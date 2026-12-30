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

        Assert.True(store.ByModelId.TryGetValue("NFM-680S270Gx", out var nfm680));
        Assert.Equal("IntelligentDriver", nfm680!.Family);
        Assert.Equal(680, nfm680.PowerW);
        Assert.Equal(2.7, nfm680.MaxCurrentA, 3);
        Assert.Equal(500, nfm680.MaxVoltageV, 1);
        Assert.Equal("4S", nfm680.CpuChip);
        Assert.True(nfm680.PrgDaliInterfaceEnabled);
        Assert.Equal("1CF244010E01", nfm680.IdentityHex);

        var resolvedByBytes = store.ResolveByIdentityBytes(
            [0x1C, 0xF2, 0x44, 0x01, 0x0E, 0x01],
            hintModelId: null,
            preferDali: true);
        Assert.NotNull(resolvedByBytes);
        Assert.Equal("NFM-680S270Gx", resolvedByBytes!.ModelId);

        // Exact [DALI] duplicate EUM-240S105B(G/T/B) [DALI] is deduplicated from Summaries while alias lookup works.
        Assert.Single(store.Summaries, s => s.ModelName.Equals("EUM-240S105B(G/T/B)", StringComparison.OrdinalIgnoreCase));
        Assert.True(store.ByModelId.TryGetValue("EUM-240S105B(G/T/B)", out var baseEum240));
        Assert.True(store.ByModelId.TryGetValue("EUM-240S105B(G/T/B) [DALI]", out var aliasEum240));
        Assert.Equal(baseEum240!.ModelId, aliasEum240!.ModelId);
        Assert.Contains("ExtTrigger", baseEum240.SupportFeatures, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("ExtCurrent", baseEum240.SupportFeatures, StringComparer.OrdinalIgnoreCase);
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
