using System.Collections.Concurrent;
using System.Diagnostics;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Services;

public class AdapterProcessHostTests
{
    private static AdapterLaunchSpec CreateMockLaunchSpec()
    {
        var mockDllPath = Path.Combine(AppContext.BaseDirectory, "BlackLightProgrammer.Adapter.Mock.dll");
        var dotnetPath = ResolveDotnetExecutable();

        return new AdapterLaunchSpec(
            BrandId: "mock",
            ExecutablePath: dotnetPath,
            Arguments: $"exec \"{mockDllPath}\"",
            WorkingDirectory: AppContext.BaseDirectory);
    }

    private static string ResolveDotnetExecutable()
    {
        var localAppDataDotnet = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft",
            "dotnet",
            "dotnet.exe");

        return File.Exists(localAppDataDotnet) ? localAppDataDotnet : "dotnet";
    }

    [Fact]
    public async Task MockAdapter_FullLifecycle_CapabilitiesModelsReadWriteAndCapture()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateMockLaunchSpec(),
            leaseManager,
            TimeSpan.FromSeconds(10));

        var capturedFrames = new ConcurrentQueue<CaptureFrameEntry>();
        host.CaptureFrameReceived += (_, frame) => capturedFrames.Enqueue(frame);

        await host.StartAsync();
        Assert.True(host.IsRunning);
        Assert.Equal("mock", host.BrandId);

        var capabilities = await host.GetCapabilitiesAsync();
        Assert.Equal("mock", capabilities.BrandId);
        Assert.Contains(TransportKind.SerialCom, capabilities.Transports);
        Assert.Contains(TransportKind.FeigNfc, capabilities.Transports);
        Assert.Contains(TransportKind.DaliBus, capabilities.Transports);
        Assert.True(capabilities.SupportsDriverReadWrite);
        Assert.True(capabilities.SupportsProgrammerMemory);
        Assert.True(capabilities.SupportsReadbackVerify);
        Assert.True(capabilities.SupportsVendorFileImport);
        Assert.True(capabilities.SupportsVendorFileExport);
        Assert.True(capabilities.SupportsRawCapture);
        Assert.Contains(".mockdrv.json", capabilities.VendorFileExtensions);

        var ports = await host.ListPortsAsync();
        Assert.Contains(ports, p => p.Kind == TransportKind.SerialCom);
        Assert.Contains(ports, p => p.Kind == TransportKind.FeigNfc);
        Assert.Contains(ports, p => p.Kind == TransportKind.DaliBus);

        var models = await host.ListModelsAsync();
        Assert.Contains(models, m => m.ModelId == "MOCK-CC-150W" && m.SupportedTransports.Contains(TransportKind.SerialCom));
        Assert.Contains(models, m => m.ModelId == "MOCK-NFC-75W" && m.SupportedTransports.Contains(TransportKind.FeigNfc));
        Assert.Contains(models, m => m.ModelId == "MOCK-DALI2-100W" && m.SupportedTransports.Contains(TransportKind.DaliBus));

        var schema = await host.GetModelSchemaAsync("MOCK-CC-150W");
        Assert.Equal("MOCK-CC-150W", schema.ModelId);
        Assert.Contains(schema.Parameters, p => p.Key == "output_current_ma");
        Assert.Contains(schema.Parameters, p => p.Kind == ParameterKind.Curve);

        var serialPort = ports.First(p => p.Kind == TransportKind.SerialCom);
        await host.ConnectAsync(serialPort.PortId, TransportKind.SerialCom, dryRun: false);

        var initialSnapshot = await host.ReadDriverAsync("MOCK-CC-150W");
        Assert.Equal("mock", initialSnapshot.BrandId);
        Assert.Equal("MOCK-CC-150W", initialSnapshot.ModelId);
        Assert.True(initialSnapshot.IsFromLiveRead);
        Assert.True(initialSnapshot.Values.TryGetValue("output_current_ma", out var originalCurrent));

        var updatedCurrentMa = Math.Abs((originalCurrent.NumberValue ?? 0) - 1200) < 0.01 ? 900.0 : 1200.0;
        var updatedValues = new Dictionary<string, ParameterValue>(initialSnapshot.Values)
        {
            ["output_current_ma"] = ParameterValue.FromNumber(updatedCurrentMa)
        };
        var updatedSnapshot = initialSnapshot with { Values = updatedValues };

        while (capturedFrames.TryDequeue(out _))
        {
        }

        await host.WriteDriverAsync(updatedSnapshot, dryRun: false);

        var writeFrames = capturedFrames.ToArray();
        Assert.Contains(writeFrames, f => f.Direction == CaptureDirection.Tx && !string.IsNullOrWhiteSpace(f.HexPayload));
        Assert.Contains(writeFrames, f => f.Direction == CaptureDirection.Rx && !string.IsNullOrWhiteSpace(f.HexPayload));

        var readback = await host.ReadDriverAsync("MOCK-CC-150W");
        Assert.True(readback.Values.TryGetValue("output_current_ma", out var verifiedCurrent));
        Assert.Equal(updatedCurrentMa, verifiedCurrent.NumberValue);

        await host.DisconnectAsync();
    }

    [Fact]
    public async Task MockAdapter_ImportAndExportVendorFile_RoundTripsParameters()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateMockLaunchSpec(),
            leaseManager,
            TimeSpan.FromSeconds(10));

        await host.StartAsync();

        var schema = await host.GetModelSchemaAsync("MOCK-DALI2-100W");
        var values = schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue);
        values["output_current_ma"] = ParameterValue.FromNumber(950);
        values["dali_short_address"] = ParameterValue.FromNumber(17);
        values["clo_enabled"] = ParameterValue.FromBool(true);

        var snapshot = new DriverSnapshot(
            BrandId: "mock",
            ModelId: "MOCK-DALI2-100W",
            ReportedHardwareModelId: "MOCK-DALI2-100W",
            Values: values,
            IsFromLiveRead: false);

        var tempFile = Path.Combine(Path.GetTempPath(), $"blp-mock-{Guid.NewGuid():N}.mockdrv.json");
        try
        {
            await host.ExportVendorFileAsync(tempFile, snapshot);
            Assert.True(File.Exists(tempFile));

            var imported = await host.ImportVendorFileAsync(tempFile);
            Assert.Equal("mock", imported.BrandId);
            Assert.Equal("MOCK-DALI2-100W", imported.ModelId);
            Assert.Equal(Path.GetFullPath(tempFile), Path.GetFullPath(imported.FilePath));
            Assert.Equal("MOCK-DALI2-100W", imported.Snapshot.ModelId);
            Assert.True(imported.Snapshot.Values["output_current_ma"].ValueEquals(ParameterValue.FromNumber(950)));
            Assert.True(imported.Snapshot.Values["dali_short_address"].ValueEquals(ParameterValue.FromNumber(17)));
            Assert.True(imported.Snapshot.Values["clo_enabled"].ValueEquals(ParameterValue.FromBool(true)));
            Assert.True(imported.Snapshot.Values["dimming_curve"].ValueEquals(values["dimming_curve"]));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task ProcessCrash_FailsPendingCallAndReleasesLease()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateMockLaunchSpec(),
            leaseManager,
            TimeSpan.FromSeconds(10));

        await host.StartAsync();
        await leaseManager.AcquireAsync(
            brandId: "mock",
            portId: "MOCK-COM1",
            kind: TransportKind.SerialCom,
            disconnectActiveAsync: _ => Task.CompletedTask);
        await host.ConnectAsync("MOCK-COM1", TransportKind.SerialCom, dryRun: false);

        Assert.NotNull(leaseManager.ActiveLease);

        using var crashDeadlineCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAsync<AdapterCrashedException>(
            () => host.InvokeRawAsync("debug.crash", ct: crashDeadlineCts.Token));

        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Crash detection took {stopwatch.ElapsedMilliseconds}ms");
        Assert.Null(leaseManager.ActiveLease);
        Assert.False(host.IsRunning);

        // Clean restart after crash must succeed without locking up.
        await host.StartAsync();
        Assert.True(host.IsRunning);

        var capabilities = await host.GetCapabilitiesAsync();
        Assert.Equal("mock", capabilities.BrandId);
    }

    [Fact]
    public async Task MockAdapter_ProgrammerMemory_ReadAndWriteRoundTripsValues()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateMockLaunchSpec(),
            leaseManager,
            TimeSpan.FromSeconds(10));

        await host.StartAsync();
        var ports = await host.ListPortsAsync();
        var nfcPort = ports.First(p => p.Kind == TransportKind.FeigNfc);
        await host.ConnectAsync(nfcPort.PortId, TransportKind.FeigNfc, dryRun: false);

        var initial = await host.ReadProgrammerAsync("MOCK-NFC-75W");
        Assert.Equal("MOCK-NFC-75W", initial.ModelId);

        var nextCurrent = Math.Abs((initial.Values["output_current_ma"].NumberValue ?? 0) - 850) < 0.01 ? 650.0 : 850.0;
        var updatedValues = new Dictionary<string, ParameterValue>(initial.Values)
        {
            ["output_current_ma"] = ParameterValue.FromNumber(nextCurrent)
        };
        await host.WriteProgrammerAsync(initial with { Values = updatedValues }, dryRun: false);

        var verified = await host.ReadProgrammerAsync("MOCK-NFC-75W");
        Assert.Equal(nextCurrent, verified.Values["output_current_ma"].NumberValue);
    }

    [Fact]
    public async Task MockAdapter_InvalidModel_ThrowsAdapterRpcExceptionWithoutCrashing()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateMockLaunchSpec(),
            leaseManager,
            TimeSpan.FromSeconds(10));

        await host.StartAsync();

        var ex = await Assert.ThrowsAsync<AdapterRpcException>(
            () => host.GetModelSchemaAsync("NON-EXISTENT-MODEL"));

        Assert.True(ex.ErrorCode != 0);
        Assert.True(host.IsRunning);

        var capabilities = await host.GetCapabilitiesAsync();
        Assert.Equal("mock", capabilities.BrandId);
    }

    [Fact]
    public async Task MockAdapter_WriteSafetyCoordinator_ExecutesWriteAndVerifiesReadback()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateMockLaunchSpec(),
            leaseManager,
            TimeSpan.FromSeconds(10));

        await host.StartAsync();
        await host.ConnectAsync("MOCK-COM1", TransportKind.SerialCom, dryRun: false);

        var schema = await host.GetModelSchemaAsync("MOCK-CC-150W");
        var baseline = await host.ReadDriverAsync("MOCK-CC-150W");
        var proposedValues = new Dictionary<string, ParameterValue>(baseline.Values)
        {
            ["output_current_ma"] = ParameterValue.FromNumber(1150),
            ["clo_enabled"] = ParameterValue.FromBool(true)
        };
        var proposed = baseline with { Values = proposedValues };

        var coordinator = new WriteSafetyCoordinator();
        var result = await coordinator.ExecuteWriteAsync(
            client: host,
            schema: schema,
            proposed: proposed,
            liveReadBaseline: baseline,
            dryRun: false,
            forceModelMismatchOverride: false);

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.False(result.WasDryRun);
        Assert.True(result.VerifiedByReadback);
        Assert.Empty(result.ReadbackMismatches);
    }

    [Fact]
    public async Task MockAdapter_DiagnosticLineReceived_SurfacesChildDiagnostics()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateMockLaunchSpec(),
            leaseManager,
            TimeSpan.FromSeconds(10));

        var diagnosticReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.DiagnosticLineReceived += (_, line) =>
        {
            if (line.Contains("Connected port=MOCK-COM1", StringComparison.Ordinal))
            {
                diagnosticReceived.TrySetResult(line);
            }
        };

        await host.StartAsync();
        await host.ConnectAsync("MOCK-COM1", TransportKind.SerialCom, dryRun: false);

        var completed = await Task.WhenAny(diagnosticReceived.Task, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.Same(diagnosticReceived.Task, completed);
        Assert.Contains("MOCK-COM1", await diagnosticReceived.Task);
    }

    [Fact]
    public async Task ProcessCrash_ConcurrentCallsAndImmediateRestart_PreserveNewLeaseAndFailCleanly()
    {
        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(
            CreateMockLaunchSpec(),
            leaseManager,
            TimeSpan.FromSeconds(10));

        // Part 1: Concurrent RPC calls racing with a crash must not throw AdapterCrashedException
        // before ActiveLease is cleared and IsRunning becomes false.
        await host.StartAsync();
        await leaseManager.AcquireAsync(
            brandId: "mock",
            portId: "MOCK-COM1",
            kind: TransportKind.SerialCom,
            disconnectActiveAsync: _ => Task.CompletedTask);
        await host.ConnectAsync("MOCK-COM1", TransportKind.SerialCom, dryRun: false);

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var raceViolations = new ConcurrentQueue<string>();
        var concurrentTasks = new List<Task>
        {
            Task.Run(async () =>
            {
                await startGate.Task;
                try
                {
                    await host.InvokeRawAsync("debug.crash");
                    raceViolations.Enqueue("debug.crash unexpectedly succeeded.");
                }
                catch (AdapterCrashedException)
                {
                    if (leaseManager.ActiveLease is not null)
                    {
                        raceViolations.Enqueue("ActiveLease was non-null when debug.crash threw AdapterCrashedException.");
                    }

                    if (host.IsRunning)
                    {
                        raceViolations.Enqueue("IsRunning was true when debug.crash threw AdapterCrashedException.");
                    }
                }
            })
        };

        for (var i = 0; i < 6; i++)
        {
            concurrentTasks.Add(Task.Run(async () =>
            {
                await startGate.Task;
                try
                {
                    await host.ReadDriverAsync("MOCK-CC-150W");
                }
                catch (AdapterCrashedException)
                {
                    if (leaseManager.ActiveLease is not null)
                    {
                        raceViolations.Enqueue("ActiveLease was non-null when concurrent ReadDriverAsync threw AdapterCrashedException.");
                    }

                    if (host.IsRunning)
                    {
                        raceViolations.Enqueue("IsRunning was true when concurrent ReadDriverAsync threw AdapterCrashedException.");
                    }
                }
            }));
        }

        startGate.SetResult();
        await Task.WhenAll(concurrentTasks).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(raceViolations);
        Assert.Null(leaseManager.ActiveLease);
        Assert.False(host.IsRunning);

        // Part 2: Immediate StartAsync + AcquireAsync as soon as !IsRunning is observed must retire
        // the crashed session cleanly so delayed dead-session cleanup never revokes the new lease.
        for (var iteration = 0; iteration < 3; iteration++)
        {
            await host.StartAsync();
            await leaseManager.AcquireAsync(
                brandId: "mock",
                portId: "MOCK-COM1",
                kind: TransportKind.SerialCom,
                disconnectActiveAsync: _ => Task.CompletedTask);
            await host.ConnectAsync("MOCK-COM1", TransportKind.SerialCom, dryRun: false);

            var pendingCrashTask = host.InvokeRawAsync("debug.crash");

            var deadline = Stopwatch.StartNew();
            while (host.IsRunning && deadline.Elapsed < TimeSpan.FromSeconds(3))
            {
                await Task.Delay(1);
            }

            Assert.False(host.IsRunning);

            await host.StartAsync();
            var newLease = await leaseManager.AcquireAsync(
                brandId: "mock",
                portId: "MOCK-COM1",
                kind: TransportKind.SerialCom,
                disconnectActiveAsync: _ => Task.CompletedTask);

            await Assert.ThrowsAsync<AdapterCrashedException>(() => pendingCrashTask).WaitAsync(TimeSpan.FromSeconds(5));

            // Allow any delayed exit watchers/cleanup timers from the dead session to run if still active.
            await Task.Delay(250);

            Assert.Equal(newLease, leaseManager.ActiveLease);
            Assert.True(host.IsRunning);

            var capabilities = await host.GetCapabilitiesAsync();
            Assert.Equal("mock", capabilities.BrandId);

            await host.DisconnectAsync();
            await leaseManager.ReleaseAsync("mock");
        }
    }

    [Fact]
    public async Task ProcessCrash_StdoutEofBeforeExit_WaitsForLeaseReleaseAndPreservesRestartedLease()
    {
        // Reproduces the exact race where stdout hits EOF while the child process takes >50ms to exit:
        // TerminateSessionAsync enters the 50ms WaitForExitAsync window before clearing ActiveLease.
        const string script =
            "while ($null -ne ($line = [Console]::In.ReadLine())) { " +
            "if ($line.Contains('crash-eof')) { " +
            "[Console]::Out.WriteLine('BLP-RPC:{broken'); [Console]::Out.Flush(); Start-Sleep -Milliseconds 350; exit 77 " +
            "} " +
            "if ($line -match '\"id\":\"([^\"]+)\"') { " +
            "[Console]::Out.WriteLine('BLP-RPC:{\"jsonrpc\":\"2.0\",\"id\":\"' + $Matches[1] + '\",\"result\":{\"ok\":true}}'); " +
            "[Console]::Out.Flush() " +
            "} }";

        var encodedCommand = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        var spec = new AdapterLaunchSpec(
            BrandId: "mock-race",
            ExecutablePath: "powershell.exe",
            Arguments: $"-NoProfile -NonInteractive -EncodedCommand {encodedCommand}",
            WorkingDirectory: AppContext.BaseDirectory);

        var leaseManager = new TransportLeaseManager();
        await using var host = new AdapterProcessHost(spec, leaseManager, TimeSpan.FromSeconds(10));

        await host.StartAsync();
        await leaseManager.AcquireAsync(
            brandId: "mock-race",
            portId: "MOCK-COM1",
            kind: TransportKind.SerialCom,
            disconnectActiveAsync: _ => Task.CompletedTask);

        // First verify the worker is responsive before triggering EOF-before-exit.
        await host.InvokeRawAsync("warmup");

        // Now send a request that closes stdout immediately and keeps the process alive for 180ms.
        // Wait briefly so ReadStdoutLoopAsync enters TerminateSessionAsync and hits the 50ms WaitForExitAsync wait.
        var inFlightTask = host.InvokeRawAsync("crash-eof");
        var waitDeadline = Stopwatch.StartNew();
        while (host.IsRunning && waitDeadline.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(1);
        }

        Assert.False(host.IsRunning);

        // Concurrent InvokeRawAsync during the termination window must wait for ForceRelease before throwing.
        await Assert.ThrowsAsync<AdapterCrashedException>(() => host.InvokeRawAsync("concurrent-ping"));
        Assert.Null(leaseManager.ActiveLease);

        // Also test immediate StartAsync + AcquireAsync directly while the prior session is still terminating:
        // Restart first, acquire new lease, then wait past the dead child's 180ms exit delay.
        await host.StartAsync();
        await leaseManager.AcquireAsync(
            brandId: "mock-race",
            portId: "MOCK-COM1",
            kind: TransportKind.SerialCom,
            disconnectActiveAsync: _ => Task.CompletedTask);

        var secondInFlight = host.InvokeRawAsync("crash-eof");
        var waitSecond = Stopwatch.StartNew();
        while (host.IsRunning && waitSecond.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(1);
        }

        await host.StartAsync();
        var restartedLease = await leaseManager.AcquireAsync(
            brandId: "mock-race",
            portId: "MOCK-COM1",
            kind: TransportKind.SerialCom,
            disconnectActiveAsync: _ => Task.CompletedTask);

        await Assert.ThrowsAsync<AdapterCrashedException>(() => inFlightTask);
        await Assert.ThrowsAsync<AdapterCrashedException>(() => secondInFlight);

        // Sleep past the 180ms child exit + 50ms/150ms watchers of the retired dead session.
        await Task.Delay(300);

        Assert.Equal(restartedLease, leaseManager.ActiveLease);
        Assert.True(host.IsRunning);
        await host.InvokeRawAsync("post-restart-ping");
    }
}
