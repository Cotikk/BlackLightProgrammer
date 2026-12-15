using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Services;

public class WriteSafetyCoordinatorTests
{
    private static DriverSchema CreateTestSchema(string modelId = "SS-200VA") =>
        new(
            BrandId: "sosen",
            ModelId: modelId,
            ModelName: $"Sosen {modelId}",
            SupportedTransports: new[] { TransportKind.SerialCom, TransportKind.FeigNfc },
            Parameters: new[]
            {
                new ParameterDescriptor(
                    Key: "output_current_ma",
                    Label: "Output Current",
                    Group: "Output",
                    Kind: ParameterKind.Numeric,
                    Unit: "mA",
                    Min: 300,
                    Max: 1400,
                    Step: 10,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromNumber(1050)),
                new ParameterDescriptor(
                    Key: "dimming_mode",
                    Label: "Dimming Mode",
                    Group: "Dimming",
                    Kind: ParameterKind.Enum,
                    Unit: null,
                    Min: null,
                    Max: null,
                    Step: null,
                    EnumOptions: new[] { "0-10V", "DALI-2", "Timer" },
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromEnum("0-10V")),
                new ParameterDescriptor(
                    Key: "dimming_curve",
                    Label: "Dimming Curve",
                    Group: "Dimming",
                    Kind: ParameterKind.Curve,
                    Unit: "%",
                    Min: 0,
                    Max: 100,
                    Step: 1,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromCurve(new CurvePoint[]
                    {
                        new(0, 10),
                        new(5, 50),
                        new(10, 100)
                    }))
            });

    private static DriverSnapshot CreateSnapshot(
        string modelId = "SS-200VA",
        string? reportedHardwareModelId = null,
        double outputCurrentMa = 1200,
        string dimmingMode = "0-10V",
        IReadOnlyList<CurvePoint>? curve = null,
        bool isFromLiveRead = false) =>
        new(
            BrandId: "sosen",
            ModelId: modelId,
            ReportedHardwareModelId: reportedHardwareModelId,
            Values: new Dictionary<string, ParameterValue>
            {
                ["output_current_ma"] = ParameterValue.FromNumber(outputCurrentMa),
                ["dimming_mode"] = ParameterValue.FromEnum(dimmingMode),
                ["dimming_curve"] = ParameterValue.FromCurve(curve ?? new CurvePoint[]
                {
                    new(0, 10),
                    new(5, 50),
                    new(10, 100)
                })
            },
            IsFromLiveRead: isFromLiveRead);

    [Fact]
    public async Task ModelMismatchWithoutOverride_HardBlocksWrite()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = CreateTestSchema("SS-200VA");
        var liveBaseline = CreateSnapshot(
            modelId: "SS-200VA",
            reportedHardwareModelId: "SS-150VA",
            outputCurrentMa: 1050,
            isFromLiveRead: true);
        var proposed = CreateSnapshot(
            modelId: "SS-200VA",
            outputCurrentMa: 1200);
        var client = new FakeAdapterClient("sosen");

        var preflight = coordinator.BuildPreflight(schema, proposed, liveBaseline);
        Assert.True(preflight.IsValid);
        Assert.True(preflight.HasModelMismatch);
        Assert.Equal("SS-200VA", preflight.SelectedModelId);
        Assert.Equal("SS-150VA", preflight.ReportedModelId);

        var result = await coordinator.ExecuteWriteAsync(
            client,
            schema,
            proposed,
            liveBaseline,
            dryRun: false,
            forceModelMismatchOverride: false);

        Assert.False(result.Succeeded);
        Assert.False(result.WasDryRun);
        Assert.False(result.VerifiedByReadback);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("SS-150VA", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, client.WriteDriverCallCount);
        Assert.Equal(0, client.ReadDriverCallCount);
    }

    [Fact]
    public async Task ModelMismatchWithForceOverride_ProceedsAndVerifiesReadback()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = CreateTestSchema("SS-200VA");
        var liveBaseline = CreateSnapshot(
            modelId: "SS-200VA",
            reportedHardwareModelId: "SS-150VA",
            outputCurrentMa: 1050,
            isFromLiveRead: true);
        var proposed = CreateSnapshot(
            modelId: "SS-200VA",
            outputCurrentMa: 1200);

        // Matching readback verifies cleanly.
        var matchingClient = new FakeAdapterClient("sosen")
        {
            SupportsReadbackVerify = true,
            ReadbackOverride = CreateSnapshot(
                modelId: "SS-200VA",
                reportedHardwareModelId: "SS-150VA",
                outputCurrentMa: 1200,
                isFromLiveRead: true)
        };

        var verifiedResult = await coordinator.ExecuteWriteAsync(
            matchingClient,
            schema,
            proposed,
            liveBaseline,
            dryRun: false,
            forceModelMismatchOverride: true);

        Assert.True(verifiedResult.Succeeded);
        Assert.False(verifiedResult.WasDryRun);
        Assert.True(verifiedResult.VerifiedByReadback);
        Assert.Empty(verifiedResult.ReadbackMismatches);
        Assert.Equal(1, matchingClient.WriteDriverCallCount);
        Assert.Equal(1, matchingClient.ReadDriverCallCount);

        // Mismatched readback reports exact differing fields.
        var mismatchClient = new FakeAdapterClient("sosen")
        {
            SupportsReadbackVerify = true,
            ReadbackOverride = CreateSnapshot(
                modelId: "SS-200VA",
                reportedHardwareModelId: "SS-150VA",
                outputCurrentMa: 900,
                isFromLiveRead: true)
        };

        var mismatchResult = await coordinator.ExecuteWriteAsync(
            mismatchClient,
            schema,
            proposed,
            liveBaseline,
            dryRun: false,
            forceModelMismatchOverride: true);

        Assert.False(mismatchResult.Succeeded);
        Assert.False(mismatchResult.VerifiedByReadback);
        Assert.Single(mismatchResult.ReadbackMismatches);
        Assert.Equal("output_current_ma", mismatchResult.ReadbackMismatches[0].Key);
        Assert.Equal(ParameterValue.FromNumber(900), mismatchResult.ReadbackMismatches[0].Baseline);
        Assert.Equal(ParameterValue.FromNumber(1200), mismatchResult.ReadbackMismatches[0].Proposed);
        Assert.Equal(1, mismatchClient.WriteDriverCallCount);
        Assert.Equal(1, mismatchClient.ReadDriverCallCount);
    }

    [Fact]
    public async Task OutOfRangeValue_BlocksWriteWithDetails()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = CreateTestSchema("SS-200VA");
        var proposed = CreateSnapshot(
            modelId: "SS-200VA",
            outputCurrentMa: 2500);
        var client = new FakeAdapterClient("sosen");

        var preflight = coordinator.BuildPreflight(schema, proposed, liveReadBaseline: null);

        Assert.False(preflight.IsValid);
        var issue = Assert.Single(preflight.ValidationIssues);
        Assert.Equal("output_current_ma", issue.Key);
        Assert.Contains("output_current_ma", issue.Message, StringComparison.OrdinalIgnoreCase);

        var result = await coordinator.ExecuteWriteAsync(
            client,
            schema,
            proposed,
            liveReadBaseline: null,
            dryRun: false,
            forceModelMismatchOverride: true);

        Assert.False(result.Succeeded);
        Assert.NotNull(result.ErrorMessage);
        Assert.Equal(0, client.WriteDriverCallCount);
    }

    [Fact]
    public void ColdWrite_DiffsAgainstSchemaDefaults()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = CreateTestSchema("SS-200VA");
        var proposed = CreateSnapshot(
            modelId: "SS-200VA",
            outputCurrentMa: 1200,
            dimmingMode: "0-10V");

        var preflight = coordinator.BuildPreflight(schema, proposed, liveReadBaseline: null);

        Assert.True(preflight.IsValid);
        Assert.False(preflight.HasModelMismatch);
        Assert.False(preflight.DiffBaselineIsLiveRead);

        var diff = Assert.Single(preflight.Diffs);
        Assert.Equal("output_current_ma", diff.Key);
        Assert.Equal("Output Current", diff.Label);
        Assert.Equal("mA", diff.Unit);
        Assert.Equal(ParameterValue.FromNumber(1050), diff.Baseline);
        Assert.Equal(ParameterValue.FromNumber(1200), diff.Proposed);
    }

    [Fact]
    public async Task DryRun_ReturnsDiffWithoutCallingHardwareWrite()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = CreateTestSchema("SS-200VA");
        var proposed = CreateSnapshot(
            modelId: "SS-200VA",
            outputCurrentMa: 1200,
            dimmingMode: "DALI-2");
        var client = new FakeAdapterClient("sosen");

        var preflight = coordinator.BuildPreflight(schema, proposed, liveReadBaseline: null);
        Assert.True(preflight.IsValid);
        Assert.Equal(2, preflight.Diffs.Count);

        var result = await coordinator.ExecuteWriteAsync(
            client,
            schema,
            proposed,
            liveReadBaseline: null,
            dryRun: true,
            forceModelMismatchOverride: false);

        Assert.True(result.Succeeded);
        Assert.True(result.WasDryRun);
        Assert.False(result.VerifiedByReadback);
        Assert.Empty(result.ReadbackMismatches);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(0, client.WriteDriverCallCount);
        Assert.Equal(0, client.ReadDriverCallCount);
    }

    [Fact]
    public void Validation_RejectsStepMismatchInvalidEnumAndCurveErrors()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = CreateTestSchema("SS-200VA");
        var proposed = CreateSnapshot(
            modelId: "SS-200VA",
            outputCurrentMa: 1055, // invalid step (step = 10)
            dimmingMode: "PWM-Invalid", // invalid enum option
            curve: new CurvePoint[]
            {
                new(0, 10),
                new(8, 50),
                new(5, 120) // non-monotonic X (5 < 8) AND Y exceeds Max (120 > 100)
            });

        var preflight = coordinator.BuildPreflight(schema, proposed, liveReadBaseline: null);

        Assert.False(preflight.IsValid);
        Assert.Contains(preflight.ValidationIssues, i => i.Key == "output_current_ma");
        Assert.Contains(preflight.ValidationIssues, i => i.Key == "dimming_mode");
        Assert.Contains(preflight.ValidationIssues, i => i.Key == "dimming_curve");
    }

    [Fact]
    public async Task ReadbackVerify_AcceptsDerivedVoltageAndHardwareQuantizedCurrent_WhenVoltageEditingDisabled()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = new DriverSchema(
            BrandId: "sosen",
            ModelId: "SS-75VH-E108B (OTP_LOCK)",
            ModelName: "SS-75VH-E108B (OTP_LOCK)",
            SupportedTransports: new[] { TransportKind.SerialCom },
            Parameters: new[]
            {
                new ParameterDescriptor(
                    Key: "output_current_ma",
                    Label: "Output Current",
                    Group: "Output",
                    Kind: ParameterKind.Numeric,
                    Unit: "mA",
                    Min: 400,
                    Max: 1050,
                    Step: 1,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromNumber(701)),
                new ParameterDescriptor(
                    Key: "output_voltage_v",
                    Label: "Output Voltage",
                    Group: "Output",
                    Kind: ParameterKind.Numeric,
                    Unit: "V",
                    Min: 54,
                    Max: 108,
                    Step: 0.001,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromNumber(106.934)),
                new ParameterDescriptor(
                    Key: "output_voltage_editable",
                    Label: "Allow Voltage Editing",
                    Group: "Output",
                    Kind: ParameterKind.Boolean,
                    Unit: null,
                    Min: null,
                    Max: null,
                    Step: null,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromBool(false))
            });

        DriverSnapshot BuildSnapshot(double currentMa, double voltageV, bool isLive) =>
            new(
                BrandId: "sosen",
                ModelId: "SS-75VH-E108B (OTP_LOCK)",
                ReportedHardwareModelId: "SS-75VH-E108B (OTP_LOCK)",
                Values: new Dictionary<string, ParameterValue>
                {
                    ["output_current_ma"] = ParameterValue.FromNumber(currentMa),
                    ["output_voltage_v"] = ParameterValue.FromNumber(voltageV),
                    ["output_voltage_editable"] = ParameterValue.FromBool(false)
                },
                IsFromLiveRead: isLive);

        var liveBaseline = BuildSnapshot(701, 106.934, isLive: true);
        var proposed = BuildSnapshot(859, 106.934, isLive: false);
        var client = new FakeAdapterClient("sosen")
        {
            ReadbackOverride = BuildSnapshot(857, 87.491, isLive: true)
        };

        var result = await coordinator.ExecuteWriteAsync(
            client,
            schema,
            proposed,
            liveBaseline,
            dryRun: false,
            forceModelMismatchOverride: false);

        Assert.True(result.Succeeded);
        Assert.True(result.VerifiedByReadback);
        Assert.Empty(result.ReadbackMismatches);
        Assert.NotNull(result.ReadbackSnapshot);
        Assert.Equal(857, result.ReadbackSnapshot!.Values["output_current_ma"].NumberValue);
        Assert.Equal(87.491, result.ReadbackSnapshot.Values["output_voltage_v"].NumberValue);
        var adjustment = Assert.Single(result.QuantizedAdjustments!);
        Assert.Equal("output_current_ma", adjustment.Key);
        Assert.Equal(857, adjustment.Baseline.NumberValue);
        Assert.Equal(859, adjustment.Proposed.NumberValue);
    }

    [Fact]
    public async Task ReadbackVerify_RejectsVoltageMismatch_WhenVoltageEditingEnabled()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = new DriverSchema(
            BrandId: "sosen",
            ModelId: "SS-75VH-E108B (OTP_LOCK)",
            ModelName: "SS-75VH-E108B (OTP_LOCK)",
            SupportedTransports: new[] { TransportKind.SerialCom },
            Parameters: new[]
            {
                new ParameterDescriptor(
                    Key: "output_current_ma",
                    Label: "Output Current",
                    Group: "Output",
                    Kind: ParameterKind.Numeric,
                    Unit: "mA",
                    Min: 400,
                    Max: 1050,
                    Step: 1,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromNumber(701)),
                new ParameterDescriptor(
                    Key: "output_voltage_v",
                    Label: "Output Voltage",
                    Group: "Output",
                    Kind: ParameterKind.Numeric,
                    Unit: "V",
                    Min: 54,
                    Max: 108,
                    Step: 0.001,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromNumber(106.934)),
                new ParameterDescriptor(
                    Key: "output_voltage_editable",
                    Label: "Allow Voltage Editing",
                    Group: "Output",
                    Kind: ParameterKind.Boolean,
                    Unit: null,
                    Min: null,
                    Max: null,
                    Step: null,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromBool(false))
            });

        DriverSnapshot BuildSnapshot(double currentMa, double voltageV, bool isLive) =>
            new(
                BrandId: "sosen",
                ModelId: "SS-75VH-E108B (OTP_LOCK)",
                ReportedHardwareModelId: "SS-75VH-E108B (OTP_LOCK)",
                Values: new Dictionary<string, ParameterValue>
                {
                    ["output_current_ma"] = ParameterValue.FromNumber(currentMa),
                    ["output_voltage_v"] = ParameterValue.FromNumber(voltageV),
                    ["output_voltage_editable"] = ParameterValue.FromBool(true)
                },
                IsFromLiveRead: isLive);

        var liveBaseline = BuildSnapshot(701, 106.934, isLive: true);
        var proposed = BuildSnapshot(859, 95.0, isLive: false);
        var client = new FakeAdapterClient("sosen")
        {
            ReadbackOverride = BuildSnapshot(859, 87.491, isLive: true)
        };

        var result = await coordinator.ExecuteWriteAsync(
            client,
            schema,
            proposed,
            liveBaseline,
            dryRun: false,
            forceModelMismatchOverride: false);

        Assert.False(result.Succeeded);
        Assert.False(result.VerifiedByReadback);
        Assert.Contains(result.ReadbackMismatches, m => m.Key == "output_voltage_v");
    }

    [Fact]
    public async Task VerifiesDuringWrite_SkipsRedundantReadbackAndReturnsVerified()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = CreateTestSchema("SS-200VA");
        var proposed = CreateSnapshot(
            modelId: "SS-200VA",
            outputCurrentMa: 900);
        var client = new FakeAdapterClient("t4tp")
        {
            SupportsReadbackVerify = true,
            VerifiesDuringWrite = true
        };

        var result = await coordinator.ExecuteWriteAsync(
            client,
            schema,
            proposed,
            liveReadBaseline: null,
            dryRun: false,
            forceModelMismatchOverride: false);

        Assert.True(result.Succeeded);
        Assert.False(result.WasDryRun);
        Assert.True(result.VerifiedByReadback);
        Assert.Empty(result.ReadbackMismatches);
        Assert.Same(proposed, result.ReadbackSnapshot);
        Assert.Equal(1, client.WriteDriverCallCount);
        Assert.Equal(0, client.ReadDriverCallCount);
    }

    private sealed class FakeAdapterClient : IAdapterClient
    {
        public FakeAdapterClient(string brandId)
        {
            BrandId = brandId;
        }

        public string BrandId { get; }
        public bool SupportsReadbackVerify { get; set; } = true;
        public bool VerifiesDuringWrite { get; set; }
        public DriverSnapshot? ReadbackOverride { get; set; }
        public int WriteDriverCallCount { get; private set; }
        public int ReadDriverCallCount { get; private set; }
        public DriverSnapshot? LastWrittenSnapshot { get; private set; }
        public TargetAddress? LastTarget { get; private set; }

        public event EventHandler<CaptureFrameEntry>? CaptureFrameReceived
        {
            add { }
            remove { }
        }

        public Task<AdapterCapabilities> GetCapabilitiesAsync(CancellationToken ct = default) =>
            Task.FromResult(new AdapterCapabilities(
                BrandId: BrandId,
                DisplayName: BrandId,
                Transports: new[] { TransportKind.SerialCom, TransportKind.FeigNfc },
                SupportsDriverReadWrite: true,
                SupportsProgrammerMemory: true,
                SupportsReadbackVerify: SupportsReadbackVerify,
                SupportsVendorFileImport: false,
                SupportsVendorFileExport: false,
                SupportsRawCapture: true,
                VendorFileExtensions: Array.Empty<string>())
            {
                VerifiesDuringWrite = VerifiesDuringWrite
            });

        public Task<IReadOnlyList<DevicePortInfo>> ListPortsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DevicePortInfo>>(Array.Empty<DevicePortInfo>());

        public Task<IReadOnlyList<DriverModelSummary>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DriverModelSummary>>(Array.Empty<DriverModelSummary>());

        public Task<DriverSchema> GetModelSchemaAsync(string modelId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ConnectAsync(string portId, TransportKind transportKind, bool dryRun, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DisconnectAsync(CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<DriverSnapshot> ReadDriverAsync(string? modelId = null, TargetAddress? target = null, CancellationToken ct = default)
        {
            ReadDriverCallCount++;
            return Task.FromResult(ReadbackOverride ?? LastWrittenSnapshot ?? CreateSnapshot(modelId: modelId ?? "MOCK-CC-150W", isFromLiveRead: true));
        }

        public Task WriteDriverAsync(DriverSnapshot snapshot, TargetAddress? target = null, bool dryRun = false, CancellationToken ct = default)
        {
            WriteDriverCallCount++;
            LastWrittenSnapshot = snapshot;
            LastTarget = target;
            return Task.CompletedTask;
        }

        public Task<DriverSnapshot> ReadProgrammerAsync(string? modelId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task WriteProgrammerAsync(DriverSnapshot snapshot, bool dryRun = false, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<VendorFileData> ImportVendorFileAsync(string path, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ExportVendorFileAsync(string path, DriverSnapshot snapshot, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
