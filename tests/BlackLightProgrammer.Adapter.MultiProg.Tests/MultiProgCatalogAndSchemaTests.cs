using BlackLightProgrammer.Adapter.MultiProg.Mapping;
using Xunit;

namespace BlackLightProgrammer.Adapter.MultiProg.Tests;

public class MultiProgCatalogAndSchemaTests
{
    [Fact]
    public void CatalogStore_Loads800PlusModelsIncludingEumSeriesAndExactIdentityHex()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var store = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);

        Assert.True(store.Models.Count > 500, $"Expected > 500 models, got {store.Models.Count}.");
        Assert.True(store.IntTempTable.Count > 100, $"Expected > 100 INTTemInfo points, got {store.IntTempTable.Count}.");

        Assert.True(store.ByModelId.TryGetValue("EUM-075S105D(G/T/B/F/E)", out var eum075));
        Assert.Equal("ConstantPower", eum075!.Family);
        Assert.Equal(75, eum075.PowerW);
        Assert.Equal(1.05, eum075.MaxCurrentA, 3);
        Assert.Equal("0E484B0069", eum075.IdentityHex);
        Assert.Equal("NV", eum075.CpuChip);

        Assert.True(store.ByModelId.TryGetValue("EUM-150S105D(G/T/B/F/E)", out var eum150));
        Assert.Equal("0E48960069", eum150!.IdentityHex);

        Assert.Contains(store.Models, m =>
            string.Equals(m.Family, "DaliConstantPower", StringComparison.OrdinalIgnoreCase) &&
            m.ModelName.StartsWith("EUM-", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SchemaBuilder_EumModels_ExposeOperatingWindowDimmingThermalAndEol()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var store = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);

        var eum150D = store.ByModelId["EUM-150S105D(G/T/B/F/E)"];
        var schemaD = MultiProgSchemaBuilder.BuildSchema(eum150D);

        Assert.Equal("multiprog", schemaD.BrandId);
        Assert.Contains(schemaD.Parameters, p => p.Key == MultiProgSchemaBuilder.KeyOutputCurrentMa && !p.ReadOnly);
        Assert.Contains(schemaD.Parameters, p => p.Key == MultiProgSchemaBuilder.KeyOutputVoltageV);
        Assert.Contains(schemaD.Parameters, p => p.Key == "rated_power_w" && p.DefaultValue.NumberValue == 150);
        Assert.Contains(schemaD.Parameters, p => p.Key == "output_current_min_ma");
        Assert.Contains(schemaD.Parameters, p => p.Key == "output_current_max_ma");
        Assert.Contains(schemaD.Parameters, p => p.Key == "output_voltage_min_v");
        Assert.Contains(schemaD.Parameters, p => p.Key == "output_voltage_max_v");
        Assert.Contains(schemaD.Parameters, p => p.Key == MultiProgSchemaBuilder.KeyDimmingMode);
        Assert.Contains(schemaD.Parameters, p => p.Key == MultiProgSchemaBuilder.KeyMinDimLevelPct);
        Assert.Contains(schemaD.Parameters, p => p.Key == MultiProgSchemaBuilder.KeyDimmingLogic);
        Assert.Contains(schemaD.Parameters, p => p.Key == MultiProgSchemaBuilder.KeyOtpIntTriggerC);
        Assert.Contains(schemaD.Parameters, p => p.Key == MultiProgSchemaBuilder.KeyHardwareIdentityHex);

        var eum150M = store.ByModelId["EUM-150S105M(G/T/B)"];
        var schemaM = MultiProgSchemaBuilder.BuildSchema(eum150M);
        Assert.Contains(schemaM.Parameters, p => p.Key == MultiProgSchemaBuilder.KeyEolEnabled);
    }
}
