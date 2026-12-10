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

        IReadOnlyList<SosenCatalogEntry> catalog = SosenSchemaMapper.BuildCatalog(rawModels);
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
        Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_dmid");
        Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_ddid");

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
}
