using System.Runtime.InteropServices;
using BlackLightProgrammer.Adapter.Sosen.Mapping;
using BlackLightProgrammer.Adapter.Sosen.Native;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Adapter.Sosen.Tests.Mapping;

[Collection("SosenNative")]
public sealed class SosenSchemaMapperTests
{
    private static string ResolveValidatedPayloadRoot()
    {
        string root = SosenPayloadLocator.ResolveDefaultPayloadRoot();
        PayloadValidationResult validation = SosenPayloadLocator.Validate(root);
        Assert.True(validation.IsValid, SosenPayloadLocator.FormatValidationError(validation));
        return validation.NormalizedRoot;
    }

    [Fact]
    public void BuildSchema_RealSosenModel_ExposesFullFeatureGroupsNotOnlyBasicDimming()
    {
        string payloadRoot = ResolveValidatedPayloadRoot();
        using var bridge = new SosenNativeBridge();
        SosenInitResult init = bridge.Initialize(payloadRoot);
        Assert.True(init.Success, init.ErrorMessage);

        IReadOnlyList<SosenModelEntry> rawModels = bridge.ListCatalogModels();
        Assert.NotEmpty(rawModels);

        IReadOnlyList<SosenCatalogEntry> catalog = SosenSchemaMapper.BuildCatalog(bridge, rawModels);
        Assert.Equal(
            rawModels.Count(m => m.TbId3 != 2 || m.FileName.EndsWith(".db", StringComparison.OrdinalIgnoreCase)),
            catalog.Count);

        var distinctIds = new HashSet<string>(catalog.Select(c => c.ModelId), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(catalog.Count, distinctIds.Count);

        SosenCatalogEntry standardEntry = catalog.First(c =>
            c.NativeEntry.FileName.Equals("DBase_N2.db", StringComparison.OrdinalIgnoreCase) &&
            !c.Summary.SupportedTransports.Contains(TransportKind.DaliBus));

        DriverSchema standardSchema = SosenSchemaMapper.BuildSchemaForModel(bridge, standardEntry);
        Assert.Equal("sosen", standardSchema.BrandId);
        Assert.Equal(standardEntry.ModelId, standardSchema.ModelId);
        Assert.Contains(TransportKind.SerialCom, standardSchema.SupportedTransports);
        Assert.Contains(TransportKind.FeigNfc, standardSchema.SupportedTransports);

        var groups = standardSchema.Parameters
            .Select(p => p.Group)
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("Output", groups);
        Assert.Contains("Dimming", groups);
        Assert.Contains("Timer Dimming", groups);
        Assert.Contains("Thermal Protection", groups);
        Assert.Contains("CLO", groups);
        Assert.Contains("SSA & ELA", groups);
        Assert.Contains("Device Info", groups);

        ParameterDescriptor currentParam = standardSchema.Parameters.First(p => p.Key == "output_current_ma");
        Assert.Equal(ParameterKind.Numeric, currentParam.Kind);
        Assert.Equal("mA", currentParam.Unit);
        Assert.NotNull(currentParam.Min);
        Assert.NotNull(currentParam.Max);
        Assert.True(currentParam.Min > 0);
        Assert.True(currentParam.Max >= currentParam.Min);
        Assert.InRange(currentParam.DefaultValue.NumberValue!.Value, currentParam.Min.Value, currentParam.Max.Value);

        Assert.Contains(standardSchema.Parameters, p => p.Key == "dimming_curve" && p.Kind == ParameterKind.Curve);
        Assert.Contains(standardSchema.Parameters, p => p.Key == "timer_schedule" && p.Kind == ParameterKind.Curve);
        Assert.Contains(standardSchema.Parameters, p => p.Key == "clo_curve" && p.Kind == ParameterKind.Curve);
        Assert.Contains(standardSchema.Parameters, p => p.Key == "ntc_valid_temperature_c");
        Assert.Contains(standardSchema.Parameters, p => p.Key == "otp_valid_temperature_c");

        DriverSnapshot standardSnapshot = SosenSchemaMapper.ReadCurrentSnapshot(bridge, standardSchema, isFromLiveRead: false);
        var coordinator = new WriteSafetyCoordinator();
        WritePreflightReport standardPreflight = coordinator.BuildPreflight(standardSchema, standardSnapshot, liveReadBaseline: null);
        Assert.True(
            standardPreflight.IsValid,
            string.Join("; ", standardPreflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}")));

        SosenCatalogEntry daliEntry = catalog.First(c =>
            c.NativeEntry.FileName.Equals("DBase_N1.db", StringComparison.OrdinalIgnoreCase) &&
            c.Summary.SupportedTransports.Contains(TransportKind.DaliBus));

        DriverSchema daliSchema = SosenSchemaMapper.BuildSchemaForModel(bridge, daliEntry);
        Assert.Contains(TransportKind.DaliBus, daliSchema.SupportedTransports);
        Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_short_address");
        Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_startup_level");
        Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_min_level_increasing");
        Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_min_level_decreasing");
        Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_output_response_time_level");
        Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_dmid");
        Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_ddid");
        Assert.Contains(daliSchema.Parameters, p => p.Group == "Timer Dimming" && p.Key == "timer_stage_1_cct_k");

        DriverSnapshot daliSnapshot = SosenSchemaMapper.ReadCurrentSnapshot(bridge, daliSchema, isFromLiveRead: false);
        WritePreflightReport daliPreflight = coordinator.BuildPreflight(daliSchema, daliSnapshot, liveReadBaseline: null);
        Assert.True(
            daliPreflight.IsValid,
            string.Join("; ", daliPreflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}")));
    }

    [Fact]
    public void SaveAndOpenModelFile_RoundTripsEditedCurrent()
    {
        string payloadRoot = ResolveValidatedPayloadRoot();
        using var bridge = new SosenNativeBridge();
        SosenInitResult init = bridge.Initialize(payloadRoot);
        Assert.True(init.Success, init.ErrorMessage);

        IReadOnlyList<SosenCatalogEntry> catalog = SosenSchemaMapper.BuildCatalog(bridge.ListCatalogModels());
        SosenCatalogEntry targetEntry = catalog.First(c =>
            c.ModelId.Equals("SS-15GA-E62D(DE)", StringComparison.OrdinalIgnoreCase));
        SosenCatalogEntry otherEntry = catalog.First(c => c.NativeEntry.Index != targetEntry.NativeEntry.Index);

        DriverSchema schema = SosenSchemaMapper.BuildSchemaForModel(bridge, targetEntry);
        DriverSnapshot baseline = SosenSchemaMapper.ReadCurrentSnapshot(bridge, schema, isFromLiveRead: false);

        ParameterDescriptor currentParam = schema.Parameters.First(p => p.Key == "output_current_ma");
        double minMa = currentParam.Min ?? 100;
        double maxMa = currentParam.Max ?? 400;
        double initialMa = baseline.Values["output_current_ma"].NumberValue!.Value;
        double editedMa = Math.Abs(initialMa - minMa) >= 10 ? minMa : maxMa;

        var editedValues = new Dictionary<string, ParameterValue>(baseline.Values, StringComparer.Ordinal)
        {
            ["output_current_ma"] = ParameterValue.FromNumber(editedMa)
        };

        SosenSchemaMapper.ApplySnapshotToActiveModel(bridge, schema, editedValues);

        string tempDir = Path.Combine(Path.GetTempPath(), "blp-sosen-mapper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string sslPath = Path.Combine(tempDir, "Örnek_RoundTrip.ssl");
            Assert.True(bridge.SaveModelFile(sslPath));
            Assert.True(File.Exists(sslPath));

            // Overwrite active native model state with a different model before reopening.
            Assert.True(bridge.LoadCatalogModel(otherEntry.NativeEntry.Index));

            int openCode = bridge.OpenModelFile(sslPath);
            Assert.True(openCode > 0, $"Expected OpenModelFile > 0, got {openCode}.");

            DriverSchema reopenedSchema = SosenSchemaMapper.BuildSchemaForCurrentModel(bridge, targetEntry.ModelId, targetEntry);
            DriverSnapshot reopenedSnapshot = SosenSchemaMapper.ReadCurrentSnapshot(
                bridge,
                reopenedSchema,
                isFromLiveRead: false,
                reportedHardwareModelId: targetEntry.ModelId);

            Assert.Equal(targetEntry.ModelId, reopenedSnapshot.ModelId);
            Assert.Equal(editedMa, reopenedSnapshot.Values["output_current_ma"].NumberValue);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void BuildSchema_And_Catalog_DoNotMisclassifyVd4OrD440F_AsDali_AndExposeDt8AndDaliParams()
    {
        string payloadRoot = ResolveValidatedPayloadRoot();
        using var bridge = new SosenNativeBridge();
        SosenInitResult init = bridge.Initialize(payloadRoot);
        Assert.True(init.Success, init.ErrorMessage);

        IReadOnlyList<SosenModelEntry> rawModels = bridge.ListCatalogModels();
        IReadOnlyList<SosenCatalogEntry> catalog = SosenSchemaMapper.BuildCatalog(bridge, rawModels);

        SosenCatalogEntry vd4Entry = catalog.First(c =>
            c.ModelId.Equals("SS-15GA-E62D(DE)", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(TransportKind.DaliBus, vd4Entry.Summary.SupportedTransports);

        DriverSchema vd4Schema = SosenSchemaMapper.BuildSchemaForModel(bridge, vd4Entry);
        Assert.DoesNotContain(TransportKind.DaliBus, vd4Schema.SupportedTransports);
        Assert.DoesNotContain(vd4Schema.Parameters, p => p.Group == "DALI");
        Assert.Contains(vd4Schema.Parameters, p => p.Group == "Timer Dimming" && p.Key == "timer_stage_1_cct_k");
        Assert.Contains(vd4Schema.Parameters, p => p.Group == "Timer Dimming" && p.Key == "timer_stage_8_cct_k");

        SosenCatalogEntry? d440fEntry = catalog.FirstOrDefault(c =>
            c.ModelId.Contains("D440F", StringComparison.OrdinalIgnoreCase));
        if (d440fEntry is not null)
        {
            Assert.DoesNotContain(TransportKind.DaliBus, d440fEntry.Summary.SupportedTransports);
        }

        Assert.False(SosenSchemaMapper.IsDaliCatalogEntry(
            new SosenModelEntry(0, "220PA-D440F", "", "DBase_N3.db", 220, "201", false, true, 201, 0, 0, 0)));
        Assert.False(SosenSchemaMapper.IsDaliCatalogEntry(
            new SosenModelEntry(1, "SS-15GA-E62D(DE)", "", "DBase_VD4.db", 15, "212", false, true, 212, 0, 0, 0)));
        Assert.True(SosenSchemaMapper.IsDaliCatalogEntry(
            new SosenModelEntry(2, "SS-100W-D4", "", "DBase_N2.db", 100, "201", false, true, 201, 0, 0, 0)));
        Assert.True(SosenSchemaMapper.IsDaliCatalogEntry(
            new SosenModelEntry(3, "SS-100W-DT8", "", "DBase_N2.db", 100, "212", false, true, 212, 0, 0, 0)));
    }

    [Fact]
    public void CloCurve_AllZeroDefaults_RoundTripAsZero_AndRejectsExceeding16Points()
    {
        using var backend = new FakeSchemaBackend
        {
            ModelName = "SS-CLO-ZERO",
            FileName = "DBase_N2.db",
            IsDali = false
        };
        backend.InitializeStandardDefaults();
        for (int p = 503; p <= 534; p++)
        {
            backend.SetRawParam(p, 0);
        }

        string tempDir = CreateMinimalStagedPayloadDir();
        try
        {
            using var bridge = new SosenNativeBridge(backend);
            SosenInitResult init = bridge.Initialize(tempDir);
            Assert.True(init.Success, init.ErrorMessage);
            IReadOnlyList<SosenCatalogEntry> catalog = SosenSchemaMapper.BuildCatalog(bridge, bridge.ListCatalogModels());
            DriverSchema schema = SosenSchemaMapper.BuildSchemaForModel(bridge, catalog[0]);

            ParameterDescriptor cloDesc = schema.Parameters.First(p => p.Key == "clo_curve");
            Assert.Equal([new CurvePoint(0, 0)], cloDesc.DefaultValue.CurvePoints);

            var values = schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
            SosenSchemaMapper.ApplySnapshotToActiveModel(bridge, schema, values);
            Assert.Equal(0, backend.GetChannelParameter(0, 519));

            DriverSnapshot snapshot = SosenSchemaMapper.ReadCurrentSnapshot(bridge, schema, isFromLiveRead: true, reportedHardwareModelId: schema.ModelId);
            var coordinator = new WriteSafetyCoordinator();
            var proposed = new DriverSnapshot(schema.BrandId, schema.ModelId, null, values, false);
            WritePreflightReport preflight = coordinator.BuildPreflight(schema, proposed, snapshot);
            Assert.True(preflight.IsValid, string.Join("; ", preflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}")));
            Assert.Empty(preflight.Diffs);

            var tooManyPoints = Enumerable.Range(0, 17).Select(i => new CurvePoint(i * 5, 100)).ToArray();
            values["clo_curve"] = ParameterValue.FromCurve(tooManyPoints);
            Assert.Throws<ArgumentException>(() => SosenSchemaMapper.ApplySnapshotToActiveModel(bridge, schema, values));
        }
        finally
        {
            DeleteTempDirBestEffort(tempDir);
        }
    }

    [Fact]
    public void Dali824And825_Hardware0x0C00Bitmask_MatchesReadbackCleanly()
    {
        using var backend = new FakeSchemaBackend
        {
            ModelName = "SS-DALI-824",
            FileName = "DBase_N1.db",
            IsDali = true,
            Apply0x0C00MaskOn824And825 = true
        };
        backend.InitializeStandardDefaults();
        backend.SetRawParam(824, 0x0C00 * 1000);
        backend.SetRawParam(825, 0x0C2A * 1000);

        string tempDir = CreateMinimalStagedPayloadDir();
        try
        {
            using var bridge = new SosenNativeBridge(backend);
            SosenInitResult init = bridge.Initialize(tempDir);
            Assert.True(init.Success, init.ErrorMessage);
            IReadOnlyList<SosenCatalogEntry> catalog = SosenSchemaMapper.BuildCatalog(bridge, bridge.ListCatalogModels());
            DriverSchema schema = SosenSchemaMapper.BuildSchemaForModel(bridge, catalog[0]);

            ParameterDescriptor p824 = schema.Parameters.First(p => p.Key == "dali_extended_flag_824");
            ParameterDescriptor p825 = schema.Parameters.First(p => p.Key == "dali_extended_flag_825");
            Assert.Equal(0, p824.Min);
            Assert.Equal(255, p824.Max);
            Assert.Equal(1, p824.Step);
            Assert.Equal(0, p824.DefaultValue.NumberValue);
            Assert.Equal(0x2A, p825.DefaultValue.NumberValue);

            var values = schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
            values["dali_extended_flag_824"] = ParameterValue.FromNumber(0);
            values["dali_extended_flag_825"] = ParameterValue.FromNumber(77);

            SosenSchemaMapper.ApplySnapshotToActiveModel(bridge, schema, values);
            Assert.Equal(0x0C00 * 1000, backend.GetChannelParameter(0, 824));
            Assert.Equal((0x0C00 | 77) * 1000, backend.GetChannelParameter(0, 825));

            DriverSnapshot readback = SosenSchemaMapper.ReadCurrentSnapshot(bridge, schema, isFromLiveRead: true, reportedHardwareModelId: schema.ModelId);
            var coordinator = new WriteSafetyCoordinator();
            var proposed = new DriverSnapshot(schema.BrandId, schema.ModelId, null, values, false);
            WritePreflightReport preflight = coordinator.BuildPreflight(schema, proposed, readback);
            Assert.True(preflight.IsValid, string.Join("; ", preflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}")));
            Assert.Empty(preflight.Diffs);
        }
        finally
        {
            DeleteTempDirBestEffort(tempDir);
        }
    }

    [Fact]
    public void SafeBounds_And_FractionalDefaults_And_NegativeSentinels_PassPreflightAndReadback()
    {
        using var backend = new FakeSchemaBackend
        {
            ModelName = "SS-FIXED-FRAC",
            FileName = "DBase_N1.db",
            IsDali = true
        };
        backend.InitializeStandardDefaults();
        // Fixed current & voltage limits (Min == Max > 0) must stay fixed.
        backend.SetRawParam(15, 700);
        backend.SetRawParam(13, 700);
        backend.SetRawParam(16, 700);
        backend.SetRawParam(10, 48000);
        backend.SetRawParam(8, 48000);
        backend.SetRawParam(12, 48000);
        // Fractional milli values on normally integer fields + negative sentinels.
        backend.SetRawParam(108, 1500);     // 1.5
        backend.SetRawParam(204, -15500);   // -15.5
        backend.SetRawParam(702, -1000);    // -1 sentinel on thermal_mode
        backend.SetRawParam(535, 1250);     // 1.25
        backend.SetRawParam(1001, -1000);   // -1 sentinel
        backend.SetRawParam(1009, 3250);    // 3.25

        string tempDir = CreateMinimalStagedPayloadDir();
        try
        {
            using var bridge = new SosenNativeBridge(backend);
            SosenInitResult init = bridge.Initialize(tempDir);
            Assert.True(init.Success, init.ErrorMessage);
            IReadOnlyList<SosenCatalogEntry> catalog = SosenSchemaMapper.BuildCatalog(bridge, bridge.ListCatalogModels());
            DriverSchema schema = SosenSchemaMapper.BuildSchemaForModel(bridge, catalog[0]);

            ParameterDescriptor currentParam = schema.Parameters.First(p => p.Key == "output_current_ma");
            Assert.Equal(700, currentParam.Min);
            Assert.Equal(700, currentParam.Max);

            ParameterDescriptor voltageParam = schema.Parameters.First(p => p.Key == "output_voltage_v");
            Assert.Equal(48, voltageParam.Min);
            Assert.Equal(48, voltageParam.Max);

            ParameterDescriptor modeParam = schema.Parameters.First(p => p.Key == "voltage_resistance_mode");
            Assert.Equal(1.5, modeParam.DefaultValue.NumberValue);
            Assert.Null(modeParam.Step);

            ParameterDescriptor thermalMode = schema.Parameters.First(p => p.Key == "thermal_mode");
            Assert.True(thermalMode.Min <= -1);
            Assert.Equal(-1, thermalMode.DefaultValue.NumberValue);

            ParameterDescriptor startup = schema.Parameters.First(p => p.Key == "dali_startup_level");
            Assert.True(startup.Min <= -1);
            Assert.Equal(-1, startup.DefaultValue.NumberValue);

            var values = schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
            DriverSnapshot snapshot = SosenSchemaMapper.ReadCurrentSnapshot(bridge, schema, isFromLiveRead: true, reportedHardwareModelId: schema.ModelId);
            var proposed = new DriverSnapshot(schema.BrandId, schema.ModelId, null, values, false);

            var coordinator = new WriteSafetyCoordinator();
            WritePreflightReport preflight = coordinator.BuildPreflight(schema, proposed, snapshot);
            Assert.True(preflight.IsValid, string.Join("; ", preflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}")));
            Assert.Empty(preflight.Diffs);
        }
        finally
        {
            DeleteTempDirBestEffort(tempDir);
        }
    }

    private static string CreateMinimalStagedPayloadDir()
    {
        string root = Path.Combine(Path.GetTempPath(), "blp-sosen-fake-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "Config"));
        Directory.CreateDirectory(Path.Combine(root, "Library"));
        Directory.CreateDirectory(Path.Combine(root, "DllExport", "DBase"));

        File.WriteAllBytes(Path.Combine(root, "Programmer3.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "sqlite3mc.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "StdHv.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "StdLibCurl.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "Library", "feusb.dll"), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(root, "Library", "CfgSerial.dll"), "[Serial]\nBaudrate=38400\n");
        File.WriteAllText(Path.Combine(root, "Config", "Config.ini"), "[Config]\nDBaseCount=1\n");
        File.WriteAllText(Path.Combine(root, "Config", "CfgFeig.ini"), "[Config]\nRfDefault=Off\n");
        File.WriteAllBytes(Path.Combine(root, "DllExport", "DBase", "DBase_N1.db"), [0x00]);
        return root;
    }

    private static void DeleteTempDirBestEffort(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private sealed class FakeSchemaBackend : ISosenNativeBackend, IDisposable
    {
        private readonly Dictionary<int, int> _params = [];
        private readonly List<IntPtr> _ansiAllocs = [];

        public string ModelName { get; init; } = "SS-FAKE";
        public string FileName { get; init; } = "DBase_N2.db";
        public bool IsDali { get; init; }
        public bool Apply0x0C00MaskOn824And825 { get; init; }

        public void SetRawParam(int paramId, int rawValue) => _params[paramId] = rawValue;

        public void InitializeStandardDefaults()
        {
            _params[3] = 1000;
            _params[5] = 100000;
            _params[8] = 56000;
            _params[10] = 28000;
            _params[12] = 48000;
            _params[13] = 1200;
            _params[15] = 250;
            _params[16] = 750;
            _params[101] = 1000;
            _params[110] = 100000;
            _params[112] = 10000;
            _params[208] = 1000;
            _params[209] = 100000;
            _params[217] = 2000;
            _params[701] = 1000;
            _params[707] = 85000;
            _params[709] = 95000;
            _params[710] = 105000;
            _params[713] = 50000;
            if (IsDali)
            {
                _params[1001] = 255000;
                _params[1002] = 255000;
                _params[1003] = 254000;
                _params[1004] = 1000;
                _params[1009] = 3000;
                _params[1011] = 1979000;
            }
        }

        public void ConfigureNativeLibraryRoot(string normalizedRoot) { }
        public void ResetDllSearchDirectory() { }
        public void InitW(string dbaseDir, string configDir, string libraryDir) { }
        public IntPtr SdkVersion() => AllocAnsi("V02.261104");
        public void SetAdmin(int adminLevel) { }
        public void SetCallback1(SosenCallback1Delegate? callback) { }
        public void SetCaptureCallback(SosenCaptureCallbackDelegate? callback) { }
        public void SetPortTypeIndex(int portTypeIndex) { }
        public int GetPortTypeIndex() => 0;
        public void EnumPorts() { }
        public int GetPortsCount() => 0;
        public IntPtr GetPortName(int index) => IntPtr.Zero;
        public int SelectPort(int index) => 0;
        public int GetSelectPortClass() => 0;
        public int GetSelectPortIndex() => -1;
        public void SetCommSpeedIndex(int speedIndex) { }
        public int GetCommSpeedIndex() => 1;
        public void Connect() { }
        public void Disconnect() { }
        public int GuidsV3Size() => 1;
        public IntPtr GuidsV3GetMdlName(int index) => AllocAnsi(ModelName);
        public IntPtr GuidsV3GetMdlDescribe(int index) => AllocAnsi(string.Empty);
        public IntPtr GuidsV3GetFileName(int index) => AllocAnsi(FileName);
        public int GuidsV3GetPowerNamed(int index) => 100;
        public IntPtr GuidsV3GetVersion(int index) => AllocAnsi("201");
        public bool GuidsV3GetRepeat(int index) => false;
        public bool GuidsV3IsFileTypeValid(int index) => true;

        public bool GuidsV3GetTbId(int guidIndex, out uint outArg1, out uint outArg2, out uint outArg3, out uint outArg4)
        {
            outArg1 = 201;
            outArg2 = 0;
            outArg3 = 1;
            outArg4 = 4;
            return true;
        }

        public bool GuidsV3GetModelByTbId(uint val0, uint val1, uint val2, uint val3, byte[] outCatalogBuf22318)
        {
            Array.Clear(outCatalogBuf22318);
            if (IsDali)
            {
                outCatalogBuf22318[8 + 0x42f] = 1;
            }

            return true;
        }

        public void SetModel(byte[] modelBuf22310) { }

        public void GetModel(byte[] outModelBuf22310, out uint outTbId)
        {
            Array.Clear(outModelBuf22310);
            if (IsDali)
            {
                outModelBuf22310[0x42f] = 1;
            }

            outTbId = 201;
        }

        public void GetModel2(byte[] outModelBuf22310) => GetModel(outModelBuf22310, out _);
        public bool IsModelValid() => true;
        public int OpenModelFileW(string filePath) => 1;
        public bool SaveModelFile(string filePath) => true;
        public IntPtr PrepareSaveModelFileName() => AllocAnsi(ModelName);
        public void ReadLedDriver() { }
        public void WriteLedDriver() { }
        public void ReadProgrammer() { }
        public void WriteProgrammer() { }
        public void DeleteLedDriver() { }
        public void Control() { }
        public void ControlCommand(int commandCode) { }
        public int GetChannelParameter(int channel, int paramId) => _params.GetValueOrDefault(paramId, 0);
        public IntPtr GetChannelParameterStr(int channel, int paramId) => AllocAnsi(paramId == 1 ? ModelName : string.Empty);
        public uint GetChannelParameterU32(int channel, int paramId) => 0u;

        public bool SetChannelParameter(int channel, int paramId, int milliValue)
        {
            if (Apply0x0C00MaskOn824And825 && paramId is 824 or 825)
            {
                int logical = ((int)Math.Round(milliValue / 1000.0)) | 0x0C00;
                _params[paramId] = logical * 1000;
                return true;
            }

            _params[paramId] = milliValue;
            return true;
        }

        public bool IsParameterValid() => true;
        public void ReadTemperature() { }
        public void ClearTemperature() { }
        public bool PickValidNtcResistance(out double outResistance) { outResistance = 0; return false; }
        public bool PickValidNtcTemperature(out double outTemperature) { outTemperature = 0; return false; }
        public bool PickValidOtpResistance(out double outResistance) { outResistance = 0; return false; }
        public bool PickValidOtpResistanceByChannel(int channel, out double outResistance) { outResistance = 0; return false; }
        public bool PickValidOtpTemperature(out double outTemperature) { outTemperature = 0; return false; }
        public bool PickValidOtpTemperatureByChannel(int channel, out double outTemperature) { outTemperature = 0; return false; }
        public void NicksV3GetNick(byte[] outBuffer521) { }
        public IntPtr NicksV3PickTemperature(byte[] outBuf149) => IntPtr.Zero;
        public bool TransD3ToV2(byte[] srcD3Buf9225, byte[] outV2ModelBuf22310) => true;
        public bool TransD4ToV2(byte[] srcD4Buf12244, byte[] outV2ModelBuf22310) => true;
        public bool TransV11ToV2(byte[] srcV11Buf38972, byte[] outV2ModelBuf22310) => true;
        public bool TransV2ToD3(byte[] srcV2ModelBuf22310, byte[] outD3Buf9225) => true;
        public bool TransV2ToD4(byte[] srcV2ModelBuf22310, byte[] outD4Buf12244) => true;
        public bool TransV2ToV11(byte[] srcV2ModelBuf22310, byte[] outV11Buf38972) => true;

        private IntPtr AllocAnsi(string text)
        {
            IntPtr ptr = Marshal.StringToHGlobalAnsi(text);
            _ansiAllocs.Add(ptr);
            return ptr;
        }

        public void Dispose()
        {
            foreach (IntPtr ptr in _ansiAllocs)
            {
                Marshal.FreeHGlobal(ptr);
            }

            _ansiAllocs.Clear();
        }
    }
}
