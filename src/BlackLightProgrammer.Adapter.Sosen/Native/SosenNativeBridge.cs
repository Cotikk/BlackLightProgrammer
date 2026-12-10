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
    private readonly object _nativeLock = new();
    private SosenCallback1Delegate? _callback1Delegate;
    private SosenCaptureCallbackDelegate? _captureCallbackDelegate;
    private string? _previousCurrentDirectory;
    private volatile string _activeTransport = "Unknown";
    private bool _disposed;

    public event EventHandler<CaptureFrameEntry>? RawFrameCaptured;
    public event EventHandler<SosenCallbackEvent>? CallbackReceived;

    public bool IsInitialized { get; private set; }
    public string? ActivePayloadRoot { get; private set; }
    public int? SelectedCatalogIndex { get; private set; }
    public string? SelectedModelName { get; private set; }

    public SosenInitResult Initialize(string payloadRoot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        PayloadValidationResult validation = SosenPayloadLocator.Validate(payloadRoot);
        if (!validation.IsValid)
        {
            return new SosenInitResult(
                Success: false,
                PayloadRoot: validation.NormalizedRoot,
                SdkVersion: string.Empty,
                MissingFiles: validation.MissingFiles,
                ErrorMessage: SosenPayloadLocator.FormatValidationError(validation));
        }

        lock (_nativeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _previousCurrentDirectory ??= Environment.CurrentDirectory;

            SosenNativeMethods.ConfigureNativeLibraryRoot(validation.NormalizedRoot);
            Environment.CurrentDirectory = validation.NormalizedRoot;

            var (dbaseDir, configDir, libraryDir) = SosenPayloadLocator.GetInitDirectories(validation.NormalizedRoot);
            SosenNativeMethods.InitW(dbaseDir, configDir, libraryDir);

            // Pin delegates in instance fields for the lifetime of the bridge so the GC never collects thunks.
            _callback1Delegate = OnNativeCallback1;
            _captureCallbackDelegate = OnNativeCaptureCallback;
            SosenNativeMethods.SetCallback1(_callback1Delegate);
            SosenNativeMethods.SetCaptureCallback(_captureCallbackDelegate);

            ActivePayloadRoot = validation.NormalizedRoot;
            IsInitialized = true;

            string sdkVersion = ReadAnsiString(SosenNativeMethods.SdkVersion());
            return new SosenInitResult(
                Success: true,
                PayloadRoot: validation.NormalizedRoot,
                SdkVersion: sdkVersion,
                MissingFiles: Array.Empty<string>(),
                ErrorMessage: null);
        }
    }

    public string GetSdkVersion()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return ReadAnsiString(SosenNativeMethods.SdkVersion());
        }
    }

    public void SetAdmin(int adminLevel)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.SetAdmin(adminLevel);
        }
    }

    public IReadOnlyList<SosenModelEntry> ListCatalogModels()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();

            int count = SosenNativeMethods.GuidsV3Size();
            if (count <= 0)
            {
                return Array.Empty<SosenModelEntry>();
            }

            var models = new List<SosenModelEntry>(count);
            for (int i = 0; i < count; i++)
            {
                string modelName = ReadAnsiString(SosenNativeMethods.GuidsV3GetMdlName(i));
                string description = ReadAnsiString(SosenNativeMethods.GuidsV3GetMdlDescribe(i));
                string fileName = ReadAnsiString(SosenNativeMethods.GuidsV3GetFileName(i));
                int powerNamed = SosenNativeMethods.GuidsV3GetPowerNamed(i);
                string version = ReadAnsiString(SosenNativeMethods.GuidsV3GetVersion(i));
                bool isRepeat = SosenNativeMethods.GuidsV3GetRepeat(i);
                bool isFileTypeValid = SosenNativeMethods.GuidsV3IsFileTypeValid(i);

                // GuidsV3GetTbId unconditionally writes all 4 out pointers; never pass null.
                bool hasTbId = SosenNativeMethods.GuidsV3GetTbId(i, out uint tb0, out uint tb1, out uint tb2, out uint tb3);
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
        lock (_nativeLock)
        {
            EnsureInitialized();

            int count = SosenNativeMethods.GuidsV3Size();
            if (index < 0 || index >= count)
            {
                return false;
            }

            if (!SosenNativeMethods.GuidsV3GetTbId(index, out uint v0, out uint v1, out uint v2, out uint v3))
            {
                return false;
            }

            byte[] catalogBuffer = new byte[SosenNativeMethods.CatalogModelBufferSize];
            if (!SosenNativeMethods.GuidsV3GetModelByTbId(v0, v1, v2, v3, catalogBuffer))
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

            SosenNativeMethods.SetModel(modelBuffer);

            SelectedCatalogIndex = index;
            SelectedModelName = ReadAnsiString(SosenNativeMethods.GuidsV3GetMdlName(index));
            return SosenNativeMethods.IsModelValid();
        }
    }

    public bool SelectModel(string modelName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);

        IReadOnlyList<SosenModelEntry> models = ListCatalogModels();
        SosenModelEntry? match = models.FirstOrDefault(m =>
            string.Equals(m.ModelName, modelName, StringComparison.OrdinalIgnoreCase))
            ?? models.FirstOrDefault(m =>
                string.Equals(m.ModelName.Trim(), modelName.Trim(), StringComparison.OrdinalIgnoreCase));

        return match is not null && LoadCatalogModel(match.Index);
    }

    public IReadOnlyList<SosenPortEntry> EnumeratePorts(int? portTypeIndex = null)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();

            if (portTypeIndex.HasValue)
            {
                SosenNativeMethods.SetPortTypeIndex(portTypeIndex.Value);
            }

            SosenNativeMethods.EnumPorts();
            int count = SosenNativeMethods.GetPortsCount();
            if (count <= 0)
            {
                return Array.Empty<SosenPortEntry>();
            }

            int previousSelection = SosenNativeMethods.GetSelectPortIndex();
            var ports = new List<SosenPortEntry>(count);

            for (int i = 0; i < count; i++)
            {
                string portName = ReadUnicodeString(SosenNativeMethods.GetPortName(i));
                int portClass = SosenNativeMethods.SelectPort(i);
                TransportKind transport = MapPortClassToTransport(portClass);
                ports.Add(new SosenPortEntry(i, portName, portClass, transport));
            }

            if (previousSelection >= 0 && previousSelection < count)
            {
                int restoredClass = SosenNativeMethods.SelectPort(previousSelection);
                _activeTransport = MapPortClassToTransport(restoredClass).ToString();
            }

            return ports;
        }
    }

    public int SelectPort(int index)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            int portClass = SosenNativeMethods.SelectPort(index);
            _activeTransport = MapPortClassToTransport(portClass).ToString();
            return portClass;
        }
    }

    public int GetSelectPortClass()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.GetSelectPortClass();
        }
    }

    public int GetSelectPortIndex()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.GetSelectPortIndex();
        }
    }

    public void SetPortTypeIndex(int portTypeIndex)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.SetPortTypeIndex(portTypeIndex);
        }
    }

    public int GetPortTypeIndex()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.GetPortTypeIndex();
        }
    }

    public void SetCommSpeedIndex(int speedIndex)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.SetCommSpeedIndex(speedIndex);
        }
    }

    public int GetCommSpeedIndex()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.GetCommSpeedIndex();
        }
    }

    public void Connect()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.Connect();
        }
    }

    public void Disconnect()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.Disconnect();
        }
    }

    public int GetParameterInt(int channel, int paramId)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.GetChannelParameter(channel, paramId);
        }
    }

    public bool SetParameterInt(int channel, int paramId, int milliValue)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.SetChannelParameter(channel, paramId, milliValue);
        }
    }

    public string GetParameterString(int channel, int paramId)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return ReadAnsiString(SosenNativeMethods.GetChannelParameterStr(channel, paramId));
        }
    }

    public uint GetParameterU32(int channel, int paramId)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.GetChannelParameterU32(channel, paramId);
        }
    }

    public byte[] GetModelBuffer()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            byte[] buffer = new byte[SosenNativeMethods.ActiveModelBufferSize];
            SosenNativeMethods.GetModel2(buffer);
            return buffer;
        }
    }

    public (byte[] ModelBuffer, uint TbId) GetModelBufferWithTbId()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            byte[] buffer = new byte[SosenNativeMethods.ActiveModelBufferSize];
            SosenNativeMethods.GetModel(buffer, out uint tbId);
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

        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.SetModel(modelBuffer);
            SelectedCatalogIndex = null;
            SelectedModelName = ReadAnsiString(SosenNativeMethods.GetChannelParameterStr(0, 1));
        }
    }

    public bool IsModelValid()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.IsModelValid();
        }
    }

    public bool IsParameterValid()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.IsParameterValid();
        }
    }

    public byte[] GetNickBuffer()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            byte[] buffer = new byte[SosenNativeMethods.NickBufferSize];
            SosenNativeMethods.NicksV3GetNick(buffer);
            return buffer;
        }
    }

    public byte[] PickTemperatureBuffer()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            byte[] buffer = new byte[SosenNativeMethods.PickTemperatureBufferSize];
            SosenNativeMethods.NicksV3PickTemperature(buffer);
            return buffer;
        }
    }

    public bool TryPickValidNtcTemperature(out double temperature)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.PickValidNtcTemperature(out temperature);
        }
    }

    public bool TryPickValidNtcResistance(out double resistance)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.PickValidNtcResistance(out resistance);
        }
    }

    public bool TryPickValidOtpTemperature(out double temperature)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.PickValidOtpTemperature(out temperature);
        }
    }

    public bool TryPickValidOtpResistance(out double resistance)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.PickValidOtpResistance(out resistance);
        }
    }

    public bool TryPickValidOtpTemperatureByChannel(int channel, out double temperature)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.PickValidOtpTemperatureByChannel(channel, out temperature);
        }
    }

    public bool TryPickValidOtpResistanceByChannel(int channel, out double resistance)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            return SosenNativeMethods.PickValidOtpResistanceByChannel(channel, out resistance);
        }
    }

    public int OpenModelFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        lock (_nativeLock)
        {
            EnsureInitialized();
            int result = SosenNativeMethods.OpenModelFileW(Path.GetFullPath(path));
            if (result > 0)
            {
                SelectedCatalogIndex = null;
                SelectedModelName = ReadAnsiString(SosenNativeMethods.GetChannelParameterStr(0, 1));
            }

            return result;
        }
    }

    public bool SaveModelFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath = Path.GetFullPath(path);
        string? targetDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        lock (_nativeLock)
        {
            EnsureInitialized();

            // SaveModelFile natively uses ANSI (LPStr); route non-ASCII paths through an ASCII staging file
            // so Unicode / non-ACP user paths (e.g. Turkish or CJK folders) never suffer '?' mangling.
            if (IsAsciiPath(fullPath))
            {
                return SosenNativeMethods.SaveModelFile(fullPath);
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
                if (!SosenNativeMethods.SaveModelFile(tempAsciiPath) || !File.Exists(tempAsciiPath))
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
        lock (_nativeLock)
        {
            EnsureInitialized();
            return ReadAnsiString(SosenNativeMethods.PrepareSaveModelFileName());
        }
    }

    public void ReadLedDriver()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.ReadLedDriver();
        }
    }

    public void WriteLedDriver()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.WriteLedDriver();
        }
    }

    public void ReadProgrammer()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.ReadProgrammer();
        }
    }

    public void WriteProgrammer()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.WriteProgrammer();
        }
    }

    public void DeleteLedDriver()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.DeleteLedDriver();
        }
    }

    public void Control()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.Control();
        }
    }

    public void ControlCommand(int commandCode)
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.ControlCommand(commandCode);
        }
    }

    public void ReadTemperature()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.ReadTemperature();
        }
    }

    public void ClearTemperature()
    {
        lock (_nativeLock)
        {
            EnsureInitialized();
            SosenNativeMethods.ClearTemperature();
        }
    }

    public bool TryTranslateD3ToV2(byte[] d3Buffer, out byte[] v2Buffer) =>
        TryTranslate(
            d3Buffer,
            SosenNativeMethods.TranslatorD3BufferSize,
            SosenNativeMethods.ActiveModelBufferSize,
            nameof(d3Buffer),
            SosenNativeMethods.TransD3ToV2,
            out v2Buffer);

    public bool TryTranslateV2ToD3(byte[] v2Buffer, out byte[] d3Buffer) =>
        TryTranslate(
            v2Buffer,
            SosenNativeMethods.ActiveModelBufferSize,
            SosenNativeMethods.TranslatorD3BufferSize,
            nameof(v2Buffer),
            SosenNativeMethods.TransV2ToD3,
            out d3Buffer);

    public bool TryTranslateD4ToV2(byte[] d4Buffer, out byte[] v2Buffer) =>
        TryTranslate(
            d4Buffer,
            SosenNativeMethods.TranslatorD4BufferSize,
            SosenNativeMethods.ActiveModelBufferSize,
            nameof(d4Buffer),
            SosenNativeMethods.TransD4ToV2,
            out v2Buffer);

    public bool TryTranslateV2ToD4(byte[] v2Buffer, out byte[] d4Buffer) =>
        TryTranslate(
            v2Buffer,
            SosenNativeMethods.ActiveModelBufferSize,
            SosenNativeMethods.TranslatorD4BufferSize,
            nameof(v2Buffer),
            SosenNativeMethods.TransV2ToD4,
            out d4Buffer);

    public bool TryTranslateV11ToV2(byte[] v11Buffer, out byte[] v2Buffer) =>
        TryTranslate(
            v11Buffer,
            SosenNativeMethods.TranslatorV11BufferSize,
            SosenNativeMethods.ActiveModelBufferSize,
            nameof(v11Buffer),
            SosenNativeMethods.TransV11ToV2,
            out v2Buffer);

    public bool TryTranslateV2ToV11(byte[] v2Buffer, out byte[] v11Buffer) =>
        TryTranslate(
            v2Buffer,
            SosenNativeMethods.ActiveModelBufferSize,
            SosenNativeMethods.TranslatorV11BufferSize,
            nameof(v2Buffer),
            SosenNativeMethods.TransV2ToV11,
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
        lock (_nativeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (IsInitialized)
            {
                try
                {
                    SosenNativeMethods.SetCallback1(null);
                    SosenNativeMethods.SetCaptureCallback(null);
                }
                catch
                {
                    // Best-effort native callback teardown.
                }

                IsInitialized = false;
            }

            _callback1Delegate = null;
            _captureCallbackDelegate = null;

            if (!string.IsNullOrEmpty(_previousCurrentDirectory) && Directory.Exists(_previousCurrentDirectory))
            {
                Environment.CurrentDirectory = _previousCurrentDirectory;
            }

            _previousCurrentDirectory = null;
            SosenNativeMethods.ResetDllSearchDirectory();
        }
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

        lock (_nativeLock)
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
