using System.Globalization;

namespace BlackLightProgrammer.Core.Models;

public enum ParameterKind
{
    Numeric,
    Enum,
    Boolean,
    Curve,
    Text,
    ReadOnly
}

public sealed record CurvePoint(double X, double Y);

public sealed record ParameterValue(
    ParameterKind Kind,
    double? NumberValue = null,
    string? StringValue = null,
    bool? BoolValue = null,
    IReadOnlyList<CurvePoint>? CurvePoints = null)
{
    public static ParameterValue FromNumber(double value) =>
        new(ParameterKind.Numeric, NumberValue: value);

    public static ParameterValue FromString(string value) =>
        new(ParameterKind.Text, StringValue: value);

    public static ParameterValue FromEnum(string value) =>
        new(ParameterKind.Enum, StringValue: value);

    public static ParameterValue FromBool(bool value) =>
        new(ParameterKind.Boolean, BoolValue: value);

    public static ParameterValue FromCurve(IReadOnlyList<CurvePoint> points) =>
        new(ParameterKind.Curve, CurvePoints: points.ToArray());

    public static ParameterValue FromReadOnly(string value) =>
        new(ParameterKind.ReadOnly, StringValue: value);

    public bool ValueEquals(ParameterValue? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (Kind != other.Kind ||
            !EqualityComparer<double?>.Default.Equals(NumberValue, other.NumberValue) ||
            !string.Equals(StringValue, other.StringValue, StringComparison.Ordinal) ||
            BoolValue != other.BoolValue)
        {
            return false;
        }

        if (CurvePoints is null && other.CurvePoints is null)
        {
            return true;
        }

        if (CurvePoints is null || other.CurvePoints is null)
        {
            return false;
        }

        return CurvePoints.SequenceEqual(other.CurvePoints);
    }

    public bool Equals(ParameterValue? other) => ValueEquals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        hash.Add(NumberValue);
        hash.Add(StringValue, StringComparer.Ordinal);
        hash.Add(BoolValue);
        if (CurvePoints is not null)
        {
            foreach (var point in CurvePoints)
            {
                hash.Add(point);
            }
        }

        return hash.ToHashCode();
    }

    public string ToDisplayString() => Kind switch
    {
        ParameterKind.Numeric => NumberValue?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty,
        ParameterKind.Boolean => BoolValue?.ToString() ?? string.Empty,
        ParameterKind.Curve => CurvePoints is null
            ? "[]"
            : string.Join(", ", CurvePoints.Select(p =>
                $"({p.X.ToString("G", CultureInfo.InvariantCulture)}, {p.Y.ToString("G", CultureInfo.InvariantCulture)})")),
        _ => StringValue ?? string.Empty
    };
}

public sealed record ParameterDescriptor(
    string Key,
    string Label,
    string Group,
    ParameterKind Kind,
    string? Unit,
    double? Min,
    double? Max,
    double? Step,
    IReadOnlyList<string>? EnumOptions,
    bool ReadOnly,
    ParameterValue DefaultValue);

public sealed record ParameterGroupMetadata(
    string GroupName,
    string? FeatureCode = null,
    bool IsModeDependent = false,
    IReadOnlyList<string>? VisibleForControllerValues = null,
    bool SupportsPartialProgramming = false,
    bool DefaultProgrammed = true,
    bool LockProgramming = false,
    IReadOnlyList<string>? DependentFeatureCodes = null);

public sealed record DriverSchema(
    string BrandId,
    string ModelId,
    string ModelName,
    IReadOnlyList<TransportKind> SupportedTransports,
    IReadOnlyList<ParameterDescriptor> Parameters)
{
    public string? ModeControllerParameterKey { get; init; }

    public string? ModeControllerFeatureCode { get; init; }

    public bool ModeControllerSupportsPartialProgramming { get; init; }

    public bool ModeControllerDefaultProgrammed { get; init; } = true;

    public bool ModeControllerLockProgramming { get; init; }

    public IReadOnlyList<string>? ModeControllerDependentFeatureCodes { get; init; }

    public IReadOnlyList<ParameterGroupMetadata>? GroupMetadata { get; init; }

    public bool HasPinnedModeController =>
        !string.IsNullOrWhiteSpace(ModeControllerParameterKey) &&
        Parameters.Any(p => string.Equals(p.Key, ModeControllerParameterKey, StringComparison.OrdinalIgnoreCase));

    public bool SupportsPartialProgramming =>
        ModeControllerSupportsPartialProgramming ||
        (GroupMetadata?.Any(g => g.SupportsPartialProgramming && !string.IsNullOrWhiteSpace(g.FeatureCode)) ?? false);

    public string? ResolveControllerValue(IReadOnlyDictionary<string, ParameterValue>? values)
    {
        if (string.IsNullOrWhiteSpace(ModeControllerParameterKey))
        {
            return null;
        }

        if (values is not null &&
            values.TryGetValue(ModeControllerParameterKey, out var value) &&
            !string.IsNullOrWhiteSpace(value.StringValue))
        {
            return value.StringValue.Trim();
        }

        var descriptor = Parameters.FirstOrDefault(p =>
            string.Equals(p.Key, ModeControllerParameterKey, StringComparison.OrdinalIgnoreCase));
        var fallback = descriptor?.DefaultValue.StringValue?.Trim();
        return string.IsNullOrWhiteSpace(fallback) ? null : fallback;
    }

    public ParameterGroupMetadata? FindGroupMetadata(string? groupName)
    {
        if (GroupMetadata is null || string.IsNullOrWhiteSpace(groupName))
        {
            return null;
        }

        var normalized = groupName.Trim();
        return GroupMetadata.FirstOrDefault(g =>
            string.Equals(g.GroupName, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsGroupVisible(string? groupName, string? controllerValue)
    {
        var meta = FindGroupMetadata(groupName);
        if (meta?.VisibleForControllerValues is null || meta.VisibleForControllerValues.Count == 0)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(controllerValue))
        {
            return true;
        }

        return meta.VisibleForControllerValues.Any(v =>
            string.Equals(v.Trim(), controllerValue.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public bool IsParameterActive(
        ParameterDescriptor descriptor,
        IReadOnlyDictionary<string, ParameterValue>? values,
        IReadOnlyList<string>? selectedProgrammingFeatures = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (!string.IsNullOrWhiteSpace(ModeControllerParameterKey) &&
            string.Equals(descriptor.Key, ModeControllerParameterKey, StringComparison.OrdinalIgnoreCase))
        {
            if (selectedProgrammingFeatures is null ||
                !ModeControllerSupportsPartialProgramming ||
                string.IsNullOrWhiteSpace(ModeControllerFeatureCode))
            {
                return true;
            }

            return selectedProgrammingFeatures.Any(f =>
                string.Equals(f.Trim(), ModeControllerFeatureCode.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        var controllerValue = ResolveControllerValue(values);
        if (!IsGroupVisible(descriptor.Group, controllerValue))
        {
            return false;
        }

        if (selectedProgrammingFeatures is null)
        {
            return true;
        }

        var meta = FindGroupMetadata(descriptor.Group);
        if (meta is null || !meta.SupportsPartialProgramming || string.IsNullOrWhiteSpace(meta.FeatureCode))
        {
            return true;
        }

        return selectedProgrammingFeatures.Any(f =>
            string.Equals(f.Trim(), meta.FeatureCode.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
