namespace BlackLightProgrammer.Core.Models;

public enum DriverIdentityCapability
{
    None = 0,
    HardwareSerial = 1,
    TagUid = 2
}

public sealed record DriverPresenceProbeResult(
    bool IsPresent,
    string? BrandId = null,
    string? ModelId = null,
    string? UniqueId = null,
    DriverIdentityCapability IdentityCapability = DriverIdentityCapability.None,
    int RecommendedPollDelayMs = 120,
    int RecommendedAttachDebounceCount = 3,
    int RecommendedRemoveDebounceCount = 3,
    string? DiagnosticDetail = null);

public enum AutoProgrammingPhase
{
    Idle = 0,
    WaitingForDriver = 1,
    VerifyingIdentity = 2,
    Writing = 3,
    WaitingForRemoval = 4,
    CompletedBatch = 5,
    StoppedOnError = 6,
    StoppedByUser = 7
}

public enum AutoProgrammingAttemptOutcome
{
    Passed = 0,
    Failed = 1
}

public sealed record AutoDriverAttemptRecord(
    string Key,
    string? DisplayUniqueId,
    DriverIdentityCapability IdentityCapability,
    AutoProgrammingAttemptOutcome Outcome,
    DateTimeOffset TimestampUtc,
    string? ErrorMessage = null);

public sealed record AutoSessionRecordResult(
    int CompletedCount,
    int FailedCount,
    bool WasAlreadyPassed,
    bool RecoveredFromFailure,
    bool BatchReached);

public sealed record AutoProgrammingOptions(
    int? BatchTargetCount = null,
    bool StopOnError = true,
    bool AllowDuplicateSerials = false,
    int? PollIntervalMsOverride = null,
    int? AttachDebounceOverride = null,
    int? RemoveDebounceOverride = null);

public sealed record AutoProgrammingProgress(
    AutoProgrammingPhase Phase,
    int CompletedCount,
    int FailedCount,
    int? BatchTargetCount,
    string? ActiveUniqueId = null,
    DriverIdentityCapability ActiveIdentityCapability = DriverIdentityCapability.None,
    string? ActiveModelId = null,
    bool WasDuplicateRewrite = false,
    bool RecoveredFromFailure = false,
    bool VerifiedByReadback = false,
    string? ErrorMessage = null,
    TimeSpan? LastWriteDuration = null);
