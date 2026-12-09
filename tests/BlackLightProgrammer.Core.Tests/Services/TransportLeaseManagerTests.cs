using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Services;

public class TransportLeaseManagerTests
{
    [Fact]
    public async Task SwitchAdapter_DisconnectsPreviousBeforeAcquiringNewLease()
    {
        var manager = new TransportLeaseManager();
        var events = new List<string>();
        var disconnectStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowDisconnectToFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var firstLease = await manager.AcquireAsync(
            brandId: "sosen",
            portId: "FEIG-USB-0",
            kind: TransportKind.FeigNfc,
            disconnectActiveAsync: _ =>
            {
                events.Add("unexpected-first-disconnect");
                return Task.CompletedTask;
            });

        Assert.Equal("sosen", firstLease.BrandId);
        Assert.Equal("FEIG-USB-0", firstLease.PortId);
        Assert.Equal(TransportKind.FeigNfc, firstLease.Kind);
        Assert.Equal(firstLease, manager.ActiveLease);
        Assert.Empty(events);

        var switchTask = manager.AcquireAsync(
            brandId: "t4tp",
            portId: "FEIG-USB-0",
            kind: TransportKind.FeigNfc,
            disconnectActiveAsync: async _ =>
            {
                events.Add("disconnect-start:sosen");
                disconnectStarted.TrySetResult();
                await allowDisconnectToFinish.Task;
                events.Add("disconnect-end:sosen");
            });

        await disconnectStarted.Task;

        // Before disconnect finishes, ActiveLease must NOT have switched to t4tp yet.
        Assert.False(switchTask.IsCompleted);
        Assert.NotNull(manager.ActiveLease);
        Assert.Equal("sosen", manager.ActiveLease!.BrandId);

        allowDisconnectToFinish.TrySetResult();
        var secondLease = await switchTask;
        events.Add("acquired:t4tp");

        Assert.Equal(
            new[] { "disconnect-start:sosen", "disconnect-end:sosen", "acquired:t4tp" },
            events);
        Assert.Equal("t4tp", secondLease.BrandId);
        Assert.Equal("FEIG-USB-0", secondLease.PortId);
        Assert.Equal(TransportKind.FeigNfc, secondLease.Kind);
        Assert.Equal(secondLease, manager.ActiveLease);
    }

    [Fact]
    public async Task ForceRelease_ClearsLeaseAfterCrash()
    {
        var manager = new TransportLeaseManager();

        await manager.AcquireAsync(
            brandId: "sosen",
            portId: "COM5",
            kind: TransportKind.SerialCom,
            disconnectActiveAsync: _ => Task.CompletedTask);

        Assert.NotNull(manager.ActiveLease);

        manager.ForceRelease("sosen");

        Assert.Null(manager.ActiveLease);

        var disconnectCalledAfterCrash = false;
        var nextLease = await manager.AcquireAsync(
            brandId: "t4tp",
            portId: "COM7",
            kind: TransportKind.SerialCom,
            disconnectActiveAsync: _ =>
            {
                disconnectCalledAfterCrash = true;
                return Task.CompletedTask;
            });

        Assert.False(disconnectCalledAfterCrash);
        Assert.Equal("t4tp", nextLease.BrandId);
        Assert.Equal(nextLease, manager.ActiveLease);
    }

    [Fact]
    public async Task ReleaseAsync_ClearsOnlyMatchingBrandLease()
    {
        var manager = new TransportLeaseManager();

        await manager.AcquireAsync(
            brandId: "t4tp",
            portId: "COM7",
            kind: TransportKind.SerialCom,
            disconnectActiveAsync: _ => Task.CompletedTask);

        // Stale release for another brand must not clear t4tp's lease.
        await manager.ReleaseAsync("sosen");
        Assert.NotNull(manager.ActiveLease);
        Assert.Equal("t4tp", manager.ActiveLease!.BrandId);

        await manager.ReleaseAsync("t4tp");
        Assert.Null(manager.ActiveLease);
    }

    [Fact]
    public async Task AcquireAsync_ConcurrentCalls_SerializeAccess()
    {
        var manager = new TransportLeaseManager();
        var activeDisconnects = 0;
        var maxConcurrentDisconnects = 0;

        await manager.AcquireAsync(
            "sosen",
            "COM5",
            TransportKind.SerialCom,
            _ => Task.CompletedTask);

        var firstSwitchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFirstSwitchFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = manager.AcquireAsync(
            "t4tp",
            "COM7",
            TransportKind.SerialCom,
            async _ =>
            {
                var current = Interlocked.Increment(ref activeDisconnects);
                maxConcurrentDisconnects = Math.Max(maxConcurrentDisconnects, current);
                firstSwitchStarted.TrySetResult();
                await allowFirstSwitchFinish.Task;
                Interlocked.Decrement(ref activeDisconnects);
            });

        await firstSwitchStarted.Task;

        var t2 = manager.AcquireAsync(
            "multiprog",
            "COM9",
            TransportKind.SerialCom,
            async _ =>
            {
                var current = Interlocked.Increment(ref activeDisconnects);
                maxConcurrentDisconnects = Math.Max(maxConcurrentDisconnects, current);
                await Task.Yield();
                Interlocked.Decrement(ref activeDisconnects);
            });

        await Task.Delay(30);
        Assert.False(t2.IsCompleted);

        allowFirstSwitchFinish.TrySetResult();
        await Task.WhenAll(t1, t2);

        Assert.Equal(1, maxConcurrentDisconnects);
        Assert.NotNull(manager.ActiveLease);
        Assert.Equal("multiprog", manager.ActiveLease!.BrandId);
    }
}
