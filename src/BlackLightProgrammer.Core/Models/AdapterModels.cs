namespace BlackLightProgrammer.Core.Models;

public sealed record DriverModelSummary(
    string ModelId,
    string ModelName,
    string Series,
    IReadOnlyList<TransportKind> SupportedTransports,
    string? Description);

public sealed record AdapterCapabilities(
    string BrandId,
    string DisplayName,
    IReadOnlyList<TransportKind> Transports,
    bool SupportsDriverReadWrite,
    bool SupportsProgrammerMemory,
    bool SupportsReadbackVerify,
    bool SupportsVendorFileImport,
    bool SupportsVendorFileExport,
    bool SupportsRawCapture,
    IReadOnlyList<string> VendorFileExtensions)
{
    public bool VerifiesDuringWrite { get; init; }
}

public sealed record DriverSnapshot(
    string BrandId,
    string ModelId,
    string? ReportedHardwareModelId,
    IReadOnlyDictionary<string, ParameterValue> Values,
    bool IsFromLiveRead)
{
    public IReadOnlyList<string>? SelectedProgrammingFeatures { get; init; }
}

public sealed record VendorFileData(
    string BrandId,
    string ModelId,
    string FilePath,
    DriverSnapshot Snapshot);
