using System.Collections;
using System.Globalization;
using BlackLightProgrammer.Adapter.Tridonic.Catalog;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.Tridonic.Mapping;

internal sealed record TridonicTagIdentityInfo(
    string TagUidHex,
    ulong Gtin,
    string FirmwareVersion,
    string HardwareVersion,
    string Batch,
    string SerialNumber,
    int NfcType,
    int HeaderLayoutVersion,
    int BlockLayoutVersion,
    int TransferBufferStartBlock,
    int TransferBufferLengthBlocks,
    bool IsOverV318,
    TridonicCatalogModel Model);

internal sealed class TridonicSchemaMapper
{
    public const string KeyOutputCurrentMa = "output_current_ma";
    public const string KeyGtin = "tridonic_gtin";
    public const string KeyOrderNumber = "tridonic_order_nr";
    public const string KeyFirmwareVersion = "tridonic_firmware_version";
    public const string KeyHardwareVersion = "tridonic_hardware_version";
    public const string KeySerialNumber = "tridonic_serial_number";
    public const string KeyBatch = "tridonic_batch";
    public const string KeyNfcUid = "tridonic_nfc_uid";
    public const string KeyNfcType = "tridonic_nfc_type";
    public const string KeySchemaSource = "tridonic_schema_source";
    public const string DeviceInfoGroupName = "Device Info";
    public const int LedCurrentFunctionId = 5;
    public const int LedCurrentParameterId = 15;
    public const int NfcInterfaceId = 3;

    public static object? SelectFirmwareVersion(object deviceDataVm, string? targetFirmwareVersion = null)
    {
        var dev = deviceDataVm.GetType().GetProperty("Device")?.GetValue(deviceDataVm);
        if (dev?.GetType().GetProperty("FirmwareVersions")?.GetValue(dev) is not IList fws || fws.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(targetFirmwareVersion))
        {
            var normalizedTarget = targetFirmwareVersion.Trim();
            foreach (var fw in fws)
            {
                var name = fw?.GetType().GetProperty("VersionName")?.GetValue(fw)?.ToString()?.Trim();
                if (string.Equals(name, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return fw;
                }
            }
        }

        // Prefer a firmware version that has an NFC interface selected or available.
        object? firstWithNfc = null;
        foreach (var fw in fws)
        {
            if (fw is null)
            {
                continue;
            }

            if (SelectNfcInterface(fw) is { } iface)
            {
                var isSelected = iface.GetType().GetProperty("IsSelected")?.GetValue(iface) as bool? ?? false;
                if (isSelected)
                {
                    return fw;
                }

                firstWithNfc ??= fw;
            }
        }

        return firstWithNfc ?? fws[0];
    }

    public static object? SelectNfcInterface(object firmwareVersionVm)
    {
        if (firmwareVersionVm.GetType().GetProperty("Interfaces")?.GetValue(firmwareVersionVm) is not IList ifaces)
        {
            return null;
        }

        object? candidate = null;
        foreach (var iface in ifaces)
        {
            if (iface is null)
            {
                continue;
            }

            var id = Convert.ToInt32(iface.GetType().GetProperty("Id")?.GetValue(iface) ?? 0, CultureInfo.InvariantCulture);
            var name = iface.GetType().GetProperty("Name")?.GetValue(iface)?.ToString() ?? string.Empty;
            if (id == NfcInterfaceId || name.Contains("NFC", StringComparison.OrdinalIgnoreCase))
            {
                var isSelected = iface.GetType().GetProperty("IsSelected")?.GetValue(iface) as bool? ?? false;
                if (isSelected)
                {
                    return iface;
                }

                candidate ??= iface;
            }
        }

        return candidate;
    }

    public static DriverSchema BuildSchema(
        TridonicCatalogModel model,
        object deviceDataVm,
        string schemaSource,
        string? targetFirmwareVersion = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(deviceDataVm);

        var parameters = new List<ParameterDescriptor>();
        var groupMetadata = new List<ParameterGroupMetadata>();
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedGroupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var fw = SelectFirmwareVersion(deviceDataVm, targetFirmwareVersion);
        var nfcIface = fw is not null ? SelectNfcInterface(fw) : null;

        if (nfcIface?.GetType().GetProperty("LogicalDevices")?.GetValue(nfcIface) is IList logicalDevices)
        {
            var multiChannel = logicalDevices.Count > 1 &&
                               logicalDevices.Cast<object>().Count(ld =>
                                   !(ld?.GetType().GetProperty("IsMainDevice")?.GetValue(ld) as bool? ?? false)) > 1;

            foreach (var ld in logicalDevices)
            {
                if (ld is null)
                {
                    continue;
                }

                var ldName = ld.GetType().GetProperty("Name")?.GetValue(ld)?.ToString()?.Trim() ?? string.Empty;
                var isMain = ld.GetType().GetProperty("IsMainDevice")?.GetValue(ld) as bool? ?? false;
                if (ld.GetType().GetProperty("Functions")?.GetValue(ld) is not IList functions)
                {
                    continue;
                }

                var orderedFunctions = functions.Cast<object>()
                    .Where(f => f is not null)
                    .OrderByDescending(f => Convert.ToInt32(f.GetType().GetProperty("Ranking")?.GetValue(f) ?? 0, CultureInfo.InvariantCulture))
                    .ThenBy(f => f.GetType().GetProperty("Name")?.GetValue(f)?.ToString() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var fn in orderedFunctions)
                {
                    var fnId = Convert.ToInt32(fn.GetType().GetProperty("Id")?.GetValue(fn) ?? 0, CultureInfo.InvariantCulture);
                    var rawFnName = fn.GetType().GetProperty("Name")?.GetValue(fn)?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(rawFnName))
                    {
                        rawFnName = $"Function {fnId}";
                    }

                    var groupName = (!isMain && multiChannel && !string.IsNullOrWhiteSpace(ldName))
                        ? $"{ldName} — {rawFnName}"
                        : rawFnName;

                    if (fn.GetType().GetProperty("FunctionVersions")?.GetValue(fn) is not IList fvs || fvs.Count == 0)
                    {
                        continue;
                    }

                    var fv = fvs[0];
                    if (fv?.GetType().GetProperty("Parameters")?.GetValue(fv) is not IList fnParams || fnParams.Count == 0)
                    {
                        continue;
                    }

                    var addedInGroup = 0;
                    var orderedParams = fnParams.Cast<object>()
                        .Where(p => p is not null)
                        .OrderBy(p => Convert.ToInt32(p.GetType().GetProperty("Ranking")?.GetValue(p) ?? 0, CultureInfo.InvariantCulture))
                        .ThenBy(p => Convert.ToInt32(p.GetType().GetProperty("Id")?.GetValue(p) ?? 0, CultureInfo.InvariantCulture))
                        .ToList();

                    foreach (var p in orderedParams)
                    {
                        var desc = MapParameter(fnId, rawFnName, groupName, p, usedKeys);
                        if (desc is null)
                        {
                            continue;
                        }

                        parameters.Add(desc);
                        addedInGroup++;
                    }

                    if (addedInGroup > 0 && usedGroupNames.Add(groupName))
                    {
                        var featureCode = fnId == LedCurrentFunctionId ? "cur" : $"fn_{fnId}";
                        groupMetadata.Add(new ParameterGroupMetadata(
                            GroupName: groupName,
                            FeatureCode: featureCode,
                            SupportsPartialProgramming: true,
                            DefaultProgrammed: true,
                            LockProgramming: false));
                    }
                }
            }
        }

        // Always append a read-only Device Info category.
        var fwName = fw?.GetType().GetProperty("VersionName")?.GetValue(fw)?.ToString()?.Trim() ?? string.Empty;
        parameters.Add(ReadOnlyParam(KeyGtin, "GTIN / EAN", DeviceInfoGroupName, model.Gtin > 0 ? model.Gtin.ToString(CultureInfo.InvariantCulture) : string.Empty));
        parameters.Add(ReadOnlyParam(KeyOrderNumber, "Order / Article Number", DeviceInfoGroupName, model.ModelId));
        parameters.Add(ReadOnlyParam(KeyFirmwareVersion, "Firmware Version", DeviceInfoGroupName, fwName));
        parameters.Add(ReadOnlyParam(KeyHardwareVersion, "Hardware Version", DeviceInfoGroupName, string.Empty));
        parameters.Add(ReadOnlyParam(KeySerialNumber, "Serial Number", DeviceInfoGroupName, string.Empty));
        parameters.Add(ReadOnlyParam(KeyBatch, "Production Batch", DeviceInfoGroupName, string.Empty));
        parameters.Add(ReadOnlyParam(KeyNfcUid, "NFC Tag UID", DeviceInfoGroupName, string.Empty));
        parameters.Add(ReadOnlyParam(KeyNfcType, "NFC Type", DeviceInfoGroupName, FormatNfcType(model.NfcType)));
        parameters.Add(ReadOnlyParam(KeySchemaSource, "Parameter Definition Source", DeviceInfoGroupName, schemaSource));

        groupMetadata.Add(new ParameterGroupMetadata(
            GroupName: DeviceInfoGroupName,
            FeatureCode: null,
            SupportsPartialProgramming: false,
            DefaultProgrammed: false,
            LockProgramming: true));

        return new DriverSchema(
            BrandId: "tridonic",
            ModelId: model.ModelId,
            ModelName: model.ModelName,
            SupportedTransports: [TransportKind.FeigNfc],
            Parameters: parameters)
        {
            GroupMetadata = groupMetadata
        };
    }

    public static DriverSnapshot BuildSnapshotFromDeviceData(
        TridonicCatalogModel model,
        DriverSchema schema,
        object deviceDataVm,
        TridonicTagIdentityInfo? tagIdentity = null,
        bool isFromLiveRead = false)
    {
        var values = new Dictionary<string, ParameterValue>(StringComparer.Ordinal);
        foreach (var p in schema.Parameters)
        {
            values[p.Key] = p.DefaultValue;
        }

        if (tagIdentity is not null)
        {
            values[KeyGtin] = ParameterValue.FromReadOnly(tagIdentity.Gtin.ToString(CultureInfo.InvariantCulture));
            values[KeyOrderNumber] = ParameterValue.FromReadOnly(model.ModelId);
            values[KeyFirmwareVersion] = ParameterValue.FromReadOnly(tagIdentity.FirmwareVersion);
            values[KeyHardwareVersion] = ParameterValue.FromReadOnly(tagIdentity.HardwareVersion);
            values[KeySerialNumber] = ParameterValue.FromReadOnly(tagIdentity.SerialNumber);
            values[KeyBatch] = ParameterValue.FromReadOnly(tagIdentity.Batch);
            values[KeyNfcUid] = ParameterValue.FromReadOnly(tagIdentity.TagUidHex);
        }

        return new DriverSnapshot(
            BrandId: "tridonic",
            ModelId: model.ModelId,
            ReportedHardwareModelId: tagIdentity?.Model.ModelId,
            Values: values,
            IsFromLiveRead: isFromLiveRead);
    }

    public static void ApplySnapshotToDeviceData(
        object deviceDataVm,
        DriverSchema schema,
        DriverSnapshot snapshot,
        string? targetFirmwareVersion = null)
    {
        ArgumentNullException.ThrowIfNull(deviceDataVm);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(snapshot);

        var fw = SelectFirmwareVersion(deviceDataVm, targetFirmwareVersion);
        var nfcIface = fw is not null ? SelectNfcInterface(fw) : null;
        if (nfcIface?.GetType().GetProperty("LogicalDevices")?.GetValue(nfcIface) is not IList logicalDevices)
        {
            return;
        }

        var hasPartialSelection = snapshot.SelectedProgrammingFeatures is not null;
        var selectedCodes = hasPartialSelection
            ? new HashSet<string>(snapshot.SelectedProgrammingFeatures!, StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var ld in logicalDevices)
        {
            if (ld?.GetType().GetProperty("Functions")?.GetValue(ld) is not IList functions)
            {
                continue;
            }

            foreach (var fn in functions)
            {
                if (fn is null)
                {
                    continue;
                }

                var fnId = Convert.ToInt32(fn.GetType().GetProperty("Id")?.GetValue(fn) ?? 0, CultureInfo.InvariantCulture);
                var featureCode = fnId == LedCurrentFunctionId ? "cur" : $"fn_{fnId}";
                var isIncluded = !hasPartialSelection || selectedCodes!.Contains(featureCode);

                if (fn.GetType().GetProperty("FunctionVersions")?.GetValue(fn) is not IList fvs || fvs.Count == 0)
                {
                    continue;
                }

                var fv = fvs[0];
                if (fv?.GetType().GetProperty("Parameters")?.GetValue(fv) is not IList fnParams)
                {
                    continue;
                }

                foreach (var p in fnParams)
                {
                    if (p is null)
                    {
                        continue;
                    }

                    var pt = p.GetType();
                    var pId = Convert.ToInt32(pt.GetProperty("Id")?.GetValue(p) ?? 0, CultureInfo.InvariantCulture);
                    var key = ResolveParameterKey(fnId, pId);

                    if (!isIncluded)
                    {
                        pt.GetProperty("ParameterEnabled")?.SetValue(p, false);
                        continue;
                    }

                    if (!snapshot.Values.TryGetValue(key, out var val))
                    {
                        continue;
                    }

                    var rawStr = ConvertParameterValueToRawString(p, val);
                    if (rawStr is null)
                    {
                        continue;
                    }

                    pt.GetProperty("UserValue")?.SetValue(p, rawStr);
                    pt.GetProperty("Value")?.SetValue(p, rawStr);
                    pt.GetProperty("ParameterEnabled")?.SetValue(p, true);
                }
            }
        }
    }

    public static string ResolveParameterKey(int fnId, int paramId) =>
        fnId == LedCurrentFunctionId && paramId == LedCurrentParameterId
            ? KeyOutputCurrentMa
            : $"fn_{fnId}_p_{paramId}";

    private static ParameterDescriptor? MapParameter(
        int fnId,
        string fnName,
        string groupName,
        object paramVm,
        HashSet<string> usedKeys)
    {
        var pt = paramVm.GetType();
        var isInternal = pt.GetProperty("IsInternal")?.GetValue(paramVm) as bool? ?? false;
        var ignore = pt.GetProperty("Ignore")?.GetValue(paramVm) as bool? ?? false;
        if (isInternal || ignore)
        {
            return null;
        }

        var pId = Convert.ToInt32(pt.GetProperty("Id")?.GetValue(paramVm) ?? 0, CultureInfo.InvariantCulture);
        var key = ResolveParameterKey(fnId, pId);
        if (!usedKeys.Add(key))
        {
            key = $"fn_{fnId}_p_{pId}_{usedKeys.Count}";
            usedKeys.Add(key);
        }

        var rawName = pt.GetProperty("Name")?.GetValue(paramVm)?.ToString()?.Trim();
        var label = key == KeyOutputCurrentMa
            ? "Output Current"
            : (string.IsNullOrWhiteSpace(rawName) || string.Equals(rawName, "Value", StringComparison.OrdinalIgnoreCase))
                ? fnName
                : rawName;

        var isReadOnly = pt.GetProperty("IsReadOnly")?.GetValue(paramVm) as bool? ?? false;
        var unitObj = pt.GetProperty("Unit")?.GetValue(paramVm);
        var unit = unitObj?.GetType().GetProperty("Name")?.GetValue(unitObj)?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(unit) && key == KeyOutputCurrentMa)
        {
            unit = "mA";
        }

        var pTypeObj = pt.GetProperty("ParameterType")?.GetValue(paramVm);
        var pTypeName = pTypeObj?.GetType().GetProperty("Name")?.GetValue(pTypeObj)?.ToString()?.Trim() ?? string.Empty;

        var rawValue = pt.GetProperty("UserValue")?.GetValue(paramVm)?.ToString();
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            rawValue = pt.GetProperty("Value")?.GetValue(paramVm)?.ToString();
        }

        if (string.IsNullOrWhiteSpace(rawValue))
        {
            rawValue = pt.GetProperty("DefValue")?.GetValue(paramVm)?.ToString() ?? string.Empty;
        }

        // Check enum values first
        if (pt.GetProperty("EnumValues")?.GetValue(paramVm) is IList enumValues && enumValues.Count > 0)
        {
            var options = new List<string>(enumValues.Count);
            string? selected = null;
            foreach (var ev in enumValues)
            {
                if (ev is null)
                {
                    continue;
                }

                var evName = ev.GetType().GetProperty("Name")?.GetValue(ev)?.ToString()?.Trim() ??
                             ev.GetType().GetProperty("Value")?.GetValue(ev)?.ToString()?.Trim() ??
                             ev.ToString()?.Trim();
                var evVal = ev.GetType().GetProperty("Value")?.GetValue(ev)?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(evName))
                {
                    options.Add(evName);
                    if (string.Equals(evVal, rawValue, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(evName, rawValue, StringComparison.OrdinalIgnoreCase))
                    {
                        selected = evName;
                    }
                }
            }

            if (options.Count > 0)
            {
                return new ParameterDescriptor(
                    Key: key,
                    Label: label,
                    Group: groupName,
                    Kind: ParameterKind.Enum,
                    Unit: null,
                    Min: null,
                    Max: null,
                    Step: null,
                    EnumOptions: options,
                    ReadOnly: isReadOnly,
                    DefaultValue: ParameterValue.FromEnum(selected ?? options[0]));
            }
        }

        // Boolean check
        if (pTypeName.Contains("bool", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rawValue, "true", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rawValue, "false", StringComparison.OrdinalIgnoreCase))
        {
            var bVal = string.Equals(rawValue, "true", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(rawValue, "1", StringComparison.OrdinalIgnoreCase);
            return new ParameterDescriptor(
                Key: key,
                Label: label,
                Group: groupName,
                Kind: ParameterKind.Boolean,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: isReadOnly,
                DefaultValue: ParameterValue.FromBool(bVal));
        }

        // Numeric check
        var minRaw = Convert.ToInt64(pt.GetProperty("MinValue")?.GetValue(paramVm) ?? -1L, CultureInfo.InvariantCulture);
        var maxRaw = Convert.ToInt64(pt.GetProperty("MaxValue")?.GetValue(paramVm) ?? -1L, CultureInfo.InvariantCulture);
        var stepRaw = Convert.ToDouble(pt.GetProperty("ValueStep")?.GetValue(paramVm) ?? 1.0, CultureInfo.InvariantCulture);
        var unitFactor = Convert.ToDouble(pt.GetProperty("UnitFactor")?.GetValue(paramVm) ?? 1.0, CultureInfo.InvariantCulture);
        if (unitFactor == 0 || !double.IsFinite(unitFactor))
        {
            unitFactor = 1.0;
        }

        var hasNumericRange = maxRaw > minRaw && minRaw >= 0;
        if (hasNumericRange ||
            double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ||
            pTypeName.Contains("int", StringComparison.OrdinalIgnoreCase) ||
            pTypeName.Contains("number", StringComparison.OrdinalIgnoreCase))
        {
            double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedNum);
            var min = hasNumericRange ? (double?)(minRaw * unitFactor) : null;
            var max = hasNumericRange ? (double?)(maxRaw * unitFactor) : null;
            var step = stepRaw > 0 ? (double?)(stepRaw * unitFactor) : null;
            var defaultVal = parsedNum;
            if (min.HasValue && max.HasValue)
            {
                defaultVal = Math.Clamp(defaultVal, min.Value, max.Value);
            }

            return new ParameterDescriptor(
                Key: key,
                Label: label,
                Group: groupName,
                Kind: isReadOnly ? ParameterKind.ReadOnly : ParameterKind.Numeric,
                Unit: string.IsNullOrWhiteSpace(unit) ? null : unit,
                Min: min,
                Max: max,
                Step: step,
                EnumOptions: null,
                ReadOnly: isReadOnly,
                DefaultValue: isReadOnly
                    ? ParameterValue.FromReadOnly(rawValue ?? string.Empty)
                    : ParameterValue.FromNumber(defaultVal));
        }

        // Default to Text / ReadOnly
        return new ParameterDescriptor(
            Key: key,
            Label: label,
            Group: groupName,
            Kind: isReadOnly ? ParameterKind.ReadOnly : ParameterKind.Text,
            Unit: string.IsNullOrWhiteSpace(unit) ? null : unit,
            Min: null,
            Max: null,
            Step: null,
            EnumOptions: null,
            ReadOnly: isReadOnly,
            DefaultValue: isReadOnly
                ? ParameterValue.FromReadOnly(rawValue ?? string.Empty)
                : ParameterValue.FromString(rawValue ?? string.Empty));
    }

    private static string? ConvertParameterValueToRawString(object paramVm, ParameterValue val)
    {
        var pt = paramVm.GetType();
        switch (val.Kind)
        {
            case ParameterKind.Boolean:
                return (val.BoolValue ?? false) ? "true" : "false";

            case ParameterKind.Numeric:
                if (!val.NumberValue.HasValue || !double.IsFinite(val.NumberValue.Value))
                {
                    return null;
                }

                var unitFactor = Convert.ToDouble(pt.GetProperty("UnitFactor")?.GetValue(paramVm) ?? 1.0, CultureInfo.InvariantCulture);
                if (unitFactor == 0 || !double.IsFinite(unitFactor))
                {
                    unitFactor = 1.0;
                }

                var scaled = val.NumberValue.Value / unitFactor;
                var rounded = Math.Round(scaled, 4);
                return rounded.ToString("G", CultureInfo.InvariantCulture);

            case ParameterKind.Enum:
                var targetName = val.StringValue ?? string.Empty;
                if (pt.GetProperty("EnumValues")?.GetValue(paramVm) is IList enumValues)
                {
                    foreach (var ev in enumValues)
                    {
                        if (ev is null)
                        {
                            continue;
                        }

                        var evName = ev.GetType().GetProperty("Name")?.GetValue(ev)?.ToString()?.Trim();
                        var evVal = ev.GetType().GetProperty("Value")?.GetValue(ev)?.ToString()?.Trim();
                        if (string.Equals(evName, targetName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(evVal))
                        {
                            return evVal;
                        }
                    }
                }

                return targetName;

            case ParameterKind.Text:
                return val.StringValue ?? string.Empty;

            default:
                return null;
        }
    }

    private static ParameterDescriptor ReadOnlyParam(string key, string label, string group, string value) =>
        new(
            Key: key,
            Label: label,
            Group: group,
            Kind: ParameterKind.ReadOnly,
            Unit: null,
            Min: null,
            Max: null,
            Step: null,
            EnumOptions: null,
            ReadOnly: true,
            DefaultValue: ParameterValue.FromReadOnly(value));

    private static string FormatNfcType(int nfcType) => nfcType switch
    {
        1 => "PRO (Type 1)",
        2 => "MULTI (Type 2)",
        3 => "LIGHT (Type 3)",
        4 => "PWM (Type 4)",
        5 => "PWM Linear (Type 5)",
        _ => $"Type {nfcType}"
    };
}
