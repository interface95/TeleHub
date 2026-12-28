using CSharpFunctionalExtensions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Results;
using TeleHub.Core.Services;
using TeleHub.Web.Endpoints;
using TeleHub.Web.Entities;

namespace TeleHub.Web.Functional;

public sealed class BuyerPageQuery(
    AccountRepository accounts,
    SettingsRepository settingsRepo,
    CodePullOrchestrator orchestrator)
{
    public async Task<Result<BuyerPageModel, BuyerPageError>> ExecuteAsync(
        BuyerGetHtmlRequest request,
        HttpContext ctx,
        CancellationToken ct)
    {
        var sys = settingsRepo.GetSystemSettings();
        if (!string.Equals(request.Prefix, sys.LinkPrefix, StringComparison.Ordinal))
        {
            return Result.Failure<BuyerPageModel, BuyerPageError>(
                new BuyerPageError(null, null, TeleHubError.NotFound("PREFIX_NOT_FOUND", "接码路径不存在")));
        }

        var accept = ctx.Request.Headers.Accept.ToString();
        var callerIp = ctx.ResolveCallerIp(sys.TrustProxyHeaders);
        if (accept.Contains("application/json", StringComparison.OrdinalIgnoreCase)
            && !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            var jsonResult = await orchestrator.PullCodeResultAsync(
                request.Guid,
                callerIp,
                request.AfterMessageId,
                Math.Clamp(request.WaitSeconds ?? 0, 0, 15),
                bypassPublicSwitch: false,
                ct).ConfigureAwait(false);

            return jsonResult.Match(
                data => Result.Success<BuyerPageModel, BuyerPageError>(new BuyerPageModel(null, sys, null, null, 200, data)),
                err => Result.Failure<BuyerPageModel, BuyerPageError>(new BuyerPageError(null, sys, err)));
        }

        var (account, _) = accounts.GetByGuid(request.Guid);
        if (!sys.PublicApiEnabled)
        {
            return Result.Failure<BuyerPageModel, BuyerPageError>(
                new BuyerPageError(account, sys, TeleHubError.ServiceUnavailable("MAINTENANCE_MODE", "系统维护中，请稍后再试")));
        }

        if (account is null)
        {
            return Result.Failure<BuyerPageModel, BuyerPageError>(
                new BuyerPageError(null, sys, TeleHubError.NotFound("GUID_NOT_FOUND", "接码链接不存在或已重置作废")));
        }

        var ua = ctx.Request.Headers.UserAgent.ToString();
        var isScriptUa = string.IsNullOrWhiteSpace(ua) || !ua.Contains("Mozilla/", StringComparison.OrdinalIgnoreCase);
        var shouldDirectPull = request.Auto == 1 || sys.HtmlFetchMode == HtmlFetchMode.SsrDirect || isScriptUa;
        if (!shouldDirectPull)
        {
            var banner = GetStaticBanner(account, sys);
            return Result.Success<BuyerPageModel, BuyerPageError>(
                new BuyerPageModel(account, sys, null, banner.Message, banner.StatusCode));
        }

        var pulled = await orchestrator.PullCodeResultAsync(
            request.Guid,
            callerIp,
            request.AfterMessageId,
            Math.Clamp(request.WaitSeconds ?? 0, 0, 15),
            bypassPublicSwitch: false,
            ct).ConfigureAwait(false);

        return pulled.Match(
            data => Result.Success<BuyerPageModel, BuyerPageError>(new BuyerPageModel(account, sys, data, null, 200)),
            err => Result.Failure<BuyerPageModel, BuyerPageError>(new BuyerPageError(account, sys, err)));
    }

    private static (int StatusCode, string? Message) GetStaticBanner(AccountEntity account, SystemSettingsEntity sys)
    {
        if (account.Status == AccountStatus.Archived)
        {
            return (410, "账号已结单归档（Session 已销毁，无法再接码）");
        }

        if (account.Status == AccountStatus.Invalid)
        {
            return (410, "账号会话已失效或被踢出（死号已熔断）");
        }

        if (!account.LinkEnabled)
        {
            return (403, "该接码链接已停用，请联系卖家确认");
        }

        if (account.LinkExpiresAt is { } exp && DateTimeOffset.UtcNow >= exp)
        {
            return (410, "该接码链接已过自动过期时间");
        }

        var effectiveMaxPulls = account.MaxSuccessPulls ?? sys.DefaultMaxCodePulls;
        if (effectiveMaxPulls == 0)
        {
            return (403, "验证码获取已停用");
        }

        if (effectiveMaxPulls is > 0 && account.SuccessPullCount >= effectiveMaxPulls.Value)
        {
            return (403, "已达最大成功取码次数上限");
        }

        return (200, null);
    }
}
