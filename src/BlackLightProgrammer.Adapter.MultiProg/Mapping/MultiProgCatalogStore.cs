using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.MultiProg.Mapping;

public sealed record MultiProgCatalogModel(
    string ModelId,
    string Family,
    string SeriesName,
    string ModelName,
    int PowerW,
    double MaxCurrentA,
    double DefaultCurrentA,
    double MaxVoltageV,
    double SmallPer,
    double LargePer,
    double DropPer,
    double OffsetPer,
    string LedModeFlag,
    string LedSeriesFlag,
    int LedModeValue,
    string IdentityHex,
    string CpuChip,
    bool IsDimEnabled,
    bool PrgInterfaceEnabled,
    bool NfcInterfaceEnabled,
    bool OfflineEnabled,
    IReadOnlyList<string> SupportFeatures,
    IReadOnlyList<string> NoSupportFeatures,
    bool PrgDaliInterfaceEnabled = false,
    int NfcChipSpace = 2048,
    int StartNfcAdr = 1024)
{
    public bool SupportsFeature(string featureName)
    {
        if (string.IsNullOrWhiteSpace(featureName))
        {
            return false;
        }

        if (NoSupportFeatures.Any(f => string.Equals(f, featureName, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return SupportFeatures.Any(f => string.Equals(f, featureName, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed record MultiProgTempEntry(
    int TemValue,
    int AdValue);

public sealed class MultiProgCatalogStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private MultiProgCatalogStore(
        IReadOnlyList<MultiProgCatalogModel> models,
        IReadOnlyList<MultiProgTempEntry> intTempTable)
    {
        Models = models;
        IntTempTable = intTempTable;

        var byModelId = new Dictionary<string, MultiProgCatalogModel>(StringComparer.OrdinalIgnoreCase);
        var byIdentityHex = new Dictionary<string, List<MultiProgCatalogModel>>(StringComparer.OrdinalIgnoreCase);
        var visibleModels = new List<MultiProgCatalogModel>(models.Count);
        var summaries = new List<DriverModelSummary>(models.Count);

        const string DaliSuffix = " [DALI]";
        var baseByModelId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var aliasTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var model in models)
        {
            if (model.ModelId.EndsWith(DaliSuffix, StringComparison.OrdinalIgnoreCase))
            {
                var baseId = model.ModelId[..^DaliSuffix.Length].TrimEnd();
                if (baseByModelId.TryGetValue(baseId, out var existingIdx))
                {
                    var existing = visibleModels[existingIdx];
                    if (IsExactDuplicateVariant(existing, model))
                    {
                        var mergedSupport = existing.SupportFeatures
                            .Concat(model.SupportFeatures)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                        visibleModels[existingIdx] = existing with { SupportFeatures = mergedSupport };
                        aliasTargets[model.ModelId] = existing.ModelId;
                        continue;
                    }
                }
            }

            baseByModelId.TryAdd(model.ModelId, visibleModels.Count);
            visibleModels.Add(model);
        }

        foreach (var model in visibleModels)
        {
            byModelId.TryAdd(model.ModelId, model);

            if (!string.IsNullOrWhiteSpace(model.IdentityHex))
            {
                var key = model.IdentityHex.Trim().ToUpperInvariant();
                if (!byIdentityHex.TryGetValue(key, out var list))
                {
                    list = new List<MultiProgCatalogModel>(2);
                    byIdentityHex[key] = list;
                }

                list.Add(model);
            }

            summaries.Add(ToModelSummary(model));
        }

        foreach (var alias in aliasTargets)
        {
            if (byModelId.TryGetValue(alias.Value, out var targetModel))
            {
                byModelId.TryAdd(alias.Key, targetModel);
            }
        }

        Models = visibleModels;
        ByModelId = byModelId;
        ByIdentityHex = byIdentityHex
            .ToDictionary(
                kvp => kvp.Key,
                kvp => (IReadOnlyList<MultiProgCatalogModel>)kvp.Value
                    .OrderByDescending(m => string.Equals(m.Family, "ConstantPower", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(m => m.PrgInterfaceEnabled)
                    .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                StringComparer.OrdinalIgnoreCase);
        Summaries = summaries;
    }

    private static bool IsExactDuplicateVariant(MultiProgCatalogModel first, MultiProgCatalogModel second) =>
        string.Equals(first.ModelName, second.ModelName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(first.IdentityHex, second.IdentityHex, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(first.Family, second.Family, StringComparison.OrdinalIgnoreCase) &&
        first.PowerW == second.PowerW &&
        Math.Abs(first.MaxCurrentA - second.MaxCurrentA) < 0.0001 &&
        Math.Abs(first.MaxVoltageV - second.MaxVoltageV) < 0.001;

    public IReadOnlyList<MultiProgCatalogModel> Models { get; }

    public IReadOnlyList<MultiProgTempEntry> IntTempTable { get; }

    public IReadOnlyList<DriverModelSummary> Summaries { get; }

    public IReadOnlyDictionary<string, MultiProgCatalogModel> ByModelId { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<MultiProgCatalogModel>> ByIdentityHex { get; }

    public static MultiProgCatalogStore LoadFromFile(string catalogJsonPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogJsonPath);
        if (!File.Exists(catalogJsonPath))
        {
            throw new FileNotFoundException($"MultiProg catalog file not found: '{catalogJsonPath}'.", catalogJsonPath);
        }

        var json = File.ReadAllText(catalogJsonPath);
        var raw = JsonSerializer.Deserialize<RawCatalogFile>(json, JsonOptions)
            ?? throw new InvalidDataException($"Failed to parse MultiProg catalog JSON '{catalogJsonPath}'.");

        var models = new List<MultiProgCatalogModel>(raw.Models?.Count ?? 0);
        if (raw.Models is not null)
        {
            foreach (var r in raw.Models)
            {
                if (string.IsNullOrWhiteSpace(r.ModelId) || string.IsNullOrWhiteSpace(r.ModelName))
                {
                    continue;
                }

                models.Add(new MultiProgCatalogModel(
                    ModelId: r.ModelId.Trim(),
                    Family: r.Family?.Trim() ?? "ConstantPower",
                    SeriesName: r.SeriesName?.Trim() ?? string.Empty,
                    ModelName: r.ModelName.Trim(),
                    PowerW: r.PowerW,
                    MaxCurrentA: r.MaxCurrentA > 0 ? r.MaxCurrentA : 0.7,
                    DefaultCurrentA: r.DefaultCurrentA > 0 ? r.DefaultCurrentA : (r.MaxCurrentA > 0 ? r.MaxCurrentA : 0.7),
                    MaxVoltageV: r.MaxVoltageV > 0 ? r.MaxVoltageV : 100.0,
                    SmallPer: r.SmallPer > 0 && r.SmallPer <= 100 ? r.SmallPer : 10.0,
                    LargePer: r.LargePer > 0 ? r.LargePer : 70.0,
                    DropPer: r.DropPer >= 0 ? r.DropPer : 30.0,
                    OffsetPer: r.OffsetPer >= 0 ? r.OffsetPer : 10.0,
                    LedModeFlag: r.LedModeFlag?.Trim() ?? string.Empty,
                    LedSeriesFlag: r.LedSeriesFlag?.Trim() ?? string.Empty,
                    LedModeValue: r.LedModeValue,
                    IdentityHex: r.IdentityHex?.Trim().ToUpperInvariant() ?? string.Empty,
                    CpuChip: r.CpuChip?.Trim() ?? string.Empty,
                    IsDimEnabled: r.IsDimEnabled,
                    PrgInterfaceEnabled: r.PrgInterfaceEnabled,
                    NfcInterfaceEnabled: r.NfcInterfaceEnabled,
                    OfflineEnabled: r.OfflineEnabled,
                    SupportFeatures: r.SupportFeatures?.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray() ?? Array.Empty<string>(),
                    NoSupportFeatures: r.NoSupportFeatures?.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray() ?? Array.Empty<string>(),
                    PrgDaliInterfaceEnabled: r.PrgDaliInterfaceEnabled,
                    NfcChipSpace: r.NfcChipSpace > 0 ? r.NfcChipSpace : 2048,
                    StartNfcAdr: r.StartNfcAdr > 0 ? r.StartNfcAdr : 1024));
            }
        }

        var temps = new List<MultiProgTempEntry>(raw.IntTempTable?.Count ?? 0);
        if (raw.IntTempTable is not null)
        {
            foreach (var t in raw.IntTempTable)
            {
                temps.Add(new MultiProgTempEntry(t.TemValue, t.AdValue));
            }
        }

        return new MultiProgCatalogStore(models, temps);
    }

    public MultiProgCatalogModel? ResolveByIdentityHex(string identityHex, string? hintModelId = null)
    {
        if (string.IsNullOrWhiteSpace(identityHex))
        {
            return !string.IsNullOrWhiteSpace(hintModelId) && ByModelId.TryGetValue(hintModelId.Trim(), out var hintedOnly)
                ? hintedOnly
                : null;
        }

        try
        {
            var bytes = Convert.FromHexString(identityHex.Trim());
            return ResolveByIdentityBytes(bytes, hintModelId, preferDali: false);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public MultiProgCatalogModel? ResolveByIdentityBytes(
        ReadOnlySpan<byte> identityBytes,
        string? hintModelId = null,
        bool preferDali = false)
    {
        if (!string.IsNullOrWhiteSpace(hintModelId) && ByModelId.TryGetValue(hintModelId.Trim(), out var hinted))
        {
            if (identityBytes.IsEmpty || MatchesHardwareIdentity(hinted, identityBytes))
            {
                return hinted;
            }
        }

        var hex = identityBytes.IsEmpty ? string.Empty : Convert.ToHexString(identityBytes).ToUpperInvariant();
        if (!string.IsNullOrEmpty(hex) &&
            ByIdentityHex.TryGetValue(hex, out var exactCandidates) &&
            exactCandidates.Count > 0)
        {
            return OrderCandidates(exactCandidates, preferDali, identityBytes.Length >= 6).First();
        }

        if (identityBytes.Length < 5)
        {
            return null;
        }

        var decoded = DecodeHardwareIdentity(identityBytes);
        var hasExtendedFlag = (identityBytes[1] & 0xF0) == 0xF0;
        var hasSixByteSeries = identityBytes.Length >= 6;
        var fuzzyMatches = Models
            .Where(m => MatchesDecodedIdentity(m, decoded, hasExtendedFlag, hasSixByteSeries))
            .ToArray();

        return fuzzyMatches.Length > 0
            ? OrderCandidates(fuzzyMatches, preferDali, hasSixByteSeries).First()
            : null;
    }

    public static bool MatchesHardwareIdentity(MultiProgCatalogModel model, ReadOnlySpan<byte> identityBytes)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (identityBytes.IsEmpty)
        {
            return false;
        }

        var hex = Convert.ToHexString(identityBytes).ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(model.IdentityHex) &&
            string.Equals(model.IdentityHex, hex, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (identityBytes.Length < 5)
        {
            return false;
        }

        var decoded = DecodeHardwareIdentity(identityBytes);
        var hasExtendedFlag = (identityBytes[1] & 0xF0) == 0xF0;
        return MatchesDecodedIdentity(model, decoded, hasExtendedFlag, hasSixByteSeries: identityBytes.Length >= 6);
    }

    public static (byte ModeFlag, byte SeriesFlag, int PowerW, int ModeValue) DecodeHardwareIdentity(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 5)
        {
            throw new ArgumentException("Hardware identity must contain at least 5 bytes.", nameof(bytes));
        }

        var modeFlag = bytes[0];
        byte seriesFlag;
        int powerW;

        if ((bytes[1] & 0xF0) == 0xF0)
        {
            seriesFlag = bytes.Length > 5 ? bytes[5] : (byte)(bytes[1] & 0xF8);
            var mantissa = ((bytes[1] & 0x01) * 256) + bytes[2];
            var exponent = (bytes[1] & 0x06) >> 1;
            powerW = (int)Math.Round(mantissa * Math.Pow(10, exponent));
        }
        else
        {
            seriesFlag = (byte)(bytes[1] & 0xF8);
            powerW = ((bytes[1] & 0x07) * 256) + bytes[2];
        }

        if (modeFlag == 0xFF && seriesFlag == 0 && powerW == 60)
        {
            seriesFlag = 0x60;
            modeFlag = 0x04;
        }
        else if (modeFlag == 0xFF)
        {
            modeFlag = 0x00;
        }

        var modeValue = (bytes[3] * 256) + bytes[4];
        return (modeFlag, seriesFlag, powerW, modeValue);
    }

    private static bool MatchesDecodedIdentity(
        MultiProgCatalogModel model,
        (byte ModeFlag, byte SeriesFlag, int PowerW, int ModeValue) decoded,
        bool hasExtendedFlag,
        bool hasSixByteSeries)
    {
        if (model.PowerW != decoded.PowerW || model.LedModeValue != decoded.ModeValue)
        {
            return false;
        }

        if (!TryParseHexByte(model.LedModeFlag, out var expectedModeFlag) || expectedModeFlag != decoded.ModeFlag)
        {
            return false;
        }

        if (hasExtendedFlag && !hasSixByteSeries)
        {
            return true;
        }

        return TryParseHexByte(model.LedSeriesFlag, out var expectedSeriesFlag) &&
               expectedSeriesFlag == decoded.SeriesFlag;
    }

    private static IEnumerable<MultiProgCatalogModel> OrderCandidates(
        IEnumerable<MultiProgCatalogModel> candidates,
        bool preferDali,
        bool preferIntelligent)
    {
        return candidates
            .OrderByDescending(m => preferDali ? m.PrgDaliInterfaceEnabled : m.PrgInterfaceEnabled)
            .ThenByDescending(m => preferIntelligent
                ? string.Equals(m.Family, "IntelligentDriver", StringComparison.OrdinalIgnoreCase)
                : string.Equals(m.Family, "ConstantPower", StringComparison.OrdinalIgnoreCase))
            .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase);
    }

    private static bool TryParseHexByte(string? hex, out byte value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        return byte.TryParse(hex.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    public static DriverModelSummary ToModelSummary(MultiProgCatalogModel model)
    {
        var transports = new List<TransportKind>(2) { TransportKind.SerialCom };
        if (model.NfcInterfaceEnabled)
        {
            transports.Add(TransportKind.FeigNfc);
        }

        var maxMa = Math.Round(model.MaxCurrentA * 1000.0);
        var minMa = Math.Max(10.0, Math.Round(maxMa * model.SmallPer / 100.0));
        var desc = string.Create(
            CultureInfo.InvariantCulture,
            $"{model.Family} | {model.PowerW} W | {minMa:0}-{maxMa:0} mA | <= {model.MaxVoltageV:0.#} V | ID {model.IdentityHex}");

        return new DriverModelSummary(
            ModelId: model.ModelId,
            ModelName: model.ModelName,
            Series: model.SeriesName,
            SupportedTransports: transports,
            Description: desc);
    }

    private sealed class RawCatalogFile
    {
        public int SchemaVersion { get; set; }
        public List<RawCatalogModel>? Models { get; set; }
        public List<RawTempEntry>? IntTempTable { get; set; }
    }

    private sealed class RawCatalogModel
    {
        public string? ModelId { get; set; }
        public string? Family { get; set; }
        public string? SeriesName { get; set; }
        public string? ModelName { get; set; }
        public int PowerW { get; set; }
        public double MaxCurrentA { get; set; }
        public double DefaultCurrentA { get; set; }
        public double MaxVoltageV { get; set; }
        public double SmallPer { get; set; }
        public double LargePer { get; set; }
        public double DropPer { get; set; }
        public double OffsetPer { get; set; }
        public string? LedModeFlag { get; set; }
        public string? LedSeriesFlag { get; set; }
        public int LedModeValue { get; set; }
        public string? IdentityHex { get; set; }
        public string? CpuChip { get; set; }
        public bool IsDimEnabled { get; set; }
        public bool PrgInterfaceEnabled { get; set; }
        public bool PrgDaliInterfaceEnabled { get; set; }
        public int NfcChipSpace { get; set; } = 2048;
        public int StartNfcAdr { get; set; } = 1024;
        public bool NfcInterfaceEnabled { get; set; }
        public bool OfflineEnabled { get; set; }
        [JsonPropertyName("SupportFeatures")]
        public List<string>? SupportFeatures { get; set; }
        [JsonPropertyName("NoSupportFeatures")]
        public List<string>? NoSupportFeatures { get; set; }
    }

    private sealed class RawTempEntry
    {
        public int TemValue { get; set; }
        public int AdValue { get; set; }
    }
}
