using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Services;

public enum DriverReadWaitPhase
{
    Idle,
    WaitingForDriver,
    DriverDetectedReading,
    ContactLostRetrying,
    Completed,
    Cancelled,
    Failed
}

public sealed record DriverReadProbeHit(
    string BrandId,
    string? ModelId,
    int RecommendedPollDelayMs);

public sealed record DriverReadWaitProgress(
    DriverReadWaitPhase Phase,
    string? BrandId = null,
    string? DetectedModelId = null,
    int AttemptCount = 0,
    string? DetailMessage = null);

public sealed class DriverReadWaitCoordinator
{
    private static readonly string[] FatalProgrammerTokens =
    [
        "No OSRAM DALI magic interface found",
        "FEIG NFC reader not found",
        "(200)",
        "(205)",
        "(206)",
        "(700)",
        "MagicNotFound",
        "MagicDisconnected",
        "was disconnected",
        "Cannot open COM",
        "port does not exist",
        "Access to the port",
        "Specified PI not found"
    ];

    public async Task<(DriverReadProbeHit Hit, DriverSnapshot Snapshot)> WaitAndReadAsync(
        Func<CancellationToken, Task<(DriverReadProbeHit? Hit, int NextPollDelayMs)>> probeOnceAsync,
        Func<DriverReadProbeHit, CancellationToken, Task<DriverSnapshot>> readDriverAsync,
        IProgress<DriverReadWaitProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(probeOnceAsync);
        ArgumentNullException.ThrowIfNull(readDriverAsync);

        var attempt = 0;
        progress?.Report(new DriverReadWaitProgress(DriverReadWaitPhase.WaitingForDriver));

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            DriverReadProbeHit? hit;
            int nextPollDelayMs;
            try
            {
                (hit, nextPollDelayMs) = await probeOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                progress?.Report(new DriverReadWaitProgress(DriverReadWaitPhase.Cancelled, AttemptCount: attempt));
                throw;
            }
            catch (Exception ex) when (IsFatalProgrammerError(ex))
            {
                progress?.Report(new DriverReadWaitProgress(
                    DriverReadWaitPhase.Failed,
                    AttemptCount: attempt,
                    DetailMessage: ex.Message));
                throw;
            }

            if (hit is null)
            {
                var clampedDelay = Math.Clamp(nextPollDelayMs, 100, 1000);
                try
                {
                    await Task.Delay(clampedDelay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    progress?.Report(new DriverReadWaitProgress(DriverReadWaitPhase.Cancelled, AttemptCount: attempt));
                    throw;
                }

                continue;
            }

            ct.ThrowIfCancellationRequested();
            attempt++;
            progress?.Report(new DriverReadWaitProgress(
                DriverReadWaitPhase.DriverDetectedReading,
                hit.BrandId,
                hit.ModelId,
                attempt));

            try
            {
                var snapshot = await readDriverAsync(hit, ct).ConfigureAwait(false);
                progress?.Report(new DriverReadWaitProgress(
                    DriverReadWaitPhase.Completed,
                    hit.BrandId,
                    snapshot.ModelId ?? hit.ModelId,
                    attempt));
                return (hit, snapshot);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                progress?.Report(new DriverReadWaitProgress(
                    DriverReadWaitPhase.Cancelled,
                    hit.BrandId,
                    hit.ModelId,
                    attempt));
                throw;
            }
            catch (Exception ex) when (IsFatalProgrammerError(ex))
            {
                progress?.Report(new DriverReadWaitProgress(
                    DriverReadWaitPhase.Failed,
                    hit.BrandId,
                    hit.ModelId,
                    attempt,
                    ex.Message));
                throw;
            }
            catch (Exception ex)
            {
                progress?.Report(new DriverReadWaitProgress(
                    DriverReadWaitPhase.ContactLostRetrying,
                    hit.BrandId,
                    hit.ModelId,
                    attempt,
                    ex.Message));

                var retryDelay = Math.Clamp(hit.RecommendedPollDelayMs, 200, 1000);
                try
                {
                    await Task.Delay(retryDelay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    progress?.Report(new DriverReadWaitProgress(
                        DriverReadWaitPhase.Cancelled,
                        hit.BrandId,
                        hit.ModelId,
                        attempt));
                    throw;
                }

                progress?.Report(new DriverReadWaitProgress(
                    DriverReadWaitPhase.WaitingForDriver,
                    AttemptCount: attempt));
            }
        }
    }

    public static bool IsFatalProgrammerError(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        if (ex is AdapterCrashedException)
        {
            return true;
        }

        return IsFatalProgrammerDiagnostic(ex.Message) ||
               IsFatalProgrammerDiagnostic(ex.GetType().Name);
    }

    public static bool IsFatalProgrammerDiagnostic(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        foreach (var token in FatalProgrammerTokens)
        {
            if (message.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
