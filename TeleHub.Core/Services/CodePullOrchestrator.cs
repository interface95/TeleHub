using System.Diagnostics;
using CSharpFunctionalExtensions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Proxies;
using TeleHub.Core.Results;
using TeleHub.Core.Telegram;

namespace TeleHub.Core.Services;

public sealed class CodePullOrchestrator(
    AccountRepository accounts,
    SettingsRepository settingsRepo,
    StaticProxyRepository staticProxies,
    PullRecordRepository pullRecords,
    DuckIpStickyPool duckIpPool,
    AccountMutexRegistry mutexRegistry,
    ITelegramAccountInspector telegramInspector,
    RateLimitAndCacheService rateLimiter,
    TimeProvider? timeProvider = null)
{
    private static readonly TimeSpan FullPipelineBudget = TimeSpan.FromSeconds(30);

    public async Task<Result<CodePullResponse, TeleHubError>> PullCodeResultAsync(
        string guid,
        string callerIp,
        int? afterMessageId,
        int waitSeconds,
        bool bypassPublicSwitch,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var clock = timeProvider ?? TimeProvider.System;
        var sys = settingsRepo.GetSystemSettings();

        if (!bypassPublicSwitch)
        {
            var rateCheck = rateLimiter.CheckPublicEndpointNotAbusedResult(callerIp);
            if (rateCheck.IsFailure)
            {
                return Result.Failure<CodePullResponse, TeleHubError>(rateCheck.Error);
            }

            if (!sys.PublicApiEnabled)
            {
                return Result.Failure<CodePullResponse, TeleHubError>(
                    TeleHubError.ServiceUnavailable("MAINTENANCE_MODE", "系统维护中，请稍后再试"));
            }
        }

        var (account, revoked) = accounts.GetByGuid(guid);
        if (account is null)
        {
            if (!bypassPublicSwitch)
            {
                rateLimiter.RecordPublicInvalidAccess(callerIp);
            }

            return Result.Failure<CodePullResponse, TeleHubError>(
                TeleHubError.NotFound("GUID_NOT_FOUND", revoked ? "接码链接已重置作废" : "接码 GUID 不存在"));
        }

        var policyCheck = ValidateAccountAndLinkPolicy(account, clock.GetUtcNow(), sys, callerIp, bypassPublicSwitch);
        if (policyCheck.IsFailure)
        {
            return Result.Failure<CodePullResponse, TeleHubError>(policyCheck.Error);
        }

        // 命中单号短期缓存时直接返回，不触发达可云提取与 TG 连接
        if (afterMessageId is null && waitSeconds <= 0)
        {
            var cachedMaybe = rateLimiter.TryGetCachedCode(account.Id, sys.CacheSeconds);
            if (cachedMaybe.HasValue)
            {
                var cached = cachedMaybe.Value;
                sw.Stop();
                pullRecords.Insert(new PullRecordInsert(
                    account.Guid,
                    account.Name,
                    account.Phone,
                    PullActionType.CodePull,
                    cached.Status == "ready" ? PullResultKind.Success : PullResultKind.NoCode,
                    cached.Code,
                    null,
                    cached.Status == "ready" ? "命中短期缓存" : "缓存：暂无新验证码",
                    callerIp,
                    null,
                    account.CountryCode,
                    true,
                    (int)sw.ElapsedMilliseconds));
                return Result.Success<CodePullResponse, TeleHubError>(cached);
            }
        }

        using var budgetCts = new CancellationTokenSource(FullPipelineBudget, clock);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, budgetCts.Token);
        var token = linkedCts.Token;

        await using var accountLock = await mutexRegistry.AcquireAsync(account.Id, token).ConfigureAwait(false);

        // 持锁后再次校验状态与单号限流
        var lockedAccountMaybe = accounts.GetById(account.Id);
        if (lockedAccountMaybe.HasNoValue)
        {
            return Result.Failure<CodePullResponse, TeleHubError>(
                TeleHubError.NotFound("GUID_NOT_FOUND", "账号不存在"));
        }

        account = lockedAccountMaybe.Value;
        var lockedPolicyCheck = ValidateAccountAndLinkPolicy(account, clock.GetUtcNow(), sys, callerIp, bypassPublicSwitch);
        if (lockedPolicyCheck.IsFailure)
        {
            return Result.Failure<CodePullResponse, TeleHubError>(lockedPolicyCheck.Error);
        }

        var pullRateCheck = rateLimiter.CheckAndRecordAccountPullRateResult(account.Id, sys);
        if (pullRateCheck.IsFailure)
        {
            return Result.Failure<CodePullResponse, TeleHubError>(pullRateCheck.Error);
        }

        if (account.SessionPayload is not { } session)
        {
            return Result.Failure<CodePullResponse, TeleHubError>(
                TeleHubError.Gone("SESSION_MISSING", "账号会话数据缺失或已销毁"));
        }

        var proxyResult = await ResolveProxyAsync(account, callerIp, sw, token).ConfigureAwait(false);
        if (proxyResult.IsFailure)
        {
            return Result.Failure<CodePullResponse, TeleHubError>(proxyResult.Error);
        }

        var (proxy, lease, duckSettings, targetCountry) = proxyResult.Value;

        var pullResult = await telegramInspector.PullServiceMessagesAsync(
            session,
            proxy,
            afterMessageId,
            Math.Clamp(waitSeconds, 0, 15),
            token).ConfigureAwait(false);

        // 若使用达可云且遇到代理/509 网络中断，加锁换一条同国新节点重试一次
        if (!pullResult.Succeeded && lease is not null && duckSettings is not null && IsRetryableProxyFailure(pullResult.ErrorCode))
        {
            var refreshed = await duckIpPool.RefreshAfterFailureAsync(duckSettings, targetCountry!, lease, token).ConfigureAwait(false);
            if (refreshed.IsFailure)
            {
                return Result.Failure<CodePullResponse, TeleHubError>(refreshed.Error);
            }

            proxy = refreshed.Value.Proxy;
            pullResult = await telegramInspector.PullServiceMessagesAsync(
                session,
                proxy,
                afterMessageId,
                Math.Clamp(waitSeconds, 0, 15),
                token).ConfigureAwait(false);
        }

        sw.Stop();

        if (!pullResult.Succeeded)
        {
            accounts.MarkCheckResult(account.Id, pullResult.ResultingStatus, pullResult.FloodWaitSeconds);
            pullRecords.Insert(new PullRecordInsert(
                account.Guid,
                account.Name,
                account.Phone,
                PullActionType.CodePull,
                PullResultKind.Error,
                null,
                pullResult.ErrorCode,
                pullResult.ErrorDetail,
                callerIp,
                proxy.ExitIp,
                proxy.CountryCode ?? account.CountryCode,
                false,
                (int)sw.ElapsedMilliseconds));

            if (pullResult.ResultingStatus == AccountStatus.Invalid)
            {
                return Result.Failure<CodePullResponse, TeleHubError>(
                    TeleHubError.Gone("ACCOUNT_INVALID", "账号已失效（死号已熔断）", pullResult.ErrorDetail));
            }

            if (pullResult.ResultingStatus == AccountStatus.Cooldown)
            {
                var wait = pullResult.FloodWaitSeconds ?? 60;
                return Result.Failure<CodePullResponse, TeleHubError>(
                    TeleHubError.TooManyRequests("TG_FLOOD_WAIT", "Telegram 官方限流冷却中", wait, pullResult.ErrorDetail));
            }

            return Result.Failure<CodePullResponse, TeleHubError>(
                TeleHubError.ServiceUnavailable(pullResult.ErrorCode ?? "TELEGRAM_CONNECT_FAILED", "Telegram 连接失败", pullResult.ErrorDetail));
        }

        var now = clock.GetUtcNow();
        var effectiveMaxPulls = account.MaxSuccessPulls ?? sys.DefaultMaxCodePulls;
        var effectiveMaxFiles = account.MaxFileDownloads ?? sys.DefaultMaxFileDownloads;
        int? remainingDownloads = effectiveMaxFiles switch
        {
            0 => 0,
            > 0 => Math.Max(0, effectiveMaxFiles.Value - account.FileDownloadCount),
            _ => null,
        };

        var recentCodes = ExtractRecentCodes(pullResult.Messages, now, sys.MaxCodeAgeSeconds, afterMessageId);
        if (recentCodes.Count == 0)
        {
            accounts.MarkCodePullOutcome(account.Id, AccountStatus.Ready, null, null, incrementSuccessPull: false);
            var noCodeResp = new CodePullResponse(
                account.Guid,
                "no_code",
                null,
                account.Phone,
                null,
                account.TwoFactorPassword,
                null,
                null,
                null,
                [],
                false,
                effectiveMaxPulls.HasValue ? Math.Max(0, effectiveMaxPulls.Value - account.SuccessPullCount) : null,
                account.LinkExpiresAt,
                remainingDownloads);

            pullRecords.Insert(new PullRecordInsert(
                account.Guid,
                account.Name,
                account.Phone,
                PullActionType.CodePull,
                PullResultKind.NoCode,
                null,
                null,
                $"暂无 {sys.MaxCodeAgeSeconds}s 内官方 777000 新验证码",
                callerIp,
                proxy.ExitIp,
                proxy.CountryCode ?? account.CountryCode,
                false,
                (int)sw.ElapsedMilliseconds));

            return noCodeResp;
        }

        var latest = recentCodes[0];
        accounts.MarkCodePullOutcome(account.Id, AccountStatus.Ready, latest.Code, null, incrementSuccessPull: true);

        var remainingPulls = effectiveMaxPulls.HasValue
            ? Math.Max(0, effectiveMaxPulls.Value - (account.SuccessPullCount + 1))
            : (int?)null;

        var readyResp = new CodePullResponse(
            account.Guid,
            "ready",
            latest.CodeType == TelegramCodeType.WebLoginCode ? "web_login_code" : "app_login_code",
            account.Phone,
            latest.Code,
            account.TwoFactorPassword,
            latest.MessageId,
            latest.ReceivedAt,
            latest.AgeSeconds,
            recentCodes.Select(c => new RecentCodeItemDto(c.Code, c.ReceivedAt, c.AgeSeconds)).ToList(),
            false,
            remainingPulls,
            account.LinkExpiresAt,
            remainingDownloads);

        rateLimiter.SetCachedCode(account.Id, readyResp, sys.CacheSeconds);
        pullRecords.Insert(new PullRecordInsert(
            account.Guid,
            account.Name,
            account.Phone,
            PullActionType.CodePull,
            PullResultKind.Success,
            latest.Code,
            null,
            "已提取官方 777000 登录码",
            callerIp,
            proxy.ExitIp,
            proxy.CountryCode ?? account.CountryCode,
            false,
            (int)sw.ElapsedMilliseconds));

        return readyResp;
    }

    public Task<Result<CodePullResponse, TeleHubError>> PullBuyerCodeResultAsync(
        string prefix,
        string guid,
        int? afterMessageId,
        int? waitSeconds,
        string callerIp,
        CancellationToken ct)
    {
        var sys = settingsRepo.GetSystemSettings();
        if (!string.Equals(prefix, sys.LinkPrefix, StringComparison.Ordinal))
        {
            return Task.FromResult(Result.Failure<CodePullResponse, TeleHubError>(
                TeleHubError.NotFound("PREFIX_NOT_FOUND", "接码路径不存在")));
        }

        return PullCodeResultAsync(
            guid,
            callerIp,
            afterMessageId,
            Math.Clamp(waitSeconds ?? 0, 0, 15),
            bypassPublicSwitch: false,
            ct);
    }

    private UnitResult<TeleHubError> ValidateAccountAndLinkPolicy(
        AccountEntity account,
        DateTimeOffset now,
        SystemSettingsEntity sys,
        string callerIp,
        bool bypassPublicSwitch)
    {
        if (account.Status == AccountStatus.Archived)
        {
            return UnitResult.Failure(TeleHubError.Gone("SESSION_ARCHIVED", "账号已结单归档（后台 Session 已销毁）"));
        }

        if (account.Status == AccountStatus.Invalid)
        {
            return UnitResult.Failure(TeleHubError.Gone("ACCOUNT_INVALID", "账号已失效（死号已熔断）"));
        }

        if (!account.LinkEnabled)
        {
            if (!bypassPublicSwitch)
            {
                rateLimiter.RecordPublicInvalidAccess(callerIp);
            }

            return UnitResult.Failure(TeleHubError.Forbidden("LINK_DISABLED", "接码链接已停用"));
        }

        if (account.LinkExpiresAt is { } exp && now >= exp)
        {
            return UnitResult.Failure(TeleHubError.Gone("LINK_EXPIRED", "接码链接已过期"));
        }

        var effectiveMaxPulls = account.MaxSuccessPulls ?? sys.DefaultMaxCodePulls;
        if (effectiveMaxPulls == 0)
        {
            return UnitResult.Failure(TeleHubError.Forbidden("CODE_PULL_DISABLED", "验证码获取已停用"));
        }

        if (effectiveMaxPulls is > 0 && account.SuccessPullCount >= effectiveMaxPulls.Value)
        {
            return UnitResult.Failure(TeleHubError.Forbidden("QUOTA_EXCEEDED", "已达最大成功取码次数上限"));
        }

        if (account.Status == AccountStatus.Cooldown && account.CooldownUntil is { } until && until > now)
        {
            var waitSec = Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
            return UnitResult.Failure(TeleHubError.TooManyRequests(
                "TG_FLOOD_WAIT",
                "账号处于 Telegram 限流冷却期",
                waitSec,
                $"请 {waitSec} 秒后再试"));
        }

        return UnitResult.Success<TeleHubError>();
    }

    private async Task<Result<(ProxyEndpoint Proxy, DuckIpLease? Lease, DuckIpSettingsEntity? DuckSettings, string? TargetCountry), TeleHubError>> ResolveProxyAsync(
        AccountEntity account,
        string callerIp,
        Stopwatch sw,
        CancellationToken ct)
    {
        if (account.StaticProxyId is { } staticId
            && staticProxies.GetById(staticId) is { HasValue: true, Value: { Enabled: true } staticProxy })
        {
            var endpoint = new ProxyEndpoint(
                staticProxy.Protocol,
                staticProxy.Host,
                staticProxy.Port,
                staticProxy.Username,
                staticProxy.Password,
                staticProxy.Host,
                account.CountryCode);
            return Result.Success<(ProxyEndpoint, DuckIpLease?, DuckIpSettingsEntity?, string?), TeleHubError>(
                (endpoint, null, null, null));
        }

        var duckSettings = settingsRepo.GetDuckIpSettings();
        var countryResult = CountryDialCatalog.ResolveTargetCountry(duckSettings.CountryCode, account.CountryCode);
        if (countryResult.IsFailure)
        {
            var err = TeleHubError.ServiceUnavailable("PROXY_UNAVAILABLE", "代理国家校验失败", countryResult.Error);
            RecordProxyFailure(account, callerIp, sw, err);
            return Result.Failure<(ProxyEndpoint, DuckIpLease?, DuckIpSettingsEntity?, string?), TeleHubError>(err);
        }

        var targetCountry = countryResult.Value;
        var matchResult = CountryDialCatalog.ValidatePhoneMatchesCountry(account.Phone, targetCountry);
        if (matchResult.IsFailure)
        {
            var err = TeleHubError.BadRequest("COUNTRY_MISMATCH", "国家校验未通过", matchResult.Error);
            RecordProxyFailure(account, callerIp, sw, err);
            return Result.Failure<(ProxyEndpoint, DuckIpLease?, DuckIpSettingsEntity?, string?), TeleHubError>(err);
        }

        var leaseResult = await duckIpPool.AcquireAsync(duckSettings, targetCountry, forceRefresh: false, ct).ConfigureAwait(false);
        if (leaseResult.IsFailure)
        {
            RecordProxyFailure(account, callerIp, sw, leaseResult.Error);
            return Result.Failure<(ProxyEndpoint, DuckIpLease?, DuckIpSettingsEntity?, string?), TeleHubError>(leaseResult.Error);
        }

        var lease = leaseResult.Value;
        return Result.Success<(ProxyEndpoint, DuckIpLease?, DuckIpSettingsEntity?, string?), TeleHubError>(
            (lease.Proxy, lease, duckSettings, targetCountry));
    }

    private void RecordProxyFailure(AccountEntity account, string callerIp, Stopwatch sw, TeleHubError error)
    {
        pullRecords.Insert(new PullRecordInsert(
            account.Guid,
            account.Name,
            account.Phone,
            PullActionType.CodePull,
            PullResultKind.Error,
            null,
            error.Code,
            error.Detail ?? error.Title,
            callerIp,
            null,
            account.CountryCode,
            false,
            (int)sw.ElapsedMilliseconds));
    }

    private static bool IsRetryableProxyFailure(string? errorCode) =>
        errorCode is "PROXY_IO_ERROR" or "TIMEOUT" or "ConnectionReset" or "ConnectionRefused" or "TimedOut";

    private static List<(string Code, TelegramCodeType CodeType, int MessageId, DateTimeOffset ReceivedAt, int AgeSeconds)> ExtractRecentCodes(
        IReadOnlyList<TelegramServiceMessage> messages,
        DateTimeOffset now,
        int maxCodeAgeSeconds,
        int? afterMessageId)
    {
        var list = new List<(string Code, TelegramCodeType CodeType, int MessageId, DateTimeOffset ReceivedAt, int AgeSeconds)>();
        foreach (var msg in messages.OrderByDescending(m => m.MessageId))
        {
            if (afterMessageId is > 0 && msg.MessageId <= afterMessageId.Value)
            {
                continue;
            }

            var age = Math.Max(0, (int)(now - msg.ReceivedAt).TotalSeconds);
            if (age > maxCodeAgeSeconds)
            {
                continue;
            }

            var parsedMaybe = TelegramCodeParser.Extract(msg.Text);
            if (parsedMaybe.HasNoValue)
            {
                continue;
            }

            var parsed = parsedMaybe.Value;

            list.Add((parsed.Code, parsed.CodeType, msg.MessageId, msg.ReceivedAt, age));
            if (list.Count >= 3)
            {
                break;
            }
        }

        return list;
    }
}
