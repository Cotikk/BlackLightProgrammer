using System.Globalization;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;

namespace BlackLightProgrammer.Core.Services;

public sealed record ParameterDiffEntry(
    string Key,
    string Label,
    string? Unit,
    ParameterValue Baseline,
    ParameterValue Proposed);

public sealed record ValidationIssue(
    string Key,
    string Message);

public sealed record WritePreflightReport(
    bool IsValid,
    bool HasModelMismatch,
    string SelectedModelId,
    string? ReportedModelId,
    IReadOnlyList<ValidationIssue> ValidationIssues,
    IReadOnlyList<ParameterDiffEntry> Diffs,
    bool DiffBaselineIsLiveRead);

public sealed record ReadbackComparisonResult(
    IReadOnlyList<ParameterDiffEntry> Mismatches,
    IReadOnlyList<ParameterDiffEntry> QuantizedAdjustments);

public sealed record WriteExecutionResult(
    bool Succeeded,
    bool VerifiedByReadback,
    IReadOnlyList<ParameterDiffEntry> ReadbackMismatches,
    string? ErrorMessage,
    DriverSnapshot? ReadbackSnapshot = null,
    IReadOnlyList<ParameterDiffEntry>? QuantizedAdjustments = null);

public sealed class WriteSafetyCoordinator
{
    private const double NumericTolerance = 1e-9;
    private const double StepRelativeTolerance = 1e-6;

    public WritePreflightReport BuildPreflight(
        DriverSchema schema,
        DriverSnapshot proposed,
        DriverSnapshot? liveReadBaseline)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(proposed);

        var validationIssues = new List<ValidationIssue>();
        var diffs = new List<ParameterDiffEntry>();

        var reportedModelId = liveReadBaseline?.ReportedHardwareModelId;
        var hasModelMismatch = !string.IsNullOrWhiteSpace(reportedModelId) &&
            !string.Equals(reportedModelId.Trim(), schema.ModelId.Trim(), StringComparison.OrdinalIgnoreCase);

        if (schema.SupportsPartialProgramming &&
            proposed.SelectedProgrammingFeatures is { Count: 0 })
        {
            validationIssues.Add(new ValidationIssue(
                "programming_selection",
                "Select at least one feature category to program."));
        }

        foreach (var descriptor in schema.Parameters)
        {
            if (!schema.IsParameterActive(descriptor, proposed.Values, proposed.SelectedProgrammingFeatures))
            {
                continue;
            }

            if (!proposed.Values.TryGetValue(descriptor.Key, out var proposedValue))
            {
                continue;
            }

            ValidateParameter(descriptor, proposedValue, validationIssues);

            var baselineValue = liveReadBaseline is not null &&
                liveReadBaseline.Values.TryGetValue(descriptor.Key, out var liveValue)
                ? liveValue
                : descriptor.DefaultValue;

            if (!baselineValue.ValueEquals(proposedValue))
            {
                diffs.Add(new ParameterDiffEntry(
                    descriptor.Key,
                    descriptor.Label,
                    descriptor.Unit,
                    baselineValue,
                    proposedValue));
            }
        }

        return new WritePreflightReport(
            IsValid: validationIssues.Count == 0,
            HasModelMismatch: hasModelMismatch,
            SelectedModelId: schema.ModelId,
            ReportedModelId: reportedModelId,
            ValidationIssues: validationIssues,
            Diffs: diffs,
            DiffBaselineIsLiveRead: liveReadBaseline is not null);
    }

    public async Task<WriteExecutionResult> ExecuteWriteAsync(
        IAdapterClient client,
        DriverSchema schema,
        DriverSnapshot proposed,
        DriverSnapshot? liveReadBaseline,
        bool forceModelMismatchOverride,
        TargetAddress? target = null,
        CancellationToken ct = default,
        bool verifyIdentityWhenBaselineMissing = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(proposed);

        var preflight = BuildPreflight(schema, proposed, liveReadBaseline);
        if (!preflight.IsValid)
        {
            var details = string.Join("; ", preflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}"));
            return new WriteExecutionResult(
                Succeeded: false,
                VerifiedByReadback: false,
                ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                ErrorMessage: $"Validation failed: {details}");
        }

        if (preflight.HasModelMismatch && !forceModelMismatchOverride)
        {
            return new WriteExecutionResult(
                Succeeded: false,
                VerifiedByReadback: false,
                ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                ErrorMessage: $"Hardware model mismatch: connected '{preflight.ReportedModelId}' does not match selected '{preflight.SelectedModelId}'. Enable Force Override to proceed.");
        }

        // Option A pre-write identity shield: when writing from a saved profile or catalog model
        // without a fresh live read baseline, verify connected driver identity before writing.
        if (liveReadBaseline is null &&
            !forceModelMismatchOverride &&
            verifyIdentityWhenBaselineMissing)
        {
            var probe = await client.ProbeDriverPresenceAsync(schema.ModelId, target, ct).ConfigureAwait(false);
            if (!probe.IsPresent)
            {
                var detail = string.IsNullOrWhiteSpace(probe.DiagnosticDetail)
                    ? "driver did not respond or belongs to a different brand"
                    : probe.DiagnosticDetail.Trim();
                return new WriteExecutionResult(
                    Succeeded: false,
                    VerifiedByReadback: false,
                    ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                    ErrorMessage: $"Pre-write identity check failed for '{schema.ModelId}' ({schema.BrandId}): {detail}.");
            }

            if (!string.IsNullOrWhiteSpace(probe.BrandId) &&
                !string.Equals(probe.BrandId.Trim(), schema.BrandId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new WriteExecutionResult(
                    Succeeded: false,
                    VerifiedByReadback: false,
                    ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                    ErrorMessage: $"Hardware brand mismatch: connected '{probe.BrandId}' ({probe.ModelId ?? "unknown"}) does not match selected '{schema.BrandId}' ({schema.ModelId}). Enable Force Override to proceed.");
            }

            if (!string.IsNullOrWhiteSpace(probe.ModelId) &&
                !string.Equals(probe.ModelId.Trim(), schema.ModelId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new WriteExecutionResult(
                    Succeeded: false,
                    VerifiedByReadback: false,
                    ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                    ErrorMessage: $"Hardware model mismatch: connected '{probe.ModelId}' does not match selected '{schema.ModelId}'. Enable Force Override to proceed.");
            }
        }

        await client.WriteDriverAsync(proposed, target, ct).ConfigureAwait(false);

        var capabilities = await client.GetCapabilitiesAsync(ct).ConfigureAwait(false);
        if (capabilities.VerifiesDuringWrite)
        {
            return new WriteExecutionResult(
                Succeeded: true,
                VerifiedByReadback: true,
                ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                ErrorMessage: null,
                ReadbackSnapshot: proposed);
        }

        if (!capabilities.SupportsReadbackVerify)
        {
            return new WriteExecutionResult(
                Succeeded: true,
                VerifiedByReadback: false,
                ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                ErrorMessage: null);
        }

        var readback = await client.ReadDriverAsync(schema.ModelId, target, ct).ConfigureAwait(false);
        var comparison = CompareReadback(schema, proposed, readback);
        if (comparison.Mismatches.Count > 0)
        {
            return new WriteExecutionResult(
                Succeeded: false,
                VerifiedByReadback: false,
                ReadbackMismatches: comparison.Mismatches,
                ErrorMessage: $"Readback verification detected {comparison.Mismatches.Count} mismatched parameter(s).",
                ReadbackSnapshot: readback,
                QuantizedAdjustments: comparison.QuantizedAdjustments);
        }

        return new WriteExecutionResult(
            Succeeded: true,
            VerifiedByReadback: true,
            ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
            ErrorMessage: null,
            ReadbackSnapshot: readback,
            QuantizedAdjustments: comparison.QuantizedAdjustments);
    }

    private static void ValidateParameter(
        ParameterDescriptor descriptor,
        ParameterValue value,
        List<ValidationIssue> issues)
    {
        if (value.Kind != descriptor.Kind)
        {
            issues.Add(new ValidationIssue(
                descriptor.Key,
                $"Parameter '{descriptor.Key}' expected kind {descriptor.Kind}, but received {value.Kind}."));
            return;
        }

        switch (descriptor.Kind)
        {
            case ParameterKind.Numeric:
                ValidateNumeric(descriptor, value, issues);
                break;
            case ParameterKind.Enum:
                ValidateEnum(descriptor, value, issues);
                break;
            case ParameterKind.Boolean:
                if (!value.BoolValue.HasValue)
                {
                    issues.Add(new ValidationIssue(
                        descriptor.Key,
                        $"Parameter '{descriptor.Key}' ({descriptor.Label}) requires a boolean value."));
                }

                break;
            case ParameterKind.Curve:
                ValidateCurve(descriptor, value, issues);
                break;
            case ParameterKind.Text:
                if (value.StringValue is null)
                {
                    issues.Add(new ValidationIssue(
                        descriptor.Key,
                        $"Parameter '{descriptor.Key}' ({descriptor.Label}) requires a text value."));
                }

                break;
            case ParameterKind.ReadOnly:
                break;
        }
    }

    private static void ValidateNumeric(
        ParameterDescriptor descriptor,
        ParameterValue value,
        List<ValidationIssue> issues)
    {
        if (value.NumberValue is not double num || !double.IsFinite(num))
        {
            issues.Add(new ValidationIssue(
                descriptor.Key,
                $"Parameter '{descriptor.Key}' ({descriptor.Label}) must be a finite number."));
            return;
        }

        if (descriptor.Min.HasValue && num < descriptor.Min.Value - NumericTolerance)
        {
            issues.Add(new ValidationIssue(
                descriptor.Key,
                $"Parameter '{descriptor.Key}' ({descriptor.Label}) value {num.ToString("G", CultureInfo.InvariantCulture)} is below minimum {descriptor.Min.Value.ToString("G", CultureInfo.InvariantCulture)}."));
        }

        if (descriptor.Max.HasValue && num > descriptor.Max.Value + NumericTolerance)
        {
            issues.Add(new ValidationIssue(
                descriptor.Key,
                $"Parameter '{descriptor.Key}' ({descriptor.Label}) value {num.ToString("G", CultureInfo.InvariantCulture)} exceeds maximum {descriptor.Max.Value.ToString("G", CultureInfo.InvariantCulture)}."));
        }

        if (descriptor.Step is double step && step > 0)
        {
            var origin = descriptor.Min ?? 0.0;
            var stepCount = (num - origin) / step;
            if (Math.Abs(stepCount - Math.Round(stepCount)) > StepRelativeTolerance)
            {
                issues.Add(new ValidationIssue(
                    descriptor.Key,
                    $"Parameter '{descriptor.Key}' ({descriptor.Label}) value {num.ToString("G", CultureInfo.InvariantCulture)} does not align with step {step.ToString("G", CultureInfo.InvariantCulture)} from {origin.ToString("G", CultureInfo.InvariantCulture)}."));
            }
        }
    }

    private static void ValidateEnum(
        ParameterDescriptor descriptor,
        ParameterValue value,
        List<ValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(value.StringValue))
        {
            issues.Add(new ValidationIssue(
                descriptor.Key,
                $"Parameter '{descriptor.Key}' ({descriptor.Label}) requires a non-empty option."));
            return;
        }

        if (descriptor.EnumOptions is { Count: > 0 } options &&
            !options.Contains(value.StringValue, StringComparer.Ordinal))
        {
            issues.Add(new ValidationIssue(
                descriptor.Key,
                $"Parameter '{descriptor.Key}' ({descriptor.Label}) value '{value.StringValue}' is not in allowed options [{string.Join(", ", options)}]."));
        }
    }

    private static void ValidateCurve(
        ParameterDescriptor descriptor,
        ParameterValue value,
        List<ValidationIssue> issues)
    {
        if (value.CurvePoints is null || value.CurvePoints.Count == 0)
        {
            issues.Add(new ValidationIssue(
                descriptor.Key,
                $"Curve parameter '{descriptor.Key}' ({descriptor.Label}) must contain at least one point."));
            return;
        }

        var reportedBoundsIssue = false;
        var reportedMonotonicityIssue = false;

        for (var i = 0; i < value.CurvePoints.Count; i++)
        {
            var point = value.CurvePoints[i];
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            {
                issues.Add(new ValidationIssue(
                    descriptor.Key,
                    $"Curve parameter '{descriptor.Key}' ({descriptor.Label}) contains non-finite coordinates at point index {i}."));
                return;
            }

            if (!reportedBoundsIssue)
            {
                if (descriptor.Min.HasValue && point.Y < descriptor.Min.Value - NumericTolerance)
                {
                    issues.Add(new ValidationIssue(
                        descriptor.Key,
                        $"Curve parameter '{descriptor.Key}' ({descriptor.Label}) point {i} Y={point.Y.ToString("G", CultureInfo.InvariantCulture)} is below minimum {descriptor.Min.Value.ToString("G", CultureInfo.InvariantCulture)}."));
                    reportedBoundsIssue = true;
                }
                else if (descriptor.Max.HasValue && point.Y > descriptor.Max.Value + NumericTolerance)
                {
                    issues.Add(new ValidationIssue(
                        descriptor.Key,
                        $"Curve parameter '{descriptor.Key}' ({descriptor.Label}) point {i} Y={point.Y.ToString("G", CultureInfo.InvariantCulture)} exceeds maximum {descriptor.Max.Value.ToString("G", CultureInfo.InvariantCulture)}."));
                    reportedBoundsIssue = true;
                }
            }

            if (!reportedMonotonicityIssue && i > 0 && point.X < value.CurvePoints[i - 1].X - NumericTolerance)
            {
                issues.Add(new ValidationIssue(
                    descriptor.Key,
                    $"Curve parameter '{descriptor.Key}' ({descriptor.Label}) X coordinates must be monotonically non-decreasing (point {i}: {point.X.ToString("G", CultureInfo.InvariantCulture)} < {value.CurvePoints[i - 1].X.ToString("G", CultureInfo.InvariantCulture)})."));
                reportedMonotonicityIssue = true;
            }
        }
    }

    public ReadbackComparisonResult CompareReadback(
        DriverSchema schema,
        DriverSnapshot proposed,
        DriverSnapshot readback)
    {
        var mismatches = new List<ParameterDiffEntry>();
        var quantizedAdjustments = new List<ParameterDiffEntry>();

        var isVoltageEditable = true;
        if (proposed.Values.TryGetValue("output_voltage_editable", out var editableValue) && editableValue.BoolValue.HasValue)
        {
            isVoltageEditable = editableValue.BoolValue.Value;
        }
        else if (readback.Values.TryGetValue("output_voltage_editable", out editableValue) && editableValue.BoolValue.HasValue)
        {
            isVoltageEditable = editableValue.BoolValue.Value;
        }

        foreach (var descriptor in schema.Parameters)
        {
            if (descriptor.ReadOnly || descriptor.Kind == ParameterKind.ReadOnly)
            {
                continue;
            }

            if (!schema.IsParameterActive(descriptor, proposed.Values, proposed.SelectedProgrammingFeatures))
            {
                continue;
            }

            if (!isVoltageEditable && string.Equals(descriptor.Key, "output_voltage_v", StringComparison.Ordinal))
            {
                continue;
            }

            if (!proposed.Values.TryGetValue(descriptor.Key, out var expectedValue))
            {
                continue;
            }

            if (!readback.Values.TryGetValue(descriptor.Key, out var actualValue))
            {
                mismatches.Add(new ParameterDiffEntry(
                    descriptor.Key,
                    descriptor.Label,
                    descriptor.Unit,
                    ParameterValue.FromReadOnly("<missing>"),
                    expectedValue));
                continue;
            }

            if (!expectedValue.ValueEquals(actualValue))
            {
                if (string.Equals(descriptor.Key, "output_current_ma", StringComparison.Ordinal) &&
                    expectedValue.NumberValue is double expectedMa &&
                    actualValue.NumberValue is double actualMa &&
                    double.IsFinite(expectedMa) &&
                    double.IsFinite(actualMa))
                {
                    var span = descriptor.Min.HasValue && descriptor.Max.HasValue && descriptor.Max.Value > descriptor.Min.Value
                        ? descriptor.Max.Value - descriptor.Min.Value
                        : 0.0;
                    var ceiling = descriptor.Max.HasValue && descriptor.Max.Value > 0.0
                        ? descriptor.Max.Value
                        : span;
                    var tolerance = Math.Max(4.0, Math.Max(span * 0.006, ceiling * 0.006));
                    if (Math.Abs(actualMa - expectedMa) <= tolerance)
                    {
                        quantizedAdjustments.Add(new ParameterDiffEntry(
                            descriptor.Key,
                            descriptor.Label,
                            descriptor.Unit,
                            actualValue,
                            expectedValue));
                        continue;
                    }
                }

                mismatches.Add(new ParameterDiffEntry(
                    descriptor.Key,
                    descriptor.Label,
                    descriptor.Unit,
                    actualValue,
                    expectedValue));
            }
        }

        return new ReadbackComparisonResult(mismatches, quantizedAdjustments);
    }
}
