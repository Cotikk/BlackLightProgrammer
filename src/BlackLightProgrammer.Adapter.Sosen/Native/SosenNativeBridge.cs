using System.IO;
using System.Runtime.InteropServices;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.Sosen.Native;

public sealed record SosenInitResult(
    bool Success,
    string PayloadRoot,
    string SdkVersion,
    IReadOnlyList<string> MissingFiles,
    string? ErrorMessage);

public sealed record SosenModelEntry(
    int Index,
    string ModelName,
    string Description,
    string FileName,
    int PowerNamed,
    string Version,
    bool IsRepeat,
    bool IsFileTypeValid,
    uint TbId0,
    uint TbId1,
    uint TbId2,
    uint TbId3);

public sealed record SosenPortEntry(
    int Index,
    string Name,
    int PortClass,
    TransportKind Transport);

public sealed record SosenCallbackEvent(
    uint EventOrCommand,
    uint Param1,
    uint Param2,
    string EventDescription,
    string? Param1ErrorDescription);

/// <summary>
/// Managed lifecycle wrapper over the 32-bit x86 Sosen <c>Programmer3.dll</c> singleton,
/// keeping native paths, callbacks, and capture marshaling isolated and thread-safe.
/// </summary>
public sealed class SosenNativeBridge : IDisposable
{
    private static readonly object s_nativeLock = new();
    private static SosenNativeBridge? s_activeOwner;
    private static string? s_savedCurrentDirectory;

    private readonly ISosenNativeBackend _backend;
    private SosenCallback1Delegate? _callback1Delegate;
    private SosenCaptureCallbackDelegate? _captureCallbackDelegate;
    private volatile string _activeTransport = "Unknown";
    private bool _disposed;

    public SosenNativeBridge()
        : this(SosenNativeBackend.Instance)
    {
    }

    internal SosenNativeBridge(ISosenNativeBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public event EventHandler<CaptureFrameEntry>? RawFrameCaptured;
    public event EventHandler<SosenCallbackEvent>? CallbackReceived;

    public bool IsInitialized { get; private set; }
    public string? ActivePayloadRoot { get; private set; }
    public int? SelectedCatalogIndex { get; private set; }
    public string? SelectedModelName { get; private set; }

    public SosenInitResult Initialize(string payloadRoot)
    {
        lock (s_nativeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (s_activeOwner is not null && !ReferenceEquals(s_activeOwner, this))
            {
                throw new InvalidOperationException(
                    "Another SosenNativeBridge instance already owns the process-global Programmer3.dll runtime. Dispose it before initializing a new instance.");
            }

            string effectivePayloadInput = string.IsNullOrWhiteSpace(payloadRoot)
                ? payloadRoot
                : ResolveCallerPathCore(payloadRoot);

            PayloadValidationResult validation = SosenPayloadLocator.Validate(effectivePayloadInput);
            if (!validation.IsValid)
            {
                return new SosenInitResult(
                    Success: false,
                    PayloadRoot: validation.NormalizedRoot,
                    SdkVersion: string.Empty,
                    MissingFiles: validation.MissingFiles,
                    ErrorMessage: SosenPayloadLocator.FormatValidationError(validation));
            }

            bool takingOwnership = !ReferenceEquals(s_activeOwner, this);
            string priorCwd = takingOwnership
                ? Environment.CurrentDirectory
                : (s_savedCurrentDirectory ?? Environment.CurrentDirectory);
            string? previousPayloadRoot = ActivePayloadRoot;

            if (takingOwnership)
            {
                s_savedCurrentDirectory = priorCwd;
                s_activeOwner = this;
            }

            bool callbacksRegistered = false;
            try
            {
                _backend.ConfigureNativeLibraryRoot(validation.NormalizedRoot);
                Environment.CurrentDirectory = validation.NormalizedRoot;

                var (dbaseDir, configDir, libraryDir) = SosenPayloadLocator.GetInitDirectories(validation.NormalizedRoot);
                _backend.InitW(dbaseDir, configDir, libraryDir);

                // Pin delegates in instance fields for the lifetime of the bridge so the GC never collects thunks.
                _callback1Delegate = OnNativeCallback1;
                _captureCallbackDelegate = OnNativeCaptureCallback;
                _backend.SetCallback1(_callback1Delegate);
                _backend.SetCaptureCallback(_captureCallbackDelegate);
                callbacksRegistered = true;

                ActivePayloadRoot = validation.NormalizedRoot;
                IsInitialized = true;

                string sdkVersion = ReadAnsiString(_backend.SdkVersion());
                return new SosenInitResult(
                    Success: true,
                    PayloadRoot: validation.NormalizedRoot,
                    SdkVersion: sdkVersion,
                    MissingFiles: Array.Empty<string>(),
                    ErrorMessage: null);
            }
            catch
            {
                if (takingOwnership)
                {
                    RollbackActiveSession(priorCwd, callbacksRegistered);
                }
                else if (IsInitialized && !string.IsNullOrEmpty(previousPayloadRoot))
                {
                    _backend.ConfigureNativeLibraryRoot(previousPayloadRoot);
                    if (Directory.Exists(previousPayloadRoot))
                    {
                        Environment.CurrentDirectory = previousPayloadRoot;
                    }
                }

                throw;
            }
        }
    }

    public string GetSdkVersion()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return ReadAnsiString(_backend.SdkVersion());
        }
    }

    public void SetAdmin(int adminLevel)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.SetAdmin(adminLevel);
        }
    }

    public IReadOnlyList<SosenModelEntry> ListCatalogModels()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();

            int count = _backend.GuidsV3Size();
            if (count <= 0)
            {
                return Array.Empty<SosenModelEntry>();
            }

            var models = new List<SosenModelEntry>(count);
            for (int i = 0; i < count; i++)
            {
                string modelName = ReadAnsiString(_backend.GuidsV3GetMdlName(i));
                string description = ReadAnsiString(_backend.GuidsV3GetMdlDescribe(i));
                string fileName = ReadAnsiString(_backend.GuidsV3GetFileName(i));
                int powerNamed = _backend.GuidsV3GetPowerNamed(i);
                string version = ReadAnsiString(_backend.GuidsV3GetVersion(i));
                bool isRepeat = _backend.GuidsV3GetRepeat(i);
                bool isFileTypeValid = _backend.GuidsV3IsFileTypeValid(i);

                // GuidsV3GetTbId unconditionally writes all 4 out pointers; never pass null.
                bool hasTbId = _backend.GuidsV3GetTbId(i, out uint tb0, out uint tb1, out uint tb2, out uint tb3);
                if (!hasTbId)
                {
                    tb0 = tb1 = tb2 = tb3 = 0;
                }

                models.Add(new SosenModelEntry(
                    Index: i,
                    ModelName: modelName,
                    Description: description,
                    FileName: fileName,
                    PowerNamed: powerNamed,
                    Version: version,
                    IsRepeat: isRepeat,
                    IsFileTypeValid: isFileTypeValid,
                    TbId0: tb0,
                    TbId1: tb1,
                    TbId2: tb2,
                    TbId3: tb3));
            }

            return models;
        }
    }

    public bool LoadCatalogModel(int index)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return LoadCatalogModelCore(index);
        }
    }

    internal bool LoadCatalogModel(SosenModelEntry expectedEntry)
    {
        ArgumentNullException.ThrowIfNull(expectedEntry);

        lock (s_nativeLock)
        {
            EnsureInitialized();

            int count = _backend.GuidsV3Size();
            if (expectedEntry.Index >= 0 &&
                expectedEntry.Index < count &&
                MatchesCatalogEntry(expectedEntry.Index, expectedEntry))
            {
                return LoadCatalogModelCore(expectedEntry.Index, expectedEntry.ModelName);
            }

            // OpenModelFileW prepends opened .ssl files into GuidsV3 and shifts DB indices forward.
            for (int i = Math.Max(0, expectedEntry.Index + 1); i < count; i++)
            {
                if (MatchesCatalogEntry(i, expectedEntry))
                {
                    return LoadCatalogModelCore(i, expectedEntry.ModelName);
                }
            }

            for (int i = 0; i < Math.Min(expectedEntry.Index, count); i++)
            {
                if (MatchesCatalogEntry(i, expectedEntry))
                {
                    return LoadCatalogModelCore(i, expectedEntry.ModelName);
                }
            }

            return false;
        }
    }

    private bool MatchesCatalogEntry(int index, SosenModelEntry expected)
    {
        string candidateName = ReadAnsiString(_backend.GuidsV3GetMdlName(index));
        if (!string.Equals(candidateName, expected.ModelName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!_backend.GuidsV3GetTbId(index, out uint tb0, out _, out uint tb2, out uint tb3) ||
            tb0 != expected.TbId0 ||
            tb2 != expected.TbId2 ||
            tb3 != expected.TbId3)
        {
            return false;
        }

        string candidateFile = ReadAnsiString(_backend.GuidsV3GetFileName(index));
        return string.Equals(candidateFile, expected.FileName, StringComparison.OrdinalIgnoreCase);
    }

    public bool SelectModel(string modelName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);
        string trimmedTarget = modelName.Trim();

        lock (s_nativeLock)
        {
            EnsureInitialized();

            int count = _backend.GuidsV3Size();
            List<(int Index, string Name)>? trimmedMatches = null;

            for (int i = 0; i < count; i++)
            {
                string candidate = ReadAnsiString(_backend.GuidsV3GetMdlName(i));
                if (string.Equals(candidate, modelName, StringComparison.OrdinalIgnoreCase))
                {
                    if (LoadCatalogModelCore(i, candidate))
                    {
                        return true;
                    }

                    continue;
                }

                if (string.Equals(candidate.Trim(), trimmedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    trimmedMatches ??= new List<(int, string)>(1);
                    trimmedMatches.Add((i, candidate));
                }
            }

            if (trimmedMatches is not null)
            {
                foreach (var (index, name) in trimmedMatches)
                {
                    if (LoadCatalogModelCore(index, name))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    public IReadOnlyList<SosenPortEntry> EnumeratePorts(int? portTypeIndex = null)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();

            if (portTypeIndex.HasValue)
            {
                _backend.SetPortTypeIndex(portTypeIndex.Value);
            }

            _backend.EnumPorts();
            int count = _backend.GetPortsCount();
            if (count <= 0)
            {
                return Array.Empty<SosenPortEntry>();
            }

            int previousSelection = _backend.GetSelectPortIndex();
            var ports = new List<SosenPortEntry>(count);

            for (int i = 0; i < count; i++)
            {
                string portName = ReadUnicodeString(_backend.GetPortName(i));
                int portClass = _backend.SelectPort(i);
                TransportKind transport = MapPortClassToTransport(portClass);
                ports.Add(new SosenPortEntry(i, portName, portClass, transport));
            }

            if (previousSelection >= 0 && previousSelection < count)
            {
                int restoredClass = _backend.SelectPort(previousSelection);
                _activeTransport = MapPortClassToTransport(restoredClass).ToString();
            }

            return ports;
        }
    }

    public int SelectPort(int index)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            int portClass = _backend.SelectPort(index);
            _activeTransport = MapPortClassToTransport(portClass).ToString();
            return portClass;
        }
    }

    public int GetSelectPortClass()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.GetSelectPortClass();
        }
    }

    public int GetSelectPortIndex()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.GetSelectPortIndex();
        }
    }

    public void SetPortTypeIndex(int portTypeIndex)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.SetPortTypeIndex(portTypeIndex);
        }
    }

    public int GetPortTypeIndex()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.GetPortTypeIndex();
        }
    }

    public void SetCommSpeedIndex(int speedIndex)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.SetCommSpeedIndex(speedIndex);
        }
    }

    public int GetCommSpeedIndex()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.GetCommSpeedIndex();
        }
    }

    public void Connect()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.Connect();
        }
    }

    public void Disconnect()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.Disconnect();
        }
    }

    public int GetParameterInt(int channel, int paramId)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.GetChannelParameter(channel, paramId);
        }
    }

    public bool SetParameterInt(int channel, int paramId, int milliValue)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.SetChannelParameter(channel, paramId, milliValue);
        }
    }

    public string GetParameterString(int channel, int paramId)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return ReadAnsiString(_backend.GetChannelParameterStr(channel, paramId));
        }
    }

    public uint GetParameterU32(int channel, int paramId)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.GetChannelParameterU32(channel, paramId);
        }
    }

    public byte[] GetModelBuffer()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            byte[] buffer = new byte[SosenNativeMethods.ActiveModelBufferSize];
            _backend.GetModel2(buffer);
            return buffer;
        }
    }

    public (byte[] ModelBuffer, uint TbId) GetModelBufferWithTbId()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            byte[] buffer = new byte[SosenNativeMethods.ActiveModelBufferSize];
            _backend.GetModel(buffer, out uint tbId);
            return (buffer, tbId);
        }
    }

    public void SetModelBuffer(byte[] modelBuffer)
    {
        ArgumentNullException.ThrowIfNull(modelBuffer);
        if (modelBuffer.Length != SosenNativeMethods.ActiveModelBufferSize)
        {
            throw new ArgumentException(
                $"Model buffer must be exactly {SosenNativeMethods.ActiveModelBufferSize} bytes, got {modelBuffer.Length}.",
                nameof(modelBuffer));
        }

        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.SetModel(modelBuffer);
            SelectedCatalogIndex = null;
            SelectedModelName = ReadAnsiString(_backend.GetChannelParameterStr(0, 1));
        }
    }

    public bool IsModelValid()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.IsModelValid();
        }
    }

    public bool IsParameterValid()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.IsParameterValid();
        }
    }

    public byte[] GetNickBuffer()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            byte[] buffer = new byte[SosenNativeMethods.NickBufferSize];
            _backend.NicksV3GetNick(buffer);
            return buffer;
        }
    }

    public byte[] PickTemperatureBuffer()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            byte[] buffer = new byte[SosenNativeMethods.PickTemperatureBufferSize];
            _backend.NicksV3PickTemperature(buffer);
            return buffer;
        }
    }

    public bool TryPickValidNtcTemperature(out double temperature)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.PickValidNtcTemperature(out temperature);
        }
    }

    public bool TryPickValidNtcResistance(out double resistance)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.PickValidNtcResistance(out resistance);
        }
    }

    public bool TryPickValidOtpTemperature(out double temperature)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.PickValidOtpTemperature(out temperature);
        }
    }

    public bool TryPickValidOtpResistance(out double resistance)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.PickValidOtpResistance(out resistance);
        }
    }

    public bool TryPickValidOtpTemperatureByChannel(int channel, out double temperature)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.PickValidOtpTemperatureByChannel(channel, out temperature);
        }
    }

    public bool TryPickValidOtpResistanceByChannel(int channel, out double resistance)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return _backend.PickValidOtpResistanceByChannel(channel, out resistance);
        }
    }

    public int OpenModelFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        lock (s_nativeLock)
        {
            EnsureInitialized();
            string fullPath = ResolveCallerPathCore(path);
            int result = _backend.OpenModelFileW(fullPath);
            if (result > 0)
            {
                SelectedCatalogIndex = null;
                SelectedModelName = ReadAnsiString(_backend.GetChannelParameterStr(0, 1));
            }

            return result;
        }
    }

    public bool SaveModelFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        lock (s_nativeLock)
        {
            EnsureInitialized();

            string fullPath = ResolveCallerPathCore(path);
            string? targetDir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            // SaveModelFile natively uses ANSI (LPStr); route non-ASCII paths through an ASCII staging file
            // so Unicode / non-ACP user paths (e.g. Turkish or CJK folders) never suffer '?' mangling.
            if (IsAsciiPath(fullPath))
            {
                return _backend.SaveModelFile(fullPath);
            }

            string tempDir = ResolveAsciiTempDirectory();
            Directory.CreateDirectory(tempDir);

            string ext = Path.GetExtension(fullPath);
            if (string.IsNullOrEmpty(ext) || !IsAsciiPath(ext))
            {
                ext = ".ssl";
            }

            string tempAsciiPath = Path.Combine(tempDir, $"blp_sosen_{Guid.NewGuid():N}{ext}");
            try
            {
                if (!_backend.SaveModelFile(tempAsciiPath) || !File.Exists(tempAsciiPath))
                {
                    return false;
                }

                File.Move(tempAsciiPath, fullPath, overwrite: true);
                return true;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempAsciiPath))
                    {
                        File.Delete(tempAsciiPath);
                    }
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }

    public string PrepareSaveModelFileName()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            return ReadAnsiString(_backend.PrepareSaveModelFileName());
        }
    }

    public void ReadLedDriver()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.ReadLedDriver();
        }
    }

    public void WriteLedDriver()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.WriteLedDriver();
        }
    }

    public void ReadProgrammer()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.ReadProgrammer();
        }
    }

    public void WriteProgrammer()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.WriteProgrammer();
        }
    }

    public void DeleteLedDriver()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.DeleteLedDriver();
        }
    }

    public void Control()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.Control();
        }
    }

    public void ControlCommand(int commandCode)
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.ControlCommand(commandCode);
        }
    }

    public void ReadTemperature()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.ReadTemperature();
        }
    }

    public void ClearTemperature()
    {
        lock (s_nativeLock)
        {
            EnsureInitialized();
            _backend.ClearTemperature();
        }
    }

    public bool TryTranslateD3ToV2(byte[] d3Buffer, out byte[] v2Buffer) =>
        TryTranslate(
            d3Buffer,
            SosenNativeMethods.TranslatorD3BufferSize,
            SosenNativeMethods.ActiveModelBufferSize,
            nameof(d3Buffer),
            _backend.TransD3ToV2,
            out v2Buffer);

    public bool TryTranslateV2ToD3(byte[] v2Buffer, out byte[] d3Buffer) =>
        TryTranslate(
            v2Buffer,
            SosenNativeMethods.ActiveModelBufferSize,
            SosenNativeMethods.TranslatorD3BufferSize,
            nameof(v2Buffer),
            _backend.TransV2ToD3,
            out d3Buffer);

    public bool TryTranslateD4ToV2(byte[] d4Buffer, out byte[] v2Buffer) =>
        TryTranslate(
            d4Buffer,
            SosenNativeMethods.TranslatorD4BufferSize,
            SosenNativeMethods.ActiveModelBufferSize,
            nameof(d4Buffer),
            _backend.TransD4ToV2,
            out v2Buffer);

    public bool TryTranslateV2ToD4(byte[] v2Buffer, out byte[] d4Buffer) =>
        TryTranslate(
            v2Buffer,
            SosenNativeMethods.ActiveModelBufferSize,
            SosenNativeMethods.TranslatorD4BufferSize,
            nameof(v2Buffer),
            _backend.TransV2ToD4,
            out d4Buffer);

    public bool TryTranslateV11ToV2(byte[] v11Buffer, out byte[] v2Buffer) =>
        TryTranslate(
            v11Buffer,
            SosenNativeMethods.TranslatorV11BufferSize,
            SosenNativeMethods.ActiveModelBufferSize,
            nameof(v11Buffer),
            _backend.TransV11ToV2,
            out v2Buffer);

    public bool TryTranslateV2ToV11(byte[] v2Buffer, out byte[] v11Buffer) =>
        TryTranslate(
            v2Buffer,
            SosenNativeMethods.ActiveModelBufferSize,
            SosenNativeMethods.TranslatorV11BufferSize,
            nameof(v2Buffer),
            _backend.TransV2ToV11,
            out v11Buffer);

    public static CaptureFrameEntry MarshalCapturePacket(IntPtr packetPtr, string transport)
    {
        if (packetPtr == IntPtr.Zero)
        {
            throw new ArgumentException("Capture packet pointer must not be null.", nameof(packetPtr));
        }

        SosenCapturePacket packet = MarshalPacket(packetPtr);
        byte[] payloadBytes = packet.CopyPayloadBytes();

        CaptureDirection direction = packet.Direction switch
        {
            1 => CaptureDirection.Tx,
            0 => CaptureDirection.Rx,
            _ => CaptureDirection.Info
        };

        DateTimeOffset timestampUtc = packet.TimestampSeconds > 0 && packet.TimestampSeconds < 4_102_444_800L
            ? DateTimeOffset.FromUnixTimeSeconds(packet.TimestampSeconds)
            : DateTimeOffset.UtcNow;

        string hexPayload = payloadBytes.Length == 0
            ? string.Empty
            : BitConverter.ToString(payloadBytes).Replace('-', ' ');

        string truncationNote = packet.PayloadLength > SosenNativeMethods.MaxCapturePayloadBytes
            ? $", truncated from {packet.PayloadLength}"
            : string.Empty;

        string summary = $"Sosen {direction} frame ({payloadBytes.Length} B{truncationNote}, tag=0x{packet.ReservedTag:X8})";

        return new CaptureFrameEntry(
            TimestampUtc: timestampUtc,
            BrandId: "sosen",
            Direction: direction,
            Transport: string.IsNullOrWhiteSpace(transport) ? "Unknown" : transport,
            Summary: summary,
            HexPayload: hexPayload);
    }

    public static TransportKind MapPortClassToTransport(int portClass) =>
        (SosenPortClass)portClass switch
        {
            SosenPortClass.FeigNfc => TransportKind.FeigNfc,
            SosenPortClass.UsbHid => TransportKind.DaliBus,
            _ => TransportKind.SerialCom
        };

    public void Dispose()
    {
        lock (s_nativeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (ReferenceEquals(s_activeOwner, this))
            {
                RollbackActiveSession(s_savedCurrentDirectory, clearCallbacks: IsInitialized);
            }
            else
            {
                _callback1Delegate = null;
                _captureCallbackDelegate = null;
                IsInitialized = false;
                ActivePayloadRoot = null;
                SelectedCatalogIndex = null;
                SelectedModelName = null;
            }
        }
    }

    private bool LoadCatalogModelCore(int index, string? preloadedModelName = null)
    {
        int count = _backend.GuidsV3Size();
        if (index < 0 || index >= count)
        {
            return false;
        }

        if (!_backend.GuidsV3GetTbId(index, out uint v0, out uint v1, out uint v2, out uint v3))
        {
            return false;
        }

        byte[] catalogBuffer = new byte[SosenNativeMethods.CatalogModelBufferSize];
        if (!_backend.GuidsV3GetModelByTbId(v0, v1, v2, v3, catalogBuffer))
        {
            return false;
        }

        byte[] modelBuffer = new byte[SosenNativeMethods.ActiveModelBufferSize];
        Buffer.BlockCopy(
            catalogBuffer,
            SosenNativeMethods.CatalogModelPayloadOffset,
            modelBuffer,
            0,
            SosenNativeMethods.ActiveModelBufferSize);

        _backend.SetModel(modelBuffer);

        SelectedCatalogIndex = index;
        SelectedModelName = preloadedModelName ?? ReadAnsiString(_backend.GuidsV3GetMdlName(index));
        return _backend.IsModelValid();
    }

    private void RollbackActiveSession(string? priorCwd, bool clearCallbacks)
    {
        if (clearCallbacks)
        {
            try
            {
                _backend.SetCallback1(null);
                _backend.SetCaptureCallback(null);
            }
            catch
            {
                // Best-effort native callback teardown.
            }
        }

        _callback1Delegate = null;
        _captureCallbackDelegate = null;
        IsInitialized = false;
        ActivePayloadRoot = null;
        SelectedCatalogIndex = null;
        SelectedModelName = null;

        if (ReferenceEquals(s_activeOwner, this))
        {
            s_activeOwner = null;
            s_savedCurrentDirectory = null;

            if (!string.IsNullOrEmpty(priorCwd) && Directory.Exists(priorCwd))
            {
                Environment.CurrentDirectory = priorCwd;
            }

            _backend.ResetDllSearchDirectory();
        }
    }

    private static string ResolveCallerPathCore(string path)
    {
        if (Path.IsPathFullyQualified(path))
        {
            return Path.GetFullPath(path);
        }

        string baseDir = !string.IsNullOrEmpty(s_savedCurrentDirectory)
            ? s_savedCurrentDirectory
            : Environment.CurrentDirectory;

        return Path.GetFullPath(path, baseDir);
    }

    private bool TryTranslate(
        byte[] source,
        int expectedSourceSize,
        int targetSize,
        string paramName,
        Func<byte[], byte[], bool> nativeTranslator,
        out byte[] output)
    {
        ArgumentNullException.ThrowIfNull(source, paramName);
        if (source.Length != expectedSourceSize)
        {
            throw new ArgumentException(
                $"Source buffer must be exactly {expectedSourceSize} bytes, got {source.Length}.",
                paramName);
        }

        lock (s_nativeLock)
        {
            EnsureInitialized();
            output = new byte[targetSize];
            return nativeTranslator(source, output);
        }
    }

    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsInitialized)
        {
            throw new InvalidOperationException("SosenNativeBridge must be initialized before calling native methods.");
        }
    }

    private void OnNativeCallback1(uint eventOrCmd, uint param1, uint param2)
    {
        try
        {
            int eventCode = unchecked((int)eventOrCmd);
            int param1Code = unchecked((int)param1);

            string eventDesc = SosenErrorCodes.DescribeEvent(eventCode);
            string? param1ErrDesc = param1 != 0 && SosenErrorCodes.IsKnownErrorCode(param1Code)
                ? SosenErrorCodes.DescribeError(param1Code)
                : null;

            CallbackReceived?.Invoke(
                this,
                new SosenCallbackEvent(eventOrCmd, param1, param2, eventDesc, param1ErrDesc));
        }
        catch
        {
            // Never let managed exceptions unwind across a native __cdecl callback boundary.
        }
    }

    private void OnNativeCaptureCallback(IntPtr packetPtr)
    {
        if (packetPtr == IntPtr.Zero)
        {
            return;
        }

        try
        {
            CaptureFrameEntry entry = MarshalCapturePacket(packetPtr, _activeTransport);
            RawFrameCaptured?.Invoke(this, entry);
        }
        catch
        {
            // Never let managed exceptions unwind across a native __cdecl callback boundary.
        }
    }

    private static unsafe SosenCapturePacket MarshalPacket(IntPtr packetPtr) =>
        *(SosenCapturePacket*)packetPtr;

    private static string ReadAnsiString(IntPtr ptr) =>
        ptr == IntPtr.Zero ? string.Empty : Marshal.PtrToStringAnsi(ptr) ?? string.Empty;

    private static string ReadUnicodeString(IntPtr ptr) =>
        ptr == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(ptr) ?? string.Empty;

    private static bool IsAsciiPath(string value)
    {
        foreach (char c in value)
        {
            if (c > 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    private static string ResolveAsciiTempDirectory()
    {
        string userTemp = Path.GetTempPath();
        if (IsAsciiPath(userTemp))
        {
            return userTemp;
        }

        string commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(commonAppData) && IsAsciiPath(commonAppData))
        {
            return Path.Combine(commonAppData, "BlackLightProgrammer", "Temp");
        }

        return Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "Temp", "BlackLightProgrammer");
    }
}
