using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.Adapter.T4TP.Native;

public sealed class T4tpHardwareBridge : IT4tpHardwareBridge
{
    private static readonly ConcurrentDictionary<string, T4tpProgrammingLoadContext> LoadContexts =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly T4tpPayloadPaths _paths;
    private readonly Action<string>? _diagnosticLog;
    private readonly SemaphoreSlim _hwLock = new(1, 1);
    private readonly T4tpProgrammingLoadContext _loadContext;

    private readonly Assembly _apiAssembly;
    private readonly Type _apiType;
    private readonly Type _interfaceTypeEnum;
    private readonly Type _driverInfoType;
    private readonly EventInfo? _progressChangedEvent;
    private readonly EventInfo? _programmingStatusChangedEvent;
    private readonly FieldInfo? _currentOptionsField;
    private readonly MethodInfo? _loadConfigurationMethod;

    private (int InterfaceTypeValue, string InterfaceName)? _lastLoadedIfaceKey;
    private string? _lastLoadedOsrtupSha256;
    private object? _cachedCurrentOptions;
    private bool _disposed;

    public T4tpHardwareBridge(T4tpPayloadPaths paths, Action<string>? diagnosticLog = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _diagnosticLog = diagnosticLog;

        EnsureNativeSearchPath(_paths.ProgDir);
        var fullProgDir = Path.GetFullPath(_paths.ProgDir);
        _loadContext = LoadContexts.GetOrAdd(fullProgDir, static dir => new T4tpProgrammingLoadContext(dir));

        _apiAssembly = _loadContext.LoadFromAssemblyPath(Path.GetFullPath(_paths.ProgrammingApiPath));
        _apiType = _apiAssembly.GetType("ProgrammingAPI.ProgrammingAPI", throwOnError: true)!;
        _interfaceTypeEnum = _apiAssembly.GetType("ProgrammingAPI.Helper+InterfaceType", throwOnError: true)!;
        _driverInfoType = _apiAssembly.GetType("ProgrammingAPI.DriverInfo", throwOnError: true)!;
        _progressChangedEvent = _apiType.GetEvent("ProgressChanged", BindingFlags.Public | BindingFlags.Static);
        _programmingStatusChangedEvent = _apiType.GetEvent("ProgrammingStatusChanged", BindingFlags.Public | BindingFlags.Static);
        _currentOptionsField = _apiType.GetField("currentOptions", BindingFlags.NonPublic | BindingFlags.Static);
        _loadConfigurationMethod = _apiType.GetMethod(
            "LoadConfiguration",
            BindingFlags.NonPublic | BindingFlags.Static,
            binder: null,
            types: [typeof(string)],
            modifiers: null);

        var versionProp = _apiType.GetProperty("Version", BindingFlags.Public | BindingFlags.Static);
        ApiVersion = versionProp?.GetValue(null) as string ?? "unknown";
    }

    internal AssemblyLoadContext LoadContext => _loadContext;

    internal bool SupportsFastReload => _currentOptionsField is not null && _loadConfigurationMethod is not null;

    public string ApiVersion { get; }

    public void InvalidateCachedSession()
    {
        if (_disposed)
        {
            return;
        }

        _hwLock.Wait();
        try
        {
            if (_disposed)
            {
                return;
            }

            ClearSessionCache();
        }
        finally
        {
            _hwLock.Release();
        }
    }

    public IReadOnlyList<DevicePortInfo> DiscoverInterfaces()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _hwLock.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var _ = PushBaseDirectory(_paths.ProgDir);

            // ProgrammingAPI.GetInterfaceList() returns List<string> (calling ToString() on each item).
            // Call the underlying CommonHw.InterfacesScan.scanEverything(InterfaceScanType.Dali) directly
            // so we read the real ProgrammingInterfaceBase objects (Type, ID, Name, Version).
            var commonHwAsm = _loadContext.LoadFromAssemblyName(new AssemblyName("CommonHw"));
            var scannerType = commonHwAsm.GetType("T4Tproduction.CommonHw.InterfacesScan", throwOnError: true)!;
            var commonAsm = _loadContext.LoadFromAssemblyName(new AssemblyName("Common"));
            var scanTypeEnum = commonAsm.GetType("T4Tproduction.Common.InterfaceScanType", throwOnError: true)!;
            var scanMethod = scannerType.GetMethod(
                "scanEverything",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: [scanTypeEnum],
                modifiers: null)
                ?? throw new MissingMethodException(scannerType.FullName, "scanEverything");

            var scanDaliValue = Enum.ToObject(scanTypeEnum, 1); // InterfaceScanType.Dali
            IEnumerable? rawList;
            try
            {
                rawList = scanMethod.Invoke(null, [scanDaliValue]) as IEnumerable;
            }
            catch (TargetInvocationException tie) when (tie.InnerException is not null)
            {
                throw tie.InnerException;
            }

            return MapDiscoveredInterfaces(rawList);
        }
        catch (Exception ex)
        {
            _diagnosticLog?.Invoke($"CommonHw.InterfacesScan.scanEverything(Dali) failed: {ex.Message}");
            return [];
        }
        finally
        {
            _hwLock.Release();
        }
    }

    internal static IReadOnlyList<DevicePortInfo> MapDiscoveredInterfaces(IEnumerable? rawList)
    {
        var ports = new List<DevicePortInfo>();
        if (rawList is null)
        {
            return ports;
        }

        foreach (var item in rawList)
        {
            if (item is null || item is string)
            {
                continue;
            }

            var t = item.GetType();
            var rawType = t.GetProperty("Type")?.GetValue(item);
            if (rawType is null)
            {
                continue;
            }

            var typeCode = Convert.ToInt32(rawType);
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
            var idHex = transport == TransportKind.FeigNfc
                ? t.GetProperty("IDhex")?.GetValue(item) as string
                : null;
            var formattedId = t.GetProperty("FormattedID")?.GetValue(item) as string;
            var name = t.GetProperty("Name")?.GetValue(item) as string;
            var version = t.GetProperty("Version")?.GetValue(item) as string;
            var typeString = t.GetProperty("TypeString")?.GetValue(item) as string;

            var portId = transport == TransportKind.FeigNfc
                ? FirstNonEmpty(FormatNfcReaderIdHex(idHex, id), formattedId, name)
                : FirstNonEmpty(id, formattedId, name);
            if (string.IsNullOrWhiteSpace(portId))
            {
                continue;
            }

            var displayName = !string.IsNullOrWhiteSpace(name) && !string.Equals(name, portId, StringComparison.OrdinalIgnoreCase)
                ? $"{name} ({portId})"
                : portId;

            var hwDesc = string.Join(" ", new[] { typeString, version }.Where(s => !string.IsNullOrWhiteSpace(s)));
            string? vidPid = transport == TransportKind.DaliBus
                ? PortClassificationHelper.OsramDaliMagicVidPid
                : null;

            ports.Add(new DevicePortInfo(
                PortId: portId,
                DisplayName: displayName,
                Kind: transport.Value,
                VidPid: vidPid,
                HardwareDescription: string.IsNullOrWhiteSpace(hwDesc) ? null : hwDesc,
                SuggestedBrandId: "t4tp"));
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
            using var baseDirScope = PushBaseDirectory(_paths.ProgDir);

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
                        $"ReadDriverInfo failed on '{iface.DisplayLabel}': {T4tpErrorCodes.FormatReturnCodeForInterface(rc, iface.InterfaceTypeValue)}");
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

    internal static string? FormatNfcReaderIdHex(string? idHex, string? rawId)
    {
        if (!string.IsNullOrWhiteSpace(idHex))
        {
            var trimmed = idHex.Trim();
            if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[2..];
            }

            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                return trimmed.ToUpperInvariant();
            }
        }

        if (!string.IsNullOrWhiteSpace(rawId))
        {
            var trimmed = rawId.Trim();
            if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                var hex = trimmed[2..];
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    return hex.ToUpperInvariant();
                }
            }

            if (uint.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var numericId))
            {
                return numericId.ToString("X8", CultureInfo.InvariantCulture);
            }

            return trimmed;
        }

        return null;
    }

    public async Task<T4tpDriverIdentity?> ProbeDriverPresenceAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(iface);
        ObjectDisposedException.ThrowIf(_disposed, this);

        // On PRG-MUL2 1-10V, ProgrammingAPI.ReadDriverInfo triggers a slow/blocking full readback
        // (OneToTenReadbackEngine.StartConnectedEcgReadback). Use OneToTenHWS directly for a ~100ms
        // non-blocking Bank 0 presence + GTIN + 64-bit SerialNumber probe instead.
        if (iface.InterfaceTypeValue == T4tpInterfaceResolver.InterfaceTypePrgMul2_1To10)
        {
            return await ProbeOneToTenPresenceAsync(iface, ct).ConfigureAwait(false);
        }

        // On FEIG NFC, ProgrammingAPI.ReadDriverInfo calls ConnectAndWaitForOneEcg(), which blocks
        // indefinitely when no tag is on the pad. Perform a single non-blocking ISO15693 inventory
        // and identification read via NfcHw.dll instead, then release the reader immediately.
        if (iface.InterfaceTypeValue is T4tpInterfaceResolver.InterfaceTypeNfc or T4tpInterfaceResolver.InterfaceTypeNfcCom)
        {
            return await ProbeNfcPresenceAsync(iface, ct).ConfigureAwait(false);
        }

        try
        {
            return await ReadDriverInfoAsync(iface, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (iface.InterfaceTypeValue == T4tpInterfaceResolver.InterfaceTypeDali && IT4tpHardwareBridge.IsDaliInterfaceFailure(ex))
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<T4tpDriverIdentity?> ProbeNfcPresenceAsync(T4tpResolvedInterface iface, CancellationToken ct)
    {
        await _hwLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var baseDirScope = PushBaseDirectory(_paths.ProgDir);

            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                var progCommonAsm = _loadContext.LoadFromAssemblyName(new AssemblyName("ProgrammingCommon"));
                var nfcHwAsm = _loadContext.LoadFromAssemblyName(new AssemblyName("NfcHw"));

                var portTypeEnum = progCommonAsm.GetType("T4Tproduction.ProgrammingCommon.ReaderPortType", throwOnError: true)!;
                var readerConnType = progCommonAsm.GetType("T4Tproduction.ProgrammingCommon.ReaderConnection", throwOnError: true)!;
                var nfcBaseType = nfcHwAsm.GetType("T4Tproduction.NfcHw.NfcHwInterfaceBase", throwOnError: true)!;

                object readerConn;
                if (iface.InterfaceTypeValue == T4tpInterfaceResolver.InterfaceTypeNfcCom)
                {
                    var rawPort = iface.InterfaceName.Trim();
                    var comDigits = rawPort.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                        ? rawPort[3..]
                        : rawPort;
                    if (!uint.TryParse(comDigits, NumberStyles.None, CultureInfo.InvariantCulture, out var comNum))
                    {
                        throw new InvalidOperationException(
                            T4tpErrorCodes.FormatReturnCodeForInterface(200, iface.InterfaceTypeValue));
                    }

                    var comEnumVal = Enum.ToObject(portTypeEnum, 3); // ReaderPortType.Com
                    readerConn = Activator.CreateInstance(readerConnType, comEnumVal, comNum)
                        ?? throw new InvalidOperationException("Failed to create FEIG COM ReaderConnection.");
                }
                else
                {
                    var hexText = iface.InterfaceName.Trim();
                    if (hexText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    {
                        hexText = hexText[2..];
                    }

                    if (uint.TryParse(hexText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var deviceId) &&
                        deviceId != 0)
                    {
                        var usbEnumVal = Enum.ToObject(portTypeEnum, 1); // ReaderPortType.Usb
                        readerConn = Activator.CreateInstance(readerConnType, usbEnumVal, deviceId)
                            ?? throw new InvalidOperationException("Failed to create FEIG USB ReaderConnection.");
                    }
                    else
                    {
                        var usbAnyEnumVal = Enum.ToObject(portTypeEnum, 2); // ReaderPortType.UsbAny
                        readerConn = Activator.CreateInstance(readerConnType, usbAnyEnumVal, 0u)
                            ?? throw new InvalidOperationException("Failed to create FEIG USB ReaderConnection.");
                    }
                }

                var hw = Activator.CreateInstance(nfcBaseType)
                    ?? throw new InvalidOperationException("Failed to instantiate NfcHwInterfaceBase.");
                var connectMethod = nfcBaseType.GetMethod("ConnectReader", [readerConnType])
                    ?? throw new MissingMethodException(nfcBaseType.FullName, "ConnectReader");
                var configureMethod = nfcBaseType.GetMethod("ConfigureReader", Type.EmptyTypes)
                    ?? throw new MissingMethodException(nfcBaseType.FullName, "ConfigureReader");
                var inventoryMethod = nfcBaseType.GetMethod("PerformInventory", Type.EmptyTypes)
                    ?? throw new MissingMethodException(nfcBaseType.FullName, "PerformInventory");
                var disconnectMethod = nfcBaseType.GetMethod("Disconnect", Type.EmptyTypes)
                    ?? throw new MissingMethodException(nfcBaseType.FullName, "Disconnect");

                bool connected;
                try
                {
                    connected = connectMethod.Invoke(hw, [readerConn]) is bool ok && ok;
                }
                catch (TargetInvocationException tie) when (tie.InnerException is not null)
                {
                    throw new InvalidOperationException(
                        T4tpErrorCodes.FormatReturnCodeForInterface(200, iface.InterfaceTypeValue),
                        tie.InnerException);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        T4tpErrorCodes.FormatReturnCodeForInterface(200, iface.InterfaceTypeValue),
                        ex);
                }

                if (!connected)
                {
                    throw new InvalidOperationException(
                        T4tpErrorCodes.FormatReturnCodeForInterface(200, iface.InterfaceTypeValue));
                }

                try
                {
                    ct.ThrowIfCancellationRequested();
                    configureMethod.Invoke(hw, null);

                    ct.ThrowIfCancellationRequested();
                    if (inventoryMethod.Invoke(hw, null) is not IList tags || tags.Count != 1)
                    {
                        return (T4tpDriverIdentity?)null;
                    }

                    var tag = tags[0];
                    if (tag is null)
                    {
                        return null;
                    }

                    var tagType = tag.GetType();
                    foreach (var nfcTypeName in new[]
                             {
                                 "T4Tproduction.NfcHw.NFC2_HwInterface",
                                 "T4Tproduction.NfcHw.NFC3_HwInterface",
                                 "T4Tproduction.NfcHw.NFC1_HwInterface"
                             })
                    {
                        var ifaceType = nfcHwAsm.GetType(nfcTypeName, throwOnError: false);
                        if (ifaceType is null)
                        {
                            continue;
                        }

                        try
                        {
                            var nfcProto = Activator.CreateInstance(ifaceType, hw);
                            if (nfcProto is null)
                            {
                                continue;
                            }

                            if (nfcTypeName.EndsWith("NFC1_HwInterface", StringComparison.Ordinal))
                            {
                                var isNfc1Method = ifaceType.GetMethod("IsNfc1", [tagType]);
                                if (isNfc1Method is not null && !(isNfc1Method.Invoke(nfcProto, [tag]) is bool isNfc1 && isNfc1))
                                {
                                    continue;
                                }
                            }

                            var readIdMethod = ifaceType.GetMethod("ReadTagDeviceIdentification", [tagType]);
                            if (readIdMethod is null)
                            {
                                continue;
                            }

                            readIdMethod.Invoke(nfcProto, [tag]);
                            var gtinVal = GetFieldOrPropertyUInt64(tagType, tag, "GTIN");
                            if (gtinVal > 0)
                            {
                                var fwHigh = GetFieldOrPropertyByte(tagType, tag, "Fw_high");
                                var fwLow = GetFieldOrPropertyByte(tagType, tag, "Fw_low");
                                var hwHigh = GetFieldOrPropertyByte(tagType, tag, "Hw_high");
                                var serial = GetFieldOrPropertyString(tagType, tag, "SerialNumber");
                                var uuid = GetFieldOrPropertyString(tagType, tag, "UUID");

                                return new T4tpDriverIdentity(
                                    Gtin: gtinVal.ToString(CultureInfo.InvariantCulture),
                                    ModelId: string.Empty,
                                    FwVersion: $"{fwHigh}.{fwLow}",
                                    HwVersion: hwHigh.ToString(CultureInfo.InvariantCulture),
                                    SerialNumber: !string.IsNullOrWhiteSpace(serial) ? serial : uuid);
                            }
                        }
                        catch
                        {
                            // Non-T4TP ISO15693 tags (e.g., Tridonic / MultiProg) may throw during decode; try next or return null.
                        }
                    }

                    return null;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (IT4tpHardwareBridge.IsNfcInterfaceFailure(ex))
                {
                    throw;
                }
                catch
                {
                    return null;
                }
                finally
                {
                    try
                    {
                        disconnectMethod.Invoke(hw, null);
                    }
                    catch
                    {
                        // Best-effort FEIG USB reader handle release.
                    }
                }
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _hwLock.Release();
        }
    }

    private async Task<T4tpDriverIdentity?> ProbeOneToTenPresenceAsync(T4tpResolvedInterface iface, CancellationToken ct)
    {
        await _hwLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var baseDirScope = PushBaseDirectory(_paths.ProgDir);

            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                var hwAsm = _loadContext.LoadFromAssemblyName(new AssemblyName("OneToTenHWS"));
                var dx2Type = hwAsm.GetType("OneToTenHW.OneToTenInventronicsHwDx2", throwOnError: true)!;
                var hw = Activator.CreateInstance(dx2Type, false)
                    ?? throw new InvalidOperationException("Failed to instantiate OneToTenInventronicsHwDx2.");

                var openMethod = dx2Type.GetMethod("Open", [typeof(string)])!;
                var closeMethod = dx2Type.GetMethod("Close", Type.EmptyTypes)!;
                var selectBankMethod = dx2Type.GetMethod("SelectBank", [typeof(int)])!;
                var readMethod = dx2Type.GetMethod("Read", [typeof(int), typeof(int), typeof(byte[]).MakeByRefType()])!;
                var readByteLegacyMethod = dx2Type.GetMethod("ReadByteLegacy", [typeof(int), typeof(byte).MakeByRefType()])!;
                var readGeneralLegacyMethod = dx2Type.GetMethod("ReadGeneralLegacy", [typeof(int), typeof(int), typeof(byte[]).MakeByRefType()])!;

                try
                {
                    openMethod.Invoke(hw, [iface.InterfaceName]);
                }
                catch
                {
                    return (T4tpDriverIdentity?)null;
                }

                try
                {
                    ct.ThrowIfCancellationRequested();

                    var bank0Selected = selectBankMethod.Invoke(hw, [0]) is bool ok && ok;
                    if (bank0Selected)
                    {
                        var readArgs = new object?[] { 0, 21, null };
                        var readOk = readMethod.Invoke(hw, readArgs) is bool rOk && rOk;
                        if (readOk && readArgs[2] is byte[] bank0 && bank0.Length >= 19)
                        {
                            return ParseDali2Bank0Identity(bank0);
                        }

                        // SelectBank(0) succeeded, so a Dx2 driver is definitely present even if full Bank 0 read fell short.
                        return new T4tpDriverIdentity(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
                    }

                    // Fallback: check legacy Dx1 1-10V driver presence via ReadByteLegacy(0).
                    var legacyByteArgs = new object?[] { 0, (byte)0 };
                    var legacyPresent = readByteLegacyMethod.Invoke(hw, legacyByteArgs) is bool legOk && legOk;
                    if (!legacyPresent)
                    {
                        return null;
                    }

                    var legacySn = string.Empty;
                    try
                    {
                        var snArgs = new object?[] { 0, 8, null };
                        if (readGeneralLegacyMethod.Invoke(hw, snArgs) is bool snOk &&
                            snOk &&
                            snArgs[2] is byte[] rawSn &&
                            rawSn.Length == 8)
                        {
                            legacySn = DecodeBigEndianUInt64(rawSn).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        }
                    }
                    catch
                    {
                        // Optional legacy serial read; presence is already confirmed.
                    }

                    return new T4tpDriverIdentity(string.Empty, string.Empty, string.Empty, string.Empty, legacySn);
                }
                catch
                {
                    return null;
                }
                finally
                {
                    try
                    {
                        closeMethod.Invoke(hw, null);
                    }
                    catch
                    {
                        // Best-effort COM port release.
                    }
                }
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _hwLock.Release();
        }
    }

    public static T4tpDriverIdentity ParseDali2Bank0Identity(ReadOnlySpan<byte> bank0)
    {
        if (bank0.Length < 19)
        {
            return new T4tpDriverIdentity(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
        }

        // IEC 62386-102 Memory Bank 0 layout (verified from MemoryBanks.dll MemoryBank0.DecodeData):
        //   0x03..0x08: 48-bit Big-Endian GTIN
        //   0x09..0x0A: FW high / FW low
        //   0x0B..0x12: 64-bit Big-Endian SerialNumber
        //   0x13..0x14: HW high / HW low (optional if length >= 21)
        ulong gtinVal = 0;
        for (var i = 3; i <= 8; i++)
        {
            gtinVal = (gtinVal << 8) | bank0[i];
        }

        var gtin = gtinVal > 0
            ? gtinVal.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : string.Empty;
        var fw = $"{bank0[9]}.{bank0[10]}";
        var snVal = DecodeBigEndianUInt64(bank0.Slice(11, 8));
        var serial = snVal > 0
            ? snVal.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : string.Empty;
        var hw = bank0.Length >= 21 ? $"{bank0[19]}.{bank0[20]}" : string.Empty;

        return new T4tpDriverIdentity(
            Gtin: gtin,
            ModelId: string.Empty,
            FwVersion: fw,
            HwVersion: hw,
            SerialNumber: serial);
    }

    private static ulong DecodeBigEndianUInt64(ReadOnlySpan<byte> bytes)
    {
        ulong value = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            value = (value << 8) | bytes[i];
        }

        return value;
    }

    public async Task<byte[]> ReadbackDriverAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(iface);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _hwLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var baseDirScope = PushBaseDirectory(_paths.ProgDir);
            DisableCloudAndResultUpdates();

            var ifaceEnum = Enum.ToObject(_interfaceTypeEnum, iface.InterfaceTypeValue);
            using var cancelReg = ct.Register(SafeAbort);

            try
            {
                var taskObj = InvokeStatic("EcgReadbackAsync", ifaceEnum, iface.InterfaceName)
                    ?? throw new InvalidOperationException("ProgrammingAPI.EcgReadbackAsync returned null.");

                var task = (Task)taskObj;
                await task.ConfigureAwait(false);

                var resultProp = taskObj.GetType().GetProperty("Result")
                    ?? throw new InvalidOperationException("Readback task does not expose Result property.");

                return resultProp.GetValue(taskObj) as byte[] ?? Array.Empty<byte>();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var formatted = T4tpErrorCodes.FormatHardwareException(ex, iface.InterfaceTypeValue);
                if (!string.Equals(formatted, ex.Message, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(formatted, ex);
                }

                throw;
            }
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
            using var baseDirScope = PushBaseDirectory(_paths.ProgDir);

            DisableCloudAndResultUpdates();
            InvokeStatic("ConfigureFamilyProgramming", !allowFamilyProgramming);

            var ifaceEnum = Enum.ToObject(_interfaceTypeEnum, iface.InterfaceTypeValue);
            var loadCode = PrepareProductionSession(osrtupPath, iface, ifaceEnum);
            if (loadCode != 0)
            {
                return new T4tpProgramResult(
                    loadCode,
                    T4tpErrorCodes.FormatReturnCodeForInterface(loadCode, iface.InterfaceTypeValue),
                    Succeeded: false);
            }

            var callbackSink = new ProgressCallbackSink(onProgress, iface.InterfaceTypeValue);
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
                if (code is >= 200 and <= 206)
                {
                    ClearSessionCache();
                }

                return new T4tpProgramResult(
                    code,
                    T4tpErrorCodes.FormatReturnCodeForInterface(code, iface.InterfaceTypeValue),
                    Succeeded: code == 0);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                ClearSessionCache();
                var formatted = T4tpErrorCodes.FormatHardwareException(ex, iface.InterfaceTypeValue);
                if (!string.Equals(formatted, ex.Message, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(formatted, ex);
                }

                throw;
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
        ClearSessionCache();
        _hwLock.Dispose();
    }

    private int PrepareProductionSession(string osrtupPath, T4tpResolvedInterface iface, object ifaceEnum)
    {
        var osrtupHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(osrtupPath)));
        var ifaceKey = (iface.InterfaceTypeValue, iface.InterfaceName.Trim().ToUpperInvariant());
        var sameInterface = _lastLoadedIfaceKey.HasValue && _lastLoadedIfaceKey.Value == ifaceKey;

        if (sameInterface &&
            _cachedCurrentOptions is not null &&
            string.Equals(_lastLoadedOsrtupSha256, osrtupHash, StringComparison.Ordinal))
        {
            _currentOptionsField?.SetValue(null, _cachedCurrentOptions);
            return 0;
        }

        if (sameInterface &&
            _cachedCurrentOptions is not null &&
            _loadConfigurationMethod is not null)
        {
            try
            {
                var configResult = _loadConfigurationMethod.Invoke(null, [osrtupPath]);
                var configCode = configResult is not null ? Convert.ToInt32(configResult) : 1;
                if (configCode == 0)
                {
                    _currentOptionsField?.SetValue(null, _cachedCurrentOptions);
                    _lastLoadedOsrtupSha256 = osrtupHash;
                    return 0;
                }
            }
            catch (TargetInvocationException tie) when (tie.InnerException is not null)
            {
                _diagnosticLog?.Invoke($"LoadConfiguration fast reload fallback: {tie.InnerException.Message}");
            }
            catch (Exception ex)
            {
                _diagnosticLog?.Invoke($"LoadConfiguration fast reload fallback: {ex.Message}");
            }
        }

        var loadResult = InvokeStatic("LoadProductionFile", osrtupPath, ifaceEnum, iface.InterfaceName);
        var loadCode = loadResult is not null ? Convert.ToInt32(loadResult) : 1;
        if (loadCode != 0)
        {
            ClearSessionCache();
            return loadCode;
        }

        _cachedCurrentOptions = _currentOptionsField?.GetValue(null);
        _lastLoadedIfaceKey = ifaceKey;
        _lastLoadedOsrtupSha256 = osrtupHash;
        return 0;
    }

    private void ClearSessionCache()
    {
        _lastLoadedIfaceKey = null;
        _lastLoadedOsrtupSha256 = null;
        _cachedCurrentOptions = null;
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

    private static ulong GetFieldOrPropertyUInt64(Type type, object instance, string memberName)
    {
        var raw = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance)
                  ?? type.GetField(memberName, BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance);
        return raw is null ? 0UL : Convert.ToUInt64(raw, CultureInfo.InvariantCulture);
    }

    private static byte GetFieldOrPropertyByte(Type type, object instance, string memberName)
    {
        var raw = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance)
                  ?? type.GetField(memberName, BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance);
        return raw is null ? (byte)0 : Convert.ToByte(raw, CultureInfo.InvariantCulture);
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

    private static BaseDirectoryScope PushBaseDirectory(string targetBaseDir)
    {
        return new BaseDirectoryScope(targetBaseDir);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    private readonly struct BaseDirectoryScope : IDisposable
    {
        private readonly string _previousBaseDirectory;

        public BaseDirectoryScope(string targetBaseDirectory)
        {
            _previousBaseDirectory = AppContext.BaseDirectory;
            AppDomain.CurrentDomain.SetData("APP_CONTEXT_BASE_DIRECTORY", Path.GetFullPath(targetBaseDirectory));
        }

        public void Dispose()
        {
            AppDomain.CurrentDomain.SetData("APP_CONTEXT_BASE_DIRECTORY", _previousBaseDirectory);
        }
    }

    private sealed class T4tpProgrammingLoadContext : AssemblyLoadContext
    {
        private readonly string _progDir;
        private readonly AssemblyDependencyResolver? _depsResolver;
        private readonly string[] _runtimeLibProbeDirs;

        public T4tpProgrammingLoadContext(string progDir)
            : base(name: $"T4TP:{progDir}", isCollectible: false)
        {
            _progDir = Path.GetFullPath(progDir);

            var t4tCmdDll = Path.Combine(_progDir, "T4T-cmd.dll");
            var t4tProdDll = Path.Combine(_progDir, "T4Tproduction.dll");
            var hostDll = File.Exists(t4tCmdDll)
                ? t4tCmdDll
                : (File.Exists(t4tProdDll) ? t4tProdDll : null);

            if (hostDll is not null)
            {
                _depsResolver = new AssemblyDependencyResolver(hostDll);
            }

            _runtimeLibProbeDirs =
            [
                Path.Combine(_progDir, "runtimes", "win-x86", "lib", "net8.0"),
                Path.Combine(_progDir, "runtimes", "win", "lib", "net8.0"),
                Path.Combine(_progDir, "runtimes", "win-x86", "lib", "netstandard2.0"),
                Path.Combine(_progDir, "runtimes", "win", "lib", "netstandard2.0")
            ];

            Resolving += OnResolving;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var simpleName = assemblyName.Name;
            if (string.IsNullOrWhiteSpace(simpleName))
            {
                return null;
            }

            foreach (var dir in _runtimeLibProbeDirs)
            {
                var candidate = Path.Combine(dir, simpleName + ".dll");
                if (File.Exists(candidate))
                {
                    return LoadFromAssemblyPath(candidate);
                }
            }

            var resolvedPath = _depsResolver?.ResolveAssemblyToPath(assemblyName);
            if (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
            {
                return LoadFromAssemblyPath(resolvedPath);
            }

            return null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var resolvedPath = _depsResolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
            if (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
            {
                return LoadUnmanagedDllFromPath(resolvedPath);
            }

            var directCandidate = Path.Combine(_progDir, unmanagedDllName);
            if (File.Exists(directCandidate))
            {
                return LoadUnmanagedDllFromPath(directCandidate);
            }

            if (!unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var dllCandidate = Path.Combine(_progDir, unmanagedDllName + ".dll");
                if (File.Exists(dllCandidate))
                {
                    return LoadUnmanagedDllFromPath(dllCandidate);
                }
            }

            return IntPtr.Zero;
        }

        private Assembly? OnResolving(AssemblyLoadContext context, AssemblyName assemblyName)
        {
            var simpleName = assemblyName.Name;
            if (string.IsNullOrWhiteSpace(simpleName))
            {
                return null;
            }

            foreach (var dir in _runtimeLibProbeDirs)
            {
                var runtimeCandidate = Path.Combine(dir, simpleName + ".dll");
                if (File.Exists(runtimeCandidate))
                {
                    return LoadFromAssemblyPath(runtimeCandidate);
                }
            }

            var fallbackCandidate = Path.Combine(_progDir, simpleName + ".dll");
            return File.Exists(fallbackCandidate) ? LoadFromAssemblyPath(fallbackCandidate) : null;
        }
    }

    private sealed class ProgressCallbackSink
    {
        private readonly Action<int, string>? _onProgress;
        private readonly int _interfaceTypeValue;

        public ProgressCallbackSink(Action<int, string>? onProgress, int interfaceTypeValue)
        {
            _onProgress = onProgress;
            _interfaceTypeValue = interfaceTypeValue;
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
                _onProgress(-1, T4tpErrorCodes.FormatReturnCodeForInterface(code, _interfaceTypeValue));
            }
        }
    }
}
