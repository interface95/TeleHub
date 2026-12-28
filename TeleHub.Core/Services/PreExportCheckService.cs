using System.Diagnostics;
using CSharpFunctionalExtensions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Proxies;
using TeleHub.Core.Results;
using TeleHub.Core.Telegram;

namespace TeleHub.Core.Services;

public sealed class PreExportCheckService(
    AccountRepository accounts,
    SettingsRepository settingsRepo,
    StaticProxyRepository staticProxies,
    PullRecordRepository pullRecords,
    DuckIpStickyPool duckIpPool,
    AccountMutexRegistry mutexRegistry,
    ITelegramAccountInspector telegramInspector,
    TimeProvider? timeProvider = null)
{
    public async Task<Result<PreExportCheckResponse, TeleHubError>> CheckResultAsync(
        IReadOnlyList<TargetItem> targets,
        string callerIp,
        CancellationToken ct)
    {
        var targetsResult = Result.Success<IReadOnlyList<TargetItem>, TeleHubError>(targets)
            .Ensure(t => t.Count > 0, TeleHubError.BadRequest("EMPTY_TARGETS", "请至少选择一个账号"))
            .Bind(accounts.GetByTargetsResult);
        if (targetsResult.IsFailure)
        {
            return Result.Failure<PreExportCheckResponse, TeleHubError>(targetsResult.Error);
        }

        var accountList = targetsResult.Value;
        var sys = settingsRepo.GetSystemSettings();
        var concurrency = Math.Clamp(sys.CheckConcurrency, 1, 10);
        var results = new PreExportCheckItemDto[accountList.Count];

        using var sem = new SemaphoreSlim(concurrency, concurrency);
        var tasks = new List<Task>(accountList.Count);
        for (var i = 0; i < accountList.Count; i++)
        {
            var index = i;
            var acc = accountList[i];
            tasks.Add(Task.Run(async () =>
            {
                await sem.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    results[index] = await CheckSingleAsync(acc, callerIp, ct).ConfigureAwait(false);
                }
                finally
                {
                    sem.Release();
                }
            }, ct));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var clock = timeProvider ?? TimeProvider.System;
        var ready = results.Count(r => r.Exportable);
        return Result.Success<PreExportCheckResponse, TeleHubError>(new PreExportCheckResponse(
            clock.GetUtcNow(),
            new PreExportCheckSummaryDto(results.Length, ready, results.Length - ready),
            results));
    }

    private async Task<PreExportCheckItemDto> CheckSingleAsync(
        AccountEntity account,
        string callerIp,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var clock = timeProvider ?? TimeProvider.System;

        if (account.Status == AccountStatus.Archived)
        {
            var now = clock.GetUtcNow();
            pullRecords.Insert(new PullRecordInsert(
                account.Guid, account.Name, account.Phone, PullActionType.PreExportCheck,
                PullResultKind.Error, null, "SESSION_ARCHIVED", "已结单归档（Session 已销毁）",
                callerIp, null, account.CountryCode, false, 0));
            return new PreExportCheckItemDto(
                account.Id, account.Version, account.Guid, account.Name,
                false, "invalid", "已结单归档（Session 已销毁）", now);
        }

        await using var accountLock = await mutexRegistry.AcquireAsync(account.Id, ct).ConfigureAwait(false);
        account = accounts.GetById(account.Id).GetValueOrDefault(account);

        if (account.SessionPayload is not { } session)
        {
            var now = clock.GetUtcNow();
            accounts.MarkCheckResult(account.Id, AccountStatus.Invalid, null);
            return new PreExportCheckItemDto(
                account.Id, account.Version + 1, account.Guid, account.Name,
                false, "invalid", "会话数据缺失", now);
        }

        var proxyResult = await AcquireProxyForCheckAsync(account, ct).ConfigureAwait(false);
        if (proxyResult.IsFailure)
        {
            sw.Stop();
            var detail = proxyResult.Error.Detail ?? proxyResult.Error.Title;
            pullRecords.Insert(new PullRecordInsert(
                account.Guid, account.Name, account.Phone, PullActionType.PreExportCheck,
                PullResultKind.Error, null, proxyResult.Error.Code, detail,
                callerIp, null, account.CountryCode, false, (int)sw.ElapsedMilliseconds));
            return new PreExportCheckItemDto(
                account.Id, account.Version, account.Guid, account.Name,
                false, "invalid", detail, clock.GetUtcNow());
        }

        var proxy = proxyResult.Value;

        var check = await telegramInspector.CheckHealthAsync(session, proxy, ct).ConfigureAwait(false);
        sw.Stop();

        var persistedStatus = check.IsHealthy
            ? AccountStatus.Ready
            : (check.ResultingStatus == AccountStatus.Cooldown ? AccountStatus.Cooldown : AccountStatus.Invalid);
        accounts.MarkCheckResult(account.Id, persistedStatus, check.FloodWaitSeconds);

        pullRecords.Insert(new PullRecordInsert(
            account.Guid,
            account.Name,
            account.Phone,
            PullActionType.PreExportCheck,
            check.IsHealthy ? PullResultKind.Success : PullResultKind.Error,
            null,
            check.ErrorCode,
            check.IsHealthy ? "正常可出库" : check.ErrorDetail,
            callerIp,
            proxy.ExitIp,
            proxy.CountryCode ?? account.CountryCode,
            false,
            (int)sw.ElapsedMilliseconds));

        return new PreExportCheckItemDto(
            account.Id,
            account.Version + 1,
            account.Guid,
            account.Name,
            check.IsHealthy,
            check.IsHealthy ? "ready" : "invalid",
            check.IsHealthy ? null : (check.ErrorDetail ?? "异常不可出库"),
            clock.GetUtcNow());
    }

    private async Task<Result<ProxyEndpoint, TeleHubError>> AcquireProxyForCheckAsync(AccountEntity account, CancellationToken ct)
    {
        if (account.StaticProxyId is { } staticId
            && staticProxies.GetById(staticId) is { HasValue: true, Value: { Enabled: true } staticProxy })
        {
            return Result.Success<ProxyEndpoint, TeleHubError>(new ProxyEndpoint(
                staticProxy.Protocol, staticProxy.Host, staticProxy.Port,
                staticProxy.Username, staticProxy.Password, staticProxy.Host, account.CountryCode));
        }

        var duck = settingsRepo.GetDuckIpSettings();
        var countryResult = CountryDialCatalog.ResolveTargetCountry(duck.CountryCode, account.CountryCode);
        if (countryResult.IsFailure)
        {
            return Result.Failure<ProxyEndpoint, TeleHubError>(
                TeleHubError.BadRequest("COUNTRY_MISMATCH", "国家校验未通过", countryResult.Error));
        }

        var targetCountry = countryResult.Value;
        var matchResult = CountryDialCatalog.ValidatePhoneMatchesCountry(account.Phone, targetCountry);
        if (matchResult.IsFailure)
        {
            return Result.Failure<ProxyEndpoint, TeleHubError>(
                TeleHubError.BadRequest("COUNTRY_MISMATCH", "国家校验未通过", matchResult.Error));
        }

        var leaseResult = await duckIpPool.AcquireAsync(duck, targetCountry, forceRefresh: false, ct).ConfigureAwait(false);
        return leaseResult.Map(lease => lease.Proxy);
    }
}
