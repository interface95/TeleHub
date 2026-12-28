using System.Collections.Concurrent;
using CSharpFunctionalExtensions;
using TeleHub.Core.Models;
using TeleHub.Core.Results;

namespace TeleHub.Core.Proxies;

public sealed class DuckIpStickyPool(IDuckIpClient duckIpClient, TimeProvider? timeProvider = null)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _countryLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DuckIpLease> _leasesByCountry = new(StringComparer.Ordinal);

    public async Task<Result<DuckIpLease, TeleHubError>> AcquireAsync(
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
                return Result.Success<DuckIpLease, TeleHubError>(existing);
            }

            var freshResult = await duckIpClient.AcquireVerifiedNodeAsync(settings, targetCountry, ct).ConfigureAwait(false);
            if (freshResult.IsSuccess)
            {
                _leasesByCountry[targetCountry] = freshResult.Value;
            }

            return freshResult;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<Result<DuckIpLease, TeleHubError>> RefreshAfterFailureAsync(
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
                return Result.Success<DuckIpLease, TeleHubError>(current);
            }

            var freshResult = await duckIpClient.AcquireVerifiedNodeAsync(settings, targetCountry, ct).ConfigureAwait(false);
            if (freshResult.IsSuccess)
            {
                _leasesByCountry[targetCountry] = freshResult.Value;
            }

            return freshResult;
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
