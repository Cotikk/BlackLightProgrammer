using System.Globalization;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Services;

public static class ParameterDefaultDiffBuilder
{
    private static readonly HashSet<string> ExcludedTelemetryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ops.ti"
    };

    public static bool IsExcludedTelemetryKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && ExcludedTelemetryKeys.Contains(key.Trim());

    public static IReadOnlyList<LuminaireProfileChangeSummary> BuildDefaultChanges(
        DriverSchema schema,
        DriverSnapshot snapshot,
        Func<string, string, string>? labelSelector = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(snapshot);

        var changes = new List<LuminaireProfileChangeSummary>();
        foreach (var descriptor in schema.Parameters)
        {
            if (descriptor.ReadOnly || descriptor.Kind == ParameterKind.ReadOnly || IsExcludedTelemetryKey(descriptor.Key))
            {
                continue;
            }

            if (!schema.IsParameterActive(descriptor, snapshot.Values, snapshot.SelectedProgrammingFeatures))
            {
                continue;
            }

            if (!snapshot.Values.TryGetValue(descriptor.Key, out var profileValue))
            {
                continue;
            }

            if (descriptor.DefaultValue.ValueEquals(profileValue))
            {
                continue;
            }

            var label = labelSelector is not null
                ? labelSelector(descriptor.Key, descriptor.Label)
                : descriptor.Label;

            changes.Add(new LuminaireProfileChangeSummary(
                Key: descriptor.Key,
                Label: label,
                DefaultValue: FormatValueWithUnit(descriptor.DefaultValue, descriptor.Unit),
                ProfileValue: FormatValueWithUnit(profileValue, descriptor.Unit),
                Unit: descriptor.Unit));
        }

        return changes;
    }

    private static readonly string[] PreferredOutputCurrentKeys =
    [
        "output_current_ma",
        "cur.0",
        "cur.i0",
        "output_current",
        "operating_current"
    ];

    public static ParameterDescriptor? FindOutputCurrentDescriptor(DriverSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        foreach (var key in PreferredOutputCurrentKeys)
        {
            var descriptor = schema.Parameters.FirstOrDefault(p =>
                p.Kind == ParameterKind.Numeric &&
                !p.ReadOnly &&
                string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (descriptor is not null)
            {
                return descriptor;
            }
        }

        foreach (var descriptor in schema.Parameters)
        {
            if (descriptor.Kind == ParameterKind.Numeric &&
                !descriptor.ReadOnly &&
                string.Equals(descriptor.Unit?.Trim(), "mA", StringComparison.OrdinalIgnoreCase) &&
                !descriptor.Key.Contains("min", StringComparison.OrdinalIgnoreCase) &&
                !descriptor.Key.Contains("max", StringComparison.OrdinalIgnoreCase))
            {
                return descriptor;
            }
        }

        return null;
    }

    public static string? ExtractOutputCurrentDisplay(
        DriverSchema schema,
        IReadOnlyDictionary<string, ParameterValue> values)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(values);

        var editableMatch = FindOutputCurrentDescriptor(schema);
        if (editableMatch is not null &&
            values.TryGetValue(editableMatch.Key, out var editableVal) &&
            editableVal.Kind == ParameterKind.Numeric &&
            editableVal.NumberValue is double editableNum &&
            double.IsFinite(editableNum))
        {
            var unit = string.IsNullOrWhiteSpace(editableMatch.Unit) ? "mA" : editableMatch.Unit.Trim();
            return $"{editableNum.ToString("G", CultureInfo.InvariantCulture)} {unit}";
        }

        foreach (var key in PreferredOutputCurrentKeys)
        {
            var descriptor = schema.Parameters.FirstOrDefault(p =>
                string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (descriptor is not null &&
                values.TryGetValue(descriptor.Key, out var val) &&
                val.Kind == ParameterKind.Numeric &&
                val.NumberValue is double num &&
                double.IsFinite(num))
            {
                var unit = string.IsNullOrWhiteSpace(descriptor.Unit) ? "mA" : descriptor.Unit.Trim();
                return $"{num.ToString("G", CultureInfo.InvariantCulture)} {unit}";
            }
        }

        return null;
    }

    public static bool MatchesLiveSnapshot(
        DriverSchema schema,
        DriverSnapshot liveSnapshot,
        LuminaireProfile profile)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(liveSnapshot);
        ArgumentNullException.ThrowIfNull(profile);

        if (!string.Equals(schema.BrandId, profile.DriverBinding.BrandId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(schema.ModelId, profile.DriverBinding.ModelId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (schema.SupportsPartialProgramming &&
            !AreProgrammingFeaturesEquivalent(liveSnapshot.SelectedProgrammingFeatures, profile.SelectedProgrammingFeatures))
        {
            return false;
        }

        foreach (var descriptor in schema.Parameters)
        {
            if (descriptor.ReadOnly || descriptor.Kind == ParameterKind.ReadOnly || IsExcludedTelemetryKey(descriptor.Key))
            {
                continue;
            }

            if (!schema.IsParameterActive(descriptor, profile.Parameters, profile.SelectedProgrammingFeatures))
            {
                continue;
            }

            var profileVal = profile.Parameters.TryGetValue(descriptor.Key, out var pv)
                ? pv
                : descriptor.DefaultValue;
            var liveVal = liveSnapshot.Values.TryGetValue(descriptor.Key, out var lv)
                ? lv
                : descriptor.DefaultValue;

            if (!profileVal.ValueEquals(liveVal))
            {
                return false;
            }
        }

        return true;
    }

    public static string FormatValueWithUnit(ParameterValue value, string? unit)
    {
        ArgumentNullException.ThrowIfNull(value);

        switch (value.Kind)
        {
            case ParameterKind.Numeric:
            {
                var numText = value.NumberValue?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty;
                return FormatWithUnit(numText, unit);
            }

            case ParameterKind.Boolean:
                return value.BoolValue == true ? "On" : "Off";

            case ParameterKind.Curve:
            {
                if (value.CurvePoints is null || value.CurvePoints.Count == 0)
                {
                    return "—";
                }

                if (value.CurvePoints.Count <= 2)
                {
                    return string.Join(" → ", value.CurvePoints.Select(p =>
                        $"({p.X.ToString("G", CultureInfo.InvariantCulture)}, {p.Y.ToString("G", CultureInfo.InvariantCulture)})"));
                }

                var first = value.CurvePoints[0];
                var last = value.CurvePoints[^1];
                return $"{value.CurvePoints.Count} pts ({first.X.ToString("G", CultureInfo.InvariantCulture)}..{last.X.ToString("G", CultureInfo.InvariantCulture)})";
            }

            default:
                return FormatWithUnit(value.StringValue ?? string.Empty, unit);
        }
    }

    private static string FormatWithUnit(string text, string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit) || string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var trimmedUnit = unit.Trim();
        return trimmedUnit == "%" ? $"{text}%" : $"{text} {trimmedUnit}";
    }

    private static bool AreProgrammingFeaturesEquivalent(
        IReadOnlyList<string>? left,
        IReadOnlyList<string>? right)
    {
        if (left is null && right is null)
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        var leftSet = new HashSet<string>(left.Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
        var rightSet = new HashSet<string>(right.Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
        return leftSet.SetEquals(rightSet);
    }
}
