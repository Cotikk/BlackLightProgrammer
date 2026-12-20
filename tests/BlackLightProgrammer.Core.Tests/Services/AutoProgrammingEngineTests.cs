using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Services;

public sealed class AutoProgrammingEngineTests
{
    private static DriverSchema CreateSchema(string modelId = "IT-150W") =>
        new(
            BrandId: "t4tp",
            ModelId: modelId,
            ModelName: modelId,
            SupportedTransports: [TransportKind.SerialCom],
            Parameters:
            [
                new ParameterDescriptor(
                    Key: "output_current_ma",
                    Label: "Output Current",
                    Group: "Output",
                    Kind: ParameterKind.Numeric,
                    Unit: "mA",
                    Min: 100,
                    Max: 1500,
                    Step: 10,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromNumber(700))
            ]);

    private static DriverSnapshot CreateSnapshot(string modelId = "IT-150W", double currentMa = 720) =>
        new(
            BrandId: "t4tp",
            ModelId: modelId,
            ReportedHardwareModelId: modelId,
            Values: new Dictionary<string, ParameterValue>(StringComparer.OrdinalIgnoreCase)
            {
                ["output_current_ma"] = ParameterValue.FromNumber(currentMa)
            },
            IsFromLiveRead: false);

    [Fact]
    public async Task RunAsync_TwoDriversWith3PollDebounceAndTransientGlitch_CompletesBatchCleanly()
    {
        var probes = new Queue<DriverPresenceProbeResult>(
        [
            // Driver 1 attach with transient false glitch before 3 consecutive true polls
            Absent(),
            Present("IT-150W", "SN-001"),
            Present("IT-150W", "SN-001"),
            Absent(), // glitch resets streak
            Present("IT-150W", "SN-001"),
            Present("IT-150W", "SN-001"),
            Present("IT-150W", "SN-001"), // 3rd consecutive -> triggers write #1
            // Driver 1 removal (3 consecutive absent)
            Present("IT-150W", "SN-001"),
            Absent(),
            Absent(),
            Absent(),
            // Driver 2 attach (3 consecutive true)
            Present("IT-150W", "SN-002"),
            Present("IT-150W", "SN-002"),
            Present("IT-150W", "SN-002") // 3rd consecutive -> triggers write #2 -> batch reached!
        ]);

        var client = new ScriptedAutoAdapterClient(probes);
        var store = new AutoProgrammingSessionStore();
        var engine = new AutoProgrammingEngine(new WriteSafetyCoordinator());
        var reported = new List<AutoProgrammingProgress>();

        var result = await engine.RunAsync(
            client,
            CreateSchema(),
            CreateSnapshot(),
            store,
            options: new AutoProgrammingOptions(BatchTargetCount: 2, PollIntervalMsOverride: 0),
            progress: new SynchronousProgress(reported));

        Assert.Equal(AutoProgrammingPhase.CompletedBatch, result.Phase);
        Assert.Equal(2, client.WriteCount);
        Assert.Equal(2, store.CompletedCount);
        Assert.Equal(0, store.FailedCount);
        Assert.Contains(reported, p => p.Phase == AutoProgrammingPhase.WaitingForRemoval && p.ActiveUniqueId == "SN-001");
    }

    [Fact]
    public async Task RunAsync_CableDisconnectDuringWrite_RecordsFailedCachedSerial_AndStops_ThenRetryRecovers()
    {
        var probesRun1 = new Queue<DriverPresenceProbeResult>(
        [
            Present("IT-150W", "SN-CABLE-1"),
            Present("IT-150W", "SN-CABLE-1"),
            Present("IT-150W", "SN-CABLE-1")
        ]);

        var client = new ScriptedAutoAdapterClient(probesRun1)
        {
            ThrowOnWrite = new IOException("Cable unplugged mid-write")
        };

        var store = new AutoProgrammingSessionStore();
        var engine = new AutoProgrammingEngine(new WriteSafetyCoordinator());

        var failResult = await engine.RunAsync(
            client,
            CreateSchema(),
            CreateSnapshot(),
            store,
            options: new AutoProgrammingOptions(BatchTargetCount: 1, StopOnError: true, PollIntervalMsOverride: 0));

        Assert.Equal(AutoProgrammingPhase.StoppedOnError, failResult.Phase);
        Assert.Equal("SN-CABLE-1", failResult.ActiveUniqueId);
        Assert.Equal(0, store.CompletedCount);
        Assert.Equal(1, store.FailedCount);

        // Retry same failed driver successfully -> Failed 1 -> 0, Completed 0 -> 1
        client.ThrowOnWrite = null;
        client.EnqueueProbes(
            Present("IT-150W", "SN-CABLE-1"),
            Present("IT-150W", "SN-CABLE-1"),
            Present("IT-150W", "SN-CABLE-1"));

        var recovered = await engine.RunAsync(
            client,
            CreateSchema(),
            CreateSnapshot(),
            store,
            options: new AutoProgrammingOptions(BatchTargetCount: 1, StopOnError: true, PollIntervalMsOverride: 0));

        Assert.Equal(AutoProgrammingPhase.CompletedBatch, recovered.Phase);
        Assert.True(recovered.RecoveredFromFailure);
        Assert.Equal(1, store.CompletedCount);
        Assert.Equal(0, store.FailedCount);
    }

    [Fact]
    public async Task RunAsync_OptionB_DuplicatePassedSerialReinserted_RewritesWithoutDoubleCounting()
    {
        var probes = new Queue<DriverPresenceProbeResult>(
        [
            // First write SN-DUP
            Present("IT-150W", "SN-DUP"),
            Present("IT-150W", "SN-DUP"),
            Present("IT-150W", "SN-DUP"),
            // Remove SN-DUP
            Absent(),
            Absent(),
            Absent(),
            // Re-insert same SN-DUP -> MUST rewrite (Option B) but keep Completed = 1
            Present("IT-150W", "SN-DUP"),
            Present("IT-150W", "SN-DUP"),
            Present("IT-150W", "SN-DUP"),
            // Remove SN-DUP
            Absent(),
            Absent(),
            Absent(),
            // Insert SN-NEW -> Completed = 2 -> Batch complete
            Present("IT-150W", "SN-NEW"),
            Present("IT-150W", "SN-NEW"),
            Present("IT-150W", "SN-NEW")
        ]);

        var client = new ScriptedAutoAdapterClient(probes);
        var store = new AutoProgrammingSessionStore();
        var engine = new AutoProgrammingEngine(new WriteSafetyCoordinator());
        var reported = new List<AutoProgrammingProgress>();

        var finalResult = await engine.RunAsync(
            client,
            CreateSchema(),
            CreateSnapshot(),
            store,
            options: new AutoProgrammingOptions(BatchTargetCount: 2, PollIntervalMsOverride: 0),
            progress: new SynchronousProgress(reported));

        Assert.Equal(AutoProgrammingPhase.CompletedBatch, finalResult.Phase);
        Assert.Equal(3, client.WriteCount); // SN-DUP written twice + SN-NEW once
        Assert.Equal(2, store.CompletedCount); // deduplicated!
        Assert.Contains(reported, p => p.WasDuplicateRewrite && p.ActiveUniqueId == "SN-DUP" && p.CompletedCount == 1);
    }

    [Fact]
    public async Task RunAsync_ModelMismatchDetectedByProbe_BlocksWriteAndStopsImmediately()
    {
        var probes = new Queue<DriverPresenceProbeResult>(
        [
            Present("WRONG-MODEL-100W", "SN-WRONG"),
            Present("WRONG-MODEL-100W", "SN-WRONG"),
            Present("WRONG-MODEL-100W", "SN-WRONG")
        ]);

        var client = new ScriptedAutoAdapterClient(probes);
        var store = new AutoProgrammingSessionStore();
        var engine = new AutoProgrammingEngine(new WriteSafetyCoordinator());

        var result = await engine.RunAsync(
            client,
            CreateSchema("IT-150W"),
            CreateSnapshot("IT-150W"),
            store,
            options: new AutoProgrammingOptions(PollIntervalMsOverride: 0));

        Assert.Equal(AutoProgrammingPhase.StoppedOnError, result.Phase);
        Assert.Equal(0, client.WriteCount);
        Assert.Contains("WRONG-MODEL-100W", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_FastNfcHotSwapToDifferentUid_TriggersNextWriteWithoutIntermediateAbsent()
    {
        var probes = new Queue<DriverPresenceProbeResult>(
        [
            Present("IT-150W", "UID-1", DriverIdentityCapability.TagUid, attach: 2, remove: 2),
            Present("IT-150W", "UID-1", DriverIdentityCapability.TagUid, attach: 2, remove: 2),
            // Immediately swapped to UID-2 on NFC pad
            Present("IT-150W", "UID-2", DriverIdentityCapability.TagUid, attach: 2, remove: 2),
            Present("IT-150W", "UID-2", DriverIdentityCapability.TagUid, attach: 2, remove: 2)
        ]);

        var client = new ScriptedAutoAdapterClient(probes);
        var store = new AutoProgrammingSessionStore();
        var engine = new AutoProgrammingEngine(new WriteSafetyCoordinator());

        var result = await engine.RunAsync(
            client,
            CreateSchema(),
            CreateSnapshot(),
            store,
            options: new AutoProgrammingOptions(BatchTargetCount: 2, PollIntervalMsOverride: 0));

        Assert.Equal(AutoProgrammingPhase.CompletedBatch, result.Phase);
        Assert.Equal(2, client.WriteCount);
        Assert.Equal(2, store.CompletedCount);
    }

    private static DriverPresenceProbeResult Present(
        string modelId,
        string? uniqueId,
        DriverIdentityCapability cap = DriverIdentityCapability.HardwareSerial,
        int attach = 3,
        int remove = 3) =>
        new(
            IsPresent: true,
            BrandId: "t4tp",
            ModelId: modelId,
            UniqueId: uniqueId,
            IdentityCapability: uniqueId is not null ? cap : DriverIdentityCapability.None,
            RecommendedPollDelayMs: 0,
            RecommendedAttachDebounceCount: attach,
            RecommendedRemoveDebounceCount: remove);

    private static DriverPresenceProbeResult Absent(int remove = 3) =>
        new(
            IsPresent: false,
            BrandId: "t4tp",
            RecommendedPollDelayMs: 0,
            RecommendedAttachDebounceCount: 3,
            RecommendedRemoveDebounceCount: remove);

    private sealed class SynchronousProgress(List<AutoProgrammingProgress> sink) : IProgress<AutoProgrammingProgress>
    {
        public void Report(AutoProgrammingProgress value) => sink.Add(value);
    }

    private sealed class ScriptedAutoAdapterClient : IAdapterClient
    {
        private readonly Queue<DriverPresenceProbeResult> _probes;

        public ScriptedAutoAdapterClient(Queue<DriverPresenceProbeResult> probes)
        {
            _probes = probes;
        }

        public string BrandId => "t4tp";

        public int WriteCount { get; private set; }

        public Exception? ThrowOnWrite { get; set; }

        public event EventHandler<CaptureFrameEntry>? CaptureFrameReceived { add { } remove { } }

        public void EnqueueProbes(params DriverPresenceProbeResult[] items)
        {
            foreach (var item in items)
            {
                _probes.Enqueue(item);
            }
        }

        public Task<AdapterCapabilities> GetCapabilitiesAsync(CancellationToken ct = default) =>
            Task.FromResult(new AdapterCapabilities(
                BrandId: BrandId,
                DisplayName: "T4TP",
                Transports: [TransportKind.SerialCom],
                SupportsDriverReadWrite: true,
                SupportsProgrammerMemory: false,
                SupportsReadbackVerify: true,
                SupportsVendorFileImport: false,
                SupportsVendorFileExport: false,
                SupportsRawCapture: false,
                VendorFileExtensions: Array.Empty<string>())
            {
                VerifiesDuringWrite = true
            });

        public Task<DriverPresenceProbeResult> ProbeDriverPresenceAsync(
            string? hintModelId = null,
            TargetAddress? target = null,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(_probes.Count > 0 ? _probes.Dequeue() : Absent());
        }

        public Task WriteDriverAsync(DriverSnapshot snapshot, TargetAddress? target = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }

            WriteCount++;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<DevicePortInfo>> ListPortsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DevicePortInfo>>(Array.Empty<DevicePortInfo>());

        public Task<IReadOnlyList<DriverModelSummary>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DriverModelSummary>>(Array.Empty<DriverModelSummary>());

        public Task<DriverSchema> GetModelSchemaAsync(string modelId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ConnectAsync(string portId, TransportKind transportKind, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DisconnectAsync(CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<DriverSnapshot> ReadDriverAsync(string? modelId = null, TargetAddress? target = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DriverSnapshot> ReadProgrammerAsync(string? modelId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task WriteProgrammerAsync(DriverSnapshot snapshot, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<VendorFileData> ImportVendorFileAsync(string path, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ExportVendorFileAsync(string path, DriverSnapshot snapshot, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
