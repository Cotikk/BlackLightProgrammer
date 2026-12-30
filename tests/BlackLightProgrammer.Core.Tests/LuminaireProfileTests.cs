using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests;

public sealed class LuminaireProfileTests : IDisposable
{
    private readonly string _tempRoot;

    public LuminaireProfileTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "blp-profile-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup races.
        }
    }

    [Fact]
    public void LuminaireProfileStore_SavesLoadsDuplicatesDeletesAndExportsImportsZipAndSingleFile()
    {
        var store = new LuminaireProfileStore(Path.Combine(_tempRoot, "profiles"));
        var profile = BuildSampleT4tpProfile("baham-150w-192l-am52320", "BAHAM 150W • 192L");

        var saved = store.Save(profile);
        Assert.Equal("baham-150w-192l-am52320", saved.ProfileId);
        Assert.True(File.Exists(store.GetProfilePath(saved.ProfileId)));

        var loaded = store.LoadAll();
        Assert.Single(loaded);
        Assert.Equal("BAHAM 150W • 192L", loaded[0].ProfileName);
        Assert.Equal(146, loaded[0].MeasuredPowerW);
        Assert.Equal("720 mA", loaded[0].ResolveOutputCurrentDisplay());
        Assert.Equal(["cur", "clm"], loaded[0].SelectedProgrammingFeatures);

        // Duplicate gets a unique slug and preserves parameters
        var duplicated = store.Duplicate(saved.ProfileId, "BAHAM 150W • 192L Yedek");
        Assert.NotEqual(saved.ProfileId, duplicated.ProfileId);
        Assert.Equal(2, store.LoadAll().Count);

        // Corrupted JSON file in folder is safely skipped
        File.WriteAllText(Path.Combine(store.ProfilesDirectory, "corrupted.blp.json"), "{ invalid json");
        Assert.Equal(2, store.LoadAll().Count);

        // Export single file and ZIP archive, then import into a fresh store
        var singleExport = Path.Combine(_tempRoot, "single.blp.json");
        var zipExport = Path.Combine(_tempRoot, "backup.zip");
        store.ExportProfileToFile(saved, singleExport);
        Assert.Equal(2, store.ExportAllToZip(zipExport));

        var secondStore = new LuminaireProfileStore(Path.Combine(_tempRoot, "profiles-import"));
        var singleImported = secondStore.ImportFromFile(singleExport);
        Assert.Single(singleImported);
        Assert.Equal(saved.ProfileId, singleImported[0].ProfileId);

        // Importing ZIP with colliding ID allocates unique IDs without overwriting
        var zipImported = secondStore.ImportFromFile(zipExport, overwriteExisting: false);
        Assert.Equal(2, zipImported.Count);
        Assert.Equal(3, secondStore.LoadAll().Count);

        // Delete works cleanly
        Assert.True(store.Delete(duplicated.ProfileId));
        Assert.False(store.Delete("non-existent-id"));
        Assert.Single(store.LoadAll());
    }

    [Fact]
    public void ParameterDefaultDiffBuilder_ExcludesOpsTiLiveTelemetryCounter()
    {
        var schema = new DriverSchema(
            BrandId: "t4tp",
            ModelId: "AM51776",
            ModelName: "AM51776",
            SupportedTransports: [TransportKind.SerialCom],
            Parameters:
            [
                new ParameterDescriptor("cur.0", "Current", "Output Current", ParameterKind.Numeric, "mA", 70, 1050, 1, null, false, ParameterValue.FromNumber(700)),
                new ParameterDescriptor("ops.ti", "Time", "Operating Time", ParameterKind.Numeric, "kh", 0, 1000, 0.0001, null, false, ParameterValue.FromNumber(0))
            ]);
        var snapshot = new DriverSnapshot(
            BrandId: "t4tp",
            ModelId: "AM51776",
            ReportedHardwareModelId: "AM51776",
            Values: new Dictionary<string, ParameterValue>(StringComparer.Ordinal)
            {
                ["cur.0"] = ParameterValue.FromNumber(850),
                ["ops.ti"] = ParameterValue.FromNumber(0.0007)
            },
            IsFromLiveRead: true);

        var diffs = ParameterDefaultDiffBuilder.BuildDefaultChanges(schema, snapshot);
        Assert.Single(diffs);
        Assert.Equal("cur.0", diffs[0].Key);

        var profile = new LuminaireProfile(
            SchemaVersion: 1,
            ProfileId: "p-opsti",
            ProfileName: "Test",
            LuminaireFamily: "BAHAM",
            TargetPowerW: null,
            MeasuredPowerW: null,
            LedBoardSpec: null,
            Notes: null,
            DriverBinding: new LuminaireDriverBinding("t4tp", "AM51776", "AM51776"),
            Parameters: new Dictionary<string, ParameterValue>(StringComparer.Ordinal)
            {
                ["cur.0"] = ParameterValue.FromNumber(850),
                ["ops.ti"] = ParameterValue.FromNumber(0)
            },
            SelectedProgrammingFeatures: null,
            DefaultChangesSummary: diffs,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        Assert.True(ParameterDefaultDiffBuilder.MatchesLiveSnapshot(schema, snapshot, profile));
    }

    [Fact]
    public void LuminaireProfileStore_PersistsColorTemperatureK_AndKeepsLegacyJsonCompatible()
    {
        var store = new LuminaireProfileStore(Path.Combine(_tempRoot, "profiles-cct"));
        var profile4000 = BuildSampleT4tpProfile("baham-150w-4000k", "BAHAM 150W • 4000K • 192L") with
        {
            ColorTemperatureK = 4000
        };
        store.Save(profile4000);

        var profileLegacy = BuildSampleT4tpProfile("baham-150w-legacy", "BAHAM 150W • 192L");
        store.Save(profileLegacy);
        // Simulate legacy JSON written before ColorTemperatureK existed by removing the property
        var legacyPath = store.GetProfilePath(profileLegacy.ProfileId);
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(legacyPath))!.AsObject();
        node.Remove("colorTemperatureK");
        File.WriteAllText(legacyPath, node.ToJsonString());

        var loaded = store.LoadAll();
        Assert.Equal(2, loaded.Count);
        Assert.Equal(4000, loaded.Single(p => p.ProfileId == "baham-150w-4000k").ColorTemperatureK);
        Assert.Null(loaded.Single(p => p.ProfileId == "baham-150w-legacy").ColorTemperatureK);
    }

    [Fact]
    public void LuminaireProfile_ResolvesFamilyAndVariant_SortsCorrectly_AndPersistsVariant()
    {
        // Explicit family + variant
        var explicitXl = BuildSampleT4tpProfile("p-xl", "BAHAM-XL 200W") with { LuminaireFamily = "BAHAM", LuminaireVariant = "XL" };
        Assert.Equal(("BAHAM", "XL"), explicitXl.ResolveFamilyAndVariant());

        // Legacy profile where technician typed "BAHAM-XL" into LuminaireFamily
        var legacyXl = BuildSampleT4tpProfile("p-legacy-xl", "BAHAM-XL 200W") with { LuminaireFamily = "BAHAM-XL", LuminaireVariant = null };
        Assert.Equal(("BAHAM", "XL"), legacyXl.ResolveFamilyAndVariant());

        // Base/standard family without variant
        var baseStd = BuildSampleT4tpProfile("p-std", "BAHAM 150W") with { LuminaireFamily = "BAHAM", LuminaireVariant = null };
        Assert.Equal(("BAHAM", (string?)null), baseStd.ResolveFamilyAndVariant());

        // Sort order: XS < S < M < Standard ("") < L < XL < XXL < Custom
        string[] unsorted = ["XL", "Custom", "S", "", "XXL", "M", "L", "XS"];
        var sorted = unsorted.OrderBy(LuminaireProfile.GetVariantSortOrder).ToArray();
        Assert.Equal(["XS", "S", "M", "", "L", "XL", "XXL", "Custom"], sorted);

        // JSON store round-trip preserves LuminaireVariant
        var store = new LuminaireProfileStore(Path.Combine(_tempRoot, "profiles-variants"));
        store.Save(explicitXl);
        var loaded = store.LoadAll();
        Assert.Single(loaded);
        Assert.Equal("BAHAM", loaded[0].LuminaireFamily);
        Assert.Equal("XL", loaded[0].LuminaireVariant);
    }

    [Fact]
    public void ParameterDefaultDiffBuilder_ComputesActiveDiffsAndMatchesLiveSnapshot()
    {
        var schema = BuildSampleT4tpSchema("AM52320", "IT 0-10 150/100-277/1A05 P67 E", maxCurrentMa: 1050);
        var snapshot = new DriverSnapshot(
            BrandId: "t4tp",
            ModelId: "AM52320",
            ReportedHardwareModelId: "AM52320",
            Values: new Dictionary<string, ParameterValue>(StringComparer.Ordinal)
            {
                ["opmode"] = ParameterValue.FromEnum("Adjustable Dimming"),
                ["cur.0"] = ParameterValue.FromNumber(720),
                ["clm.en"] = ParameterValue.FromBool(true),
                ["ajdim.xv"] = ParameterValue.FromNumber(2.0),
                ["pwmdim.logic"] = ParameterValue.FromEnum("Negative"), // Inactive under Adjustable Dimming
                ["dimming_curve"] = ParameterValue.FromCurve([new CurvePoint(0, 10), new CurvePoint(10, 100)]),
                ["rated_power_w"] = ParameterValue.FromReadOnly("150")
            },
            IsFromLiveRead: true)
        {
            SelectedProgrammingFeatures = ["cur", "clm", "ajdim", "om"]
        };

        var diffs = ParameterDefaultDiffBuilder.BuildDefaultChanges(schema, snapshot);

        Assert.Equal(4, diffs.Count);
        Assert.Contains(diffs, d => d.Key == "cur.0" && d.DefaultValue == "700 mA" && d.ProfileValue == "720 mA");
        Assert.Contains(diffs, d => d.Key == "clm.en" && d.DefaultValue == "Off" && d.ProfileValue == "On");
        Assert.Contains(diffs, d => d.Key == "ajdim.xv" && d.DefaultValue == "1 V" && d.ProfileValue == "2 V");
        Assert.Contains(diffs, d => d.Key == "dimming_curve" && d.ProfileValue == "(0, 10) → (10, 100)");
        // Inactive PWM parameter & ReadOnly parameter excluded
        Assert.DoesNotContain(diffs, d => d.Key == "pwmdim.logic");
        Assert.DoesNotContain(diffs, d => d.Key == "rated_power_w");

        Assert.Equal("720 mA", ParameterDefaultDiffBuilder.ExtractOutputCurrentDisplay(schema, snapshot.Values));

        // MatchesLiveSnapshot matches identical settings and rejects drift
        var profile = new LuminaireProfile(
            SchemaVersion: 1,
            ProfileId: "p1",
            ProfileName: "BAHAM 150W",
            LuminaireFamily: "BAHAM",
            TargetPowerW: 150,
            MeasuredPowerW: 146,
            LedBoardSpec: "192L",
            Notes: null,
            DriverBinding: new LuminaireDriverBinding("t4tp", "AM52320", schema.ModelName),
            Parameters: snapshot.Values,
            SelectedProgrammingFeatures: snapshot.SelectedProgrammingFeatures,
            DefaultChangesSummary: diffs,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        Assert.True(ParameterDefaultDiffBuilder.MatchesLiveSnapshot(schema, snapshot, profile));

        var driftedValues = new Dictionary<string, ParameterValue>(snapshot.Values)
        {
            ["cur.0"] = ParameterValue.FromNumber(750)
        };
        Assert.False(ParameterDefaultDiffBuilder.MatchesLiveSnapshot(schema, snapshot with { Values = driftedValues }, profile));
    }

    [Fact]
    public void ParameterTransferHelper_TransfersWithinSameBrandWithBoundsChecksAndBlocksCrossBrand()
    {
        var sourceProfile = BuildSampleT4tpProfile("baham-150w-p67e", "BAHAM 150W (P67 E)", currentMa: 900);
        var targetSameBrandSchema = BuildSampleT4tpSchema("AM52329", "IT 0-10 150/100-277/1A05 P67 G", maxCurrentMa: 850);

        // Current 900 mA exceeds target max 850 mA -> skipped cleanly while clm.en transfers!
        var transfer = ParameterTransferHelper.TransferWithinBrand(sourceProfile, targetSameBrandSchema);

        Assert.True(transfer.AppliedCount > 0);
        Assert.True(transfer.ProgrammingFeaturesTransferred);
        Assert.Equal(true, transfer.TransferredSnapshot.Values["clm.en"].BoolValue);
        Assert.Equal(700, transfer.TransferredSnapshot.Values["cur.0"].NumberValue); // Stays at target default
        Assert.Contains(transfer.SkippedEntries, s => s.Key == "cur.0" && s.Reason.Contains("Above max"));

        // Within bounds transfers cleanly
        var inBoundsProfile = BuildSampleT4tpProfile("baham-150w-p67e-low", "BAHAM 150W Low", currentMa: 720);
        var inBoundsTransfer = ParameterTransferHelper.TransferWithinBrand(inBoundsProfile, targetSameBrandSchema);
        Assert.Empty(inBoundsTransfer.SkippedEntries);
        Assert.Equal(720, inBoundsTransfer.TransferredSnapshot.Values["cur.0"].NumberValue);

        // Cross-brand transfer is strictly forbidden
        var sosenSchema = new DriverSchema(
            BrandId: "sosen",
            ModelId: "SS-100VH-E95B",
            ModelName: "SS-100VH-E95B",
            SupportedTransports: [TransportKind.SerialCom],
            Parameters: [new ParameterDescriptor("output_current_ma", "Output Current", "Output", ParameterKind.Numeric, "mA", 100, 1050, 1, null, false, ParameterValue.FromNumber(700))]);

        Assert.Throws<InvalidOperationException>(() =>
            ParameterTransferHelper.TransferWithinBrand(sourceProfile, sosenSchema));
    }

    [Fact]
    public async Task WriteSafetyCoordinator_OptionAShield_BlocksMismatchedOrAbsentDriverWhenBaselineMissing()
    {
        var coordinator = new WriteSafetyCoordinator();
        var schema = BuildSampleT4tpSchema("AM52320", "IT 0-10 150/100-277/1A05 P67 E", maxCurrentMa: 1050);
        var proposed = new DriverSnapshot(
            BrandId: "t4tp",
            ModelId: "AM52320",
            ReportedHardwareModelId: null,
            Values: new Dictionary<string, ParameterValue>
            {
                ["opmode"] = ParameterValue.FromEnum("Adjustable Dimming"),
                ["cur.0"] = ParameterValue.FromNumber(720),
                ["clm.en"] = ParameterValue.FromBool(false),
                ["ajdim.xv"] = ParameterValue.FromNumber(1.0)
            },
            IsFromLiveRead: false);

        // Case 1: Connected driver is a DIFFERENT model (AM52329 vs AM52320) -> blocked before WriteDriverAsync!
        var mismatchedClient = new ShieldTestAdapterClient(
            new DriverPresenceProbeResult(true, BrandId: "t4tp", ModelId: "AM52329", UniqueId: "SN-1", IdentityCapability: DriverIdentityCapability.HardwareSerial));
        var mismatchResult = await coordinator.ExecuteWriteAsync(
            mismatchedClient,
            schema,
            proposed,
            liveReadBaseline: null,
            forceModelMismatchOverride: false,
            verifyIdentityWhenBaselineMissing: true);

        Assert.False(mismatchResult.Succeeded);
        Assert.Equal(0, mismatchedClient.WriteCallCount);
        Assert.Contains("AM52329", mismatchResult.ErrorMessage);

        // Case 2: No matching driver present -> blocked before WriteDriverAsync!
        var absentClient = new ShieldTestAdapterClient(
            new DriverPresenceProbeResult(false, BrandId: "t4tp", DiagnosticDetail: "No driver on bus"));
        var absentResult = await coordinator.ExecuteWriteAsync(
            absentClient,
            schema,
            proposed,
            liveReadBaseline: null,
            forceModelMismatchOverride: false,
            verifyIdentityWhenBaselineMissing: true);

        Assert.False(absentResult.Succeeded);
        Assert.Equal(0, absentClient.WriteCallCount);

        // Case 3: Matching driver present -> proceeds and writes cleanly!
        var matchingClient = new ShieldTestAdapterClient(
            new DriverPresenceProbeResult(true, BrandId: "t4tp", ModelId: "AM52320", UniqueId: "SN-2", IdentityCapability: DriverIdentityCapability.HardwareSerial));
        var okResult = await coordinator.ExecuteWriteAsync(
            matchingClient,
            schema,
            proposed,
            liveReadBaseline: null,
            forceModelMismatchOverride: false,
            verifyIdentityWhenBaselineMissing: true);

        Assert.True(okResult.Succeeded);
        Assert.Equal(1, matchingClient.WriteCallCount);

        // Case 4: Force override bypasses pre-write probe
        var overrideResult = await coordinator.ExecuteWriteAsync(
            mismatchedClient,
            schema,
            proposed,
            liveReadBaseline: null,
            forceModelMismatchOverride: true,
            verifyIdentityWhenBaselineMissing: true);

        Assert.True(overrideResult.Succeeded);
        Assert.Equal(1, mismatchedClient.WriteCallCount);
    }

    private static DriverSchema BuildSampleT4tpSchema(string modelId, string modelName, double maxCurrentMa) =>
        new(
            BrandId: "t4tp",
            ModelId: modelId,
            ModelName: modelName,
            SupportedTransports: [TransportKind.SerialCom],
            Parameters:
            [
                new ParameterDescriptor("opmode", "Operating Mode", "Operating Mode", ParameterKind.Enum, null, null, null, null,
                    ["Adjustable Dimming", "PWM Dimming"], false, ParameterValue.FromEnum("Adjustable Dimming")),
                new ParameterDescriptor("cur.0", "Current", "Output Current", ParameterKind.Numeric, "mA", 70, maxCurrentMa, 1, null, false, ParameterValue.FromNumber(700)),
                new ParameterDescriptor("clm.en", "Enable", "Constant Lumen", ParameterKind.Boolean, null, null, null, null, null, false, ParameterValue.FromBool(false)),
                new ParameterDescriptor("ajdim.xv", "X Point Voltage", "Adjustable DIM", ParameterKind.Numeric, "V", 0, 10, 0.01, null, false, ParameterValue.FromNumber(1)),
                new ParameterDescriptor("pwmdim.logic", "Dimming Logic", "PWM DIM", ParameterKind.Enum, null, null, null, null,
                    ["Negative", "Positive"], false, ParameterValue.FromEnum("Positive")),
                new ParameterDescriptor("dimming_curve", "Dimming Curve", "Adjustable DIM", ParameterKind.Curve, null, 0, 100, 1, null, false,
                    ParameterValue.FromCurve([new CurvePoint(0, 0), new CurvePoint(10, 100)])),
                new ParameterDescriptor("rated_power_w", "Rated Power", "Device Info", ParameterKind.ReadOnly, "W", null, null, null, null, true, ParameterValue.FromReadOnly("150"))
            ])
        {
            ModeControllerParameterKey = "opmode",
            ModeControllerFeatureCode = "om",
            ModeControllerSupportsPartialProgramming = true,
            GroupMetadata =
            [
                new ParameterGroupMetadata("Output Current", "cur", false, ["Adjustable Dimming", "PWM Dimming"], true, true, false, null),
                new ParameterGroupMetadata("Constant Lumen", "clm", false, ["Adjustable Dimming", "PWM Dimming"], true, true, false, null),
                new ParameterGroupMetadata("Adjustable DIM", "ajdim", true, ["Adjustable Dimming"], true, true, false, null),
                new ParameterGroupMetadata("PWM DIM", "pwmdim", true, ["PWM Dimming"], true, true, false, null),
                new ParameterGroupMetadata("Device Info", null, false, null, false, true, false, null)
            ]
        };

    private static LuminaireProfile BuildSampleT4tpProfile(string id, string name, double currentMa = 720) =>
        new(
            SchemaVersion: LuminaireProfile.CurrentSchemaVersion,
            ProfileId: id,
            ProfileName: name,
            LuminaireFamily: "BAHAM",
            TargetPowerW: 150,
            MeasuredPowerW: 146,
            LedBoardSpec: "192L",
            Notes: "Wattmetrede 146W hedefi",
            DriverBinding: new LuminaireDriverBinding("t4tp", "AM52320", "IT 0-10 150/100-277/1A05 P67 E"),
            Parameters: new Dictionary<string, ParameterValue>(StringComparer.Ordinal)
            {
                ["opmode"] = ParameterValue.FromEnum("Adjustable Dimming"),
                ["cur.0"] = ParameterValue.FromNumber(currentMa),
                ["clm.en"] = ParameterValue.FromBool(true),
                ["ajdim.xv"] = ParameterValue.FromNumber(1.5)
            },
            SelectedProgrammingFeatures: ["cur", "clm"],
            DefaultChangesSummary:
            [
                new LuminaireProfileChangeSummary("cur.0", "Current", "700 mA", $"{currentMa} mA", "mA"),
                new LuminaireProfileChangeSummary("clm.en", "Enable", "Off", "On")
            ],
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow)
        {
            OutputCurrentDisplay = $"{currentMa} mA"
        };

    private sealed class ShieldTestAdapterClient(DriverPresenceProbeResult probeResult) : IAdapterClient
    {
        public string BrandId => "t4tp";
        public int WriteCallCount { get; private set; }
        public event EventHandler<CaptureFrameEntry>? CaptureFrameReceived { add { } remove { } }

        public Task<AdapterCapabilities> GetCapabilitiesAsync(CancellationToken ct = default) =>
            Task.FromResult(new AdapterCapabilities("t4tp", "T4TP", [TransportKind.SerialCom], true, false, true, true, true, true, [".osrtux"]) { VerifiesDuringWrite = true });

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

        public Task<DriverSnapshot> ReadDriverAsync(string? modelId, TargetAddress? target = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DriverPresenceProbeResult> ProbeDriverPresenceAsync(string? expectedModelId = null, TargetAddress? target = null, CancellationToken ct = default) =>
            Task.FromResult(probeResult);

        public Task WriteDriverAsync(DriverSnapshot snapshot, TargetAddress? target = null, CancellationToken ct = default)
        {
            WriteCallCount++;
            return Task.CompletedTask;
        }

        public Task<DriverSnapshot> ReadProgrammerAsync(string? modelId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task WriteProgrammerAsync(DriverSnapshot snapshot, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<VendorFileData> ImportVendorFileAsync(string path, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ExportVendorFileAsync(string path, DriverSnapshot snapshot, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
