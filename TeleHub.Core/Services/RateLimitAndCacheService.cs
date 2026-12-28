using System.Collections.Concurrent;
using CSharpFunctionalExtensions;
using TeleHub.Core.Models;
using TeleHub.Core.Results;

namespace TeleHub.Core.Services;

public sealed class RateLimitAndCacheService(TimeProvider? timeProvider = null)
{
    private readonly ConcurrentDictionary<string, LoginFailureState> _loginFailures = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SlidingWindowCounter> _publicProbeCounters = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, AccountPullTracker> _accountTrackers = new();
    private readonly ConcurrentDictionary<long, CachedPullEntry> _pullCache = new();

    public void EnsureLoginNotLocked(string callerIp)
    {
        var check = CheckLoginNotLockedResult(callerIp);
        if (check.IsFailure)
        {
            throw new TeleHubException(
                check.Error.StatusCode,
                check.Error.Code,
                check.Error.Title,
                check.Error.Detail,
                check.Error.RetryAfterSeconds);
        }
    }

    public UnitResult<TeleHubError> CheckLoginNotLockedResult(string callerIp)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        if (!_loginFailures.TryGetValue(callerIp, out var state) || state.LockedUntil <= now)
        {
            return UnitResult.Success<TeleHubError>();
        }

        var retry = Math.Max(1, (int)Math.Ceiling((state.LockedUntil - now).TotalSeconds));
        return UnitResult.Failure(TeleHubError.TooManyRequests(
            "LOGIN_LOCKED",
            "登录失败次数过多，已临时锁定",
            retry,
            $"请 {retry} 秒后再试"));
    }

    public void RecordLoginFailure(string callerIp)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        _loginFailures.AddOrUpdate(
            callerIp,
            _ => new LoginFailureState(1, DateTimeOffset.MinValue),
            (_, existing) =>
            {
                if (existing.LockedUntil > now)
                {
                    return existing;
                }

                var nextCount = existing.Count + 1;
                if (nextCount >= 5)
                {
                    return new LoginFailureState(0, now.AddMinutes(15));
                }

                return new LoginFailureState(nextCount, DateTimeOffset.MinValue);
            });
    }

    public void ClearLoginFailures(string callerIp)
    {
        _loginFailures.TryRemove(callerIp, out _);
    }

    public void EnsurePublicEndpointNotAbused(string callerIp)
    {
        var check = CheckPublicEndpointNotAbusedResult(callerIp);
        if (check.IsFailure)
        {
            throw new TeleHubException(
                check.Error.StatusCode,
                check.Error.Code,
                check.Error.Title,
                check.Error.Detail,
                check.Error.RetryAfterSeconds);
        }
    }

    public UnitResult<TeleHubError> CheckPublicEndpointNotAbusedResult(string callerIp)
    {
        if (!_publicProbeCounters.TryGetValue(callerIp, out var counter))
        {
            return UnitResult.Success<TeleHubError>();
        }

        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        lock (counter)
        {
            counter.PruneOlderThan(now.AddMinutes(-1));
            if (counter.Count >= 30)
            {
                return UnitResult.Failure(TeleHubError.TooManyRequests(
                    "PUBLIC_RATE_LIMITED",
                    "请求过于频繁",
                    60,
                    "同一 IP 连续触发无效访问过多，请 1 分钟后再试"));
            }
        }

        return UnitResult.Success<TeleHubError>();
    }

    public void RecordPublicInvalidAccess(string callerIp)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        var counter = _publicProbeCounters.GetOrAdd(callerIp, _ => new SlidingWindowCounter());
        lock (counter)
        {
            counter.PruneOlderThan(now.AddMinutes(-1));
            counter.Add(now);
        }
    }

    public CodePullResponse? TryGetCachedCode(long accountId, int cacheSeconds)
    {
        if (cacheSeconds <= 0)
        {
            return null;
        }

        var clock = timeProvider ?? TimeProvider.System;
        if (!_pullCache.TryGetValue(accountId, out var entry))
        {
            return null;
        }

        if (clock.GetUtcNow() - entry.CachedAt > TimeSpan.FromSeconds(cacheSeconds))
        {
            _pullCache.TryRemove(accountId, out _);
            return null;
        }

        return entry.Response with { CacheHit = true };
    }

    public void SetCachedCode(long accountId, CodePullResponse response, int cacheSeconds)
    {
        if (cacheSeconds <= 0)
        {
            return;
        }

        var clock = timeProvider ?? TimeProvider.System;
        _pullCache[accountId] = new CachedPullEntry(clock.GetUtcNow(), response);
    }

    public void InvalidateAccountCache(long accountId)
    {
        _pullCache.TryRemove(accountId, out _);
    }

    public void CheckAndRecordAccountPullRate(long accountId, SystemSettingsEntity settings)
    {
        var check = CheckAndRecordAccountPullRateResult(accountId, settings);
        if (check.IsFailure)
        {
            throw new TeleHubException(
                check.Error.StatusCode,
                check.Error.Code,
                check.Error.Title,
                check.Error.Detail,
                check.Error.RetryAfterSeconds);
        }
    }

    public UnitResult<TeleHubError> CheckAndRecordAccountPullRateResult(long accountId, SystemSettingsEntity settings)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        var tracker = _accountTrackers.GetOrAdd(accountId, _ => new AccountPullTracker());

        lock (tracker)
        {
            if (tracker.LastPullAt != DateTimeOffset.MinValue)
            {
                var elapsed = now - tracker.LastPullAt;
                if (elapsed.TotalSeconds < settings.MinIntervalSeconds)
                {
                    var retry = Math.Max(1, (int)Math.Ceiling(settings.MinIntervalSeconds - elapsed.TotalSeconds));
                    return UnitResult.Failure(TeleHubError.TooManyRequests(
                        "ACCOUNT_MIN_INTERVAL",
                        "单号请求过于频繁",
                        retry,
                        $"请 {retry} 秒后再试"));
                }
            }

            tracker.Prune(now);
            if (tracker.MinuteCount >= settings.PerMinute)
            {
                return UnitResult.Failure(TeleHubError.TooManyRequests(
                    "ACCOUNT_MINUTE_LIMIT",
                    "已达单号每分钟取码上限",
                    60,
                    "请 60 秒后再试"));
            }

            if (tracker.DailyCount >= settings.DailyLimit)
            {
                return UnitResult.Failure(TeleHubError.TooManyRequests(
                    "ACCOUNT_DAILY_LIMIT",
                    "已达单号每日取码上限",
                    3600,
                    "请明日再试"));
            }

            tracker.Record(now);
            return UnitResult.Success<TeleHubError>();
        }
    }

    private sealed record LoginFailureState(int Count, DateTimeOffset LockedUntil);

    private sealed record CachedPullEntry(DateTimeOffset CachedAt, CodePullResponse Response);

    private sealed class SlidingWindowCounter
    {
        private readonly Queue<DateTimeOffset> _timestamps = new();

        public int Count => _timestamps.Count;

        public void Add(DateTimeOffset ts) => _timestamps.Enqueue(ts);

        public void PruneOlderThan(DateTimeOffset cutoff)
        {
            while (_timestamps.Count > 0 && _timestamps.Peek() < cutoff)
            {
                _timestamps.Dequeue();
            }
        }
    }

    private sealed class AccountPullTracker
    {
        private readonly Queue<DateTimeOffset> _minuteWindow = new();
        private readonly Queue<DateTimeOffset> _dayWindow = new();

        public DateTimeOffset LastPullAt { get; private set; } = DateTimeOffset.MinValue;

        public int MinuteCount => _minuteWindow.Count;

        public int DailyCount => _dayWindow.Count;

        public void Prune(DateTimeOffset now)
        {
            var minCutoff = now.AddMinutes(-1);
            while (_minuteWindow.Count > 0 && _minuteWindow.Peek() < minCutoff)
            {
                _minuteWindow.Dequeue();
            }

            var dayCutoff = now.AddDays(-1);
            while (_dayWindow.Count > 0 && _dayWindow.Peek() < dayCutoff)
            {
                _dayWindow.Dequeue();
            }
        }

        public void Record(DateTimeOffset now)
        {
            LastPullAt = now;
            _minuteWindow.Enqueue(now);
            _dayWindow.Enqueue(now);
        }
    }
}
