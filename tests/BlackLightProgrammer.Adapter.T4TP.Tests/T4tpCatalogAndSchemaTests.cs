using System.IO;
using BlackLightProgrammer.Adapter.T4TP.Mapping;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Adapter.T4TP.Tests;

public class T4tpCatalogAndSchemaTests
{
    [Fact]
    public void LoadAll_ReadsRealDdStoreDatabase_ReturnsOver1200UniqueModels()
    {
        var paths = T4tpPayloadLocator.Resolve();

        var entries = T4tpCatalogStore.LoadAll(paths.DatabasePath, paths.FeaDir);

        Assert.True(entries.Count > 1200, $"Expected > 1200 models, got {entries.Count}");
        var uniqueIds = new HashSet<string>(entries.Select(e => e.ModelId), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(entries.Count, uniqueIds.Count);

        var am52320 = Assert.Single(entries, e => string.Equals(e.ModelId, "AM52320", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("am52320.xml", am52320.XmlRef, ignoreCase: true);
        Assert.Contains(TransportKind.SerialCom, am52320.SupportedTransports);

        var summary = T4tpCatalogStore.ToModelSummary(am52320);
        Assert.Equal(am52320.DeviceTypeName, summary.ModelName);
        Assert.DoesNotContain("—", summary.ModelName, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSchema_Am52320_ParsesOperatingModesCurrentAndMultiplierLimits()
    {
        var paths = T4tpPayloadLocator.Resolve();
        var entries = T4tpCatalogStore.LoadAll(paths.DatabasePath, paths.FeaDir);
        var am52320 = entries.Single(e => string.Equals(e.ModelId, "AM52320", StringComparison.OrdinalIgnoreCase));

        var parsed = T4tpFeaSchemaMapper.BuildSchema(am52320, Path.Combine(paths.FeaDir, am52320.FeaFileName));
        Assert.Equal(am52320.DeviceTypeName, parsed.Schema.ModelName);

        var cur0 = parsed.Schema.Parameters.Single(p => p.Key == "cur.0");
        Assert.Equal(ParameterKind.Numeric, cur0.Kind);
        Assert.Equal(70, cur0.Min);
        Assert.Equal(1050, cur0.Max);
        Assert.Equal(700, cur0.DefaultValue.NumberValue);
        Assert.Equal("mA", cur0.Unit);

        var curU0 = parsed.Schema.Parameters.Single(p => p.Key == "cur.u0");
        Assert.Equal(ParameterKind.Numeric, curU0.Kind);
        Assert.Equal(72, curU0.Min);
        Assert.Equal(214, curU0.Max);
        Assert.Equal("V", curU0.Unit);
        Assert.Equal(0.1, parsed.PropertiesByKey["cur.u0"].Multiplier);

        var opMode = parsed.Schema.Parameters.Single(p => p.Key == "opmode");
        Assert.Equal(ParameterKind.Enum, opMode.Kind);
        Assert.NotNull(opMode.EnumOptions);
        Assert.Contains("Adjustable Dimming", opMode.EnumOptions!);
        Assert.Contains("PWM Dimming", opMode.EnumOptions!);
        Assert.Contains("AstroDIM(Timer)", opMode.EnumOptions!);
        Assert.Contains("AstroDIM(Timer)+Override", opMode.EnumOptions!);

        var defaultSnapshot = new DriverSnapshot(
            BrandId: "t4tp",
            ModelId: parsed.Schema.ModelId,
            ReportedHardwareModelId: null,
            Values: parsed.Schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue),
            IsFromLiveRead: false);
        var preflight = new WriteSafetyCoordinator().BuildPreflight(parsed.Schema, defaultSnapshot, liveReadBaseline: null);
        Assert.True(preflight.IsValid, string.Join("; ", preflight.ValidationIssues.Select(i => i.Message)));
    }

    [Fact]
    public void BuildSchema_145000_ParsesDaliAndNfcDriverWithClmCurve()
    {
        var paths = T4tpPayloadLocator.Resolve();
        var entries = T4tpCatalogStore.LoadAll(paths.DatabasePath, paths.FeaDir);
        var entry = entries.First(e => string.Equals(e.FeaFileName, "145000.fea", StringComparison.OrdinalIgnoreCase));

        var parsed = T4tpFeaSchemaMapper.BuildSchema(entry, Path.Combine(paths.FeaDir, entry.FeaFileName));

        var curU0 = parsed.Schema.Parameters.Single(p => p.Key == "cur.u0");
        Assert.Equal(ParameterKind.ReadOnly, curU0.Kind);
        Assert.True(curU0.ReadOnly);
        Assert.Contains(parsed.Schema.Parameters, p => p.Key == "clm.t1");
        Assert.Contains(parsed.Schema.Parameters, p => p.Key == "clm.l1");

        var defaultSnapshot = new DriverSnapshot(
            BrandId: "t4tp",
            ModelId: parsed.Schema.ModelId,
            ReportedHardwareModelId: null,
            Values: parsed.Schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue),
            IsFromLiveRead: false);
        var preflight = new WriteSafetyCoordinator().BuildPreflight(parsed.Schema, defaultSnapshot, liveReadBaseline: null);
        Assert.True(preflight.IsValid, string.Join("; ", preflight.ValidationIssues.Select(i => i.Message)));
    }
}
