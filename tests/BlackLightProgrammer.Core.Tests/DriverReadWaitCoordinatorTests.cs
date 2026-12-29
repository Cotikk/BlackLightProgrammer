using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests;

public class DriverReadWaitCoordinatorTests
{
    private static DriverSnapshot CreateSnapshot(string brandId, string modelId) =>
        new(
            BrandId: brandId,
            ModelId: modelId,
            ReportedHardwareModelId: modelId,
            Values: new Dictionary<string, ParameterValue>(StringComparer.OrdinalIgnoreCase),
            IsFromLiveRead: true);

    [Fact]
    public async Task WaitAndReadAsync_DriverAlreadyPresent_ReadsImmediately()
    {
        var coordinator = new DriverReadWaitCoordinator();
        var phases = new List<DriverReadWaitPhase>();
        var progress = new SyncProgress(p => phases.Add(p.Phase));
        var probeCount = 0;

        var (hit, snapshot) = await coordinator.WaitAndReadAsync(
            probeOnceAsync: _ =>
            {
                probeCount++;
                return Task.FromResult<(DriverReadProbeHit?, int)>((new DriverReadProbeHit("t4tp", "AM38509", 400), 400));
            },
            readDriverAsync: (h, _) => Task.FromResult(CreateSnapshot(h.BrandId, h.ModelId ?? "AM38509")),
            progress: progress);

        Assert.Equal(1, probeCount);
        Assert.Equal("t4tp", hit.BrandId);
        Assert.Equal("AM38509", snapshot.ModelId);
        Assert.Equal(
            [DriverReadWaitPhase.WaitingForDriver, DriverReadWaitPhase.DriverDetectedReading, DriverReadWaitPhase.Completed],
            phases);
    }

    [Fact]
    public async Task WaitAndReadAsync_WaitsAcrossEmptyProbes_ThenReadsWhenTouched()
    {
        var coordinator = new DriverReadWaitCoordinator();
        var probeCount = 0;

        var (_, snapshot) = await coordinator.WaitAndReadAsync(
            probeOnceAsync: _ =>
            {
                probeCount++;
                if (probeCount < 4)
                {
                    return Task.FromResult<(DriverReadProbeHit?, int)>((null, 100));
                }

                return Task.FromResult<(DriverReadProbeHit?, int)>((new DriverReadProbeHit("t4tp", "AM38509", 100), 100));
            },
            readDriverAsync: (h, _) => Task.FromResult(CreateSnapshot(h.BrandId, h.ModelId!)));

        Assert.Equal(4, probeCount);
        Assert.Equal("AM38509", snapshot.ModelId);
    }

    [Fact]
    public async Task WaitAndReadAsync_TransientContactLossDuringRead_RetriesAutomatically()
    {
        var coordinator = new DriverReadWaitCoordinator();
        var phases = new List<DriverReadWaitPhase>();
        var progress = new SyncProgress(p => phases.Add(p.Phase));
        var readAttempts = 0;

        var (_, snapshot) = await coordinator.WaitAndReadAsync(
            probeOnceAsync: _ => Task.FromResult<(DriverReadProbeHit?, int)>((new DriverReadProbeHit("t4tp", "AM38509", 100), 100)),
            readDriverAsync: (h, _) =>
            {
                readAttempts++;
                if (readAttempts == 1)
                {
                    throw new InvalidOperationException("No LED driver (ECG) found on DALI bus (300).");
                }

                return Task.FromResult(CreateSnapshot(h.BrandId, h.ModelId!));
            },
            progress: progress);

        Assert.Equal(2, readAttempts);
        Assert.Equal("AM38509", snapshot.ModelId);
        Assert.Contains(DriverReadWaitPhase.ContactLostRetrying, phases);
        Assert.Equal(DriverReadWaitPhase.Completed, phases[^1]);
    }

    [Fact]
    public async Task WaitAndReadAsync_FatalProgrammerError_StopsImmediatelyWithoutRetrying()
    {
        var coordinator = new DriverReadWaitCoordinator();
        var phases = new List<DriverReadWaitPhase>();
        var progress = new SyncProgress(p => phases.Add(p.Phase));
        var readAttempts = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.WaitAndReadAsync(
                probeOnceAsync: _ => Task.FromResult<(DriverReadProbeHit?, int)>((new DriverReadProbeHit("t4tp", "AM38509", 100), 100)),
                readDriverAsync: (_, _) =>
                {
                    readAttempts++;
                    throw new InvalidOperationException("No OSRAM DALI magic interface found (200).");
                },
                progress: progress));

        Assert.Equal(1, readAttempts);
        Assert.Equal(DriverReadWaitPhase.Failed, phases[^1]);
    }

    [Fact]
    public async Task WaitAndReadAsync_CancelledWhileWaiting_EmitsCancelledAndThrows()
    {
        var coordinator = new DriverReadWaitCoordinator();
        var phases = new List<DriverReadWaitPhase>();
        var progress = new SyncProgress(p => phases.Add(p.Phase));
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            coordinator.WaitAndReadAsync(
                probeOnceAsync: _ =>
                {
                    cts.CancelAfter(50);
                    return Task.FromResult<(DriverReadProbeHit?, int)>((null, 500));
                },
                readDriverAsync: (h, _) => Task.FromResult(CreateSnapshot(h.BrandId, h.ModelId!)),
                progress: progress,
                ct: cts.Token));

        Assert.Equal(DriverReadWaitPhase.Cancelled, phases[^1]);
    }

    [Fact]
    public void IsFatalProgrammerDiagnostic_ClassifiesCorrectly()
    {
        Assert.True(DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic("No OSRAM DALI magic interface found (200)."));
        Assert.True(DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic("MagicDisconnectedException"));
        Assert.True(DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic("Specified PI not found"));
        Assert.True(DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic("Cannot open COM port!"));

        Assert.False(DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic("No LED driver (ECG) found on DALI bus (300)."));
        Assert.False(DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic("No LED driver responded on DALI bus (500)."));
        Assert.False(DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic("DALI bus timeout"));
        Assert.False(DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic(null));
    }

    [Fact]
    public async Task WaitAndReadAsync_PreservesSynchronizationContextAcrossPollIterations()
    {
        var previousCtx = SynchronizationContext.Current;
        var testCtx = new TrackingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(testCtx);
        try
        {
            var coordinator = new DriverReadWaitCoordinator();
            var probeContexts = new List<SynchronizationContext?>();
            SynchronizationContext? readContext = null;
            var probeCount = 0;

            var (_, snapshot) = await coordinator.WaitAndReadAsync(
                probeOnceAsync: async _ =>
                {
                    probeContexts.Add(SynchronizationContext.Current);
                    probeCount++;
                    await Task.Yield();
                    return probeCount < 2
                        ? (null, 100)
                        : (new DriverReadProbeHit("multiprog", "EUM-240S105B(G/T/B)", 100), 100);
                },
                readDriverAsync: (h, _) =>
                {
                    readContext = SynchronizationContext.Current;
                    return Task.FromResult(CreateSnapshot(h.BrandId, h.ModelId!));
                });

            Assert.Equal("EUM-240S105B(G/T/B)", snapshot.ModelId);
            Assert.Equal(2, probeContexts.Count);
            Assert.All(probeContexts, ctx => Assert.Same(testCtx, ctx));
            Assert.Same(testCtx, readContext);
            Assert.True(testCtx.PostCount > 0);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousCtx);
        }
    }

    private sealed class TrackingSynchronizationContext : SynchronizationContext
    {
        public int PostCount;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref PostCount);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var prev = Current;
                SetSynchronizationContext(this);
                try
                {
                    d(state);
                }
                finally
                {
                    SetSynchronizationContext(prev);
                }
            });
        }
    }

    private sealed class SyncProgress(Action<DriverReadWaitProgress> callback) : IProgress<DriverReadWaitProgress>
    {
        public void Report(DriverReadWaitProgress value) => callback(value);
    }
}
