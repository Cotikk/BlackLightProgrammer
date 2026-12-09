using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Services;

public sealed record TransportLease(
    string BrandId,
    string PortId,
    TransportKind Kind,
    DateTimeOffset AcquiredAtUtc);

public sealed class TransportLeaseManager
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private TransportLease? _activeLease;

    public TransportLease? ActiveLease
    {
        get
        {
            lock (_stateLock)
            {
                return _activeLease;
            }
        }
    }

    public async Task<TransportLease> AcquireAsync(
        string brandId,
        string portId,
        TransportKind kind,
        Func<CancellationToken, Task> disconnectActiveAsync,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(brandId);
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);
        ArgumentNullException.ThrowIfNull(disconnectActiveAsync);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            TransportLease? previous;
            lock (_stateLock)
            {
                previous = _activeLease;
            }

            if (previous is not null)
            {
                await disconnectActiveAsync(ct).ConfigureAwait(false);
                lock (_stateLock)
                {
                    _activeLease = null;
                }
            }

            var nextLease = new TransportLease(brandId, portId, kind, DateTimeOffset.UtcNow);
            lock (_stateLock)
            {
                _activeLease = nextLease;
            }

            return nextLease;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ReleaseAsync(string brandId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(brandId);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ClearIfMatching(brandId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void ForceRelease(string brandId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(brandId);
        ClearIfMatching(brandId);
    }

    private void ClearIfMatching(string brandId)
    {
        lock (_stateLock)
        {
            if (_activeLease is not null &&
                string.Equals(_activeLease.BrandId, brandId, StringComparison.OrdinalIgnoreCase))
            {
                _activeLease = null;
            }
        }
    }
}
