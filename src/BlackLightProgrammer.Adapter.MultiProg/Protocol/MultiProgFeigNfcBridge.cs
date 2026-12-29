using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.MultiProg.Protocol;

public sealed class MultiProgFeigNfcBridge : IMultiProgNfcBridge
{
    private static readonly ConcurrentDictionary<string, MultiProgFeigLoadContext> LoadContexts =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _driverDir;
    private readonly SemaphoreSlim _sync = new(1, 1);

    private MultiProgFeigLoadContext? _loadContext;
    private object? _wrapper;
    private PropertyInfo? _dicScanReaderProp;
    private PropertyInfo? _uiSelectReaderProp;
    private MethodInfo? _feigScanMethod;
    private MethodInfo? _frontConnectMethod;
    private MethodInfo? _connectMethod;
    private MethodInfo? _frontDisConnectMethod;
    private MethodInfo? _getSysInfoMethod;
    private MethodInfo? _readFromTransmitMethod;
    private MethodInfo? _programmTransmitMethod;
    private FieldInfo? _programmeIdField;
    private FieldInfo? _nfcEndSpaceField;
    private object? _feUsbInstance;
    private MethodInfo? _clearScanListMethod;
    private object? _readerPortInstance;
    private MethodInfo? _isPortConnectedMethod;
    private IReadOnlyList<(string Id, string Name)> _lastScannedReaders = Array.Empty<(string Id, string Name)>();
    private bool _disposed;

    public MultiProgFeigNfcBridge(string intelligentDriverDir)
    {
        if (string.IsNullOrWhiteSpace(intelligentDriverDir))
        {
            throw new ArgumentException("Intelligent Driver directory path is required.", nameof(intelligentDriverDir));
        }

        _driverDir = Path.GetFullPath(intelligentDriverDir.Trim());
    }

    public IReadOnlyList<DevicePortInfo> DiscoverReaders()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!TryEnsureInitialized())
            {
                return Array.Empty<DevicePortInfo>();
            }

            var readers = ScanReadersLocked();
            var list = new List<DevicePortInfo>(readers.Count);
            foreach (var (id, name) in readers)
            {
                var display = string.IsNullOrWhiteSpace(name) ? id : $"{name} ({id})";
                list.Add(new DevicePortInfo(
                    PortId: id,
                    DisplayName: display,
                    Kind: TransportKind.FeigNfc,
                    VidPid: null,
                    HardwareDescription: string.IsNullOrWhiteSpace(name) ? "FEIG NFC Reader" : name,
                    SuggestedBrandId: "multiprog"));
            }

            return list;
        }
        finally
        {
            _sync.Release();
        }
    }

    public void VerifyAndConfigureReader(string portId, Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureInitializedOrThrow();

            var readers = ScanReadersLocked();
            if (!TryMatchReader(readers, portId, out var canonicalKey, out var readerName))
            {
                throw new InvalidOperationException(
                    $"FEIG NFC reader '{portId}' was not found. Reconnect the USB cable and click Refresh.");
            }

            if (!string.Equals(portId.Trim(), canonicalKey, StringComparison.OrdinalIgnoreCase))
            {
                log?.Invoke($"Resolved synthetic port '{portId}' -> MultiProg FEIG NFC reader '{canonicalKey}' ({readerName}).");
            }

            // Do NOT invoke SetFEIGReaderSpecificCfgCPR / SetFEIGReaderSpecificCfg:
            // Communication.NfcFEIGWapper.SetFEIGReaderSpecificCfg* calls OBID.FedmIscReader.ResetCompleteConfiguration(),
            // which sends 0x83 C0 (EEPROM factory reset) followed by 0x63 (CPU Reset), rebooting the FEIG ID CPR30-USB
            // off USB mid-session and aborting the read/wait workflow. The reader is already ready for FrontConnect,
            // GetSystemInformation, ReadfromTransmit, and ProgrammTransmit without resetting its EEPROM.
            _programmeIdField!.SetValue(null, canonicalKey);
            _uiSelectReaderProp!.SetValue(_wrapper, canonicalKey);
            log?.Invoke($"Verified FEIG NFC reader '{readerName}' ({canonicalKey}).");
        }
        finally
        {
            _sync.Release();
        }
    }

    public void OpenTagSession(string portId, Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureInitializedOrThrow();

            var sw = Stopwatch.StartNew();
            var usedCachedScan = false;
            string canonicalKey;
            if (TryMatchReader(_lastScannedReaders, portId, out var cachedKey, out _))
            {
                canonicalKey = cachedKey;
                usedCachedScan = true;
            }
            else
            {
                var readers = ScanReadersLocked();
                canonicalKey = TryMatchReader(readers, portId, out var matchedKey, out _)
                    ? matchedKey
                    : portId.Trim().ToUpperInvariant();
            }

            BestEffortFrontDisconnectLocked();

            // Connect() compares uppercase hex deviceID.ToString("X"). Call single-shot Connect()
            // instead of FrontConnect() (which loops 3x internally without disconnecting on failure).
            _programmeIdField!.SetValue(null, canonicalKey);
            _uiSelectReaderProp!.SetValue(_wrapper, canonicalKey);

            var rc = Convert.ToUInt32(_connectMethod!.Invoke(_wrapper, null), CultureInfo.InvariantCulture);
            var portWasOpen = IsReaderPortConnectedLocked();
            if (rc != 0u)
            {
                BestEffortFrontDisconnectLocked();
                if (usedCachedScan && !portWasOpen)
                {
                    var freshReaders = ScanReadersLocked();
                    if (TryMatchReader(freshReaders, portId, out var freshKey, out _))
                    {
                        canonicalKey = freshKey;
                        _programmeIdField!.SetValue(null, canonicalKey);
                        _uiSelectReaderProp!.SetValue(_wrapper, canonicalKey);
                        rc = Convert.ToUInt32(_connectMethod!.Invoke(_wrapper, null), CultureInfo.InvariantCulture);
                        portWasOpen = IsReaderPortConnectedLocked();
                        if (rc != 0u)
                        {
                            BestEffortFrontDisconnectLocked();
                        }
                    }
                }
            }

            if (rc != 0u)
            {
                throw new InvalidOperationException(
                    $"FEIG NFC reader '{canonicalKey}' could not detect an NFC driver tag (code {rc}, portOpen={portWasOpen}, {sw.ElapsedMilliseconds} ms). Place the driver's NFC antenna directly on the reader pad and retry.");
            }

            log?.Invoke($"FEIG NFC tag inventory active on reader '{canonicalKey}' ({sw.ElapsedMilliseconds} ms).");
        }
        finally
        {
            _sync.Release();
        }
    }

    public void CloseTagSession()
    {
        if (_disposed)
        {
            return;
        }

        _sync.Wait();
        try
        {
            _lastScannedReaders = Array.Empty<(string Id, string Name)>();
            BestEffortFrontDisconnectLocked();
        }
        finally
        {
            _sync.Release();
        }
    }

    public void SetChipEndSpace(int nfcChipSpace)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureInitializedOrThrow();
            _nfcEndSpaceField!.SetValue(null, nfcChipSpace > 0 ? nfcChipSpace : 2048);
        }
        finally
        {
            _sync.Release();
        }
    }

    public MultiProgNfcTagInfo GetTagSystemInfo()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureInitializedOrThrow();

            var args = new object[] { string.Empty, 0, 0 };
            var rc = Convert.ToUInt32(_getSysInfoMethod!.Invoke(_wrapper, args), CultureInfo.InvariantCulture);
            if (rc != 0u)
            {
                throw new InvalidOperationException($"FEIG NFC GetSystemInformation failed (code {rc}).");
            }

            var uid = args[0] as string ?? string.Empty;
            var memSize = Convert.ToInt32(args[1], CultureInfo.InvariantCulture);
            var icRef = Convert.ToInt32(args[2], CultureInfo.InvariantCulture);
            return new MultiProgNfcTagInfo(uid, memSize, icRef);
        }
        finally
        {
            _sync.Release();
        }
    }

    public byte[] ReadBytes(uint address, uint length)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureInitializedOrThrow();

            var args = new object?[] { string.Empty, address, length, string.Empty, 0u, null, string.Empty };
            var rc = Convert.ToUInt32(_readFromTransmitMethod!.Invoke(_wrapper, args), CultureInfo.InvariantCulture);
            var err = args[6] as string ?? string.Empty;
            if (rc != 0u || args[5] is not byte[] bytes || bytes.Length < length)
            {
                throw new InvalidOperationException(
                    $"FEIG NFC read failed at 0x{address:X4} ({length} B): rc={rc} err='{err}'");
            }

            return bytes.Length == length ? bytes : bytes[..(int)length];
        }
        finally
        {
            _sync.Release();
        }
    }

    public void WriteBytes(uint address, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureInitializedOrThrow();

            var args = new object?[] { string.Empty, address, data, string.Empty, 0 };
            var rc = Convert.ToUInt32(_programmTransmitMethod!.Invoke(_wrapper, args), CultureInfo.InvariantCulture);
            var err = args[3] as string ?? string.Empty;
            if (rc != 0u)
            {
                throw new InvalidOperationException(
                    $"FEIG NFC write failed at 0x{address:X4} ({data.Length} B): rc={rc} err='{err}'");
            }
        }
        finally
        {
            _sync.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _sync.Wait();
        try
        {
            _lastScannedReaders = Array.Empty<(string Id, string Name)>();
            BestEffortFrontDisconnectLocked();
        }
        finally
        {
            _sync.Release();
            _sync.Dispose();
        }
    }

    private bool TryEnsureInitialized()
    {
        if (_wrapper is not null)
        {
            return true;
        }

        var commDll = Path.Combine(_driverDir, "Communication.dll");
        if (!File.Exists(commDll))
        {
            return false;
        }

        EnsureInitializedOrThrow();
        return true;
    }

    private void EnsureInitializedOrThrow()
    {
        if (_wrapper is not null)
        {
            return;
        }

        var commDll = Path.Combine(_driverDir, "Communication.dll");
        if (!File.Exists(commDll))
        {
            throw new FileNotFoundException(
                $"MultiProg FEIG assembly not found at '{commDll}'. Run scripts/stage-multiprog-vendor.ps1.",
                commDll);
        }

        SetDllDirectoryW(_driverDir);
        _loadContext ??= LoadContexts.GetOrAdd(_driverDir, static dir => new MultiProgFeigLoadContext(dir));

        var commAsm = _loadContext.LoadFromAssemblyPath(commDll);
        var wrapperType = commAsm.GetType("Communication.NfcFEIGWapper", throwOnError: true)!;
        var pmType = commAsm.GetType("Communication.ProtocolManager", throwOnError: true)!;

        _dicScanReaderProp = wrapperType.GetProperty("DicScanReader", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new MissingMemberException("Communication.NfcFEIGWapper", "DicScanReader");
        _uiSelectReaderProp = wrapperType.GetProperty("UiSelectReader", BindingFlags.Public | BindingFlags.Instance)
            ?? throw new MissingMemberException("Communication.NfcFEIGWapper", "UiSelectReader");
        _feigScanMethod = RequireMethod(wrapperType, "FEIG_Scan");
        _frontConnectMethod = RequireMethod(wrapperType, "FrontConnect");
        _connectMethod = wrapperType.GetMethod("Connect", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            ?? _frontConnectMethod;
        _frontDisConnectMethod = RequireMethod(wrapperType, "FrontDisConnect");
        _getSysInfoMethod = RequireMethod(wrapperType, "GetSystemInformation");
        _readFromTransmitMethod = RequireMethod(wrapperType, "ReadfromTransmit");
        _programmTransmitMethod = RequireMethod(wrapperType, "ProgrammTransmit");

        _programmeIdField = pmType.GetField("sProgrammeID", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingFieldException("Communication.ProtocolManager", "sProgrammeID");
        _nfcEndSpaceField = pmType.GetField("uComNFCchipEndSpace", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingFieldException("Communication.ProtocolManager", "uComNFCchipEndSpace");

        _wrapper = Activator.CreateInstance(wrapperType)
            ?? throw new InvalidOperationException("Failed to create Communication.NfcFEIGWapper instance.");

        TryBindFeUsbClearScanList(wrapperType, _wrapper);
        TryBindReaderPortConnected(wrapperType, _wrapper);
    }

    private void TryBindReaderPortConnected(Type wrapperType, object wrapper)
    {
        try
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var readerField = wrapperType.GetField("reader", flags);
            var reader = readerField?.GetValue(wrapper);
            if (reader is null)
            {
                return;
            }

            var portField = reader.GetType().GetField("IPort", flags);
            var port = portField?.GetValue(reader);
            if (port is null)
            {
                return;
            }

            var isConnectedMethod = port.GetType().GetMethod("IsConnected", flags, binder: null, Type.EmptyTypes, modifiers: null);
            if (isConnectedMethod is null)
            {
                return;
            }

            _readerPortInstance = port;
            _isPortConnectedMethod = isConnectedMethod;
        }
        catch
        {
            _readerPortInstance = null;
            _isPortConnectedMethod = null;
        }
    }

    private bool IsReaderPortConnectedLocked()
    {
        if (_readerPortInstance is null || _isPortConnectedMethod is null)
        {
            return false;
        }

        try
        {
            return _isPortConnectedMethod.Invoke(_readerPortInstance, null) is true;
        }
        catch
        {
            return false;
        }
    }

    private void TryBindFeUsbClearScanList(Type wrapperType, object wrapper)
    {
        try
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var usbManField = wrapperType.GetField("usbMan", flags);
            var usbMan = usbManField?.GetValue(wrapper);
            if (usbMan is null)
            {
                return;
            }

            var feUsbField = usbMan.GetType().GetField("mFeUsbLib", flags);
            var feUsb = feUsbField?.GetValue(usbMan);
            if (feUsb is null)
            {
                return;
            }

            var clearMethod = feUsb.GetType().GetMethod("ClearScanList", flags, binder: null, Type.EmptyTypes, modifiers: null);
            if (clearMethod is null)
            {
                return;
            }

            _feUsbInstance = feUsb;
            _clearScanListMethod = clearMethod;
        }
        catch
        {
            _feUsbInstance = null;
            _clearScanListMethod = null;
        }
    }

    private void ClearFeigUsbScanListLocked()
    {
        if (_feUsbInstance is null || _clearScanListMethod is null)
        {
            return;
        }

        try
        {
            _clearScanListMethod.Invoke(_feUsbInstance, null);
        }
        catch
        {
            // Best-effort clear; FEIG_Scan will still run and report its own status.
        }
    }

    private List<(string Id, string Name)> ScanReadersLocked()
    {
        ClearFeigUsbScanListLocked();

        var rc = Convert.ToUInt32(_feigScanMethod!.Invoke(_wrapper, null), CultureInfo.InvariantCulture);
        if (rc != 0u)
        {
            _lastScannedReaders = Array.Empty<(string Id, string Name)>();
            return new List<(string Id, string Name)>();
        }

        if (_dicScanReaderProp!.GetValue(_wrapper) is not IDictionary dict || dict.Count == 0)
        {
            _lastScannedReaders = Array.Empty<(string Id, string Name)>();
            return new List<(string Id, string Name)>();
        }

        var result = new List<(string Id, string Name)>(dict.Count);
        foreach (DictionaryEntry entry in dict)
        {
            var id = entry.Key?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var name = entry.Value?.ToString()?.Trim() ?? string.Empty;
            result.Add((id, name));
        }

        _lastScannedReaders = result;
        return result;
    }

    internal static bool TryMatchReader(
        IReadOnlyList<(string Id, string Name)> readers,
        string requestedPortId,
        out string canonicalKey,
        out string readerName)
    {
        var trimmed = requestedPortId.Trim();
        foreach (var (id, name) in readers)
        {
            if (string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                canonicalKey = id;
                readerName = name;
                return true;
            }
        }

        if (trimmed.StartsWith("FEIG-USB-", StringComparison.OrdinalIgnoreCase) && readers.Count > 0)
        {
            (string Id, string Name) matched;
            if (readers.Count == 1)
            {
                matched = readers[0];
            }
            else
            {
                var suffix = trimmed["FEIG-USB-".Length..];
                if (int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
                    index >= 0 && index < readers.Count)
                {
                    matched = readers[index];
                }
                else
                {
                    matched = readers[0];
                }
            }

            canonicalKey = matched.Id;
            readerName = matched.Name;
            return true;
        }

        canonicalKey = string.Empty;
        readerName = string.Empty;
        return false;
    }

    private void BestEffortFrontDisconnectLocked()
    {
        if (_wrapper is null || _frontDisConnectMethod is null)
        {
            return;
        }

        try
        {
            _frontDisConnectMethod.Invoke(_wrapper, null);
        }
        catch
        {
            // Ignore cleanup disconnect errors.
        }
    }

    private static MethodInfo RequireMethod(Type type, string name) =>
        type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new MissingMethodException(type.FullName, name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    private sealed class MultiProgFeigLoadContext : AssemblyLoadContext
    {
        private readonly string _driverDir;

        public MultiProgFeigLoadContext(string driverDir)
            : base(name: $"MultiProgFEIG:{driverDir}", isCollectible: false)
        {
            _driverDir = Path.GetFullPath(driverDir);
            Resolving += OnResolving;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            return ResolveManaged(assemblyName);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var direct = Path.Combine(_driverDir, unmanagedDllName);
            if (File.Exists(direct))
            {
                return LoadUnmanagedDllFromPath(direct);
            }

            if (!unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var withExt = Path.Combine(_driverDir, unmanagedDllName + ".dll");
                if (File.Exists(withExt))
                {
                    return LoadUnmanagedDllFromPath(withExt);
                }
            }

            return IntPtr.Zero;
        }

        private Assembly? OnResolving(AssemblyLoadContext context, AssemblyName assemblyName) =>
            ResolveManaged(assemblyName);

        private Assembly? ResolveManaged(AssemblyName assemblyName)
        {
            var simpleName = assemblyName.Name;
            if (string.IsNullOrWhiteSpace(simpleName))
            {
                return null;
            }

            var candidate = Path.Combine(_driverDir, simpleName + ".dll");
            return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
        }
    }
}
