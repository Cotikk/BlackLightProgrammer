using System.Globalization;
using System.IO;
using System.Xml.Linq;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.T4TP.Mapping;

public sealed record T4tpOperatingModeSpec(
    string Name,
    string DisplayName,
    string FeaturesRaw);

public sealed record T4tpFeaPropertyMeta(
    string Key,
    string Label,
    string Group,
    string? Unit,
    double Multiplier,
    double? OffRawValue,
    double? RawMin,
    double? RawMax,
    double? RawDefault,
    bool IsBoolean,
    bool IsReadOnly,
    IReadOnlyDictionary<string, string>? EnumLabelToRawValue,
    IReadOnlyDictionary<string, string>? EnumRawValueToLabel);

public sealed record T4tpParsedFeaSchema(
    DriverSchema Schema,
    IReadOnlyDictionary<string, T4tpFeaPropertyMeta> PropertiesByKey,
    IReadOnlyList<T4tpOperatingModeSpec> OperatingModes);

public static class T4tpFeaSchemaMapper
{
    public const string OperatingModeKey = "opmode";

    public static T4tpParsedFeaSchema BuildSchema(T4tpCatalogEntry entry, string feaFilePath)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(feaFilePath);

        if (!File.Exists(feaFilePath))
        {
            throw new FileNotFoundException($"T4TP feature file not found: '{feaFilePath}'.", feaFilePath);
        }

        var doc = XDocument.Load(feaFilePath);
        var root = doc.Root ?? throw new InvalidDataException($"Invalid .fea XML root in '{feaFilePath}'.");

        var parameters = new List<ParameterDescriptor>();
        var propertiesByKey = new Dictionary<string, T4tpFeaPropertyMeta>(StringComparer.OrdinalIgnoreCase);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var constants = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var constantsElem = root.Element("Constants");
        if (constantsElem is not null)
        {
            foreach (var c in constantsElem.Elements("Constant"))
            {
                var name = c.Attribute("Name")?.Value?.Trim();
                var val = c.Attribute("Value")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(name) && val is not null)
                {
                    constants[name] = val;
                }
            }
        }

        if (TryGetFiniteDouble(constants, "MaxPower", out var maxPower) && maxPower > 0)
        {
            AddReadOnlyParameter(
                parameters,
                propertiesByKey,
                seenKeys,
                key: "rated_power_w",
                label: "Rated Power",
                group: "Output",
                unit: "W",
                value: maxPower.ToString("G", CultureInfo.InvariantCulture));
        }

        if (TryGetFiniteDouble(constants, "RatedMinNominalCurrent", out var ratedMinCur) && ratedMinCur >= 0)
        {
            AddReadOnlyParameter(
                parameters,
                propertiesByKey,
                seenKeys,
                key: "output_current_min_ma",
                label: "Rated Min Current",
                group: "Output",
                unit: "mA",
                value: ratedMinCur.ToString("G", CultureInfo.InvariantCulture));
        }

        if (TryGetFiniteDouble(constants, "RatedMaxNominalCurrent", out var ratedMaxCur) && ratedMaxCur > 0)
        {
            AddReadOnlyParameter(
                parameters,
                propertiesByKey,
                seenKeys,
                key: "output_current_max_ma",
                label: "Rated Max Current",
                group: "Output",
                unit: "mA",
                value: ratedMaxCur.ToString("G", CultureInfo.InvariantCulture));
        }

        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_gtin", "GTIN", "Device Info", null, entry.Gtin);
        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_basic_code", "Basic Code", "Device Info", null, entry.BasicCode);
        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_fw_version", "Firmware Version", "Device Info", null, entry.FwVersion);
        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_hw_version", "Hardware Version", "Device Info", null, entry.HwVersion);
        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_interface_type", "Interface Type", "Device Info", null, entry.InterfaceTypeRaw);

        var switchDefaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var switchesElem = root.Element("Switches");
        if (switchesElem is not null)
        {
            foreach (var sw in switchesElem.Elements("Switch"))
            {
                var swName = sw.Attribute("Name")?.Value?.Trim();
                var swSetVal = sw.Attribute("SetValue")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(swName) && swSetVal is not null)
                {
                    switchDefaults[swName] = swSetVal;
                }
            }
        }

        var operatingModes = new List<T4tpOperatingModeSpec>();
        var opModeLabels = new List<string>();
        var seenModeLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? defaultModeDisplayName = null;

        var opModesElem = root.Element("OperatingModes");
        if (opModesElem is not null)
        {
            foreach (var modeElem in opModesElem.Elements("Mode"))
            {
                var modeName = modeElem.Attribute("Name")?.Value?.Trim() ?? string.Empty;
                var displayName = modeElem.Attribute("DName")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    displayName = modeName;
                }

                if (string.IsNullOrWhiteSpace(displayName) || !seenModeLabels.Add(displayName))
                {
                    continue;
                }

                var featuresRaw = modeElem.Attribute("Features")?.Value?.Trim() ?? string.Empty;
                operatingModes.Add(new T4tpOperatingModeSpec(modeName, displayName, featuresRaw));
                opModeLabels.Add(displayName);

                if (defaultModeDisplayName is null && switchDefaults.Count > 0)
                {
                    var settings = modeElem.Elements("Setting").ToList();
                    if (settings.Count > 0 && settings.All(s =>
                    {
                        var r = s.Attribute("Ref")?.Value?.Trim();
                        var v = s.Attribute("Value")?.Value?.Trim();
                        return r is not null && v is not null &&
                               switchDefaults.TryGetValue(r, out var swVal) &&
                               string.Equals(swVal, v, StringComparison.OrdinalIgnoreCase);
                    }))
                    {
                        defaultModeDisplayName = displayName;
                    }
                }
            }
        }

        if (opModeLabels.Count > 0)
        {
            var selectedDefaultMode = defaultModeDisplayName ?? opModeLabels[0];
            var labelToRaw = opModeLabels.ToDictionary(l => l, l => l, StringComparer.OrdinalIgnoreCase);
            var rawToLabel = opModeLabels.ToDictionary(l => l, l => l, StringComparer.OrdinalIgnoreCase);

            seenKeys.Add(OperatingModeKey);
            parameters.Add(new ParameterDescriptor(
                Key: OperatingModeKey,
                Label: "Operating Mode",
                Group: "Operating Mode",
                Kind: ParameterKind.Enum,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: opModeLabels,
                ReadOnly: opModeLabels.Count <= 1,
                DefaultValue: ParameterValue.FromEnum(selectedDefaultMode)));

            propertiesByKey[OperatingModeKey] = new T4tpFeaPropertyMeta(
                Key: OperatingModeKey,
                Label: "Operating Mode",
                Group: "Operating Mode",
                Unit: null,
                Multiplier: 1.0,
                OffRawValue: null,
                RawMin: null,
                RawMax: null,
                RawDefault: null,
                IsBoolean: false,
                IsReadOnly: opModeLabels.Count <= 1,
                EnumLabelToRawValue: labelToRaw,
                EnumRawValueToLabel: rawToLabel);
        }

        var featuresElem = root.Element("Features");
        if (featuresElem is not null)
        {
            foreach (var featureElem in featuresElem.Elements("Feature"))
            {
                var group = featureElem.Attribute("DName")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(group))
                {
                    group = featureElem.Attribute("Name")?.Value?.Trim();
                }

                if (string.IsNullOrWhiteSpace(group))
                {
                    group = "General";
                }

                foreach (var propElem in featureElem.Elements("Property"))
                {
                    var key = propElem.Attribute("Name")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(key) || !seenKeys.Add(key))
                    {
                        continue;
                    }

                    var label = propElem.Attribute("DName")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(label))
                    {
                        label = key;
                    }

                    var unitRaw = propElem.Attribute("Unit")?.Value?.Trim();
                    var unit = string.IsNullOrWhiteSpace(unitRaw) ? null : unitRaw;

                    ParseProperty(key, label, group, unit, propElem, parameters, propertiesByKey);
                }
            }
        }

        var modelName = string.IsNullOrWhiteSpace(entry.DeviceTypeName)
            ? entry.ModelId
            : $"{entry.ModelId} — {entry.DeviceTypeName}";

        var schema = new DriverSchema(
            BrandId: "t4tp",
            ModelId: entry.ModelId,
            ModelName: modelName,
            SupportedTransports: entry.SupportedTransports,
            Parameters: parameters);

        return new T4tpParsedFeaSchema(schema, propertiesByKey, operatingModes);
    }

    private static void ParseProperty(
        string key,
        string label,
        string group,
        string? unit,
        XElement propElem,
        List<ParameterDescriptor> parameters,
        Dictionary<string, T4tpFeaPropertyMeta> propertiesByKey)
    {
        var formatElem = propElem.Element("Format");
        var child = formatElem?.Elements().FirstOrDefault();

        if (child is null || string.Equals(child.Name.LocalName, "HexBytes", StringComparison.OrdinalIgnoreCase))
        {
            var rawDefault = child?.Attribute("Default")?.Value ?? string.Empty;
            parameters.Add(new ParameterDescriptor(
                Key: key,
                Label: label,
                Group: group,
                Kind: ParameterKind.ReadOnly,
                Unit: unit,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: true,
                DefaultValue: ParameterValue.FromReadOnly(rawDefault)));

            propertiesByKey[key] = new T4tpFeaPropertyMeta(
                Key: key,
                Label: label,
                Group: group,
                Unit: unit,
                Multiplier: 1.0,
                OffRawValue: null,
                RawMin: null,
                RawMax: null,
                RawDefault: null,
                IsBoolean: false,
                IsReadOnly: true,
                EnumLabelToRawValue: null,
                EnumRawValueToLabel: null);
            return;
        }

        if (string.Equals(child.Name.LocalName, "EnumValues", StringComparison.OrdinalIgnoreCase))
        {
            var enumNodes = child.Elements("EnumValue").ToList();
            if (enumNodes.Count > 0)
            {
                var options = new List<string>(enumNodes.Count);
                var labelToRaw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var rawToLabel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var node in enumNodes)
                {
                    var optLabel = node.Attribute("Label")?.Value?.Trim();
                    var optValue = node.Attribute("Value")?.Value?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(optLabel))
                    {
                        optLabel = optValue;
                    }

                    if (string.IsNullOrWhiteSpace(optLabel) || labelToRaw.ContainsKey(optLabel))
                    {
                        continue;
                    }

                    options.Add(optLabel);
                    labelToRaw[optLabel] = optValue;
                    rawToLabel.TryAdd(optValue, optLabel);
                }

                if (options.Count > 0)
                {
                    var defaultRaw = child.Attribute("Default")?.Value?.Trim() ?? string.Empty;
                    var defaultLabel = rawToLabel.TryGetValue(defaultRaw, out var mapped)
                        ? mapped
                        : options[0];

                    var isReadOnly = options.Count <= 1;
                    parameters.Add(new ParameterDescriptor(
                        Key: key,
                        Label: label,
                        Group: group,
                        Kind: ParameterKind.Enum,
                        Unit: unit,
                        Min: null,
                        Max: null,
                        Step: null,
                        EnumOptions: options,
                        ReadOnly: isReadOnly,
                        DefaultValue: ParameterValue.FromEnum(defaultLabel)));

                    propertiesByKey[key] = new T4tpFeaPropertyMeta(
                        Key: key,
                        Label: label,
                        Group: group,
                        Unit: unit,
                        Multiplier: 1.0,
                        OffRawValue: null,
                        RawMin: null,
                        RawMax: null,
                        RawDefault: null,
                        IsBoolean: false,
                        IsReadOnly: isReadOnly,
                        EnumLabelToRawValue: labelToRaw,
                        EnumRawValueToLabel: rawToLabel);
                    return;
                }
            }
        }

        ParseNumericOrBooleanScale(key, label, group, unit, child, parameters, propertiesByKey);
    }

    private static void ParseNumericOrBooleanScale(
        string key,
        string label,
        string group,
        string? unit,
        XElement scaleElem,
        List<ParameterDescriptor> parameters,
        Dictionary<string, T4tpFeaPropertyMeta> propertiesByKey)
    {
        var typeAttr = scaleElem.Attribute("Type")?.Value?.Trim() ?? string.Empty;
        var hasMin = TryParseFiniteDouble(scaleElem.Attribute("Min")?.Value, out var rawMin);
        var hasMax = TryParseFiniteDouble(scaleElem.Attribute("Max")?.Value, out var rawMax);
        var hasDefault = TryParseFiniteDouble(scaleElem.Attribute("Default")?.Value, out var rawDefault);
        var hasInitial = TryParseFiniteDouble(scaleElem.Attribute("Initial")?.Value, out var rawInitial);
        var hasOff = TryParseFiniteDouble(scaleElem.Attribute("Off")?.Value, out var rawOff);
        var hasMultiplier = TryParseFiniteDouble(scaleElem.Attribute("Multiplier")?.Value, out var parsedMultiplier)
            && parsedMultiplier > 0;

        var multiplier = hasMultiplier ? parsedMultiplier : 1.0;

        if (hasMin && hasMax && Math.Abs(rawMin - (-1.0)) < 1e-9 && Math.Abs(rawMax - (-1.0)) < 1e-9)
        {
            parameters.Add(new ParameterDescriptor(
                Key: key,
                Label: label,
                Group: group,
                Kind: ParameterKind.ReadOnly,
                Unit: unit,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: true,
                DefaultValue: ParameterValue.FromReadOnly("N/A")));

            propertiesByKey[key] = new T4tpFeaPropertyMeta(
                Key: key,
                Label: label,
                Group: group,
                Unit: unit,
                Multiplier: multiplier,
                OffRawValue: hasOff ? rawOff : null,
                RawMin: rawMin,
                RawMax: rawMax,
                RawDefault: hasDefault ? rawDefault : null,
                IsBoolean: false,
                IsReadOnly: true,
                EnumLabelToRawValue: null,
                EnumRawValueToLabel: null);
            return;
        }

        var isBoolean = string.Equals(typeAttr, "xsd:boolean", StringComparison.OrdinalIgnoreCase) ||
            (hasMin && hasMax && Math.Abs(rawMin) < 1e-9 && Math.Abs(rawMax - 1.0) < 1e-9 &&
             key.EndsWith(".en", StringComparison.OrdinalIgnoreCase));

        if (isBoolean)
        {
            var rawVal = hasDefault ? rawDefault : (hasInitial ? rawInitial : (hasMin ? rawMin : 0.0));
            var boolVal = Math.Abs(rawVal) > 1e-9;
            var isReadOnly = hasMin && hasMax && Math.Abs(rawMin - rawMax) < 1e-9;

            parameters.Add(new ParameterDescriptor(
                Key: key,
                Label: label,
                Group: group,
                Kind: ParameterKind.Boolean,
                Unit: unit,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: isReadOnly,
                DefaultValue: ParameterValue.FromBool(boolVal)));

            propertiesByKey[key] = new T4tpFeaPropertyMeta(
                Key: key,
                Label: label,
                Group: group,
                Unit: unit,
                Multiplier: 1.0,
                OffRawValue: hasOff ? rawOff : null,
                RawMin: hasMin ? rawMin : null,
                RawMax: hasMax ? rawMax : null,
                RawDefault: rawVal,
                IsBoolean: true,
                IsReadOnly: isReadOnly,
                EnumLabelToRawValue: null,
                EnumRawValueToLabel: null);
            return;
        }

        if (!hasMin || !hasMax)
        {
            var rawText = scaleElem.Attribute("Default")?.Value ?? string.Empty;
            parameters.Add(new ParameterDescriptor(
                Key: key,
                Label: label,
                Group: group,
                Kind: ParameterKind.ReadOnly,
                Unit: unit,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: true,
                DefaultValue: ParameterValue.FromReadOnly(rawText)));

            propertiesByKey[key] = new T4tpFeaPropertyMeta(
                Key: key,
                Label: label,
                Group: group,
                Unit: unit,
                Multiplier: multiplier,
                OffRawValue: hasOff ? rawOff : null,
                RawMin: null,
                RawMax: null,
                RawDefault: hasDefault ? rawDefault : null,
                IsBoolean: false,
                IsReadOnly: true,
                EnumLabelToRawValue: null,
                EnumRawValueToLabel: null);
            return;
        }

        var scaledMin = Math.Round(rawMin * multiplier, 6);
        var scaledMax = Math.Round(rawMax * multiplier, 6);
        if (scaledMin > scaledMax)
        {
            (scaledMin, scaledMax) = (scaledMax, scaledMin);
        }

        var effectiveRawDefault = hasDefault ? rawDefault : (hasInitial ? rawInitial : rawMin);
        var scaledDefault = Math.Round(effectiveRawDefault * multiplier, 6);

        if (hasOff && Math.Abs(effectiveRawDefault - rawOff) < 1e-9 &&
            (scaledDefault < scaledMin - 1e-9 || scaledDefault > scaledMax + 1e-9))
        {
            if (hasInitial && rawInitial >= rawMin - 1e-9 && rawInitial <= rawMax + 1e-9)
            {
                scaledDefault = Math.Round(rawInitial * multiplier, 6);
            }
            else
            {
                scaledDefault = scaledMin;
            }
        }

        if (scaledDefault < scaledMin)
        {
            scaledDefault = scaledMin;
        }
        else if (scaledDefault > scaledMax)
        {
            scaledDefault = scaledMax;
        }

        var isFloat = string.Equals(typeAttr, "xsd:float", StringComparison.OrdinalIgnoreCase);
        double? step = multiplier < 1.0
            ? Math.Round(multiplier, 6)
            : (isFloat ? null : 1.0);

        if (step is double s && s > 0)
        {
            var stepCount = (scaledDefault - scaledMin) / s;
            if (Math.Abs(stepCount - Math.Round(stepCount)) > 1e-6)
            {
                step = null;
            }
        }

        var numericReadOnly = Math.Abs(scaledMax - scaledMin) < 1e-9;

        parameters.Add(new ParameterDescriptor(
            Key: key,
            Label: label,
            Group: group,
            Kind: ParameterKind.Numeric,
            Unit: unit,
            Min: scaledMin,
            Max: scaledMax,
            Step: step,
            EnumOptions: null,
            ReadOnly: numericReadOnly,
            DefaultValue: ParameterValue.FromNumber(scaledDefault)));

        propertiesByKey[key] = new T4tpFeaPropertyMeta(
            Key: key,
            Label: label,
            Group: group,
            Unit: unit,
            Multiplier: multiplier,
            OffRawValue: hasOff ? rawOff : null,
            RawMin: rawMin,
            RawMax: rawMax,
            RawDefault: effectiveRawDefault,
            IsBoolean: false,
            IsReadOnly: numericReadOnly,
            EnumLabelToRawValue: null,
            EnumRawValueToLabel: null);
    }

    private static void AddReadOnlyParameter(
        List<ParameterDescriptor> parameters,
        Dictionary<string, T4tpFeaPropertyMeta> propertiesByKey,
        HashSet<string> seenKeys,
        string key,
        string label,
        string group,
        string? unit,
        string? value)
    {
        if (!seenKeys.Add(key))
        {
            return;
        }

        var normalized = value ?? string.Empty;
        parameters.Add(new ParameterDescriptor(
            Key: key,
            Label: label,
            Group: group,
            Kind: ParameterKind.ReadOnly,
            Unit: unit,
            Min: null,
            Max: null,
            Step: null,
            EnumOptions: null,
            ReadOnly: true,
            DefaultValue: ParameterValue.FromReadOnly(normalized)));

        propertiesByKey[key] = new T4tpFeaPropertyMeta(
            Key: key,
            Label: label,
            Group: group,
            Unit: unit,
            Multiplier: 1.0,
            OffRawValue: null,
            RawMin: null,
            RawMax: null,
            RawDefault: null,
            IsBoolean: false,
            IsReadOnly: true,
            EnumLabelToRawValue: null,
            EnumRawValueToLabel: null);
    }

    private static bool TryGetFiniteDouble(Dictionary<string, string> constants, string name, out double result)
    {
        result = 0;
        return constants.TryGetValue(name, out var raw) && TryParseFiniteDouble(raw, out result);
    }

    private static bool TryParseFiniteDouble(string? raw, out double result)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
            double.IsFinite(parsed))
        {
            result = parsed;
            return true;
        }

        result = 0;
        return false;
    }
}
