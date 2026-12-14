using System.Globalization;
using System.IO;
using System.Text;
using BlackLightProgrammer.Adapter.MultiProg.Protocol;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.MultiProg.Mapping;

public sealed record MultiProgIniDocument(
    string ModelInfo,
    IReadOnlyDictionary<string, string> BasSetting);

public static class MultiProgIniCodec
{
    private const string SectionBasSetting = "BasSetting";
    private const string SectionOtpSetting = "OTPSetting";
    private const string SectionDimSetting = "DimSetting";

    public static MultiProgIniDocument ParseFile(string iniPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(iniPath);
        if (!File.Exists(iniPath))
        {
            throw new FileNotFoundException($"Inventronics INI file not found: '{iniPath}'.", iniPath);
        }

        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var currentSection = string.Empty;

        foreach (var rawLine in File.ReadAllLines(iniPath))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']') && line.Length > 2)
            {
                currentSection = line[1..^1].Trim();
                if (!sections.ContainsKey(currentSection))
                {
                    sections[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (!sections.TryGetValue(currentSection, out var dict))
            {
                dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                sections[currentSection] = dict;
            }

            dict[key] = value;
        }

        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sec in sections.Values)
        {
            foreach (var (k, v) in sec)
            {
                merged[k] = v;
            }
        }

        merged.TryGetValue("ModelInfo", out var modelInfo);
        if (string.IsNullOrWhiteSpace(modelInfo))
        {
            throw new InvalidDataException($"INI file '{iniPath}' does not declare [BasSetting] ModelInfo.");
        }

        return new MultiProgIniDocument(modelInfo.Trim(), merged);
    }

    public static DriverSnapshot ToSnapshot(MultiProgCatalogModel model, DriverSchema schema, MultiProgIniDocument doc)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(doc);

        var values = schema.Parameters.ToDictionary(
            p => p.Key,
            p => p.DefaultValue,
            StringComparer.OrdinalIgnoreCase);

        if (doc.BasSetting.TryGetValue("MaxCurMa", out var curMaText) &&
            double.TryParse(curMaText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedMa) &&
            double.IsFinite(parsedMa))
        {
            values[MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(parsedMa);
        }
        else if (doc.BasSetting.TryGetValue("MaxCur", out var curPctOrAText) &&
                 double.TryParse(curPctOrAText, NumberStyles.Float, CultureInfo.InvariantCulture, out var pctOrA) &&
                 double.IsFinite(pctOrA))
        {
            var resolvedMa = pctOrA <= model.MaxCurrentA + 0.001
                ? Math.Round(pctOrA * 1000.0)
                : Math.Round(pctOrA / 100.0 * model.MaxCurrentA * 1000.0);
            values[MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(resolvedMa);
        }

        if (values.ContainsKey(MultiProgSchemaBuilder.KeyMinDimLevelPct) &&
            doc.BasSetting.TryGetValue("MinDim", out var minDimText) &&
            double.TryParse(minDimText, NumberStyles.Float, CultureInfo.InvariantCulture, out var minDim))
        {
            values[MultiProgSchemaBuilder.KeyMinDimLevelPct] = ParameterValue.FromNumber(Math.Clamp(minDim, 1.0, 100.0));
        }

        if (values.ContainsKey(MultiProgSchemaBuilder.KeyDimmingMode) &&
            doc.BasSetting.TryGetValue("DimMode", out var dimModeText) &&
            !string.IsNullOrWhiteSpace(dimModeText))
        {
            if (byte.TryParse(dimModeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var modeCode))
            {
                values[MultiProgSchemaBuilder.KeyDimmingMode] = ParameterValue.FromEnum(MultiProgRegisterCodec.DecodeDimmingMode(modeCode));
            }
            else if (MultiProgSchemaBuilder.DimmingModeOptions.Contains(dimModeText, StringComparer.OrdinalIgnoreCase))
            {
                var opt = MultiProgSchemaBuilder.DimmingModeOptions.First(o => string.Equals(o, dimModeText, StringComparison.OrdinalIgnoreCase));
                values[MultiProgSchemaBuilder.KeyDimmingMode] = ParameterValue.FromEnum(opt);
            }
        }

        if (values.ContainsKey(MultiProgSchemaBuilder.KeyDimmingLogic) &&
            doc.BasSetting.TryGetValue("DimLogic", out var dimLogicText) &&
            !string.IsNullOrWhiteSpace(dimLogicText))
        {
            if (byte.TryParse(dimLogicText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var logicCode))
            {
                values[MultiProgSchemaBuilder.KeyDimmingLogic] = ParameterValue.FromEnum(MultiProgRegisterCodec.DecodeDimmingLogic(logicCode));
            }
            else if (MultiProgSchemaBuilder.DimmingLogicOptions.Contains(dimLogicText, StringComparer.OrdinalIgnoreCase))
            {
                var opt = MultiProgSchemaBuilder.DimmingLogicOptions.First(o => string.Equals(o, dimLogicText, StringComparison.OrdinalIgnoreCase));
                values[MultiProgSchemaBuilder.KeyDimmingLogic] = ParameterValue.FromEnum(opt);
            }
        }

        if (values.ContainsKey(MultiProgSchemaBuilder.KeyFadeTimeS) &&
            doc.BasSetting.TryGetValue("FadeTime", out var fadeText) &&
            double.TryParse(fadeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var fadeVal))
        {
            values[MultiProgSchemaBuilder.KeyFadeTimeS] = ParameterValue.FromNumber(Math.Clamp(fadeVal, 0.0, 255.0));
        }

        if (values.ContainsKey(MultiProgSchemaBuilder.KeyEolEnabled) &&
            doc.BasSetting.TryGetValue("EOL", out var eolText))
        {
            var eolOn = string.Equals(eolText, "1", StringComparison.Ordinal) ||
                        string.Equals(eolText, "true", StringComparison.OrdinalIgnoreCase);
            values[MultiProgSchemaBuilder.KeyEolEnabled] = ParameterValue.FromBool(eolOn);
        }

        TryReadDoubleInto(doc.BasSetting, "IntTrigger", MultiProgSchemaBuilder.KeyOtpIntTriggerC, 60.0, 120.0, values);
        TryReadDoubleInto(doc.BasSetting, "IntRecovery", MultiProgSchemaBuilder.KeyOtpIntRecoveryC, 40.0, 110.0, values);
        TryReadDoubleInto(doc.BasSetting, "IntDerated", MultiProgSchemaBuilder.KeyOtpIntDeratedPct, 10.0, 100.0, values);

        return new DriverSnapshot(
            BrandId: "multiprog",
            ModelId: model.ModelId,
            ReportedHardwareModelId: model.ModelId,
            Values: values,
            IsFromLiveRead: false);
    }

    public static string SerializeToIni(MultiProgCatalogModel model, DriverSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(snapshot);

        var sb = new StringBuilder();
        sb.AppendLine($"[{SectionBasSetting}]");
        sb.AppendLine("SoftwareVer=1.2.20.41");
        sb.AppendLine("ProductMode=03");
        sb.AppendLine($"SeriesInfo={model.SeriesName}");
        sb.AppendLine($"ModelInfo={model.ModelId}");
        sb.AppendLine($"IdentityHex={model.IdentityHex}");

        var currentMa = snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOutputCurrentMa, out var curVal) && curVal.NumberValue is double ma
            ? ma
            : Math.Round(model.DefaultCurrentA * 1000.0);
        var pctByte = MultiProgRegisterCodec.EncodeCurrentPercent(model, currentMa);
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"MaxCur={pctByte}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"MaxCurMa={Math.Round(currentMa)}"));

        if (snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyEolEnabled, out var eolVal) && eolVal.BoolValue is bool eol)
        {
            sb.AppendLine($"EOL={(eol ? 1 : 0)}");
        }

        sb.AppendLine();
        sb.AppendLine($"[{SectionDimSetting}]");
        if (snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyMinDimLevelPct, out var minDimVal) && minDimVal.NumberValue is double minDim)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"MinDim={Math.Round(minDim)}"));
        }

        if (snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyDimmingMode, out var dimModeVal) && !string.IsNullOrWhiteSpace(dimModeVal.StringValue))
        {
            sb.AppendLine($"DimMode={dimModeVal.StringValue}");
        }

        if (snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyDimmingLogic, out var dimLogicVal) && !string.IsNullOrWhiteSpace(dimLogicVal.StringValue))
        {
            sb.AppendLine($"DimLogic={dimLogicVal.StringValue}");
        }

        if (snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyFadeTimeS, out var fadeVal) && fadeVal.NumberValue is double fade)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"FadeTime={Math.Round(fade)}"));
        }

        sb.AppendLine();
        sb.AppendLine($"[{SectionOtpSetting}]");
        if (snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOtpIntTriggerC, out var trigVal) && trigVal.NumberValue is double trig)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"IntTrigger={Math.Round(trig)}"));
        }

        if (snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOtpIntRecoveryC, out var recVal) && recVal.NumberValue is double rec)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"IntRecovery={Math.Round(rec)}"));
        }

        if (snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOtpIntDeratedPct, out var derVal) && derVal.NumberValue is double der)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"IntDerated={Math.Round(der)}"));
        }

        return sb.ToString();
    }

    private static void TryReadDoubleInto(
        IReadOnlyDictionary<string, string> dict,
        string iniKey,
        string paramKey,
        double min,
        double max,
        Dictionary<string, ParameterValue> values)
    {
        if (values.ContainsKey(paramKey) &&
            dict.TryGetValue(iniKey, out var raw) &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
            double.IsFinite(parsed))
        {
            values[paramKey] = ParameterValue.FromNumber(Math.Clamp(parsed, min, max));
        }
    }
}
