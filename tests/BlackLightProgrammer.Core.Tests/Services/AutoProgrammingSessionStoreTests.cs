using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Services;

public sealed class AutoProgrammingSessionStoreTests
{
    [Fact]
    public void RecordAttempt_DistinctSerialNumbers_IncrementsCompletedAndFailedSeparately()
    {
        var store = new AutoProgrammingSessionStore();

        var r1 = store.RecordAttempt("SN-001", DriverIdentityCapability.HardwareSerial, succeeded: true);
        var r2 = store.RecordAttempt("SN-002", DriverIdentityCapability.HardwareSerial, succeeded: false, errorMessage: "Cable unplugged");
        var r3 = store.RecordAttempt("SN-003", DriverIdentityCapability.HardwareSerial, succeeded: true);

        Assert.Equal(1, r1.CompletedCount);
        Assert.Equal(0, r1.FailedCount);
        Assert.Equal(1, r2.CompletedCount);
        Assert.Equal(1, r2.FailedCount);
        Assert.Equal(2, r3.CompletedCount);
        Assert.Equal(1, r3.FailedCount);
        Assert.False(r3.WasAlreadyPassed);
        Assert.False(r3.RecoveredFromFailure);
    }

    [Fact]
    public void RecordAttempt_FailedSerialRetriedSuccessfully_TransitionsFailedToCompleted()
    {
        var store = new AutoProgrammingSessionStore();

        store.RecordAttempt("SN-FAIL-1", DriverIdentityCapability.HardwareSerial, succeeded: false, errorMessage: "Timeout");
        Assert.Equal(0, store.CompletedCount);
        Assert.Equal(1, store.FailedCount);

        var recovered = store.RecordAttempt("SN-FAIL-1", DriverIdentityCapability.HardwareSerial, succeeded: true);

        Assert.Equal(1, recovered.CompletedCount);
        Assert.Equal(0, recovered.FailedCount);
        Assert.True(recovered.RecoveredFromFailure);
        Assert.False(recovered.WasAlreadyPassed);
    }

    [Fact]
    public void RecordAttempt_OptionB_AlreadyPassedSerialRewritten_DoesNotDoubleCountAndFlagsDuplicate()
    {
        var store = new AutoProgrammingSessionStore(batchTargetCount: 3);

        var first = store.RecordAttempt("TAG-ABCDEF01", DriverIdentityCapability.TagUid, succeeded: true);
        var second = store.RecordAttempt("TAG-ABCDEF01", DriverIdentityCapability.TagUid, succeeded: true);

        Assert.Equal(1, first.CompletedCount);
        Assert.False(first.WasAlreadyPassed);
        Assert.Equal(1, second.CompletedCount);
        Assert.Equal(0, second.FailedCount);
        Assert.True(second.WasAlreadyPassed);
        Assert.False(second.BatchReached);
    }

    [Fact]
    public void RecordAttempt_PassedSerialLaterFails_TransitionsCompletedToFailed()
    {
        var store = new AutoProgrammingSessionStore();

        store.RecordAttempt("SN-100", DriverIdentityCapability.HardwareSerial, succeeded: true);
        var failed = store.RecordAttempt("SN-100", DriverIdentityCapability.HardwareSerial, succeeded: false, errorMessage: "Verify mismatch");

        Assert.Equal(0, failed.CompletedCount);
        Assert.Equal(1, failed.FailedCount);
    }

    [Fact]
    public void RecordAttempt_AnonymousOrZeroSerial_CountsEachAttemptIndependently()
    {
        var store = new AutoProgrammingSessionStore(batchTargetCount: 2);

        var first = store.RecordAttempt("0", DriverIdentityCapability.HardwareSerial, succeeded: true);
        var second = store.RecordAttempt(null, DriverIdentityCapability.None, succeeded: true);

        Assert.Equal(1, first.CompletedCount);
        Assert.False(first.BatchReached);
        Assert.Equal(2, second.CompletedCount);
        Assert.False(second.WasAlreadyPassed);
        Assert.True(second.BatchReached);
        Assert.True(store.IsBatchReached);
    }

    [Fact]
    public void Reset_ClearsCountsAndHistoryWhileKeepingBatchTarget()
    {
        var store = new AutoProgrammingSessionStore(batchTargetCount: 5);
        store.RecordAttempt("SN-1", DriverIdentityCapability.HardwareSerial, succeeded: true);
        store.RecordAttempt("SN-2", DriverIdentityCapability.HardwareSerial, succeeded: false);

        store.Reset();

        Assert.Equal(0, store.CompletedCount);
        Assert.Equal(0, store.FailedCount);
        Assert.Equal(5, store.BatchTargetCount);
        Assert.Empty(store.GetRecordsSnapshot());
    }
}
