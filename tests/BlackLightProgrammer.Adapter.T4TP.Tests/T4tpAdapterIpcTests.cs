using System.Collections.Concurrent;
using System.IO;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Adapter.T4TP.Tests;

[Collection("T4tpOnPrem")]
public class T4tpAdapterIpcTests
{
    private static AdapterLaunchSpec CreateT4tpWorkerSpec()
    {
        var paths = T4tpPayloadLocator.Resolve();
        var workerExe = Path.Combine(AppContext.BaseDirectory, "BlackLightProgrammer.Adapter.T4TP.exe");
        if (!File.Exists(workerExe))
        {
            throw new FileNotFoundException($"T4TP adapter worker executable not found: '{workerExe}'.", workerExe);
        }

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["T4TP_VENDOR_ROOT"] = paths.RootDir
        };

        return new AdapterLaunchSpec(
            BrandId: "t4tp",
            ExecutablePath: workerExe,
            Arguments: string.Empty,
            WorkingDirectory: AppContext.BaseDirectory,
            Environment: env);
    }

    private static string FindRepoSamplePath(string relativePath)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i <= 8 && current is not null; i++, current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"Sample file not found: '{relativePath}'.");
    }

    [Fact]
    public async Task T4tpIpc_CapabilitiesAndCatalog_Returns1200PlusModels()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateT4tpWorkerSpec(),
            leaseManager,
            TimeSpan.FromSeconds(90));

        await host.StartAsync();

        var caps = await host.GetCapabilitiesAsync();
        Assert.Equal("t4tp", caps.BrandId);
        Assert.True(caps.SupportsVendorFileImport);
        Assert.True(caps.SupportsVendorFileExport);
        Assert.True(caps.SupportsDriverReadWrite);
        Assert.True(caps.SupportsProgrammerMemory);
        Assert.True(caps.VerifiesDuringWrite);
        Assert.Contains(".osrtup", caps.VendorFileExtensions);
        Assert.Contains(".osrtur", caps.VendorFileExtensions);

        var models = await host.ListModelsAsync();
        Assert.True(models.Count > 1200, $"Expected > 1200 models, got {models.Count}");
        Assert.Contains(models, m => string.Equals(m.ModelId, "AM52320", StringComparison.OrdinalIgnoreCase));

        var schema = await host.GetModelSchemaAsync("AM52320");
        Assert.Contains(schema.Parameters, p => p.Key == "cur.0");
        Assert.Contains(schema.Parameters, p => p.Key == "opmode");
    }

    [Fact]
    public async Task T4tpIpc_ImportAndExport600mASample_RoundTripsThroughJsonRpc()
    {
        var leaseManager = new TransportLeaseManager();
        var samplePath = FindRepoSamplePath(Path.Combine("vendors", "samples", "t4tp", "600mA.osrtup"));
        var tempOut = Path.Combine(Path.GetTempPath(), $"blp-t4tp-ipc-{Guid.NewGuid():N}.osrtup");

        await using var host = new AdapterProcessHost(
            CreateT4tpWorkerSpec(),
            leaseManager,
            TimeSpan.FromSeconds(90));
        try
        {
            await host.StartAsync();

            var imported = await host.ImportVendorFileAsync(samplePath);
            Assert.Equal("AM52320", imported.ModelId, ignoreCase: true);
            Assert.Equal(600, imported.Snapshot.Values["cur.0"].NumberValue);

            var modifiedValues = new Dictionary<string, ParameterValue>(imported.Snapshot.Values, StringComparer.OrdinalIgnoreCase)
            {
                ["cur.0"] = ParameterValue.FromNumber(650)
            };
            var modifiedSnapshot = imported.Snapshot with { Values = modifiedValues };

            await host.ExportVendorFileAsync(tempOut, modifiedSnapshot);
            Assert.True(File.Exists(tempOut));

            var reimported = await host.ImportVendorFileAsync(tempOut);
            Assert.Equal(650, reimported.Snapshot.Values["cur.0"].NumberValue);
        }
        finally
        {
            if (File.Exists(tempOut))
            {
                File.Delete(tempOut);
            }
        }
    }

    [Fact]
    public async Task T4tpIpc_DryRunConnectReadAndWriteDriverAndProgrammer_EmitsCaptureFrames()
    {
        var leaseManager = new TransportLeaseManager();
        var captures = new ConcurrentQueue<CaptureFrameEntry>();

        await using var host = new AdapterProcessHost(
            CreateT4tpWorkerSpec(),
            leaseManager,
            TimeSpan.FromSeconds(90));
        host.CaptureFrameReceived += (_, entry) => captures.Enqueue(entry);

        await host.StartAsync();
        await host.ConnectAsync("COM7", TransportKind.SerialCom, dryRun: true);

        var initial = await host.ReadDriverAsync("AM52320");
        Assert.Equal("AM52320", initial.ModelId, ignoreCase: true);
        Assert.True(initial.IsFromLiveRead);

        var updatedValues = new Dictionary<string, ParameterValue>(initial.Values, StringComparer.OrdinalIgnoreCase)
        {
            ["cur.0"] = ParameterValue.FromNumber(820)
        };
        var updatedSnapshot = initial with { Values = updatedValues, IsFromLiveRead = false };

        await host.WriteDriverAsync(updatedSnapshot, dryRun: true);
        var readBackDriver = await host.ReadDriverAsync("AM52320");
        Assert.Equal(820, readBackDriver.Values["cur.0"].NumberValue);

        await host.WriteProgrammerAsync(updatedSnapshot, dryRun: true);
        var readBackProg = await host.ReadProgrammerAsync("AM52320");
        Assert.Equal(820, readBackProg.Values["cur.0"].NumberValue);

        await host.DisconnectAsync();

        Assert.NotEmpty(captures);
        Assert.All(captures, c => Assert.Equal("t4tp", c.BrandId));
    }
}
