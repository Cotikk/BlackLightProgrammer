using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Rpc;

public interface IAdapterClient
{
    string BrandId { get; }

    Task<AdapterCapabilities> GetCapabilitiesAsync(CancellationToken ct = default);

    Task<IReadOnlyList<DevicePortInfo>> ListPortsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<DriverModelSummary>> ListModelsAsync(CancellationToken ct = default);

    Task<DriverSchema> GetModelSchemaAsync(string modelId, CancellationToken ct = default);

    Task ConnectAsync(string portId, TransportKind transportKind, bool dryRun, CancellationToken ct = default);

    Task DisconnectAsync(CancellationToken ct = default);

    Task<DriverSnapshot> ReadDriverAsync(string? modelId = null, TargetAddress? target = null, CancellationToken ct = default);

    Task WriteDriverAsync(DriverSnapshot snapshot, TargetAddress? target = null, bool dryRun = false, CancellationToken ct = default);

    Task<DriverSnapshot> ReadProgrammerAsync(string? modelId = null, CancellationToken ct = default);

    Task WriteProgrammerAsync(DriverSnapshot snapshot, bool dryRun = false, CancellationToken ct = default);

    Task<VendorFileData> ImportVendorFileAsync(string path, CancellationToken ct = default);

    Task ExportVendorFileAsync(string path, DriverSnapshot snapshot, CancellationToken ct = default);

    event EventHandler<CaptureFrameEntry>? CaptureFrameReceived;
}
