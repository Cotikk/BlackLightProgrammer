using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using BlackLightProgrammer.Adapter.T4TP.Native;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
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
    public async Task T4tpIpc_ConnectAndDisconnect_EmitsCaptureFrames()
    {
        var leaseManager = new TransportLeaseManager();
        var captures = new ConcurrentQueue<CaptureFrameEntry>();

        await using var host = new AdapterProcessHost(
            CreateT4tpWorkerSpec(),
            leaseManager,
            TimeSpan.FromSeconds(90));
        host.CaptureFrameReceived += (_, entry) => captures.Enqueue(entry);

        await host.StartAsync();
        await host.ConnectAsync("COM7", TransportKind.SerialCom);
        await host.DisconnectAsync();

        var frames = captures.ToArray();
        Assert.NotEmpty(frames);
        Assert.All(frames, c => Assert.Equal("t4tp", c.BrandId));
        Assert.Contains(frames, f => f.Summary.Contains("Connected port=COM7", StringComparison.Ordinal));
        Assert.Contains(frames, f => f.Summary.Contains("Disconnected port=COM7", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T4tpAdapterServer_ProbeDriverPresence_ReturnsSerialAndModelOrAbsentCleanly()
    {
        var fakeBridge = new FakeT4tpHardwareBridge(
            new T4tpDriverIdentity(
                Gtin: "6937186127587",
                ModelId: "AM52320",
                FwVersion: "1.0",
                HwVersion: "1.0",
                SerialNumber: "987654321012345"));

        var requests = new StringBuilder()
            .AppendLine("BLP-RPC:{\"id\":\"1\",\"method\":\"adapter.connect\",\"params\":{\"portId\":\"COM7\",\"transportKind\":\"SerialCom\"}}")
            .AppendLine("BLP-RPC:{\"id\":\"2\",\"method\":\"adapter.probeDriverPresence\",\"params\":{\"modelId\":\"AM52320\"}}")
            .AppendLine("BLP-RPC:{\"id\":\"3\",\"method\":\"adapter.probeDriverPresence\",\"params\":{\"modelId\":\"AM52320\"}}")
            .AppendLine("BLP-RPC:{\"id\":\"4\",\"method\":\"adapter.disconnect\",\"params\":{}}")
            .ToString();

        using var input = new StringReader(requests);
        var outputSb = new StringBuilder();
        await using var output = new StringWriter(outputSb);
        var channel = new JsonRpcLineChannel(input, output);

        await using (var server = new T4tpAdapterServer(channel, (_, _) => fakeBridge))
        {
            await server.RunAsync();
        }

        var responses = outputSb.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(JsonRpcLineChannel.ProtocolPrefix, StringComparison.Ordinal))
            .Select(line => JsonDocument.Parse(line[JsonRpcLineChannel.ProtocolPrefix.Length..]))
            .Where(doc => doc.RootElement.TryGetProperty("id", out _))
            .ToDictionary(doc => doc.RootElement.GetProperty("id").GetString()!);

        try
        {
            var probe1 = responses["2"].RootElement.GetProperty("result").Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
            Assert.True(probe1.IsPresent);
            Assert.Equal("t4tp", probe1.BrandId);
            Assert.Equal("AM52320", probe1.ModelId, ignoreCase: true);
            Assert.Equal("987654321012345", probe1.UniqueId);
            Assert.Equal(DriverIdentityCapability.HardwareSerial, probe1.IdentityCapability);

            var probe2 = responses["3"].RootElement.GetProperty("result").Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
            Assert.False(probe2.IsPresent);
        }
        finally
        {
            foreach (var doc in responses.Values)
            {
                doc.Dispose();
            }
        }
    }

    private sealed class FakeT4tpHardwareBridge(T4tpDriverIdentity firstIdentity) : IT4tpHardwareBridge
    {
        private int _calls;

        public string ApiVersion => "4.6.7.331";

        public IReadOnlyList<DevicePortInfo> DiscoverInterfaces() => Array.Empty<DevicePortInfo>();

        public Task<T4tpDriverIdentity> ReadDriverInfoAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
        {
            _calls++;
            if (_calls == 1)
            {
                return Task.FromResult(firstIdentity);
            }

            throw new InvalidOperationException("No ECG connected");
        }

        public Task<byte[]> ReadbackDriverAsync(T4tpResolvedInterface iface, CancellationToken ct = default) =>
            Task.FromResult(Array.Empty<byte>());

        public Task<T4tpProgramResult> ProgramFileAsync(
            string osrtupPath,
            T4tpResolvedInterface iface,
            bool allowFamilyProgramming,
            Action<int, string>? onProgress = null,
            CancellationToken ct = default) =>
            Task.FromResult(new T4tpProgramResult(0, "OK", true));

        public void Dispose()
        {
        }
    }
}
