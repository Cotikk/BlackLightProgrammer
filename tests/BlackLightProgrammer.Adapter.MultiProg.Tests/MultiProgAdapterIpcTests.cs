using System.Collections.Concurrent;
using System.IO;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Adapter.MultiProg.Tests;

public class MultiProgAdapterIpcTests
{
    private static AdapterLaunchSpec CreateMultiProgWorkerSpec()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var workerExe = Path.Combine(AppContext.BaseDirectory, "BlackLightProgrammer.Adapter.MultiProg.exe");
        if (!File.Exists(workerExe))
        {
            throw new FileNotFoundException($"MultiProg adapter worker executable not found: '{workerExe}'.", workerExe);
        }

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MULTIPROG_VENDOR_ROOT"] = paths.RootDir
        };

        return new AdapterLaunchSpec(
            BrandId: "multiprog",
            ExecutablePath: workerExe,
            Arguments: string.Empty,
            WorkingDirectory: AppContext.BaseDirectory,
            Environment: env);
    }

    [Fact]
    public async Task MultiProgIpc_CapabilitiesAndCatalog_Returns800PlusModels()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateMultiProgWorkerSpec(),
            leaseManager,
            TimeSpan.FromSeconds(60));

        await host.StartAsync();

        var caps = await host.GetCapabilitiesAsync();
        Assert.Equal("multiprog", caps.BrandId);
        Assert.True(caps.SupportsDriverReadWrite);
        Assert.False(caps.SupportsProgrammerMemory);
        Assert.True(caps.SupportsReadbackVerify);
        Assert.True(caps.SupportsVendorFileImport);
        Assert.True(caps.SupportsVendorFileExport);
        Assert.Equal([".ini"], caps.VendorFileExtensions);

        var models = await host.ListModelsAsync();
        Assert.True(models.Count > 500, $"Expected > 500 models, got {models.Count}");
        Assert.Contains(models, m => string.Equals(m.ModelId, "EUM-075S105D(G/T/B/F/E)", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(models, m => string.Equals(m.ModelId, "EUM-150S105D(G/T/B/F/E)", StringComparison.OrdinalIgnoreCase));

        var schema = await host.GetModelSchemaAsync("EUM-150S105D(G/T/B/F/E)");
        Assert.Contains(schema.Parameters, p => p.Key == "output_current_ma");
        Assert.Contains(schema.Parameters, p => p.Key == "output_voltage_v");
        Assert.Contains(schema.Parameters, p => p.Key == "rated_power_w");
    }

    [Fact]
    public async Task MultiProgIpc_IniExportImportAndConnectDisconnect_WorksEndToEnd()
    {
        var leaseManager = new TransportLeaseManager();
        var captured = new ConcurrentQueue<CaptureFrameEntry>();
        var tempIni = Path.Combine(Path.GetTempPath(), $"blp-multiprog-ipc-{Guid.NewGuid():N}.ini");

        await using var host = new AdapterProcessHost(
            CreateMultiProgWorkerSpec(),
            leaseManager,
            TimeSpan.FromSeconds(60));
        host.CaptureFrameReceived += (_, frame) => captured.Enqueue(frame);

        try
        {
            await host.StartAsync();
            await host.ConnectAsync("COM99", TransportKind.SerialCom);

            var targetModelId = "EUM-150S105D(G/T/B/F/E)";
            var schema = await host.GetModelSchemaAsync(targetModelId);
            Assert.Equal("multiprog", schema.BrandId);
            Assert.Equal(targetModelId, schema.ModelId);

            var updated = schema.Parameters.ToDictionary(
                p => p.Key,
                p => p.DefaultValue,
                StringComparer.OrdinalIgnoreCase);
            updated["output_current_ma"] = ParameterValue.FromNumber(900);

            var writeSnapshot = new DriverSnapshot(
                BrandId: "multiprog",
                ModelId: targetModelId,
                ReportedHardwareModelId: targetModelId,
                Values: updated,
                IsFromLiveRead: false);

            await host.ExportVendorFileAsync(tempIni, writeSnapshot);
            Assert.True(File.Exists(tempIni));

            var imported = await host.ImportVendorFileAsync(tempIni);
            Assert.Equal(targetModelId, imported.ModelId);
            Assert.Equal(900, imported.Snapshot.Values["output_current_ma"].NumberValue);

            await host.DisconnectAsync();

            Assert.Contains(captured, f => f.Summary.Contains("Connected port=COM99", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(captured, f => f.Summary.Contains("Exported MultiProg INI", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (File.Exists(tempIni))
            {
                File.Delete(tempIni);
            }
        }
    }
}
