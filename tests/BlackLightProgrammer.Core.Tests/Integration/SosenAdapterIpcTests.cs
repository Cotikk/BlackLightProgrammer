using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Integration;

public sealed class SosenAdapterIpcTests
{
    private static string ResolveRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && current is not null; i++, current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "BlackLightProgrammer.sln")))
            {
                return current.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            $"Could not locate BlackLightProgrammer.sln above '{AppContext.BaseDirectory}'.");
    }

    private static string ResolveSosenWorkerExe(string repoRoot)
    {
        bool isReleaseBuild = AppContext.BaseDirectory.Contains(
            $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase);

        string[] configs = isReleaseBuild ? ["Release", "Debug"] : ["Debug", "Release"];
        foreach (string config in configs)
        {
            string candidate = Path.Combine(
                repoRoot,
                "src",
                "BlackLightProgrammer.Adapter.Sosen",
                "bin",
                config,
                "net8.0",
                "win-x86",
                "BlackLightProgrammer.Adapter.Sosen.exe");

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException(
            "Compiled 32-bit BlackLightProgrammer.Adapter.Sosen.exe was not found under Debug or Release win-x86 outputs.");
    }

    private static AdapterLaunchSpec CreateSosenLaunchSpec()
    {
        string repoRoot = ResolveRepoRoot();
        string workerExe = ResolveSosenWorkerExe(repoRoot);
        string vendorRoot = Path.Combine(repoRoot, "vendors", "sosen");
        if (!File.Exists(Path.Combine(vendorRoot, "Programmer3.dll")))
        {
            throw new DirectoryNotFoundException(
                $"Staged Sosen vendor payload not found under '{vendorRoot}'. Run scripts/stage-sosen-vendor.ps1 first.");
        }

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SOSEN_VENDOR_ROOT"] = vendorRoot
        };

        string? dotnetX86 = Environment.GetEnvironmentVariable("DOTNET_ROOT_X86");
        if (string.IsNullOrWhiteSpace(dotnetX86))
        {
            string localX86 = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft",
                "dotnet-x86");
            if (Directory.Exists(localX86))
            {
                dotnetX86 = localX86;
            }
        }

        if (!string.IsNullOrWhiteSpace(dotnetX86))
        {
            env["DOTNET_ROOT_X86"] = dotnetX86;
            env["DOTNET_ROOT(x86)"] = dotnetX86;
        }

        return new AdapterLaunchSpec(
            BrandId: "sosen",
            ExecutablePath: workerExe,
            Arguments: string.Empty,
            WorkingDirectory: Path.GetDirectoryName(workerExe),
            Environment: env);
    }

    [Fact]
    public async Task Win64Host_To_Win86SosenWorker_LoadsCapabilitiesModelsAndDryRunWrite()
    {
        Assert.Equal(Architecture.X64, RuntimeInformation.ProcessArchitecture);

        AdapterLaunchSpec spec = CreateSosenLaunchSpec();
        var leaseManager = new TransportLeaseManager();
        var capturedFrames = new ConcurrentQueue<CaptureFrameEntry>();

        await using (var host = new AdapterProcessHost(spec, leaseManager, TimeSpan.FromSeconds(60)))
        {
            host.CaptureFrameReceived += (_, frame) => capturedFrames.Enqueue(frame);

            await host.StartAsync();
            Assert.True(host.IsRunning);

            // Capabilities must respond quickly without waiting on ~15s native catalog init.
            var capsWatch = Stopwatch.StartNew();
            AdapterCapabilities caps = await host.GetCapabilitiesAsync();
            capsWatch.Stop();
            Assert.True(capsWatch.Elapsed < TimeSpan.FromSeconds(5), $"adapter.getCapabilities took {capsWatch.ElapsedMilliseconds}ms");
            Assert.Equal("sosen", caps.BrandId);
            Assert.Contains(TransportKind.SerialCom, caps.Transports);
            Assert.Contains(TransportKind.FeigNfc, caps.Transports);
            Assert.Contains(TransportKind.DaliBus, caps.Transports);
            Assert.True(caps.SupportsDriverReadWrite);
            Assert.True(caps.SupportsProgrammerMemory);
            Assert.True(caps.SupportsReadbackVerify);
            Assert.True(caps.SupportsVendorFileImport);
            Assert.True(caps.SupportsVendorFileExport);
            Assert.True(caps.SupportsRawCapture);
            Assert.Equal(".dbo", caps.VendorFileExtensions[0]);
            Assert.Contains(".db", caps.VendorFileExtensions);
            Assert.Contains(".ssl", caps.VendorFileExtensions);
            Assert.Contains(".mdl", caps.VendorFileExtensions);

            IReadOnlyList<DriverModelSummary> models = await host.ListModelsAsync();
            Assert.NotEmpty(models);
            Assert.Contains(models, m => m.SupportedTransports.Contains(TransportKind.DaliBus));

            var uniqueModelIds = new HashSet<string>(models.Select(m => m.ModelId), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(models.Count, uniqueModelIds.Count);

            // Port listing without attached hardware must succeed cleanly (may return 0 or more OS ports).
            IReadOnlyList<DevicePortInfo> ports = await host.ListPortsAsync();
            Assert.NotNull(ports);

            DriverSchema schema = await host.GetModelSchemaAsync("SS-15GA-E62D(DE)");
            Assert.Equal("sosen", schema.BrandId);
            Assert.Equal("SS-15GA-E62D(DE)", schema.ModelId);
            Assert.DoesNotContain(TransportKind.DaliBus, schema.SupportedTransports);
            Assert.Contains(schema.Parameters, p => p.Key == "output_current_ma" && p.Group == "Output");
            Assert.Contains(schema.Parameters, p => p.Group == "Dimming");
            Assert.Contains(schema.Parameters, p => p.Group == "Timer Dimming");
            Assert.Contains(schema.Parameters, p => p.Key == "timer_stage_1_cct_k");
            Assert.Contains(schema.Parameters, p => p.Group == "Thermal Protection");
            Assert.Contains(schema.Parameters, p => p.Group == "CLO");
            Assert.DoesNotContain(schema.Parameters, p => p.Group == "DALI");

            DriverSchema daliSchema = await host.GetModelSchemaAsync("SS-680NP-M500M");
            Assert.Contains(TransportKind.DaliBus, daliSchema.SupportedTransports);
            Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_short_address");
            Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_min_level_increasing");
            Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_min_level_decreasing");
            Assert.Contains(daliSchema.Parameters, p => p.Group == "DALI" && p.Key == "dali_output_response_time_level");

            // Connect in Dry-Run mode (must touch zero hardware ports).
            await leaseManager.AcquireAsync(
                brandId: "sosen",
                portId: "DRYRUN-COM1",
                kind: TransportKind.SerialCom,
                disconnectActiveAsync: _ => Task.CompletedTask);

            await host.ConnectAsync("DRYRUN-COM1", TransportKind.SerialCom, dryRun: true);
            Assert.Contains(capturedFrames.ToArray(), f => f.Direction == CaptureDirection.Info && f.BrandId == "sosen");

            ParameterDescriptor currentDesc = schema.Parameters.First(p => p.Key == "output_current_ma");
            double initialMa = currentDesc.DefaultValue.NumberValue!.Value;
            double minMa = currentDesc.Min ?? 100;
            double maxMa = currentDesc.Max ?? 400;
            double targetMa = Math.Abs(initialMa - minMa) >= 10 ? minMa : maxMa;

            var proposedValues = schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
            proposedValues["output_current_ma"] = ParameterValue.FromNumber(targetMa);
            var proposedSnapshot = new DriverSnapshot(
                BrandId: "sosen",
                ModelId: schema.ModelId,
                ReportedHardwareModelId: null,
                Values: proposedValues,
                IsFromLiveRead: false);

            var coordinator = new WriteSafetyCoordinator();
            WriteExecutionResult safetyDryRun = await coordinator.ExecuteWriteAsync(
                client: host,
                schema: schema,
                proposed: proposedSnapshot,
                liveReadBaseline: null,
                dryRun: true,
                forceModelMismatchOverride: false);

            Assert.True(safetyDryRun.Succeeded, safetyDryRun.ErrorMessage);
            Assert.True(safetyDryRun.WasDryRun);

            // Also verify DALI model defaults + modified 824 register & 1005 level pass WriteSafetyCoordinator end-to-end across IPC.
            var daliValues = daliSchema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
            daliValues["dali_extended_flag_824"] = ParameterValue.FromNumber(42);
            daliValues["dali_min_level_increasing"] = ParameterValue.FromNumber(10);
            var proposedDali = new DriverSnapshot(
                BrandId: "sosen",
                ModelId: daliSchema.ModelId,
                ReportedHardwareModelId: null,
                Values: daliValues,
                IsFromLiveRead: false);

            WriteExecutionResult daliSafetyDryRun = await coordinator.ExecuteWriteAsync(
                client: host,
                schema: daliSchema,
                proposed: proposedDali,
                liveReadBaseline: null,
                dryRun: true,
                forceModelMismatchOverride: false);
            Assert.True(daliSafetyDryRun.Succeeded, daliSafetyDryRun.ErrorMessage);
            Assert.True(daliSafetyDryRun.WasDryRun);

            while (capturedFrames.TryDequeue(out _))
            {
            }

            // Direct worker dryRun write must emit simulated TX/RX capture frames without calling hardware writes.
            await host.WriteDriverAsync(proposedSnapshot, dryRun: true);
            CaptureFrameEntry[] dryRunFrames = capturedFrames.ToArray();
            Assert.Contains(dryRunFrames, f => f.Direction == CaptureDirection.Tx && !string.IsNullOrWhiteSpace(f.HexPayload));
            Assert.Contains(dryRunFrames, f => f.Direction == CaptureDirection.Rx && !string.IsNullOrWhiteSpace(f.HexPayload));

            DriverSnapshot dryDriverReadback = await host.ReadDriverAsync(schema.ModelId);
            Assert.Equal(targetMa, dryDriverReadback.Values["output_current_ma"].NumberValue);

            await host.WriteProgrammerAsync(proposedSnapshot, dryRun: true);
            DriverSnapshot dryProgrammerReadback = await host.ReadProgrammerAsync(schema.ModelId);
            Assert.Equal(targetMa, dryProgrammerReadback.Values["output_current_ma"].NumberValue);

            // Vendor file export & import round-trip (.dbo) across x64 <-> x86 IPC.
            string tempDbo = Path.Combine(Path.GetTempPath(), $"blp-sosen-ipc-{Guid.NewGuid():N}.dbo");
            try
            {
                await host.ExportVendorFileAsync(tempDbo, proposedSnapshot);
                Assert.True(File.Exists(tempDbo));

                VendorFileData imported = await host.ImportVendorFileAsync(tempDbo);
                Assert.Equal("sosen", imported.BrandId);
                Assert.Equal(schema.ModelId, imported.ModelId);
                Assert.Equal(targetMa, imported.Snapshot.Values["output_current_ma"].NumberValue);

                // Calling GetModelSchemaAsync after ImportVendorFileAsync (which prepends to GuidsV3) must still return factory defaults.
                DriverSchema postImportSchema = await host.GetModelSchemaAsync(schema.ModelId);
                Assert.Equal(initialMa, postImportSchema.Parameters.First(p => p.Key == "output_current_ma").DefaultValue.NumberValue);
            }
            finally
            {
                if (File.Exists(tempDbo))
                {
                    File.Delete(tempDbo);
                }
            }

            // Unknown model request returns AdapterRpcException without crashing worker.
            var rpcEx = await Assert.ThrowsAsync<AdapterRpcException>(
                () => host.GetModelSchemaAsync("NON-EXISTENT-SOSEN-MODEL-9999"));
            Assert.NotEqual(0, rpcEx.ErrorCode);
            Assert.True(host.IsRunning);

            await host.DisconnectAsync();

            // Missing hardware port on live connect returns AdapterRpcException without crashing worker.
            var portEx = await Assert.ThrowsAsync<AdapterRpcException>(
                () => host.ConnectAsync("COM_NONEXISTENT_999", TransportKind.SerialCom, dryRun: false));
            Assert.NotEqual(0, portEx.ErrorCode);
            Assert.True(host.IsRunning);

            await leaseManager.ReleaseAsync("sosen");
        }

        Assert.Null(leaseManager.ActiveLease);

        // Clean restart after DisposeAsync must succeed without lease lockup.
        await using var restartedHost = new AdapterProcessHost(spec, leaseManager, TimeSpan.FromSeconds(60));
        await restartedHost.StartAsync();
        Assert.True(restartedHost.IsRunning);
        AdapterCapabilities restartedCaps = await restartedHost.GetCapabilitiesAsync();
        Assert.Equal("sosen", restartedCaps.BrandId);
    }
}
