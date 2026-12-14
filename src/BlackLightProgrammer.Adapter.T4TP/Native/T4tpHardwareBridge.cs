using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.T4TP.Native;

public sealed class T4tpHardwareBridge : IT4tpHardwareBridge
{
    private readonly T4tpPayloadPaths _paths;
    private readonly Action<string>? _diagnosticLog;
    private readonly SemaphoreSlim _hwLock = new(1, 1);

    private readonly Assembly _apiAssembly;
    private readonly Type _apiType;
    private readonly Type _interfaceTypeEnum;
    private readonly Type _driverInfoType;
    private readonly EventInfo? _progressChangedEvent;
    private readonly EventInfo? _programmingStatusChangedEvent;

    private bool _disposed;

    public T4tpHardwareBridge(T4tpPayloadPaths paths, Action<string>? diagnosticLog = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _diagnosticLog = diagnosticLog;

        EnsureNativeSearchPath(_paths.ProgDir);
        RegisterAssemblyResolver(_paths.ProgDir);

        _apiAssembly = Assembly.LoadFrom(_paths.ProgrammingApiPath);
        _apiType = _apiAssembly.GetType("ProgrammingAPI.ProgrammingAPI", throwOnError: true)!;
        _interfaceTypeEnum = _apiAssembly.GetType("ProgrammingAPI.Helper+InterfaceType", throwOnError: true)!;
        _driverInfoType = _apiAssembly.GetType("ProgrammingAPI.DriverInfo", throwOnError: true)!;
        _progressChangedEvent = _apiType.GetEvent("ProgressChanged", BindingFlags.Public | BindingFlags.Static);
        _programmingStatusChangedEvent = _apiType.GetEvent("ProgrammingStatusChanged", BindingFlags.Public | BindingFlags.Static);

        var versionProp = _apiType.GetProperty("Version", BindingFlags.Public | BindingFlags.Static);
        ApiVersion = versionProp?.GetValue(null) as string ?? "unknown";
    }

    public string ApiVersion { get; }

    public IReadOnlyList<DevicePortInfo> DiscoverInterfaces()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var ports = new List<DevicePortInfo>();
        try
        {
            var rawList = InvokeStatic("GetInterfaceList") as IEnumerable;
            if (rawList is null)
            {
                return ports;
            }

            foreach (var item in rawList)
            {
                if (item is null)
                {
                    continue;
                }

                var t = item.GetType();
                var rawType = t.GetProperty("Type")?.GetValue(item);
                var typeCode = rawType is not null ? Convert.ToInt32(rawType) : 0;

                TransportKind? transport = typeCode switch
                {
                    1 => TransportKind.DaliBus,  // ProgrammingInterfaceType.ProgrammingInteface_DALI
                    2 => TransportKind.FeigNfc,  // ProgrammingInterfaceType.ProgrammingInteface_NFC
                    _ => null
                };

                if (!transport.HasValue)
                {
                    continue;
                }

                var id = t.GetProperty("ID")?.GetValue(item) as string;
                var formattedId = t.GetProperty("FormattedID")?.GetValue(item) as string;
                var name = t.GetProperty("Name")?.GetValue(item) as string;
                var version = t.GetProperty("Version")?.GetValue(item) as string;
                var typeString = t.GetProperty("TypeString")?.GetValue(item) as string;

                var portId = FirstNonEmpty(id, formattedId, name);
                if (string.IsNullOrWhiteSpace(portId))
                {
                    continue;
                }

                var displayName = !string.IsNullOrWhiteSpace(name) && !string.Equals(name, portId, StringComparison.OrdinalIgnoreCase)
                    ? $"{name} ({portId})"
                    : portId;

                var hwDesc = string.Join(" ", new[] { typeString, version }.Where(s => !string.IsNullOrWhiteSpace(s)));

                ports.Add(new DevicePortInfo(
                    PortId: portId,
                    DisplayName: displayName,
                    Kind: transport.Value,
                    VidPid: null,
                    HardwareDescription: string.IsNullOrWhiteSpace(hwDesc) ? null : hwDesc,
                    SuggestedBrandId: "t4tp"));
            }
        }
        catch (Exception ex)
        {
            _diagnosticLog?.Invoke($"ProgrammingAPI.GetInterfaceList failed: {ex.Message}");
        }

        return ports;
    }

    public async Task<T4tpDriverIdentity> ReadDriverInfoAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(iface);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _hwLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            return await Task.Run(() =>
            {
                DisableCloudAndResultUpdates();

                var driverInfo = Activator.CreateInstance(
                    _driverInfoType,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty);

                var ifaceEnum = Enum.ToObject(_interfaceTypeEnum, iface.InterfaceTypeValue);
                var args = new object?[] { driverInfo, ifaceEnum, iface.InterfaceName };
                var rawRc = InvokeStatic("ReadDriverInfo", args);
                var rc = rawRc is not null ? Convert.ToInt32(rawRc) : 1;

                if (rc != 0)
                {
                    throw new InvalidOperationException(
                        $"ReadDriverInfo failed on '{iface.DisplayLabel}': {T4tpErrorCodes.FormatReturnCode(rc)}");
                }

                var updatedInfo = args[0]!;
                var gtin = GetFieldOrPropertyString(_driverInfoType, updatedInfo, "Gtin");
                var fw = GetFieldOrPropertyString(_driverInfoType, updatedInfo, "FWVersion");
                var hw = GetFieldOrPropertyString(_driverInfoType, updatedInfo, "HWVersion");
                var sn = GetFieldOrPropertyString(_driverInfoType, updatedInfo, "SerialNumber");
                var modelId = GetFieldOrPropertyString(_driverInfoType, updatedInfo, "ModelID");

                return new T4tpDriverIdentity(
                    Gtin: gtin,
                    ModelId: modelId,
                    FwVersion: fw,
                    HwVersion: hw,
                    SerialNumber: sn);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _hwLock.Release();
        }
    }

    public async Task<byte[]> ReadbackDriverAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(iface);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _hwLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            DisableCloudAndResultUpdates();

            var ifaceEnum = Enum.ToObject(_interfaceTypeEnum, iface.InterfaceTypeValue);
            using var cancelReg = ct.Register(SafeAbort);

            var taskObj = InvokeStatic("EcgReadbackAsync", ifaceEnum, iface.InterfaceName)
                ?? throw new InvalidOperationException("ProgrammingAPI.EcgReadbackAsync returned null.");

            var task = (Task)taskObj;
            await task.ConfigureAwait(false);

            var resultProp = taskObj.GetType().GetProperty("Result")
                ?? throw new InvalidOperationException("Readback task does not expose Result property.");

            return resultProp.GetValue(taskObj) as byte[] ?? Array.Empty<byte>();
        }
        finally
        {
            _hwLock.Release();
        }
    }

    public async Task<T4tpProgramResult> ProgramFileAsync(
        string osrtupPath,
        T4tpResolvedInterface iface,
        bool allowFamilyProgramming,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(osrtupPath);
        ArgumentNullException.ThrowIfNull(iface);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _hwLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            DisableCloudAndResultUpdates();
            InvokeStatic("ConfigureFamilyProgramming", !allowFamilyProgramming);

            var ifaceEnum = Enum.ToObject(_interfaceTypeEnum, iface.InterfaceTypeValue);
            var loadResult = InvokeStatic("LoadProductionFile", osrtupPath, ifaceEnum, iface.InterfaceName);
            var loadCode = loadResult is not null ? Convert.ToInt32(loadResult) : 1;
            if (loadCode != 0)
            {
                return new T4tpProgramResult(
                    loadCode,
                    T4tpErrorCodes.FormatReturnCode(loadCode),
                    Succeeded: false);
            }

            var callbackSink = new ProgressCallbackSink(onProgress);
            Delegate? progressDelegate = null;
            Delegate? statusDelegate = null;

            if (_progressChangedEvent?.EventHandlerType is Type progressHandlerType)
            {
                progressDelegate = Delegate.CreateDelegate(
                    progressHandlerType,
                    callbackSink,
                    typeof(ProgressCallbackSink).GetMethod(nameof(ProgressCallbackSink.OnProgress))!);
                _progressChangedEvent.AddEventHandler(null, progressDelegate);
            }

            if (_programmingStatusChangedEvent?.EventHandlerType is Type statusHandlerType)
            {
                statusDelegate = Delegate.CreateDelegate(
                    statusHandlerType,
                    callbackSink,
                    typeof(ProgressCallbackSink).GetMethod(nameof(ProgressCallbackSink.OnStatus))!);
                _programmingStatusChangedEvent.AddEventHandler(null, statusDelegate);
            }

            try
            {
                using var cancelReg = ct.Register(SafeAbort);
                var taskObj = InvokeStatic(
                    "ProgramAsync",
                    0,                         // boxProgrammingEcgNumber
                    0,                         // antennaPowerSelectedIndex
                    !allowFamilyProgramming,   // disableFamilyProgramming
                    false)                     // disablePowerOnCheck MUST stay false
                    ?? throw new InvalidOperationException("ProgrammingAPI.ProgramAsync returned null.");

                var task = (Task)taskObj;
                await task.ConfigureAwait(false);

                var resultProp = taskObj.GetType().GetProperty("Result")
                    ?? throw new InvalidOperationException("ProgramAsync task does not expose Result property.");
                var rawEnumResult = resultProp.GetValue(taskObj);
                var code = rawEnumResult is not null ? Convert.ToInt32(rawEnumResult) : 1;

                return new T4tpProgramResult(
                    code,
                    T4tpErrorCodes.FormatReturnCode(code),
                    Succeeded: code == 0);
            }
            finally
            {
                if (progressDelegate is not null && _progressChangedEvent is not null)
                {
                    _progressChangedEvent.RemoveEventHandler(null, progressDelegate);
                }

                if (statusDelegate is not null && _programmingStatusChangedEvent is not null)
                {
                    _programmingStatusChangedEvent.RemoveEventHandler(null, statusDelegate);
                }
            }
        }
        finally
        {
            _hwLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _hwLock.Dispose();
    }

    private void DisableCloudAndResultUpdates()
    {
        InvokeStatic("SetCloudEnable", false);
        InvokeStatic("SetUpdateResultsEnable", false);
    }

    private void SafeAbort()
    {
        try
        {
            InvokeStatic("Abort");
        }
        catch
        {
            // Best-effort abort when CancellationToken fires.
        }
    }

    private object? InvokeStatic(string methodName, params object?[] args)
    {
        var method = FindMatchingStaticMethod(methodName, args)
            ?? throw new MissingMethodException(_apiType.FullName, methodName);

        try
        {
            return method.Invoke(null, args);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            throw tie.InnerException;
        }
    }

    private MethodInfo? FindMatchingStaticMethod(string methodName, object?[] args)
    {
        var candidates = _apiType.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => string.Equals(m.Name, methodName, StringComparison.Ordinal))
            .ToList();

        foreach (var candidate in candidates)
        {
            var parameters = candidate.GetParameters();
            if (parameters.Length != args.Length)
            {
                continue;
            }

            var match = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                var paramType = parameters[i].ParameterType;
                if (paramType.IsByRef)
                {
                    paramType = paramType.GetElementType()!;
                }

                if (args[i] is not null && !paramType.IsInstanceOfType(args[i]))
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return candidate;
            }
        }

        return null;
    }

    private static string GetFieldOrPropertyString(Type type, object instance, string memberName)
    {
        var prop = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance);
        if (prop is not null)
        {
            return prop.GetValue(instance)?.ToString() ?? string.Empty;
        }

        var field = type.GetField(memberName, BindingFlags.Public | BindingFlags.Instance);
        if (field is not null)
        {
            return field.GetValue(instance)?.ToString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c))
            {
                return c.Trim();
            }
        }

        return null;
    }

    private static void EnsureNativeSearchPath(string progDir)
    {
        if (string.IsNullOrWhiteSpace(progDir) || !Directory.Exists(progDir))
        {
            return;
        }

        SetDllDirectoryW(progDir);
    }

    private static void RegisterAssemblyResolver(string progDir)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var simpleName = new AssemblyName(e.Name).Name;
            if (string.IsNullOrWhiteSpace(simpleName))
            {
                return null;
            }

            var candidate = Path.Combine(progDir, simpleName + ".dll");
            return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
        };
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    private sealed class ProgressCallbackSink
    {
        private readonly Action<int, string>? _onProgress;

        public ProgressCallbackSink(Action<int, string>? onProgress)
        {
            _onProgress = onProgress;
        }

        public void OnProgress(object? sender, object e)
        {
            if (_onProgress is null || e is null)
            {
                return;
            }

            var valProp = e.GetType().GetProperty("Value");
            if (valProp?.GetValue(e) is int pct)
            {
                _onProgress(pct, $"Programming {pct}%");
            }
        }

        public void OnStatus(object? sender, object e)
        {
            if (_onProgress is null || e is null)
            {
                return;
            }

            var rcProp = e.GetType().GetProperty("ReturnCode");
            var rawCode = rcProp?.GetValue(e);
            if (rawCode is not null)
            {
                var code = Convert.ToInt32(rawCode);
                _onProgress(-1, T4tpErrorCodes.FormatReturnCode(code));
            }
        }
    }
}
