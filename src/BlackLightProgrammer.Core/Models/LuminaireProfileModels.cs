using System.Globalization;

namespace BlackLightProgrammer.Core.Models;

public sealed record LuminaireDriverBinding(
    string BrandId,
    string ModelId,
    string ModelName);

public sealed record LuminaireProfileChangeSummary(
    string Key,
    string Label,
    string DefaultValue,
    string ProfileValue,
    string? Unit = null);

public sealed record LuminaireProfile(
    int SchemaVersion,
    string ProfileId,
    string ProfileName,
    string LuminaireFamily,
    double? TargetPowerW,
    double? MeasuredPowerW,
    string? LedBoardSpec,
    string? Notes,
    LuminaireDriverBinding DriverBinding,
    IReadOnlyDictionary<string, ParameterValue> Parameters,
    IReadOnlyList<string>? SelectedProgrammingFeatures,
    IReadOnlyList<LuminaireProfileChangeSummary> DefaultChangesSummary,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// Cached display string for the configured output current (e.g. "720 mA")
    /// so profile cards can render immediately without spawning any brand adapter.
    /// </summary>
    public string? OutputCurrentDisplay { get; init; }

    /// <summary>
    /// Optional LED color temperature in Kelvin (e.g. 3000, 4000, 6500) to distinguish
    /// calibrations whose wattmeter output differs across CCT variants.
    /// </summary>
    public int? ColorTemperatureK { get; init; }

    /// <summary>
    /// Optional luminaire size/body variant within LuminaireFamily (e.g. "S", "M", "L", "XL").
    /// Empty/null represents the base/standard variant of the family.
    /// </summary>
    public string? LuminaireVariant { get; init; }

    private static readonly HashSet<string> KnownVariantSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "XS", "S", "M", "L", "XL", "XXL", "XXXL",
        "MINI", "MICRO", "MIDI", "MAX", "PRO", "SLIM", "COMPACT", "STD"
    };

    public (string Family, string? Variant) ResolveFamilyAndVariant() =>
        SplitFamilyAndVariant(LuminaireFamily, LuminaireVariant);

    public static (string Family, string? Variant) SplitFamilyAndVariant(string? rawFamily, string? rawVariant)
    {
        var family = (rawFamily ?? string.Empty).Trim();
        var variant = string.IsNullOrWhiteSpace(rawVariant) ? null : rawVariant.Trim();

        if (!string.IsNullOrWhiteSpace(variant))
        {
            return (family, variant);
        }

        var dashIndex = family.LastIndexOf('-');
        if (dashIndex > 0 && dashIndex < family.Length - 1)
        {
            var prefix = family[..dashIndex].Trim();
            var suffix = family[(dashIndex + 1)..].Trim();
            if (!string.IsNullOrWhiteSpace(prefix) && KnownVariantSuffixes.Contains(suffix))
            {
                return (prefix, suffix.ToUpperInvariant());
            }
        }

        return (family, null);
    }

    public static string FormatFamilyVariantDisplay(string? family, string? variant)
    {
        var f = (family ?? string.Empty).Trim();
        var v = (variant ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(f))
        {
            return string.Empty;
        }

        return string.IsNullOrEmpty(v) ? f : $"{f}-{v}";
    }

    public static int GetVariantSortOrder(string? variant)
    {
        var v = (variant ?? string.Empty).Trim().ToUpperInvariant();
        return v switch
        {
            "XS" => 10,
            "S" => 20,
            "M" => 30,
            "" or "STD" or "STANDART" or "STANDARD" => 40,
            "L" => 50,
            "XL" => 60,
            "XXL" => 70,
            "XXXL" => 80,
            _ => 100
        };
    }

    public string ResolveOutputCurrentDisplay()
    {
        if (!string.IsNullOrWhiteSpace(OutputCurrentDisplay))
        {
            return OutputCurrentDisplay.Trim();
        }

        if (Parameters is null || Parameters.Count == 0)
        {
            return "—";
        }

        string[] preferredKeys = ["output_current_ma", "cur.0", "cur.i0", "output_current", "operating_current"];
        foreach (var key in preferredKeys)
        {
            if (Parameters.TryGetValue(key, out var value) &&
                value.Kind == ParameterKind.Numeric &&
                value.NumberValue is double num &&
                double.IsFinite(num))
            {
                return $"{num.ToString("G", CultureInfo.InvariantCulture)} mA";
            }
        }

        foreach (var kv in Parameters)
        {
            if (kv.Key.Contains("current", StringComparison.OrdinalIgnoreCase) &&
                !kv.Key.Contains("min", StringComparison.OrdinalIgnoreCase) &&
                !kv.Key.Contains("max", StringComparison.OrdinalIgnoreCase) &&
                kv.Value.Kind == ParameterKind.Numeric &&
                kv.Value.NumberValue is double num &&
                double.IsFinite(num))
            {
                return $"{num.ToString("G", CultureInfo.InvariantCulture)} mA";
            }
        }

        return "—";
    }
}

public sealed record ParameterTransferSkippedEntry(
    string Key,
    string Label,
    string Reason);

public sealed record ParameterTransferResult(
    DriverSnapshot TransferredSnapshot,
    int AppliedCount,
    int AppliedChangedCount,
    IReadOnlyList<ParameterTransferSkippedEntry> SkippedEntries,
    bool ProgrammingFeaturesTransferred);
