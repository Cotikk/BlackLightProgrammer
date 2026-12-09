namespace BlackLightProgrammer.Core.Models;

public enum CaptureDirection
{
    Tx,
    Rx,
    Info,
    Error
}

public sealed record CaptureFrameEntry(
    DateTimeOffset TimestampUtc,
    string BrandId,
    CaptureDirection Direction,
    string Transport,
    string Summary,
    string? HexPayload);
