using System.Collections;
using System.Collections.Concurrent;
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
    private readonly HashSet<string> _configuredReaders = new(StringComparer.OrdinalIgnoreCase);

    private MultiProgFeigLoadContext? _loadContext;
    private object? _wrapper;
    private PropertyInfo? _dicScanReaderProp;
    private PropertyInfo? _uiSelectReaderProp;
    private MethodInfo? _feigScanMethod;
    private MethodInfo? _frontConnectMethod;
    private MethodInfo? _frontDisConnectMethod;
    private MethodInfo? _getSysInfoMethod;
    private MethodInfo? _readFromTransmitMethod;
    private MethodInfo? _programmTransmitMethod;
    private MethodInfo? _setCfgCprMethod;
    private MethodInfo? _setCfgStandardMethod;
    private FieldInfo? _programmeIdField;
    private FieldInfo? _nfcEndSpaceField;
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

            if (_configuredReaders.Add(canonicalKey))
            {
                // NFCReaderConnect (called inside SetFEIGReaderSpecificCfg*) compares decimal deviceID.ToString().
                var decimalId = TryConvertHexToDecimalId(canonicalKey);
                _programmeIdField!.SetValue(null, decimalId);
                try
                {
                    var cfgMethod = readerName.Contains("CPR", StringComparison.OrdinalIgnoreCase)
                        ? _setCfgCprMethod!
                        : _setCfgStandardMethod!;
                    cfgMethod.Invoke(_wrapper, null);
                    log?.Invoke($"Configured FEIG NFC reader '{readerName}' ({canonicalKey}).");
                }
                catch (Exception ex)
                {
                    var detail = ex is TargetInvocationException tie && tie.InnerException is not null
                        ? tie.InnerException.Message
                        : ex.Message;
                    log?.Invoke($"FEIG reader configuration warning for '{canonicalKey}': {detail}");
                }
                finally
                {
                    BestEffortFrontDisconnectLocked();
                }
            }

            _programmeIdField!.SetValue(null, canonicalKey);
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

            var readers = ScanReadersLocked();
            var canonicalKey = TryMatchReader(readers, portId, out var matchedKey, out _)
                ? matchedKey
                : portId.Trim().ToUpperInvariant();

            // FrontConnect -> Connect compares uppercase hex deviceID.ToString("X").
            _programmeIdField!.SetValue(null, canonicalKey);
            _uiSelectReaderProp!.SetValue(_wrapper, canonicalKey);

            var rc = Convert.ToUInt32(_frontConnectMethod!.Invoke(_wrapper, null), CultureInfo.InvariantCulture);
            if (rc != 0u)
            {
                BestEffortFrontDisconnectLocked();
                throw new InvalidOperationException(
                    $"FEIG NFC reader '{canonicalKey}' could not detect an NFC driver tag (code {rc}). Place the driver's NFC antenna directly on the reader pad and retry.");
            }

            log?.Invoke($"FEIG NFC tag inventory active on reader '{canonicalKey}'.");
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
        _frontDisConnectMethod = RequireMethod(wrapperType, "FrontDisConnect");
        _getSysInfoMethod = RequireMethod(wrapperType, "GetSystemInformation");
        _readFromTransmitMethod = RequireMethod(wrapperType, "ReadfromTransmit");
        _programmTransmitMethod = RequireMethod(wrapperType, "ProgrammTransmit");
        _setCfgCprMethod = RequireMethod(wrapperType, "SetFEIGReaderSpecificCfgCPR");
        _setCfgStandardMethod = RequireMethod(wrapperType, "SetFEIGReaderSpecificCfg");

        _programmeIdField = pmType.GetField("sProgrammeID", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingFieldException("Communication.ProtocolManager", "sProgrammeID");
        _nfcEndSpaceField = pmType.GetField("uComNFCchipEndSpace", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingFieldException("Communication.ProtocolManager", "uComNFCchipEndSpace");

        _wrapper = Activator.CreateInstance(wrapperType)
            ?? throw new InvalidOperationException("Failed to create Communication.NfcFEIGWapper instance.");
    }

    private List<(string Id, string Name)> ScanReadersLocked()
    {
        var rc = Convert.ToUInt32(_feigScanMethod!.Invoke(_wrapper, null), CultureInfo.InvariantCulture);
        if (rc != 0u)
        {
            return new List<(string Id, string Name)>();
        }

        if (_dicScanReaderProp!.GetValue(_wrapper) is not IDictionary dict || dict.Count == 0)
        {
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

        return result;
    }

    private static bool TryMatchReader(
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

        canonicalKey = string.Empty;
        readerName = string.Empty;
        return false;
    }

    private static string TryConvertHexToDecimalId(string canonicalHexKey)
    {
        return uint.TryParse(canonicalHexKey, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed)
            ? parsed.ToString(CultureInfo.InvariantCulture)
            : canonicalHexKey;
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
