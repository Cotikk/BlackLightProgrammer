using System.Globalization;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Services;

public static class ParameterTransferHelper
{
    private const double NumericTolerance = 1e-9;
    private const double StepRelativeTolerance = 1e-6;

    /// <summary>
    /// Safely transfers common editable parameters (and partial programming feature selections)
    /// from a saved profile to another driver model within the SAME brand, validating against
    /// target schema bounds/options and reporting any skipped entries.
    /// Cross-brand transfers are explicitly rejected.
    /// </summary>
    public static ParameterTransferResult TransferWithinBrand(
        LuminaireProfile sourceProfile,
        DriverSchema targetSchema,
        DriverSnapshot? targetBaseline = null)
    {
        ArgumentNullException.ThrowIfNull(sourceProfile);
        ArgumentNullException.ThrowIfNull(targetSchema);

        if (!string.Equals(sourceProfile.DriverBinding.BrandId, targetSchema.BrandId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Cross-brand parameter transfer is not allowed ('{sourceProfile.DriverBinding.BrandId}' -> '{targetSchema.BrandId}').");
        }

        var resultValues = new Dictionary<string, ParameterValue>(StringComparer.Ordinal);
        foreach (var descriptor in targetSchema.Parameters)
        {
            resultValues[descriptor.Key] = targetBaseline is not null &&
                                           targetBaseline.Values.TryGetValue(descriptor.Key, out var baseVal)
                ? baseVal
                : descriptor.DefaultValue;
        }

        var targetByKey = targetSchema.Parameters.ToDictionary(p => p.Key, StringComparer.Ordinal);
        var changedSummaryByKey = sourceProfile.DefaultChangesSummary
            .GroupBy(c => c.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var skipped = new List<ParameterTransferSkippedEntry>();
        var appliedCount = 0;
        var appliedChangedCount = 0;

        foreach (var (key, sourceValue) in sourceProfile.Parameters)
        {
            if (!targetByKey.TryGetValue(key, out var targetDescriptor))
            {
                if (changedSummaryByKey.TryGetValue(key, out var changedSummary))
                {
                    skipped.Add(new ParameterTransferSkippedEntry(
                        Key: key,
                        Label: changedSummary.Label,
                        Reason: "Not supported on target model"));
                }

                continue;
            }

            if (targetDescriptor.ReadOnly || targetDescriptor.Kind == ParameterKind.ReadOnly)
            {
                continue;
            }

            if (!TryAdaptValueForTarget(targetDescriptor, sourceValue, out var adaptedValue, out var rejectReason))
            {
                var label = changedSummaryByKey.TryGetValue(key, out var cs) ? cs.Label : targetDescriptor.Label;
                skipped.Add(new ParameterTransferSkippedEntry(
                    Key: key,
                    Label: label,
                    Reason: rejectReason!));
                continue;
            }

            var previousValue = resultValues[key];
            resultValues[key] = adaptedValue!;
            appliedCount++;

            if (!previousValue.ValueEquals(adaptedValue))
            {
                appliedChangedCount++;
            }
        }

        IReadOnlyList<string>? transferredFeatures = null;
        var featuresTransferred = false;
        if (targetSchema.SupportsPartialProgramming && sourceProfile.SelectedProgrammingFeatures is not null)
        {
            var validTargetCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (targetSchema.ModeControllerSupportsPartialProgramming &&
                !string.IsNullOrWhiteSpace(targetSchema.ModeControllerFeatureCode))
            {
                validTargetCodes.Add(targetSchema.ModeControllerFeatureCode.Trim());
            }

            if (targetSchema.GroupMetadata is not null)
            {
                foreach (var meta in targetSchema.GroupMetadata)
                {
                    if (meta.SupportsPartialProgramming && !string.IsNullOrWhiteSpace(meta.FeatureCode))
                    {
                        validTargetCodes.Add(meta.FeatureCode.Trim());
                    }
                }
            }

            var filtered = sourceProfile.SelectedProgrammingFeatures
                .Where(code => !string.IsNullOrWhiteSpace(code) && validTargetCodes.Contains(code.Trim()))
                .Select(code => code.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (filtered.Length > 0)
            {
                transferredFeatures = filtered;
                featuresTransferred = true;
            }
        }

        var snapshot = new DriverSnapshot(
            BrandId: targetSchema.BrandId,
            ModelId: targetSchema.ModelId,
            ReportedHardwareModelId: targetBaseline?.ReportedHardwareModelId,
            Values: resultValues,
            IsFromLiveRead: false)
        {
            SelectedProgrammingFeatures = transferredFeatures
        };

        return new ParameterTransferResult(
            TransferredSnapshot: snapshot,
            AppliedCount: appliedCount,
            AppliedChangedCount: appliedChangedCount,
            SkippedEntries: skipped,
            ProgrammingFeaturesTransferred: featuresTransferred);
    }

    private static bool TryAdaptValueForTarget(
        ParameterDescriptor descriptor,
        ParameterValue sourceValue,
        out ParameterValue? adaptedValue,
        out string? rejectReason)
    {
        adaptedValue = null;
        rejectReason = null;

        if (sourceValue.Kind != descriptor.Kind)
        {
            rejectReason = $"Type mismatch ({sourceValue.Kind} != {descriptor.Kind})";
            return false;
        }

        switch (descriptor.Kind)
        {
            case ParameterKind.Numeric:
            {
                if (sourceValue.NumberValue is not double num || !double.IsFinite(num))
                {
                    rejectReason = "Non-finite numeric value";
                    return false;
                }

                if (descriptor.Min.HasValue && num < descriptor.Min.Value - NumericTolerance)
                {
                    rejectReason = $"Below min ({num.ToString("G", CultureInfo.InvariantCulture)} < {descriptor.Min.Value.ToString("G", CultureInfo.InvariantCulture)})";
                    return false;
                }

                if (descriptor.Max.HasValue && num > descriptor.Max.Value + NumericTolerance)
                {
                    rejectReason = $"Above max ({num.ToString("G", CultureInfo.InvariantCulture)} > {descriptor.Max.Value.ToString("G", CultureInfo.InvariantCulture)})";
                    return false;
                }

                if (descriptor.Step is double step && step > 0)
                {
                    var origin = descriptor.Min ?? 0.0;
                    var stepCount = (num - origin) / step;
                    if (Math.Abs(stepCount - Math.Round(stepCount)) > StepRelativeTolerance)
                    {
                        rejectReason = $"Not aligned to step {step.ToString("G", CultureInfo.InvariantCulture)}";
                        return false;
                    }
                }

                adaptedValue = ParameterValue.FromNumber(num);
                return true;
            }

            case ParameterKind.Enum:
            {
                if (string.IsNullOrWhiteSpace(sourceValue.StringValue))
                {
                    rejectReason = "Empty enum option";
                    return false;
                }

                if (descriptor.EnumOptions is { Count: > 0 } options)
                {
                    var match = options.FirstOrDefault(o =>
                        string.Equals(o, sourceValue.StringValue, StringComparison.OrdinalIgnoreCase));
                    if (match is null)
                    {
                        rejectReason = $"Option '{sourceValue.StringValue}' not available on target model";
                        return false;
                    }

                    adaptedValue = ParameterValue.FromEnum(match);
                    return true;
                }

                adaptedValue = ParameterValue.FromEnum(sourceValue.StringValue);
                return true;
            }

            case ParameterKind.Boolean:
            {
                if (!sourceValue.BoolValue.HasValue)
                {
                    rejectReason = "Missing boolean value";
                    return false;
                }

                adaptedValue = ParameterValue.FromBool(sourceValue.BoolValue.Value);
                return true;
            }

            case ParameterKind.Text:
            {
                if (sourceValue.StringValue is null)
                {
                    rejectReason = "Missing text value";
                    return false;
                }

                adaptedValue = ParameterValue.FromString(sourceValue.StringValue);
                return true;
            }

            case ParameterKind.Curve:
            {
                if (sourceValue.CurvePoints is null || sourceValue.CurvePoints.Count == 0)
                {
                    rejectReason = "Empty curve";
                    return false;
                }

                for (var i = 0; i < sourceValue.CurvePoints.Count; i++)
                {
                    var pt = sourceValue.CurvePoints[i];
                    if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
                    {
                        rejectReason = "Non-finite curve coordinate";
                        return false;
                    }

                    if (descriptor.Min.HasValue && pt.Y < descriptor.Min.Value - NumericTolerance)
                    {
                        rejectReason = "Curve point below min";
                        return false;
                    }

                    if (descriptor.Max.HasValue && pt.Y > descriptor.Max.Value + NumericTolerance)
                    {
                        rejectReason = "Curve point above max";
                        return false;
                    }

                    if (i > 0 && pt.X < sourceValue.CurvePoints[i - 1].X - NumericTolerance)
                    {
                        rejectReason = "Curve X coordinates must be non-decreasing";
                        return false;
                    }
                }

                adaptedValue = ParameterValue.FromCurve(sourceValue.CurvePoints);
                return true;
            }

            default:
                rejectReason = "Unsupported parameter kind";
                return false;
        }
    }
}
