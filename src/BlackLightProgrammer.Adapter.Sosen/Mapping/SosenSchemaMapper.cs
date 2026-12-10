using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BlackLightProgrammer.Adapter.Sosen.Native;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.Sosen.Mapping;

public sealed record SosenCatalogEntry(
    string ModelId,
    SosenModelEntry NativeEntry,
    DriverModelSummary Summary);

/// <summary>
/// Maps Sosen <c>Programmer3.dll</c> catalog entries, channel parameters (<c>1..1012</c>),
/// and thermal/nick state into brand-agnostic <see cref="DriverSchema"/> and <see cref="DriverSnapshot"/> contracts.
/// </summary>
public static partial class SosenSchemaMapper
{
    public const string BrandId = "sosen";

    private const int DaliEnableOffset = 0x42f;
    private const uint ProtocolD4 = 212;
    private const int MaxCloPoints = 16;
    private const int MaxTimerStages = 8;

    private static readonly string[] DaliDimCurveOptions = ["Logarithmic (0)", "Linear (1)"];

    [GeneratedRegex(@"(?<![A-Za-z0-9])D4(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DaliD4TokenRegex();

    private enum SosenFieldCodec
    {
        MilliDouble,
        RawInt,
        Boolean,
        MaskedByteMilli
    }

    private sealed record ScalarParamBinding(
        string Key,
        int ParamId,
        SosenFieldCodec Codec);

    private static readonly IReadOnlyList<ScalarParamBinding> StandardBindings = CreateStandardBindings();
    private static readonly IReadOnlyList<ScalarParamBinding> DaliBindings = CreateDaliBindings();

    public static IReadOnlyList<SosenCatalogEntry> BuildCatalog(IReadOnlyList<SosenModelEntry> nativeModels) =>
        BuildCatalogCore(bridge: null, nativeModels);

    public static IReadOnlyList<SosenCatalogEntry> BuildCatalog(
        SosenNativeBridge bridge,
        IReadOnlyList<SosenModelEntry> nativeModels)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        return BuildCatalogCore(bridge, nativeModels);
    }

    private static IReadOnlyList<SosenCatalogEntry> BuildCatalogCore(
        SosenNativeBridge? bridge,
        IReadOnlyList<SosenModelEntry> nativeModels)
    {
        ArgumentNullException.ThrowIfNull(nativeModels);
        if (nativeModels.Count == 0)
        {
            return Array.Empty<SosenCatalogEntry>();
        }

        // Exclude transient file-MRU entries injected at GuidsV3[0..] by prior OpenModelFileW calls (TbId3 == 2, non-.db).
        var dbModels = nativeModels
            .Where(m => m.TbId3 != 2 || m.FileName.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (dbModels.Length == 0)
        {
            return Array.Empty<SosenCatalogEntry>();
        }

        var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (SosenModelEntry entry in dbModels)
        {
            string baseName = NormalizeModelBaseName(entry);
            nameCounts[baseName] = nameCounts.TryGetValue(baseName, out int existing) ? existing + 1 : 1;
        }

        // Prefer assigning the bare ModelName to the plain (empty-description) variant first when duplicates exist.
        var orderedForNaming = dbModels
            .OrderBy(m => string.IsNullOrWhiteSpace(m.Description) ? 0 : 1)
            .ThenBy(m => m.Index)
            .ToArray();

        var assignedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modelIdByIndex = new Dictionary<int, string>(dbModels.Length);

        foreach (SosenModelEntry entry in orderedForNaming)
        {
            string baseName = NormalizeModelBaseName(entry);
            string series = ExtractSeriesName(entry.FileName);
            string candidate = baseName;

            if (nameCounts[baseName] > 1 && assignedIds.Contains(candidate))
            {
                string trimmedDesc = entry.Description.Trim();
                if (!string.IsNullOrWhiteSpace(trimmedDesc))
                {
                    candidate = $"{baseName} {trimmedDesc}";
                }
            }

            if (assignedIds.Contains(candidate))
            {
                candidate = $"{baseName} [{series} #{entry.Index}]";
            }

            int suffix = 2;
            while (!assignedIds.Add(candidate))
            {
                candidate = $"{baseName} [{series} #{entry.Index}-{suffix++}]";
            }

            modelIdByIndex[entry.Index] = candidate;
        }

        var catalog = new List<SosenCatalogEntry>(dbModels.Length);
        foreach (SosenModelEntry entry in dbModels)
        {
            string modelId = modelIdByIndex[entry.Index];
            string series = ExtractSeriesName(entry.FileName);
            IReadOnlyList<TransportKind> transports = DetermineCatalogTransports(bridge, entry);

            string displayModelName = string.IsNullOrWhiteSpace(entry.Description)
                ? entry.ModelName.Trim()
                : $"{entry.ModelName.Trim()} {entry.Description.Trim()}";
            if (string.IsNullOrWhiteSpace(displayModelName))
            {
                displayModelName = modelId;
            }

            string powerPrefix = entry.PowerNamed > 0 ? $"{entry.PowerNamed}W • " : string.Empty;
            string description = $"{powerPrefix}{series} (proto {entry.Version})";

            var summary = new DriverModelSummary(
                ModelId: modelId,
                ModelName: displayModelName,
                Series: series,
                SupportedTransports: transports,
                Description: description);

            catalog.Add(new SosenCatalogEntry(modelId, entry, summary));
        }

        return catalog;
    }

    public static DriverSchema BuildSchemaForModel(
        SosenNativeBridge bridge,
        SosenCatalogEntry entry,
        int channel = 0)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(entry);
        ValidateChannel(channel);

        if (!bridge.LoadCatalogModel(entry.NativeEntry))
        {
            throw new InvalidOperationException(
                $"Failed to load Sosen catalog model '{entry.ModelId}' (index {entry.NativeEntry.Index}).");
        }

        return BuildSchemaForCurrentModel(bridge, entry.ModelId, entry, channel);
    }

    public static DriverSchema BuildSchemaForCurrentModel(
        SosenNativeBridge bridge,
        string? modelIdOverride = null,
        SosenCatalogEntry? catalogEntry = null,
        int channel = 0)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ValidateChannel(channel);

        var (modelBuffer, tbId) = bridge.GetModelBufferWithTbId();
        string rawModelName = bridge.GetParameterString(0, 1).Trim();
        string rawDescription = bridge.GetParameterString(0, 2).Trim();

        string modelId = !string.IsNullOrWhiteSpace(modelIdOverride)
            ? modelIdOverride
            : (!string.IsNullOrWhiteSpace(rawModelName) ? rawModelName : "SOSEN-CUSTOM");

        string modelName = catalogEntry?.Summary.ModelName
            ?? (!string.IsNullOrWhiteSpace(rawDescription) && !string.IsNullOrWhiteSpace(rawModelName)
                ? $"{rawModelName} {rawDescription}"
                : (!string.IsNullOrWhiteSpace(rawModelName) ? rawModelName : modelId));

        bool supportsDali = IsDaliActiveModel(modelBuffer, rawModelName, rawDescription, bridge, channel);
        IReadOnlyList<TransportKind> transports = BuildTransports(supportsDali);

        var parameters = new List<ParameterDescriptor>(72);

        AddOutputParameters(bridge, channel, parameters);
        AddDimmingParameters(bridge, channel, parameters);
        AddTimerParameters(bridge, channel, tbId, supportsDali, parameters);
        AddThermalParameters(bridge, channel, parameters);
        AddSsaAndElaParameters(bridge, channel, parameters);
        AddCloParameters(bridge, channel, parameters);

        if (supportsDali)
        {
            AddDaliParameters(bridge, channel, parameters);
        }

        AddDeviceInfoParameters(bridge, rawModelName, rawDescription, tbId, parameters);

        return new DriverSchema(
            BrandId: BrandId,
            ModelId: modelId,
            ModelName: modelName,
            SupportedTransports: transports,
            Parameters: parameters);
    }

    public static DriverSnapshot ReadCurrentSnapshot(
        SosenNativeBridge bridge,
        DriverSchema schema,
        bool isFromLiveRead,
        string? reportedHardwareModelId = null,
        int channel = 0)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(schema);
        ValidateChannel(channel);

        var descriptorByKey = schema.Parameters.ToDictionary(p => p.Key, StringComparer.Ordinal);
        var values = new Dictionary<string, ParameterValue>(schema.Parameters.Count, StringComparer.Ordinal);

        void SetIfInSchema(string key, ParameterValue value)
        {
            if (descriptorByKey.ContainsKey(key))
            {
                values[key] = value;
            }
        }

        foreach (ScalarParamBinding binding in StandardBindings)
        {
            if (descriptorByKey.ContainsKey(binding.Key))
            {
                values[binding.Key] = ReadScalarValue(bridge, channel, binding);
            }
        }

        foreach (ScalarParamBinding binding in DaliBindings)
        {
            if (descriptorByKey.ContainsKey(binding.Key))
            {
                values[binding.Key] = ReadScalarValue(bridge, channel, binding);
            }
        }

        if (descriptorByKey.TryGetValue("dali_dim_curve", out ParameterDescriptor? daliCurveDesc))
        {
            int rawCurve = (int)Math.Round(ReadMilli(bridge, channel, 1010));
            values["dali_dim_curve"] = ParameterValue.FromEnum(FormatDaliDimCurveOption(rawCurve, daliCurveDesc.EnumOptions));
        }

        // Read-only numeric & curve summaries
        SetIfInSchema("output_current_min_ma", ParameterValue.FromNumber(bridge.GetParameterInt(channel, 15)));
        SetIfInSchema("output_current_max_ma", ParameterValue.FromNumber(bridge.GetParameterInt(channel, 13)));
        SetIfInSchema("output_voltage_min_v", ParameterValue.FromNumber(ReadMilli(bridge, channel, 10)));
        SetIfInSchema("output_voltage_max_v", ParameterValue.FromNumber(ReadMilli(bridge, channel, 8)));
        SetIfInSchema("rated_power_w", ParameterValue.FromNumber(ReadMilli(bridge, channel, 5)));
        SetIfInSchema("channels", ParameterValue.FromNumber(ReadNormalizedChannelCount(bridge)));

        if (descriptorByKey.ContainsKey("dimming_curve"))
        {
            values["dimming_curve"] = ParameterValue.FromCurve(BuildDimmingCurvePoints(bridge, channel));
        }

        if (descriptorByKey.ContainsKey("timer_schedule"))
        {
            values["timer_schedule"] = ParameterValue.FromCurve(BuildTimerCurvePoints(bridge, channel));
        }

        if (descriptorByKey.ContainsKey("clo_curve"))
        {
            values["clo_curve"] = ParameterValue.FromCurve(BuildCloCurvePoints(bridge, channel));
        }

        if (descriptorByKey.ContainsKey("ntc_valid_temperature_c"))
        {
            values["ntc_valid_temperature_c"] = ParameterValue.FromReadOnly(FormatValidNtcText(bridge));
        }

        if (descriptorByKey.ContainsKey("otp_valid_temperature_c"))
        {
            values["otp_valid_temperature_c"] = ParameterValue.FromReadOnly(FormatValidOtpText(bridge, channel));
        }

        if (descriptorByKey.ContainsKey("dali_dmid"))
        {
            int dmid = (int)Math.Round(ReadMilli(bridge, channel, 1011));
            values["dali_dmid"] = ParameterValue.FromReadOnly(dmid.ToString(CultureInfo.InvariantCulture));
        }

        if (descriptorByKey.ContainsKey("dali_ddid"))
        {
            uint ddid = bridge.GetParameterU32(channel, 1012);
            values["dali_ddid"] = ParameterValue.FromReadOnly($"0x{ddid:X8}");
        }

        string rawModelName = bridge.GetParameterString(0, 1).Trim();
        string rawDescription = bridge.GetParameterString(0, 2).Trim();
        var (_, tbId) = bridge.GetModelBufferWithTbId();
        var (nick0, nick2, nick3) = ReadNickSlots(bridge);

        SetIfInSchema("model_name", ParameterValue.FromReadOnly(rawModelName));
        SetIfInSchema("model_description", ParameterValue.FromReadOnly(rawDescription));
        SetIfInSchema("protocol_id", ParameterValue.FromReadOnly(tbId.ToString(CultureInfo.InvariantCulture)));
        SetIfInSchema("device_nick", ParameterValue.FromReadOnly(nick0));
        SetIfInSchema("programmer_version", ParameterValue.FromReadOnly(nick2));
        SetIfInSchema("driver_version", ParameterValue.FromReadOnly(nick3));

        string? effectiveReported = !string.IsNullOrWhiteSpace(reportedHardwareModelId)
            ? reportedHardwareModelId
            : (string.IsNullOrWhiteSpace(rawModelName) ? null : rawModelName);

        return new DriverSnapshot(
            BrandId: BrandId,
            ModelId: schema.ModelId,
            ReportedHardwareModelId: effectiveReported,
            Values: values,
            IsFromLiveRead: isFromLiveRead);
    }

    public static void ApplySnapshotToActiveModel(
        SosenNativeBridge bridge,
        DriverSchema schema,
        IReadOnlyDictionary<string, ParameterValue> values,
        int channel = 0)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(values);
        ValidateChannel(channel);

        var descriptorByKey = schema.Parameters.ToDictionary(p => p.Key, StringComparer.Ordinal);
        var scalarByKey = new Dictionary<string, ScalarParamBinding>(StringComparer.Ordinal);
        foreach (ScalarParamBinding b in StandardBindings)
        {
            scalarByKey[b.Key] = b;
        }

        foreach (ScalarParamBinding b in DaliBindings)
        {
            scalarByKey[b.Key] = b;
        }

        foreach (var (key, value) in values)
        {
            if (!descriptorByKey.TryGetValue(key, out ParameterDescriptor? descriptor) ||
                descriptor.ReadOnly ||
                descriptor.Kind == ParameterKind.ReadOnly)
            {
                continue;
            }

            if (scalarByKey.TryGetValue(key, out ScalarParamBinding? binding))
            {
                WriteScalarValue(bridge, channel, binding, value);
                continue;
            }

            if (string.Equals(key, "dali_dim_curve", StringComparison.Ordinal))
            {
                int curveIndex = ParseDaliDimCurveOption(value.StringValue);
                WriteChecked(bridge, channel, 1010, curveIndex * 1000, key);
                continue;
            }

            if (string.Equals(key, "clo_curve", StringComparison.Ordinal))
            {
                IReadOnlyList<CurvePoint>? cloPoints = value.CurvePoints;
                if (cloPoints is null || cloPoints.Count == 0)
                {
                    throw new ArgumentException("CLO curve must contain at least one point.", key);
                }

                if (cloPoints.Count > MaxCloPoints)
                {
                    throw new ArgumentException(
                        $"CLO curve supports at most {MaxCloPoints} points, got {cloPoints.Count}.",
                        key);
                }

                for (int i = 0; i < cloPoints.Count; i++)
                {
                    CurvePoint pt = cloPoints[i];
                    WriteChecked(bridge, channel, 503 + i, ToMilli(pt.X), $"{key}[{i}].X");
                    WriteChecked(bridge, channel, 519 + i, ToMilli(pt.Y), $"{key}[{i}].Y");
                }

                for (int i = cloPoints.Count; i < MaxCloPoints; i++)
                {
                    WriteChecked(bridge, channel, 503 + i, 0, $"{key}[{i}].X");
                    WriteChecked(bridge, channel, 519 + i, 0, $"{key}[{i}].Y");
                }
            }
        }
    }

    public static bool IsDaliCatalogEntry(SosenModelEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.FileName.Contains("DALI", StringComparison.OrdinalIgnoreCase) ||
               HasExplicitDaliMarker(entry.ModelName) ||
               HasExplicitDaliMarker(entry.Description);
    }

    private static IReadOnlyList<TransportKind> DetermineCatalogTransports(SosenNativeBridge? bridge, SosenModelEntry entry)
    {
        if (IsDaliCatalogEntry(entry))
        {
            return BuildTransports(supportsDali: true);
        }

        // Only probe DBase_N1.db entries (12 entries) when a live bridge is supplied so catalog DALI flags
        // come from actual active model data (Model[0x42f]/1003/1011) without misclassifying non-DALI models.
        if (bridge is not null &&
            entry.FileName.Equals("DBase_N1.db", StringComparison.OrdinalIgnoreCase) &&
            bridge.LoadCatalogModel(entry))
        {
            var (modelBuffer, _) = bridge.GetModelBufferWithTbId();
            string rawName = bridge.GetParameterString(0, 1).Trim();
            string rawDesc = bridge.GetParameterString(0, 2).Trim();
            if (IsDaliActiveModel(modelBuffer, rawName, rawDesc, bridge, channel: 0))
            {
                return BuildTransports(supportsDali: true);
            }
        }

        return BuildTransports(supportsDali: false);
    }

    private static IReadOnlyList<TransportKind> BuildTransports(bool supportsDali) =>
        supportsDali
            ? [TransportKind.SerialCom, TransportKind.FeigNfc, TransportKind.DaliBus]
            : [TransportKind.SerialCom, TransportKind.FeigNfc];

    private static bool IsDaliActiveModel(
        byte[] modelBuffer,
        string rawModelName,
        string rawDescription,
        SosenNativeBridge bridge,
        int channel)
    {
        if (modelBuffer.Length > DaliEnableOffset && modelBuffer[DaliEnableOffset] != 0)
        {
            return true;
        }

        if (bridge.GetParameterInt(channel, 1003) > 0 ||
            bridge.GetParameterInt(channel, 1011) > 0)
        {
            return true;
        }

        return HasExplicitDaliMarker(rawModelName) || HasExplicitDaliMarker(rawDescription);
    }

    private static bool HasExplicitDaliMarker(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return text.Contains("DALI", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("DT8", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("D4I", StringComparison.OrdinalIgnoreCase) ||
               DaliD4TokenRegex().IsMatch(text);
    }

    private static void AddOutputParameters(
        SosenNativeBridge bridge,
        int channel,
        List<ParameterDescriptor> parameters)
    {
        double currentMaxMa = bridge.GetParameterInt(channel, 13);
        double currentMinMa = bridge.GetParameterInt(channel, 15);
        double currentMa = bridge.GetParameterInt(channel, 16);
        var (safeIMin, safeIMax) = SafeBounds(currentMa, currentMinMa, currentMaxMa, fallbackSpan: 1000);

        double voltageMaxV = ReadMilli(bridge, channel, 8);
        double voltageMinV = ReadMilli(bridge, channel, 10);
        double voltageV = ReadMilli(bridge, channel, 12);
        var (safeVMin, safeVMax) = SafeBounds(voltageV, voltageMinV, voltageMaxV, fallbackSpan: 100);

        bool editableVoltage = bridge.GetParameterInt(channel, 11) != 0;
        double ratedPowerW = ReadMilli(bridge, channel, 5);

        parameters.AddRange(
        [
            NumericParam("output_current_ma", "Output Current", "Output", "mA", safeIMin, safeIMax, step: IntegerStepIfExact(currentMa, safeIMin), readOnly: false, currentMa),
            NumericParam("output_current_min_ma", "Min Output Current", "Output", "mA", null, null, step: null, readOnly: true, currentMinMa),
            NumericParam("output_current_max_ma", "Max Output Current", "Output", "mA", null, null, step: null, readOnly: true, currentMaxMa),
            NumericParam("output_voltage_v", "Output Voltage", "Output", "V", safeVMin, safeVMax, step: null, readOnly: false, voltageV),
            NumericParam("output_voltage_min_v", "Min Output Voltage", "Output", "V", null, null, step: null, readOnly: true, voltageMinV),
            NumericParam("output_voltage_max_v", "Max Output Voltage", "Output", "V", null, null, step: null, readOnly: true, voltageMaxV),
            BoolParam("output_voltage_editable", "Allow Voltage Editing", "Output", editableVoltage),
            NumericParam("rated_power_w", "Rated Output Power", "Output", "W", null, null, step: null, readOnly: true, ratedPowerW)
        ]);
    }

    private static void AddDimmingParameters(
        SosenNativeBridge bridge,
        int channel,
        List<ParameterDescriptor> parameters)
    {
        bool dimEnable = bridge.GetParameterInt(channel, 101) != 0;
        bool digitalDim = bridge.GetParameterInt(channel, 102) != 0;
        bool constCurrent = bridge.GetParameterInt(channel, 107) != 0;

        double modeVal = ReadMilli(bridge, channel, 108);
        var (modeMin, modeMax) = SafeBounds(modeVal, 0, 100, fallbackSpan: 100);

        double startLevel = ReadMilli(bridge, channel, 109);
        var (slMin, slMax) = SafeBounds(startLevel, 0, 100, fallbackSpan: 100);

        double endLevel = ReadMilli(bridge, channel, 110);
        var (elMin, elMax) = SafeBounds(endLevel, 0, 100, fallbackSpan: 100);

        double startV = ReadMilli(bridge, channel, 111);
        var (svMin, svMax) = SafeBounds(startV, 0, 15, fallbackSpan: 15);

        double endV = ReadMilli(bridge, channel, 112);
        var (evMin, evMax) = SafeBounds(endV, 0, 15, fallbackSpan: 15);

        double volCoefK = ReadMilli(bridge, channel, 113);
        var (kMin, kMax) = SafeBounds(volCoefK, 0, 10000, fallbackSpan: 1000);

        IReadOnlyList<CurvePoint> curvePoints = BuildDimmingCurvePoints(bridge, channel);

        parameters.AddRange(
        [
            BoolParam("dimming_enable", "Enable 3-in-1 / Analog Dimming", "Dimming", dimEnable),
            BoolParam("digital_dimming_enable", "Enable Digital Dimming", "Dimming", digitalDim),
            BoolParam("const_current_output", "Constant Current Output", "Dimming", constCurrent),
            NumericParam("voltage_resistance_mode", "Voltage / Resistance Mode", "Dimming", null, modeMin, modeMax, step: IntegerStepIfExact(modeVal, modeMin), readOnly: false, modeVal),
            NumericParam("dimming_start_level_pct", "Dimming Start Level", "Dimming", "%", slMin, slMax, step: null, readOnly: false, startLevel),
            NumericParam("dimming_end_level_pct", "Dimming End Level", "Dimming", "%", elMin, elMax, step: null, readOnly: false, endLevel),
            NumericParam("dimming_start_voltage_v", "Dimming Start Voltage", "Dimming", "V", svMin, svMax, step: null, readOnly: false, startV),
            NumericParam("dimming_end_voltage_v", "Dimming End Voltage", "Dimming", "V", evMin, evMax, step: null, readOnly: false, endV),
            NumericParam("dimming_vol_coef_k", "Dimming Voltage Coef K", "Dimming", null, kMin, kMax, step: null, readOnly: false, volCoefK),
            new ParameterDescriptor(
                Key: "dimming_curve",
                Label: "Dimming Curve Preview",
                Group: "Dimming",
                Kind: ParameterKind.Curve,
                Unit: "%",
                Min: 0,
                Max: Math.Max(100, curvePoints.Max(p => p.Y)),
                Step: null,
                EnumOptions: null,
                ReadOnly: true,
                DefaultValue: ParameterValue.FromCurve(curvePoints))
        ]);
    }

    private static void AddTimerParameters(
        SosenNativeBridge bridge,
        int channel,
        uint tbId,
        bool supportsDali,
        List<ParameterDescriptor> parameters)
    {
        bool timerEnable = bridge.GetParameterInt(channel, 201) != 0;
        double timerMode = ReadMilli(bridge, channel, 202);
        var (tmMin, tmMax) = SafeBounds(timerMode, 0, 20, fallbackSpan: 20);

        double timerExMode = ReadMilli(bridge, channel, 203);
        var (txMin, txMax) = SafeBounds(timerExMode, 0, 20, fallbackSpan: 20);

        double midnightOffset = ReadMilli(bridge, channel, 204);
        var (moMin, moMax) = SafeBounds(midnightOffset, -720, 720, fallbackSpan: 720);

        double segCount = ReadMilli(bridge, channel, 208);
        var (scMin, scMax) = SafeBounds(segCount, 0, MaxTimerStages, fallbackSpan: MaxTimerStages);

        parameters.AddRange(
        [
            BoolParam("timer_enable", "Enable Timer Dimming", "Timer Dimming", timerEnable),
            NumericParam("timer_mode", "Timer Mode Index", "Timer Dimming", null, tmMin, tmMax, step: IntegerStepIfExact(timerMode, tmMin), readOnly: false, timerMode),
            NumericParam("timer_exmode", "Timer Extended Mode", "Timer Dimming", null, txMin, txMax, step: IntegerStepIfExact(timerExMode, txMin), readOnly: false, timerExMode),
            NumericParam("timer_midnight_offset_min", "Midnight Shift", "Timer Dimming", "min", moMin, moMax, step: IntegerStepIfExact(midnightOffset, moMin), readOnly: false, midnightOffset),
            NumericParam("timer_segment_count", "Active Segments", "Timer Dimming", null, scMin, scMax, step: IntegerStepIfExact(segCount, scMin), readOnly: false, segCount)
        ]);

        bool includeDt8Cct = supportsDali ||
                             tbId == ProtocolD4 ||
                             HasNonZeroParameterRange(bridge, channel, 233, MaxTimerStages);

        for (int i = 0; i < MaxTimerStages; i++)
        {
            int stageNum = i + 1;
            double level = ReadMilli(bridge, channel, 209 + i);
            var (lvlMin, lvlMax) = SafeBounds(level, 0, 100, fallbackSpan: 100);
            double hours = ReadMilli(bridge, channel, 217 + i);
            var (hrMin, hrMax) = SafeBounds(hours, 0, 24, fallbackSpan: 24);

            parameters.Add(NumericParam(
                $"timer_stage_{stageNum}_level_pct",
                $"Stage {stageNum} Level",
                "Timer Dimming",
                "%",
                lvlMin,
                lvlMax,
                step: null,
                readOnly: false,
                level));

            parameters.Add(NumericParam(
                $"timer_stage_{stageNum}_hours",
                $"Stage {stageNum} Hold Time",
                "Timer Dimming",
                "h",
                hrMin,
                hrMax,
                step: null,
                readOnly: false,
                hours));

            if (includeDt8Cct)
            {
                double cct = ReadMilli(bridge, channel, 233 + i);
                var (cctMin, cctMax) = SafeBounds(cct, 0, 20000, fallbackSpan: 20000);
                parameters.Add(NumericParam(
                    $"timer_stage_{stageNum}_cct_k",
                    $"Stage {stageNum} DT8 CCT",
                    "Timer Dimming",
                    "K",
                    cctMin,
                    cctMax,
                    step: null,
                    readOnly: false,
                    cct));
            }
        }

        IReadOnlyList<CurvePoint> schedulePoints = BuildTimerCurvePoints(bridge, channel);
        parameters.Add(new ParameterDescriptor(
            Key: "timer_schedule",
            Label: "Timer Dimming Schedule",
            Group: "Timer Dimming",
            Kind: ParameterKind.Curve,
            Unit: "%",
            Min: 0,
            Max: Math.Max(100, schedulePoints.Max(p => p.Y)),
            Step: null,
            EnumOptions: null,
            ReadOnly: true,
            DefaultValue: ParameterValue.FromCurve(schedulePoints)));
    }

    private static void AddThermalParameters(
        SosenNativeBridge bridge,
        int channel,
        List<ParameterDescriptor> parameters)
    {
        bool thermalEnable = bridge.GetParameterInt(channel, 701) != 0;
        double mode = ReadMilli(bridge, channel, 702);
        var (mMin, mMax) = SafeBounds(mode, 0, 20, fallbackSpan: 20);
        double logic = ReadMilli(bridge, channel, 703);
        var (lMin, lMax) = SafeBounds(logic, 0, 20, fallbackSpan: 20);
        double restore = ReadMilli(bridge, channel, 704);
        var (rMin, rMax) = SafeBounds(restore, 0, 20, fallbackSpan: 20);
        double sensor = ReadMilli(bridge, channel, 705);
        var (sMin, sMax) = SafeBounds(sensor, 0, 20, fallbackSpan: 20);

        double rawTempMax = ReadMilli(bridge, channel, 722);
        double rawTempMin = ReadMilli(bridge, channel, 723);
        double tempMin = rawTempMax > rawTempMin ? rawTempMin : 0;
        double tempMax = rawTempMax > rawTempMin ? rawTempMax : 150;

        double fadeStart = ReadMilli(bridge, channel, 707);
        double fadeMid = ReadMilli(bridge, channel, 708);
        double fadeEnd = ReadMilli(bridge, channel, 709);
        double shutdown = ReadMilli(bridge, channel, 710);
        double midLevel = ReadMilli(bridge, channel, 712);
        double endLevel = ReadMilli(bridge, channel, 713);

        double rawEndLvlMax = ReadMilli(bridge, channel, 726);
        double rawEndLvlMin = ReadMilli(bridge, channel, 727);
        double endLvlMin = rawEndLvlMax > rawEndLvlMin ? rawEndLvlMin : 0;
        double endLvlMax = rawEndLvlMax > rawEndLvlMin ? rawEndLvlMax : 100;

        var (fsMin, fsMax) = SafeBounds(fadeStart, tempMin, tempMax, fallbackSpan: 150);
        var (fmMin, fmMax) = SafeBounds(fadeMid, Math.Min(0, tempMin), tempMax, fallbackSpan: 150);
        var (feMin, feMax) = SafeBounds(fadeEnd, tempMin, tempMax, fallbackSpan: 150);
        var (sdMin, sdMax) = SafeBounds(shutdown, tempMin, tempMax, fallbackSpan: 150);
        var (mlMin, mlMax) = SafeBounds(midLevel, 0, 100, fallbackSpan: 100);
        var (elMin, elMax) = SafeBounds(endLevel, endLvlMin, endLvlMax, fallbackSpan: 100);

        parameters.AddRange(
        [
            BoolParam("thermal_enable", "Enable Thermal Protection (NTC/OTP)", "Thermal Protection", thermalEnable),
            NumericParam("thermal_mode", "Thermal Protection Mode", "Thermal Protection", null, mMin, mMax, step: IntegerStepIfExact(mode, mMin), readOnly: false, mode),
            NumericParam("thermal_logic", "Thermal Running Logic", "Thermal Protection", null, lMin, lMax, step: IntegerStepIfExact(logic, lMin), readOnly: false, logic),
            NumericParam("thermal_restore", "Thermal Restore Mode", "Thermal Protection", null, rMin, rMax, step: IntegerStepIfExact(restore, rMin), readOnly: false, restore),
            NumericParam("thermal_sensor", "Thermal Sensor Type", "Thermal Protection", null, sMin, sMax, step: IntegerStepIfExact(sensor, sMin), readOnly: false, sensor),
            NumericParam("thermal_fade_start_c", "Derate Start Temp", "Thermal Protection", "°C", fsMin, fsMax, step: null, readOnly: false, fadeStart),
            NumericParam("thermal_fade_mid_c", "Derate Mid Temp", "Thermal Protection", "°C", fmMin, fmMax, step: null, readOnly: false, fadeMid),
            NumericParam("thermal_fade_end_c", "Derate End Temp", "Thermal Protection", "°C", feMin, feMax, step: null, readOnly: false, fadeEnd),
            NumericParam("thermal_shutdown_c", "Thermal Shutdown Temp", "Thermal Protection", "°C", sdMin, sdMax, step: null, readOnly: false, shutdown),
            NumericParam("thermal_fade_mid_level_pct", "Derate Mid Output Level", "Thermal Protection", "%", mlMin, mlMax, step: null, readOnly: false, midLevel),
            NumericParam("thermal_fade_end_level_pct", "Derate End Output Level", "Thermal Protection", "%", elMin, elMax, step: null, readOnly: false, endLevel),
            ReadOnlyParam("ntc_valid_temperature_c", "NTC Picked Temperature", "Thermal Protection", FormatValidNtcText(bridge)),
            ReadOnlyParam("otp_valid_temperature_c", "OTP Picked Temperature", "Thermal Protection", FormatValidOtpText(bridge, channel))
        ]);
    }

    private static void AddSsaAndElaParameters(
        SosenNativeBridge bridge,
        int channel,
        List<ParameterDescriptor> parameters)
    {
        bool ssaEnable = bridge.GetParameterInt(channel, 301) != 0;
        double ssaFadeTime = ReadMilli(bridge, channel, 303);
        var (ssaMin, ssaMax) = SafeBounds(ssaFadeTime, 0, 7200, fallbackSpan: 7200);
        bool ssaReenter = bridge.GetParameterInt(channel, 304) != 0;

        bool elaEnable = bridge.GetParameterInt(channel, 401) != 0;
        double elaLife = ReadMilli(bridge, channel, 403);
        var (lifeMin, lifeMax) = SafeBounds(elaLife, 0, 500, fallbackSpan: 500);
        double elaBlinks = ReadMilli(bridge, channel, 404);
        var (blMin, blMax) = SafeBounds(elaBlinks, 0, 100, fallbackSpan: 100);
        double elaLow = ReadMilli(bridge, channel, 405);
        var (lowMin, lowMax) = SafeBounds(elaLow, 0, 100, fallbackSpan: 100);
        double elaHighInc = ReadMilli(bridge, channel, 406);
        var (hiMin, hiMax) = SafeBounds(elaHighInc, 0, 100, fallbackSpan: 100);
        bool elaShutdown = bridge.GetParameterInt(channel, 407) != 0;

        parameters.AddRange(
        [
            BoolParam("ssa_enable", "Enable Soft-Start Adjustable (SSA)", "SSA & ELA", ssaEnable),
            NumericParam("ssa_fade_time_s", "SSA Fade Time", "SSA & ELA", "s", ssaMin, ssaMax, step: null, readOnly: false, ssaFadeTime),
            BoolParam("ssa_reenter_dimoff", "Re-enter SSA After Dim-Off", "SSA & ELA", ssaReenter),
            BoolParam("ela_enable", "Enable End-of-Life Alarm (ELA)", "SSA & ELA", elaEnable),
            NumericParam("ela_life_max_kh", "ELA Lifetime Threshold", "SSA & ELA", "kh", lifeMin, lifeMax, step: null, readOnly: false, elaLife),
            NumericParam("ela_blink_times", "ELA Blink Count", "SSA & ELA", null, blMin, blMax, step: IntegerStepIfExact(elaBlinks, blMin), readOnly: false, elaBlinks),
            NumericParam("ela_blink_low_level_pct", "ELA Blink Low Level", "SSA & ELA", "%", lowMin, lowMax, step: null, readOnly: false, elaLow),
            NumericParam("ela_blink_high_increment_pct", "ELA Blink High Increment", "SSA & ELA", "%", hiMin, hiMax, step: null, readOnly: false, elaHighInc),
            BoolParam("ela_shutdown_after_alarm", "Shutdown After ELA Triggered", "SSA & ELA", elaShutdown)
        ]);
    }

    private static void AddCloParameters(
        SosenNativeBridge bridge,
        int channel,
        List<ParameterDescriptor> parameters)
    {
        bool cloEnable = bridge.GetParameterInt(channel, 501) != 0;
        double mileageScale = ReadMilli(bridge, channel, 535);
        var (msMin, msMax) = SafeBounds(mileageScale, 0, 100, fallbackSpan: 100);
        IReadOnlyList<CurvePoint> cloPoints = BuildCloCurvePoints(bridge, channel);
        double maxY = Math.Max(120, cloPoints.Max(p => p.Y));

        parameters.AddRange(
        [
            BoolParam("clo_enable", "Enable Constant Lumen Output (CLO)", "CLO", cloEnable),
            NumericParam("clo_mileage_scale", "CLO Elapsed Time Scale", "CLO", null, msMin, msMax, step: IntegerStepIfExact(mileageScale, msMin), readOnly: false, mileageScale),
            new ParameterDescriptor(
                Key: "clo_curve",
                Label: "CLO Compensation Curve (kH -> %)",
                Group: "CLO",
                Kind: ParameterKind.Curve,
                Unit: "%",
                Min: 0,
                Max: maxY,
                Step: null,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromCurve(cloPoints))
        ]);
    }

    private static void AddDaliParameters(
        SosenNativeBridge bridge,
        int channel,
        List<ParameterDescriptor> parameters)
    {
        double startup = ReadMilli(bridge, channel, 1001);
        double failure = ReadMilli(bridge, channel, 1002);
        double maxLvl = ReadMilli(bridge, channel, 1003);
        double minLvl = ReadMilli(bridge, channel, 1004);
        double minLvlInc = ReadMilli(bridge, channel, 1005);
        double minLvlDec = ReadMilli(bridge, channel, 1006);
        double responseTimeLvl = ReadMilli(bridge, channel, 1007);
        double addrMode = ReadMilli(bridge, channel, 1008);
        double shortAddr = ReadMilli(bridge, channel, 1009);
        int rawDimCurve = (int)Math.Round(ReadMilli(bridge, channel, 1010));
        int dmid = (int)Math.Round(ReadMilli(bridge, channel, 1011));
        uint ddid = bridge.GetParameterU32(channel, 1012);

        double ext824 = ReadLowByteMilli(bridge, channel, 824);
        double ext825 = ReadLowByteMilli(bridge, channel, 825);
        bool ext826 = bridge.GetParameterInt(channel, 826) != 0;

        var (stMin, stMax) = SafeBounds(startup, 0, 255, fallbackSpan: 255);
        var (flMin, flMax) = SafeBounds(failure, 0, 255, fallbackSpan: 255);
        var (mxMin, mxMax) = SafeBounds(maxLvl, 0, 255, fallbackSpan: 255);
        var (mnMin, mnMax) = SafeBounds(minLvl, 0, 255, fallbackSpan: 255);
        var (miMin, miMax) = SafeBounds(minLvlInc, 0, 255, fallbackSpan: 255);
        var (mdMin, mdMax) = SafeBounds(minLvlDec, 0, 255, fallbackSpan: 255);
        var (rtMin, rtMax) = SafeBounds(responseTimeLvl, 0, 255, fallbackSpan: 255);
        var (amMin, amMax) = SafeBounds(addrMode, 0, 255, fallbackSpan: 255);
        var (saMin, saMax) = SafeBounds(shortAddr, 0, 255, fallbackSpan: 255);

        var dimCurveOptions = new List<string>(DaliDimCurveOptions);
        string selectedDimCurve = FormatDaliDimCurveOption(rawDimCurve, dimCurveOptions);
        if (!dimCurveOptions.Contains(selectedDimCurve, StringComparer.Ordinal))
        {
            dimCurveOptions.Add(selectedDimCurve);
        }

        parameters.AddRange(
        [
            NumericParam("dali_startup_level", "Power-On Level", "DALI", null, stMin, stMax, step: IntegerStepIfExact(startup, stMin), readOnly: false, startup),
            NumericParam("dali_failure_level", "System Failure Level", "DALI", null, flMin, flMax, step: IntegerStepIfExact(failure, flMin), readOnly: false, failure),
            NumericParam("dali_max_level", "Maximum Level", "DALI", null, mxMin, mxMax, step: IntegerStepIfExact(maxLvl, mxMin), readOnly: false, maxLvl),
            NumericParam("dali_min_level", "Minimum Level", "DALI", null, mnMin, mnMax, step: IntegerStepIfExact(minLvl, mnMin), readOnly: false, minLvl),
            NumericParam("dali_min_level_increasing", "Minimum Level Increasing", "DALI", null, miMin, miMax, step: IntegerStepIfExact(minLvlInc, miMin), readOnly: false, minLvlInc),
            NumericParam("dali_min_level_decreasing", "Minimum Level Decreasing", "DALI", null, mdMin, mdMax, step: IntegerStepIfExact(minLvlDec, mdMin), readOnly: false, minLvlDec),
            NumericParam("dali_output_response_time_level", "Output Response Time Level", "DALI", null, rtMin, rtMax, step: IntegerStepIfExact(responseTimeLvl, rtMin), readOnly: false, responseTimeLvl),
            NumericParam("dali_address_mode", "Address Mode", "DALI", null, amMin, amMax, step: IntegerStepIfExact(addrMode, amMin), readOnly: false, addrMode),
            NumericParam("dali_short_address", "Short Address (255 = Mask)", "DALI", "addr", saMin, saMax, step: IntegerStepIfExact(shortAddr, saMin), readOnly: false, shortAddr),
            new ParameterDescriptor(
                Key: "dali_dim_curve",
                Label: "DALI Dimming Curve",
                Group: "DALI",
                Kind: ParameterKind.Enum,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: dimCurveOptions,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromEnum(selectedDimCurve)),
            ReadOnlyParam("dali_dmid", "DALI Manufacturer ID (DMID)", "DALI", dmid.ToString(CultureInfo.InvariantCulture)),
            ReadOnlyParam("dali_ddid", "DALI Device ID (DDID)", "DALI", $"0x{ddid:X8}"),
            NumericParam("dali_extended_flag_824", "DALI Extended Param 824", "DALI", null, 0, 255, step: 1, readOnly: false, ext824),
            NumericParam("dali_extended_flag_825", "DALI Extended Param 825", "DALI", null, 0, 255, step: 1, readOnly: false, ext825),
            BoolParam("dali_extended_flag_826", "DALI Extended Flag 826", "DALI", ext826)
        ]);
    }

    private static void AddDeviceInfoParameters(
        SosenNativeBridge bridge,
        string rawModelName,
        string rawDescription,
        uint tbId,
        List<ParameterDescriptor> parameters)
    {
        double channels = ReadNormalizedChannelCount(bridge);
        var (nick0, nick2, nick3) = ReadNickSlots(bridge);

        parameters.AddRange(
        [
            ReadOnlyParam("model_name", "Model Name", "Device Info", rawModelName),
            ReadOnlyParam("model_description", "Model Description", "Device Info", rawDescription),
            NumericParam("channels", "Output Channels", "Device Info", null, null, null, step: null, readOnly: true, channels),
            ReadOnlyParam("protocol_id", "Protocol ID", "Device Info", tbId.ToString(CultureInfo.InvariantCulture)),
            ReadOnlyParam("device_nick", "Device Nick", "Device Info", nick0),
            ReadOnlyParam("programmer_version", "Programmer Version", "Device Info", nick2),
            ReadOnlyParam("driver_version", "Driver Firmware Version", "Device Info", nick3)
        ]);
    }

    private static IReadOnlyList<CurvePoint> BuildDimmingCurvePoints(SosenNativeBridge bridge, int channel)
    {
        double startV = ReadMilli(bridge, channel, 111);
        double startLvl = ReadMilli(bridge, channel, 109);
        double endV = ReadMilli(bridge, channel, 112);
        double endLvl = ReadMilli(bridge, channel, 110);

        if (endV < startV)
        {
            endV = startV;
        }

        if (Math.Abs(endV - startV) < 1e-6)
        {
            return [new CurvePoint(startV, startLvl)];
        }

        return
        [
            new CurvePoint(startV, startLvl),
            new CurvePoint(endV, endLvl)
        ];
    }

    private static IReadOnlyList<CurvePoint> BuildTimerCurvePoints(SosenNativeBridge bridge, int channel)
    {
        int segmentCount = Math.Clamp((int)Math.Round(ReadMilli(bridge, channel, 208)), 0, MaxTimerStages);
        if (segmentCount == 0)
        {
            return [new CurvePoint(0, 100)];
        }

        var points = new List<CurvePoint>(segmentCount);
        double cumulativeHours = 0;
        for (int i = 0; i < segmentCount; i++)
        {
            double level = ReadMilli(bridge, channel, 209 + i);
            double holdHours = Math.Max(0, ReadMilli(bridge, channel, 217 + i));
            points.Add(new CurvePoint(cumulativeHours, level));
            cumulativeHours += holdHours;
        }

        return points;
    }

    private static IReadOnlyList<CurvePoint> BuildCloCurvePoints(SosenNativeBridge bridge, int channel)
    {
        var rawPoints = new List<CurvePoint>(MaxCloPoints);
        for (int i = 0; i < MaxCloPoints; i++)
        {
            double x = ReadMilli(bridge, channel, 503 + i);
            double y = ReadMilli(bridge, channel, 519 + i);
            rawPoints.Add(new CurvePoint(x, y));
        }

        int lastNonZero = -1;
        for (int i = rawPoints.Count - 1; i >= 0; i--)
        {
            if (Math.Abs(rawPoints[i].X) > 1e-9 || Math.Abs(rawPoints[i].Y) > 1e-9)
            {
                lastNonZero = i;
                break;
            }
        }

        if (lastNonZero < 0)
        {
            return [new CurvePoint(0, 0)];
        }

        // Enforce non-decreasing X so WriteSafetyCoordinator curve validation never rejects vendor defaults.
        var result = new List<CurvePoint>(lastNonZero + 1);
        double prevX = double.NegativeInfinity;
        for (int i = 0; i <= lastNonZero; i++)
        {
            CurvePoint pt = rawPoints[i];
            double safeX = pt.X < prevX ? prevX : pt.X;
            prevX = safeX;
            result.Add(new CurvePoint(safeX, pt.Y));
        }

        return result;
    }

    private static string FormatValidNtcText(SosenNativeBridge bridge)
    {
        bool hasTemp = bridge.TryPickValidNtcTemperature(out double tempC);
        bool hasRes = bridge.TryPickValidNtcResistance(out double resKOhm);

        if (hasTemp && hasRes)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tempC:0.##} °C ({resKOhm:0.##} kΩ)");
        }

        if (hasTemp)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tempC:0.##} °C");
        }

        return hasRes
            ? string.Create(CultureInfo.InvariantCulture, $"{resKOhm:0.##} kΩ")
            : "N/A";
    }

    private static string FormatValidOtpText(SosenNativeBridge bridge, int channel)
    {
        bool hasTemp = bridge.TryPickValidOtpTemperatureByChannel(channel, out double tempC) ||
                       bridge.TryPickValidOtpTemperature(out tempC);
        bool hasRes = bridge.TryPickValidOtpResistanceByChannel(channel, out double resKOhm) ||
                      bridge.TryPickValidOtpResistance(out resKOhm);

        if (hasTemp && hasRes)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tempC:0.##} °C ({resKOhm:0.##} kΩ)");
        }

        if (hasTemp)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tempC:0.##} °C");
        }

        return hasRes
            ? string.Create(CultureInfo.InvariantCulture, $"{resKOhm:0.##} kΩ")
            : "N/A";
    }

    private static (string Slot0, string Slot2, string Slot3) ReadNickSlots(SosenNativeBridge bridge)
    {
        byte[] nickBuf = bridge.GetNickBuffer();
        if (nickBuf.Length < SosenNativeMethods.NickBufferSize || nickBuf[0] == 0)
        {
            return (string.Empty, string.Empty, string.Empty);
        }

        return (
            ReadNickSlot(nickBuf, 0),
            ReadNickSlot(nickBuf, 2),
            ReadNickSlot(nickBuf, 3));
    }

    private static string ReadNickSlot(byte[] nickBuf, int slotIndex)
    {
        const int slotStride = 130;
        int offset = 1 + slotIndex * slotStride;
        if (offset + slotStride > nickBuf.Length || nickBuf[offset] == 0)
        {
            return string.Empty;
        }

        int textStart = offset + 1;
        int maxLen = slotStride - 1;
        int nullIdx = Array.IndexOf(nickBuf, (byte)0, textStart, maxLen);
        int len = nullIdx >= 0 ? nullIdx - textStart : maxLen;
        return len <= 0 ? string.Empty : Encoding.ASCII.GetString(nickBuf, textStart, len).Trim();
    }

    private static ParameterValue ReadScalarValue(SosenNativeBridge bridge, int channel, ScalarParamBinding binding)
    {
        int raw = bridge.GetParameterInt(channel, binding.ParamId);
        return binding.Codec switch
        {
            SosenFieldCodec.Boolean => ParameterValue.FromBool(raw != 0),
            SosenFieldCodec.RawInt => ParameterValue.FromNumber(raw),
            SosenFieldCodec.MilliDouble => ParameterValue.FromNumber(raw / 1000.0),
            // 824..825 SET ORs 0x0C00 into the internal word while GET exposes the low byte (0..255).
            SosenFieldCodec.MaskedByteMilli => ParameterValue.FromNumber(((int)Math.Round(raw / 1000.0)) & 0xFF),
            _ => throw new ArgumentOutOfRangeException(nameof(binding))
        };
    }

    private static void WriteScalarValue(
        SosenNativeBridge bridge,
        int channel,
        ScalarParamBinding binding,
        ParameterValue value)
    {
        int rawValue = binding.Codec switch
        {
            SosenFieldCodec.Boolean => (value.BoolValue ?? false) ? 1000 : 0,
            SosenFieldCodec.RawInt => (int)Math.Round(RequireFiniteNumber(value, binding.Key)),
            SosenFieldCodec.MilliDouble => ToMilli(RequireFiniteNumber(value, binding.Key)),
            SosenFieldCodec.MaskedByteMilli => (((int)Math.Round(RequireFiniteNumber(value, binding.Key))) & 0xFF) * 1000,
            _ => throw new ArgumentOutOfRangeException(nameof(binding))
        };

        WriteChecked(bridge, channel, binding.ParamId, rawValue, binding.Key);
    }

    private static void WriteChecked(
        SosenNativeBridge bridge,
        int channel,
        int paramId,
        int milliValue,
        string key)
    {
        if (!bridge.SetParameterInt(channel, paramId, milliValue))
        {
            throw new InvalidOperationException(
                $"Sosen Programmer3.dll rejected write for '{key}' (paramId={paramId}, raw={milliValue}).");
        }
    }

    private static double RequireFiniteNumber(ParameterValue value, string key)
    {
        if (value.NumberValue is not double d || !double.IsFinite(d))
        {
            throw new ArgumentException($"Parameter '{key}' requires a finite numeric value.", key);
        }

        return d;
    }

    private static int ToMilli(double value) =>
        (int)Math.Round(value * 1000.0, MidpointRounding.AwayFromZero);

    private static double ReadMilli(SosenNativeBridge bridge, int channel, int paramId) =>
        bridge.GetParameterInt(channel, paramId) / 1000.0;

    private static double ReadLowByteMilli(SosenNativeBridge bridge, int channel, int paramId) =>
        ((int)Math.Round(ReadMilli(bridge, channel, paramId))) & 0xFF;

    private static double ReadNormalizedChannelCount(SosenNativeBridge bridge)
    {
        int raw = bridge.GetParameterInt(0, 3);
        return raw <= 0 ? 1 : Math.Max(1, Math.Round(raw / 1000.0));
    }

    private static bool HasNonZeroParameterRange(SosenNativeBridge bridge, int channel, int startParamId, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (bridge.GetParameterInt(channel, startParamId + i) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static double? IntegerStepIfExact(double value, double min) =>
        IsIntegral(value) && IsIntegral(min) ? 1.0 : null;

    private static bool IsIntegral(double value) =>
        double.IsFinite(value) && Math.Abs(value - Math.Round(value)) < 1e-9;

    private static (double Min, double Max) SafeBounds(
        double defaultValue,
        double min,
        double max,
        double fallbackSpan)
    {
        if (max < min)
        {
            (min, max) = (max, min);
        }

        // Only expand degenerate 0..0 limits (seen on legacy ver=10 models); preserve fixed non-zero bounds (e.g. 700..700).
        if (Math.Abs(min) < 1e-9 && Math.Abs(max) < 1e-9)
        {
            min = Math.Min(0, defaultValue);
            max = Math.Max(fallbackSpan, defaultValue);
        }

        if (defaultValue < min)
        {
            min = defaultValue;
        }

        if (defaultValue > max)
        {
            max = defaultValue;
        }

        return (min, max);
    }

    private static string FormatDaliDimCurveOption(int rawIndex, IReadOnlyList<string>? options)
    {
        if (rawIndex == 0)
        {
            return DaliDimCurveOptions[0];
        }

        if (rawIndex == 1)
        {
            return DaliDimCurveOptions[1];
        }

        string custom = $"Mode ({rawIndex})";
        if (options is not null && options.Contains(custom, StringComparer.Ordinal))
        {
            return custom;
        }

        return custom;
    }

    private static int ParseDaliDimCurveOption(string? option)
    {
        if (string.Equals(option, DaliDimCurveOptions[0], StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (string.Equals(option, DaliDimCurveOptions[1], StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(option))
        {
            int openParen = option.LastIndexOf('(');
            int closeParen = option.LastIndexOf(')');
            if (openParen >= 0 && closeParen > openParen + 1)
            {
                string inner = option.Substring(openParen + 1, closeParen - openParen - 1);
                if (int.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                {
                    return parsed;
                }
            }

            if (int.TryParse(option.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int direct))
            {
                return direct;
            }
        }

        throw new ArgumentException($"Invalid DALI dimming curve option '{option}'.", nameof(option));
    }

    private static string NormalizeModelBaseName(SosenModelEntry entry)
    {
        string trimmed = entry.ModelName.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? $"SOSEN-{entry.Index}" : trimmed;
    }

    private static string ExtractSeriesName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "Sosen";
        }

        string stem = Path.GetFileNameWithoutExtension(fileName.Trim());
        if (stem.StartsWith("DBase_", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem["DBase_".Length..];
        }

        return string.IsNullOrWhiteSpace(stem) ? "Sosen" : stem;
    }

    private static void ValidateChannel(int channel)
    {
        if (channel < 0 || channel >= 4)
        {
            throw new ArgumentOutOfRangeException(
                nameof(channel),
                channel,
                "Sosen channel index must be between 0 and 3.");
        }
    }

    private static ParameterDescriptor NumericParam(
        string key,
        string label,
        string group,
        string? unit,
        double? min,
        double? max,
        double? step,
        bool readOnly,
        double defaultValue) =>
        new(
            Key: key,
            Label: label,
            Group: group,
            Kind: ParameterKind.Numeric,
            Unit: unit,
            Min: min,
            Max: max,
            Step: step,
            EnumOptions: null,
            ReadOnly: readOnly,
            DefaultValue: ParameterValue.FromNumber(defaultValue));

    private static ParameterDescriptor BoolParam(
        string key,
        string label,
        string group,
        bool defaultValue) =>
        new(
            Key: key,
            Label: label,
            Group: group,
            Kind: ParameterKind.Boolean,
            Unit: null,
            Min: null,
            Max: null,
            Step: null,
            EnumOptions: null,
            ReadOnly: false,
            DefaultValue: ParameterValue.FromBool(defaultValue));

    private static ParameterDescriptor ReadOnlyParam(
        string key,
        string label,
        string group,
        string defaultValue) =>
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
            DefaultValue: ParameterValue.FromReadOnly(defaultValue));

    private static IReadOnlyList<ScalarParamBinding> CreateStandardBindings()
    {
        var bindings = new List<ScalarParamBinding>
        {
            new("output_current_ma", 16, SosenFieldCodec.RawInt),
            new("output_voltage_v", 12, SosenFieldCodec.MilliDouble),
            new("output_voltage_editable", 11, SosenFieldCodec.Boolean),

            new("dimming_enable", 101, SosenFieldCodec.Boolean),
            new("digital_dimming_enable", 102, SosenFieldCodec.Boolean),
            new("const_current_output", 107, SosenFieldCodec.Boolean),
            new("voltage_resistance_mode", 108, SosenFieldCodec.MilliDouble),
            new("dimming_start_level_pct", 109, SosenFieldCodec.MilliDouble),
            new("dimming_end_level_pct", 110, SosenFieldCodec.MilliDouble),
            new("dimming_start_voltage_v", 111, SosenFieldCodec.MilliDouble),
            new("dimming_end_voltage_v", 112, SosenFieldCodec.MilliDouble),
            new("dimming_vol_coef_k", 113, SosenFieldCodec.MilliDouble),

            new("timer_enable", 201, SosenFieldCodec.Boolean),
            new("timer_mode", 202, SosenFieldCodec.MilliDouble),
            new("timer_exmode", 203, SosenFieldCodec.MilliDouble),
            new("timer_midnight_offset_min", 204, SosenFieldCodec.MilliDouble),
            new("timer_segment_count", 208, SosenFieldCodec.MilliDouble),

            new("thermal_enable", 701, SosenFieldCodec.Boolean),
            new("thermal_mode", 702, SosenFieldCodec.MilliDouble),
            new("thermal_logic", 703, SosenFieldCodec.MilliDouble),
            new("thermal_restore", 704, SosenFieldCodec.MilliDouble),
            new("thermal_sensor", 705, SosenFieldCodec.MilliDouble),
            new("thermal_fade_start_c", 707, SosenFieldCodec.MilliDouble),
            new("thermal_fade_mid_c", 708, SosenFieldCodec.MilliDouble),
            new("thermal_fade_end_c", 709, SosenFieldCodec.MilliDouble),
            new("thermal_shutdown_c", 710, SosenFieldCodec.MilliDouble),
            new("thermal_fade_mid_level_pct", 712, SosenFieldCodec.MilliDouble),
            new("thermal_fade_end_level_pct", 713, SosenFieldCodec.MilliDouble),

            new("ssa_enable", 301, SosenFieldCodec.Boolean),
            new("ssa_fade_time_s", 303, SosenFieldCodec.MilliDouble),
            new("ssa_reenter_dimoff", 304, SosenFieldCodec.Boolean),
            new("ela_enable", 401, SosenFieldCodec.Boolean),
            new("ela_life_max_kh", 403, SosenFieldCodec.MilliDouble),
            new("ela_blink_times", 404, SosenFieldCodec.MilliDouble),
            new("ela_blink_low_level_pct", 405, SosenFieldCodec.MilliDouble),
            new("ela_blink_high_increment_pct", 406, SosenFieldCodec.MilliDouble),
            new("ela_shutdown_after_alarm", 407, SosenFieldCodec.Boolean),

            new("clo_enable", 501, SosenFieldCodec.Boolean),
            new("clo_mileage_scale", 535, SosenFieldCodec.MilliDouble)
        };

        for (int i = 0; i < MaxTimerStages; i++)
        {
            int stageNum = i + 1;
            bindings.Add(new($"timer_stage_{stageNum}_level_pct", 209 + i, SosenFieldCodec.MilliDouble));
            bindings.Add(new($"timer_stage_{stageNum}_hours", 217 + i, SosenFieldCodec.MilliDouble));
            bindings.Add(new($"timer_stage_{stageNum}_cct_k", 233 + i, SosenFieldCodec.MilliDouble));
        }

        return bindings;
    }

    private static IReadOnlyList<ScalarParamBinding> CreateDaliBindings() =>
    [
        new("dali_startup_level", 1001, SosenFieldCodec.MilliDouble),
        new("dali_failure_level", 1002, SosenFieldCodec.MilliDouble),
        new("dali_max_level", 1003, SosenFieldCodec.MilliDouble),
        new("dali_min_level", 1004, SosenFieldCodec.MilliDouble),
        new("dali_min_level_increasing", 1005, SosenFieldCodec.MilliDouble),
        new("dali_min_level_decreasing", 1006, SosenFieldCodec.MilliDouble),
        new("dali_output_response_time_level", 1007, SosenFieldCodec.MilliDouble),
        new("dali_address_mode", 1008, SosenFieldCodec.MilliDouble),
        new("dali_short_address", 1009, SosenFieldCodec.MilliDouble),
        new("dali_extended_flag_824", 824, SosenFieldCodec.MaskedByteMilli),
        new("dali_extended_flag_825", 825, SosenFieldCodec.MaskedByteMilli),
        new("dali_extended_flag_826", 826, SosenFieldCodec.Boolean)
    ];
}
