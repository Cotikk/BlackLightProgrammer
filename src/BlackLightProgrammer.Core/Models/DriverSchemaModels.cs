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

public sealed record DriverSchema(
    string BrandId,
    string ModelId,
    string ModelName,
    IReadOnlyList<TransportKind> SupportedTransports,
    IReadOnlyList<ParameterDescriptor> Parameters);
