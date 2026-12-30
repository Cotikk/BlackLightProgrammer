using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml.Linq;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.T4TP.Mapping;

public sealed record T4tpOperatingModeSpec(
    string Name,
    string DisplayName,
    string FeaturesRaw,
    IReadOnlyList<string> FeatureCodes);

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
    public const string OperatingModeFeatureCode = "om";
    public const string DeviceInfoGroupName = "Device Info";

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<(string Label, string Value)>>> SharedEnumCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly byte[] EnumListsStartBytes = Encoding.UTF8.GetBytes("<EnumLists>");
    private static readonly byte[] EnumListsEndBytes = Encoding.UTF8.GetBytes("</EnumLists>");

    public static T4tpParsedFeaSchema BuildSchema(T4tpCatalogEntry entry, string feaFilePath)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(feaFilePath);

        if (!File.Exists(feaFilePath))
        {
            throw new FileNotFoundException($"T4TP feature file not found: '{feaFilePath}'.", feaFilePath);
        }

        var sharedEnums = LoadSharedEnumListsForFeaPath(feaFilePath);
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
                var featureCodes = ParseFeatureCodeList(featuresRaw);
                operatingModes.Add(new T4tpOperatingModeSpec(modeName, displayName, featuresRaw, featureCodes));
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

        var featuresElem = root.Element("Features");
        var rawFeatureElements = featuresElem?.Elements("Feature").ToList() ?? new List<XElement>();

        var omFeatureElem = rawFeatureElements.FirstOrDefault(f =>
            string.Equals(f.Attribute("Name")?.Value?.Trim(), OperatingModeFeatureCode, StringComparison.OrdinalIgnoreCase));
        var omDeps = ParseDependencyList(omFeatureElem?.Attribute("Dep")?.Value);
        var omDepSet = new HashSet<string>(omDeps, StringComparer.OrdinalIgnoreCase);
        var omDefaultProgrammed = ParseBoolAttribute(omFeatureElem?.Attribute("Programming")?.Value, defaultValue: true);
        var omLockProgramming = ParseBoolAttribute(omFeatureElem?.Attribute("LockProgramming")?.Value, defaultValue: false);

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

        var parsedFeatures = new List<(
            XElement Element,
            string FeatureCode,
            string GroupName,
            bool IsModeDependent,
            IReadOnlyList<string>? VisibleModes,
            bool DefaultProgrammed,
            bool LockProgramming,
            IReadOnlyList<string> Deps)>();

        foreach (var featureElem in rawFeatureElements)
        {
            var featureCode = featureElem.Attribute("Name")?.Value?.Trim() ?? string.Empty;
            if (!featureElem.Elements("Property").Any())
            {
                continue;
            }

            var group = featureElem.Attribute("DName")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(group))
            {
                group = featureCode;
            }

            if (string.IsNullOrWhiteSpace(group))
            {
                group = "General";
            }

            IReadOnlyList<string>? visibleModes = null;
            var isModeDependent = false;
            if (operatingModes.Count > 0 && !string.IsNullOrWhiteSpace(featureCode))
            {
                var matchedModes = operatingModes
                    .Where(m => m.FeatureCodes.Contains(featureCode, StringComparer.OrdinalIgnoreCase))
                    .Select(m => m.DisplayName)
                    .ToArray();

                if (matchedModes.Length > 0)
                {
                    visibleModes = matchedModes;
                    isModeDependent = matchedModes.Length < operatingModes.Count ||
                                      omDepSet.Contains(featureCode);
                }
            }

            var defaultProgrammed = ParseBoolAttribute(featureElem.Attribute("Programming")?.Value, defaultValue: true);
            var lockProgramming = ParseBoolAttribute(featureElem.Attribute("LockProgramming")?.Value, defaultValue: false);
            var deps = ParseDependencyList(featureElem.Attribute("Dep")?.Value);

            parsedFeatures.Add((
                featureElem,
                featureCode,
                group,
                isModeDependent,
                visibleModes,
                defaultProgrammed,
                lockProgramming,
                deps));
        }

        var orderedFeatures = parsedFeatures
            .Where(f => !f.IsModeDependent)
            .Concat(parsedFeatures.Where(f => f.IsModeDependent))
            .ToList();

        var groupMetadataList = new List<ParameterGroupMetadata>();
        var groupMetadataByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var feat in orderedFeatures)
        {
            var addedCount = 0;
            foreach (var propElem in feat.Element.Elements("Property"))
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
                var unit = string.IsNullOrWhiteSpace(unitRaw) ? InferMissingUnit(key, label) : unitRaw;

                ParseProperty(key, label, feat.GroupName, unit, propElem, parameters, propertiesByKey, sharedEnums);
                addedCount++;
            }

            if (addedCount == 0)
            {
                continue;
            }

            if (!groupMetadataByName.TryGetValue(feat.GroupName, out var existingIdx))
            {
                groupMetadataByName[feat.GroupName] = groupMetadataList.Count;
                groupMetadataList.Add(new ParameterGroupMetadata(
                    GroupName: feat.GroupName,
                    FeatureCode: string.IsNullOrWhiteSpace(feat.FeatureCode) ? null : feat.FeatureCode,
                    IsModeDependent: feat.IsModeDependent,
                    VisibleForControllerValues: feat.VisibleModes,
                    SupportsPartialProgramming: !string.IsNullOrWhiteSpace(feat.FeatureCode),
                    DefaultProgrammed: feat.DefaultProgrammed,
                    LockProgramming: feat.LockProgramming,
                    DependentFeatureCodes: feat.Deps.Count > 0 ? feat.Deps : null));
            }
            else if (feat.VisibleModes is not null)
            {
                var existing = groupMetadataList[existingIdx];
                var mergedModes = existing.VisibleForControllerValues is null
                    ? null
                    : existing.VisibleForControllerValues
                        .Concat(feat.VisibleModes)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                groupMetadataList[existingIdx] = existing with
                {
                    VisibleForControllerValues = mergedModes,
                    IsModeDependent = existing.IsModeDependent && feat.IsModeDependent
                };
            }
        }

        // Device Info (including nominal rating constants) placed last so Output Current opens first.
        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_gtin", "GTIN", DeviceInfoGroupName, null, entry.Gtin);
        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_basic_code", "Basic Code", DeviceInfoGroupName, null, entry.BasicCode);
        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_fw_version", "Firmware Version", DeviceInfoGroupName, null, entry.FwVersion);
        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_hw_version", "Hardware Version", DeviceInfoGroupName, null, entry.HwVersion);
        AddReadOnlyParameter(parameters, propertiesByKey, seenKeys, "device_interface_type", "Interface Type", DeviceInfoGroupName, null, entry.InterfaceTypeRaw);

        if (TryGetFiniteDouble(constants, "MaxPower", out var maxPower) && maxPower > 0)
        {
            AddReadOnlyParameter(
                parameters,
                propertiesByKey,
                seenKeys,
                key: "rated_power_w",
                label: "Rated Power",
                group: DeviceInfoGroupName,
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
                group: DeviceInfoGroupName,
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
                group: DeviceInfoGroupName,
                unit: "mA",
                value: ratedMaxCur.ToString("G", CultureInfo.InvariantCulture));
        }

        groupMetadataList.Add(new ParameterGroupMetadata(
            GroupName: DeviceInfoGroupName,
            FeatureCode: null,
            IsModeDependent: false,
            VisibleForControllerValues: null,
            SupportsPartialProgramming: false,
            DefaultProgrammed: true,
            LockProgramming: false,
            DependentFeatureCodes: null));

        var modelName = string.IsNullOrWhiteSpace(entry.DeviceTypeName)
            ? entry.ModelId
            : entry.DeviceTypeName;

        var hasOperatingModes = opModeLabels.Count > 0;
        var schema = new DriverSchema(
            BrandId: "t4tp",
            ModelId: entry.ModelId,
            ModelName: modelName,
            SupportedTransports: entry.SupportedTransports,
            Parameters: parameters)
        {
            ModeControllerParameterKey = hasOperatingModes ? OperatingModeKey : null,
            ModeControllerFeatureCode = hasOperatingModes ? OperatingModeFeatureCode : null,
            ModeControllerSupportsPartialProgramming = hasOperatingModes,
            ModeControllerDefaultProgrammed = omDefaultProgrammed,
            ModeControllerLockProgramming = omLockProgramming,
            ModeControllerDependentFeatureCodes = omDeps.Count > 0 ? omDeps : null,
            GroupMetadata = groupMetadataList
        };

        return new T4tpParsedFeaSchema(schema, propertiesByKey, operatingModes);
    }

    private static IReadOnlyList<string> ParseFeatureCodeList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colonIdx = token.IndexOf(':');
            var code = (colonIdx >= 0 ? token[..colonIdx] : token).Trim();
            if (!string.IsNullOrWhiteSpace(code) && seen.Add(code))
            {
                result.Add(code);
            }
        }

        return result;
    }

    private static IReadOnlyList<string> ParseDependencyList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!string.IsNullOrWhiteSpace(token) && seen.Add(token))
            {
                result.Add(token);
            }
        }

        return result;
    }

    private static bool ParseBoolAttribute(string? raw, bool defaultValue)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        if (bool.TryParse(raw.Trim(), out var parsed))
        {
            return parsed;
        }

        return string.Equals(raw.Trim(), "1", StringComparison.Ordinal) ||
               (defaultValue && !string.Equals(raw.Trim(), "0", StringComparison.Ordinal));
    }

    private static void ParseProperty(
        string key,
        string label,
        string group,
        string? unit,
        XElement propElem,
        List<ParameterDescriptor> parameters,
        Dictionary<string, T4tpFeaPropertyMeta> propertiesByKey,
        IReadOnlyDictionary<string, IReadOnlyList<(string Label, string Value)>>? sharedEnums = null)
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
            var rawEntries = new List<(string Label, string Value)>();
            foreach (var node in child.Elements("EnumValue"))
            {
                var optLabel = node.Attribute("Label")?.Value?.Trim();
                var optValue = node.Attribute("Value")?.Value?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(optLabel))
                {
                    optLabel = optValue;
                }

                rawEntries.Add((optLabel, optValue));
            }

            if (rawEntries.Count == 0 && sharedEnums is not null)
            {
                var refName = child.Attribute("Ref")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(refName) &&
                    sharedEnums.TryGetValue(refName, out var sharedList) &&
                    sharedList.Count > 0)
                {
                    var hasMin = TryParseFiniteDouble(child.Attribute("Min")?.Value, out var minVal);
                    var hasMax = TryParseFiniteDouble(child.Attribute("Max")?.Value, out var maxVal);
                    var defaultRawAttr = child.Attribute("Default")?.Value?.Trim();
                    var offRawAttr = child.Attribute("Off")?.Value?.Trim();

                    if (hasMin && hasMax)
                    {
                        var filtered = sharedList
                            .Where(item =>
                                string.Equals(item.Value, defaultRawAttr, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(item.Value, offRawAttr, StringComparison.OrdinalIgnoreCase) ||
                                (TryParseFiniteDouble(item.Value, out var v) && v >= minVal - 1e-9 && v <= maxVal + 1e-9))
                            .ToList();
                        rawEntries.AddRange(filtered.Count > 0 ? filtered : sharedList);
                    }
                    else
                    {
                        rawEntries.AddRange(sharedList);
                    }
                }
            }

            if (rawEntries.Count > 0)
            {
                var options = new List<string>(rawEntries.Count);
                var labelToRaw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var rawToLabel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var (optLabel, optValue) in rawEntries)
                {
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

    private static IReadOnlyDictionary<string, IReadOnlyList<(string Label, string Value)>> LoadSharedEnumListsForFeaPath(string feaFilePath)
    {
        var feaDir = Path.GetDirectoryName(Path.GetFullPath(feaFilePath));
        string? dllPath = null;
        if (!string.IsNullOrWhiteSpace(feaDir))
        {
            var relativeCandidate = Path.GetFullPath(Path.Combine(feaDir, "..", "..", "t4tapi", "t4tapi.dll"));
            if (File.Exists(relativeCandidate))
            {
                dllPath = relativeCandidate;
            }
        }

        if (dllPath is null)
        {
            var envRoot = Environment.GetEnvironmentVariable("T4TP_VENDOR_ROOT");
            if (!string.IsNullOrWhiteSpace(envRoot))
            {
                var envCandidate = Path.GetFullPath(Path.Combine(envRoot.Trim(), "onprem", "t4tapi", "t4tapi.dll"));
                if (File.Exists(envCandidate))
                {
                    dllPath = envCandidate;
                }
            }
        }

        if (dllPath is null)
        {
            return new Dictionary<string, IReadOnlyList<(string Label, string Value)>>(StringComparer.OrdinalIgnoreCase);
        }

        return SharedEnumCache.GetOrAdd(dllPath, static path => ParseEmbeddedEnumLists(path));
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<(string Label, string Value)>> ParseEmbeddedEnumLists(string dllPath)
    {
        var result = new Dictionary<string, IReadOnlyList<(string Label, string Value)>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var data = File.ReadAllBytes(dllPath);
            var span = data.AsSpan();
            var startIdx = span.IndexOf(EnumListsStartBytes);
            if (startIdx < 0)
            {
                return result;
            }

            var endRel = span[startIdx..].IndexOf(EnumListsEndBytes);
            if (endRel < 0)
            {
                return result;
            }

            var length = endRel + EnumListsEndBytes.Length;
            var xml = Encoding.UTF8.GetString(span.Slice(startIdx, length));
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root is null)
            {
                return result;
            }

            foreach (var enumValuesElem in root.Elements("EnumValues"))
            {
                var name = enumValuesElem.Attribute("Name")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var entries = new List<(string Label, string Value)>();
                foreach (var node in enumValuesElem.Elements("EnumValue"))
                {
                    var optLabel = node.Attribute("Label")?.Value?.Trim();
                    var optValue = node.Attribute("Value")?.Value?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(optLabel))
                    {
                        optLabel = optValue;
                    }

                    entries.Add((optLabel, optValue));
                }

                if (entries.Count > 0)
                {
                    result[name] = entries;
                }
            }
        }
        catch
        {
            // Graceful fallback: return whatever was parsed without breaking schema loading.
        }

        return result;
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
        double? step;
        if (multiplier < 1.0)
        {
            var roundedMultiplier = Math.Round(multiplier, 6);
            step = multiplier >= 1e-3 && Math.Abs(roundedMultiplier - multiplier) <= multiplier * 1e-6
                ? roundedMultiplier
                : null;
        }
        else
        {
            step = isFloat ? null : 1.0;
        }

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

    private static string? InferMissingUnit(string key, string label)
    {
        if (key.StartsWith("cur.lpw", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(label, "Load Power", StringComparison.OrdinalIgnoreCase) ||
            label.EndsWith("Power", StringComparison.OrdinalIgnoreCase))
        {
            return "W";
        }

        return null;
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
