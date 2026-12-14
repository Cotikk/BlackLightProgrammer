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
    public async Task MultiProgIpc_DryRunReadWriteAndIniExportImport_WorksEndToEnd()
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
            await host.ConnectAsync("COM99", TransportKind.SerialCom, dryRun: true);

            var readSnapshot = await host.ReadDriverAsync("EUM-150S105D(G/T/B/F/E)");
            Assert.Equal("multiprog", readSnapshot.BrandId);
            Assert.Equal("EUM-150S105D(G/T/B/F/E)", readSnapshot.ModelId);
            Assert.True(readSnapshot.IsFromLiveRead);

            var updated = new Dictionary<string, ParameterValue>(readSnapshot.Values, StringComparer.OrdinalIgnoreCase)
            {
                ["output_current_ma"] = ParameterValue.FromNumber(900)
            };
            var writeSnapshot = readSnapshot with { Values = updated };

            await host.WriteDriverAsync(writeSnapshot, dryRun: true);

            var readBack = await host.ReadDriverAsync("EUM-150S105D(G/T/B/F/E)");
            Assert.Equal(900, readBack.Values["output_current_ma"].NumberValue);

            await host.ExportVendorFileAsync(tempIni, writeSnapshot);
            Assert.True(File.Exists(tempIni));

            var imported = await host.ImportVendorFileAsync(tempIni);
            Assert.Equal("EUM-150S105D(G/T/B/F/E)", imported.ModelId);
            Assert.Equal(900, imported.Snapshot.Values["output_current_ma"].NumberValue);

            await host.DisconnectAsync();

            Assert.Contains(captured, f => f.Summary.Contains("Connected port=COM99", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(captured, f => f.Summary.Contains("Dry-Run WriteDriver", StringComparison.OrdinalIgnoreCase));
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
