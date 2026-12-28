using System.Collections.Concurrent;
using TeleHub.Core.Models;

namespace TeleHub.Core.Proxies;

public sealed class DuckIpStickyPool(IDuckIpClient duckIpClient, TimeProvider? timeProvider = null)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _countryLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DuckIpLease> _leasesByCountry = new(StringComparer.Ordinal);

    public async Task<DuckIpLease> AcquireAsync(
        DuckIpSettingsEntity settings,
        string targetCountry,
        bool forceRefresh,
        CancellationToken ct)
    {
        if (settings.RotationMode == DuckIpRotationMode.PerAccount || forceRefresh)
        {
            return await duckIpClient.AcquireVerifiedNodeAsync(settings, targetCountry, ct).ConfigureAwait(false);
        }

        var gate = _countryLocks.GetOrAdd(targetCountry, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_leasesByCountry.TryGetValue(targetCountry, out var existing) && IsReusable(existing, settings.LifeMinutes))
            {
                return existing;
            }

            var fresh = await duckIpClient.AcquireVerifiedNodeAsync(settings, targetCountry, ct).ConfigureAwait(false);
            _leasesByCountry[targetCountry] = fresh;
            return fresh;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<DuckIpLease> RefreshAfterFailureAsync(
        DuckIpSettingsEntity settings,
        string targetCountry,
        DuckIpLease failedLease,
        CancellationToken ct)
    {
        var gate = _countryLocks.GetOrAdd(targetCountry, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_leasesByCountry.TryGetValue(targetCountry, out var current)
                && !ReferenceEquals(current, failedLease)
                && IsReusable(current, settings.LifeMinutes))
            {
                return current;
            }

            var fresh = await duckIpClient.AcquireVerifiedNodeAsync(settings, targetCountry, ct).ConfigureAwait(false);
            _leasesByCountry[targetCountry] = fresh;
            return fresh;
        }
        finally
        {
            gate.Release();
        }
    }

    private bool IsReusable(DuckIpLease lease, int lifeMinutes)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var reuseMinutes = lifeMinutes < 5 ? Math.Max(1, lifeMinutes) : Math.Max(5, lifeMinutes - 3);
        return clock.GetUtcNow() - lease.AcquiredAt < TimeSpan.FromMinutes(reuseMinutes);
    }
}
