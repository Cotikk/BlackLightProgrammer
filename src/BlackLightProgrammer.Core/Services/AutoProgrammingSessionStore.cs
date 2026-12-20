using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Services;

/// <summary>
/// Tracks Auto Mode programming outcomes with T4TP ResultsDB-compatible unique-ID
/// deduplication (Option B: re-programming an already-passed SN succeeds and updates
/// the record without double-counting; retrying a failed SN transitions Failed -&gt; Completed).
/// Falls back cleanly to anonymous sequential counting when a driver exposes no unique ID.
/// </summary>
public sealed class AutoProgrammingSessionStore
{
    private readonly object _sync = new();
    private readonly Dictionary<string, AutoDriverAttemptRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private int _anonymousSequence;
    private int? _batchTargetCount;
    private bool _allowDuplicateSerials;

    public AutoProgrammingSessionStore(int? batchTargetCount = null, bool allowDuplicateSerials = false)
    {
        _batchTargetCount = NormalizeBatchTarget(batchTargetCount);
        _allowDuplicateSerials = allowDuplicateSerials;
    }

    public int? BatchTargetCount
    {
        get
        {
            lock (_sync)
            {
                return _batchTargetCount;
            }
        }
        set
        {
            lock (_sync)
            {
                _batchTargetCount = NormalizeBatchTarget(value);
            }
        }
    }

    public bool AllowDuplicateSerials
    {
        get
        {
            lock (_sync)
            {
                return _allowDuplicateSerials;
            }
        }
        set
        {
            lock (_sync)
            {
                _allowDuplicateSerials = value;
            }
        }
    }

    public int CompletedCount
    {
        get
        {
            lock (_sync)
            {
                return _records.Values.Count(r => r.Outcome == AutoProgrammingAttemptOutcome.Passed);
            }
        }
    }

    public int FailedCount
    {
        get
        {
            lock (_sync)
            {
                return _records.Values.Count(r => r.Outcome == AutoProgrammingAttemptOutcome.Failed);
            }
        }
    }

    public bool IsBatchReached
    {
        get
        {
            lock (_sync)
            {
                if (!_batchTargetCount.HasValue)
                {
                    return false;
                }

                var completed = _records.Values.Count(r => r.Outcome == AutoProgrammingAttemptOutcome.Passed);
                return completed >= _batchTargetCount.Value;
            }
        }
    }

    public IReadOnlyList<AutoDriverAttemptRecord> GetRecordsSnapshot()
    {
        lock (_sync)
        {
            return _records.Values
                .OrderBy(r => r.TimestampUtc)
                .ToArray();
        }
    }

    public AutoSessionRecordResult RecordAttempt(
        string? uniqueId,
        DriverIdentityCapability identityCapability,
        bool succeeded,
        string? errorMessage = null,
        DateTimeOffset? timestampUtc = null)
    {
        var outcome = succeeded
            ? AutoProgrammingAttemptOutcome.Passed
            : AutoProgrammingAttemptOutcome.Failed;
        var now = timestampUtc ?? DateTimeOffset.UtcNow;
        var normalizedId = NormalizeUniqueId(uniqueId);
        var useIdentityKey = !_allowDuplicateSerials &&
            identityCapability != DriverIdentityCapability.None &&
            normalizedId is not null;

        lock (_sync)
        {
            string recordKey;
            bool wasAlreadyPassed = false;
            bool recoveredFromFailure = false;

            if (useIdentityKey)
            {
                recordKey = $"{identityCapability}:{normalizedId}";
                if (_records.TryGetValue(recordKey, out var existing))
                {
                    if (existing.Outcome == AutoProgrammingAttemptOutcome.Passed &&
                        outcome == AutoProgrammingAttemptOutcome.Passed)
                    {
                        wasAlreadyPassed = true;
                    }
                    else if (existing.Outcome == AutoProgrammingAttemptOutcome.Failed &&
                             outcome == AutoProgrammingAttemptOutcome.Passed)
                    {
                        recoveredFromFailure = true;
                    }
                }
            }
            else
            {
                _anonymousSequence++;
                recordKey = $"anon:{_anonymousSequence}";
            }

            _records[recordKey] = new AutoDriverAttemptRecord(
                Key: recordKey,
                DisplayUniqueId: normalizedId,
                IdentityCapability: normalizedId is not null ? identityCapability : DriverIdentityCapability.None,
                Outcome: outcome,
                TimestampUtc: now,
                ErrorMessage: succeeded ? null : errorMessage);

            var completed = _records.Values.Count(r => r.Outcome == AutoProgrammingAttemptOutcome.Passed);
            var failed = _records.Values.Count(r => r.Outcome == AutoProgrammingAttemptOutcome.Failed);
            var batchReached = _batchTargetCount.HasValue && completed >= _batchTargetCount.Value;

            return new AutoSessionRecordResult(
                CompletedCount: completed,
                FailedCount: failed,
                WasAlreadyPassed: wasAlreadyPassed,
                RecoveredFromFailure: recoveredFromFailure,
                BatchReached: batchReached);
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _records.Clear();
            _anonymousSequence = 0;
        }
    }

    public static string? NormalizeUniqueId(string? rawUniqueId)
    {
        if (string.IsNullOrWhiteSpace(rawUniqueId))
        {
            return null;
        }

        var trimmed = rawUniqueId.Trim();
        if (string.Equals(trimmed, "0", StringComparison.Ordinal) ||
            trimmed.All(c => c == '0'))
        {
            return null;
        }

        return trimmed;
    }

    private static int? NormalizeBatchTarget(int? value) =>
        value.HasValue && value.Value > 0 ? value.Value : null;
}
