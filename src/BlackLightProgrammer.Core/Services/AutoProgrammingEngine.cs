using System.Diagnostics;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;

namespace BlackLightProgrammer.Core.Services;

/// <summary>
/// Brand-agnostic continuous production programming engine.
/// Uses lightweight adapter presence probing with consecutive-poll debouncing
/// for attach and removal, caches unique hardware ID before writing (so cable
/// disconnects still attribute failures cleanly), verifies model identity before
/// writing, and deduplicates session counts via <see cref="AutoProgrammingSessionStore"/>.
/// </summary>
public sealed class AutoProgrammingEngine
{
    private readonly WriteSafetyCoordinator _writeSafetyCoordinator;

    public AutoProgrammingEngine(WriteSafetyCoordinator writeSafetyCoordinator)
    {
        _writeSafetyCoordinator = writeSafetyCoordinator ?? throw new ArgumentNullException(nameof(writeSafetyCoordinator));
    }

    public async Task<AutoProgrammingProgress> RunAsync(
        IAdapterClient client,
        DriverSchema schema,
        DriverSnapshot proposed,
        AutoProgrammingSessionStore sessionStore,
        TargetAddress? target = null,
        AutoProgrammingOptions? options = null,
        IProgress<AutoProgrammingProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(proposed);
        ArgumentNullException.ThrowIfNull(sessionStore);

        options ??= new AutoProgrammingOptions();
        sessionStore.BatchTargetCount = options.BatchTargetCount;
        sessionStore.AllowDuplicateSerials = options.AllowDuplicateSerials;

        // Validate parameters once up front before starting the hardware polling loop.
        var preflight = _writeSafetyCoordinator.BuildPreflight(schema, proposed, liveReadBaseline: null);
        if (!preflight.IsValid)
        {
            var details = string.Join("; ", preflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}"));
            var invalidState = BuildProgress(
                AutoProgrammingPhase.StoppedOnError,
                sessionStore,
                errorMessage: $"Validation failed: {details}");
            progress?.Report(invalidState);
            return invalidState;
        }

        if (sessionStore.IsBatchReached)
        {
            var alreadyDone = BuildProgress(AutoProgrammingPhase.CompletedBatch, sessionStore);
            progress?.Report(alreadyDone);
            return alreadyDone;
        }

        DriverPresenceProbeResult? carriedAttachedProbe = null;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Phase 1: Wait for stable driver attachment (debounced).
                DriverPresenceProbeResult attachedProbe;
                if (carriedAttachedProbe is not null)
                {
                    attachedProbe = carriedAttachedProbe;
                    carriedAttachedProbe = null;
                }
                else
                {
                    progress?.Report(BuildProgress(AutoProgrammingPhase.WaitingForDriver, sessionStore));
                    attachedProbe = await WaitForAttachAsync(client, schema.ModelId, target, options, ct)
                        .ConfigureAwait(false);
                }

                ct.ThrowIfCancellationRequested();

                // Phase 2: Cache hardware identity BEFORE writing (cable-disconnect protection)
                // and guard against wrong driver model.
                var cachedUniqueId = AutoProgrammingSessionStore.NormalizeUniqueId(attachedProbe.UniqueId);
                var cachedCapability = cachedUniqueId is not null
                    ? attachedProbe.IdentityCapability
                    : DriverIdentityCapability.None;
                var reportedModelId = string.IsNullOrWhiteSpace(attachedProbe.ModelId)
                    ? null
                    : attachedProbe.ModelId.Trim();

                progress?.Report(BuildProgress(
                    AutoProgrammingPhase.VerifyingIdentity,
                    sessionStore,
                    activeUniqueId: cachedUniqueId,
                    activeCapability: cachedCapability,
                    activeModelId: reportedModelId));

                if (reportedModelId is not null &&
                    !string.Equals(reportedModelId, schema.ModelId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    var mismatchMessage =
                        $"Hardware model mismatch: connected '{reportedModelId}' does not match selected '{schema.ModelId}'.";
                    var mismatchState = BuildProgress(
                        AutoProgrammingPhase.StoppedOnError,
                        sessionStore,
                        activeUniqueId: cachedUniqueId,
                        activeCapability: cachedCapability,
                        activeModelId: reportedModelId,
                        errorMessage: mismatchMessage);
                    progress?.Report(mismatchState);
                    return mismatchState;
                }

                // Phase 3: Write & verify driver.
                progress?.Report(BuildProgress(
                    AutoProgrammingPhase.Writing,
                    sessionStore,
                    activeUniqueId: cachedUniqueId,
                    activeCapability: cachedCapability,
                    activeModelId: reportedModelId ?? schema.ModelId));

                var sw = Stopwatch.StartNew();
                WriteExecutionResult writeResult;
                try
                {
                    writeResult = await _writeSafetyCoordinator.ExecuteWriteAsync(
                        client,
                        schema,
                        proposed,
                        liveReadBaseline: null,
                        forceModelMismatchOverride: false,
                        target,
                        ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    writeResult = new WriteExecutionResult(
                        Succeeded: false,
                        VerifiedByReadback: false,
                        ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                        ErrorMessage: ex.Message);
                }
                finally
                {
                    sw.Stop();
                }

                // Phase 4: Record outcome using cached unique ID (handles cable-pull Fail attribution).
                var recordResult = sessionStore.RecordAttempt(
                    cachedUniqueId,
                    cachedCapability,
                    writeResult.Succeeded,
                    writeResult.ErrorMessage);

                if (!writeResult.Succeeded)
                {
                    var errText = string.IsNullOrWhiteSpace(writeResult.ErrorMessage)
                        ? "Driver programming failed."
                        : writeResult.ErrorMessage;

                    if (options.StopOnError)
                    {
                        var failedState = BuildProgress(
                            AutoProgrammingPhase.StoppedOnError,
                            sessionStore,
                            activeUniqueId: cachedUniqueId,
                            activeCapability: cachedCapability,
                            activeModelId: reportedModelId ?? schema.ModelId,
                            errorMessage: errText,
                            lastWriteDuration: sw.Elapsed);
                        progress?.Report(failedState);
                        return failedState;
                    }

                    progress?.Report(BuildProgress(
                        AutoProgrammingPhase.WaitingForRemoval,
                        sessionStore,
                        activeUniqueId: cachedUniqueId,
                        activeCapability: cachedCapability,
                        activeModelId: reportedModelId ?? schema.ModelId,
                        errorMessage: errText,
                        lastWriteDuration: sw.Elapsed));

                    carriedAttachedProbe = await WaitForRemovalOrSwapAsync(
                        client,
                        schema.ModelId,
                        target,
                        attachedProbe,
                        cachedUniqueId,
                        cachedCapability,
                        options,
                        ct).ConfigureAwait(false);
                    continue;
                }

                if (recordResult.BatchReached)
                {
                    var batchDone = BuildProgress(
                        AutoProgrammingPhase.CompletedBatch,
                        sessionStore,
                        activeUniqueId: cachedUniqueId,
                        activeCapability: cachedCapability,
                        activeModelId: reportedModelId ?? schema.ModelId,
                        wasDuplicateRewrite: recordResult.WasAlreadyPassed,
                        recoveredFromFailure: recordResult.RecoveredFromFailure,
                        verifiedByReadback: writeResult.VerifiedByReadback,
                        lastWriteDuration: sw.Elapsed);
                    progress?.Report(batchDone);
                    return batchDone;
                }

                // Phase 5: Wait for physical removal (or immediate swap to a different unique ID).
                progress?.Report(BuildProgress(
                    AutoProgrammingPhase.WaitingForRemoval,
                    sessionStore,
                    activeUniqueId: cachedUniqueId,
                    activeCapability: cachedCapability,
                    activeModelId: reportedModelId ?? schema.ModelId,
                    wasDuplicateRewrite: recordResult.WasAlreadyPassed,
                    recoveredFromFailure: recordResult.RecoveredFromFailure,
                    verifiedByReadback: writeResult.VerifiedByReadback,
                    lastWriteDuration: sw.Elapsed));

                carriedAttachedProbe = await WaitForRemovalOrSwapAsync(
                    client,
                    schema.ModelId,
                    target,
                    attachedProbe,
                    cachedUniqueId,
                    cachedCapability,
                    options,
                    ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var cancelled = BuildProgress(AutoProgrammingPhase.StoppedByUser, sessionStore);
            progress?.Report(cancelled);
            return cancelled;
        }

        var stopped = BuildProgress(AutoProgrammingPhase.StoppedByUser, sessionStore);
        progress?.Report(stopped);
        return stopped;
    }

    private static async Task<DriverPresenceProbeResult> WaitForAttachAsync(
        IAdapterClient client,
        string hintModelId,
        TargetAddress? target,
        AutoProgrammingOptions options,
        CancellationToken ct)
    {
        var consecutivePresent = 0;
        DriverPresenceProbeResult? lastPresent = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var probe = await ProbeSafelyAsync(client, hintModelId, target, ct).ConfigureAwait(false);
            var requiredCount = ResolveDebounceCount(options.AttachDebounceOverride, probe.RecommendedAttachDebounceCount);

            if (probe.IsPresent)
            {
                consecutivePresent++;
                lastPresent = probe;
                if (consecutivePresent >= requiredCount)
                {
                    return lastPresent;
                }
            }
            else
            {
                consecutivePresent = 0;
                lastPresent = null;
            }

            await DelayBetweenPollsAsync(options.PollIntervalMsOverride, probe.RecommendedPollDelayMs, ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task<DriverPresenceProbeResult?> WaitForRemovalOrSwapAsync(
        IAdapterClient client,
        string hintModelId,
        TargetAddress? target,
        DriverPresenceProbeResult previousProbe,
        string? previousUniqueId,
        DriverIdentityCapability previousCapability,
        AutoProgrammingOptions options,
        CancellationToken ct)
    {
        var consecutiveAbsent = 0;
        var consecutiveSwap = 0;
        string? pendingSwapId = null;
        DriverPresenceProbeResult? lastSwapProbe = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var probe = await ProbeSafelyAsync(client, hintModelId, target, ct).ConfigureAwait(false);
            var requiredRemove = ResolveDebounceCount(
                options.RemoveDebounceOverride,
                probe.RecommendedRemoveDebounceCount > 0
                    ? probe.RecommendedRemoveDebounceCount
                    : previousProbe.RecommendedRemoveDebounceCount);

            if (!probe.IsPresent)
            {
                consecutiveAbsent++;
                consecutiveSwap = 0;
                pendingSwapId = null;
                lastSwapProbe = null;

                if (consecutiveAbsent >= requiredRemove)
                {
                    return null;
                }
            }
            else
            {
                consecutiveAbsent = 0;

                // If the adapter exposes a verified hardware serial or NFC tag UID and the operator
                // swaps straight to a different unit on the pad, accept it after attach debounce.
                var currentUniqueId = AutoProgrammingSessionStore.NormalizeUniqueId(probe.UniqueId);
                if (previousCapability != DriverIdentityCapability.None &&
                    previousUniqueId is not null &&
                    probe.IdentityCapability != DriverIdentityCapability.None &&
                    currentUniqueId is not null &&
                    !string.Equals(currentUniqueId, previousUniqueId, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(pendingSwapId, currentUniqueId, StringComparison.OrdinalIgnoreCase))
                    {
                        consecutiveSwap++;
                    }
                    else
                    {
                        pendingSwapId = currentUniqueId;
                        consecutiveSwap = 1;
                    }

                    lastSwapProbe = probe;
                    var requiredAttach = ResolveDebounceCount(
                        options.AttachDebounceOverride,
                        probe.RecommendedAttachDebounceCount);

                    if (consecutiveSwap >= requiredAttach)
                    {
                        return lastSwapProbe;
                    }
                }
                else
                {
                    consecutiveSwap = 0;
                    pendingSwapId = null;
                    lastSwapProbe = null;
                }
            }

            await DelayBetweenPollsAsync(options.PollIntervalMsOverride, probe.RecommendedPollDelayMs, ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task<DriverPresenceProbeResult> ProbeSafelyAsync(
        IAdapterClient client,
        string hintModelId,
        TargetAddress? target,
        CancellationToken ct)
    {
        try
        {
            return await client.ProbeDriverPresenceAsync(hintModelId, target, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DriverPresenceProbeResult(
                IsPresent: false,
                DiagnosticDetail: ex.Message);
        }
    }

    private static int ResolveDebounceCount(int? overrideValue, int recommendedValue)
    {
        var candidate = overrideValue ?? recommendedValue;
        return Math.Max(1, candidate);
    }

    private static Task DelayBetweenPollsAsync(int? overrideMs, int recommendedMs, CancellationToken ct)
    {
        var delayMs = overrideMs ?? recommendedMs;
        if (delayMs <= 0)
        {
            return Task.CompletedTask;
        }

        return Task.Delay(delayMs, ct);
    }

    private static AutoProgrammingProgress BuildProgress(
        AutoProgrammingPhase phase,
        AutoProgrammingSessionStore store,
        string? activeUniqueId = null,
        DriverIdentityCapability activeCapability = DriverIdentityCapability.None,
        string? activeModelId = null,
        bool wasDuplicateRewrite = false,
        bool recoveredFromFailure = false,
        bool verifiedByReadback = false,
        string? errorMessage = null,
        TimeSpan? lastWriteDuration = null)
    {
        return new AutoProgrammingProgress(
            Phase: phase,
            CompletedCount: store.CompletedCount,
            FailedCount: store.FailedCount,
            BatchTargetCount: store.BatchTargetCount,
            ActiveUniqueId: activeUniqueId,
            ActiveIdentityCapability: activeCapability,
            ActiveModelId: activeModelId,
            WasDuplicateRewrite: wasDuplicateRewrite,
            RecoveredFromFailure: recoveredFromFailure,
            VerifiedByReadback: verifiedByReadback,
            ErrorMessage: errorMessage,
            LastWriteDuration: lastWriteDuration);
    }
}
