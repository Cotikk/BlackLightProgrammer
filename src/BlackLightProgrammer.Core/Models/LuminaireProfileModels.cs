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
