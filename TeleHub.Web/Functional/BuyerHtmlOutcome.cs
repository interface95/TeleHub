using System.Text;
using TeleHub.Core.Models;
using TeleHub.Core.Results;
using TeleHub.Web.Endpoints;

namespace TeleHub.Web.Functional;

public sealed record BuyerPageModel(
    AccountEntity? Account,
    SystemSettingsEntity Settings,
    CodePullResponse? SsrData,
    string? BannerMessage,
    int StatusCode,
    CodePullResponse? JsonOverride = null);

public sealed record BuyerPageError(
    AccountEntity? Account,
    SystemSettingsEntity? Settings,
    TeleHubError Error);

public sealed class BuyerHtmlOutcome(Func<IResult> buildResult) : IApiOutcome<BuyerHtmlOutcome>
{
    public static BuyerHtmlOutcome Canceled { get; } = new(() => Microsoft.AspNetCore.Http.Results.StatusCode(499));

    public static BuyerHtmlOutcome Failed { get; } = new(() =>
        new SecureHtmlResult("<h3>500 · 服务暂时不可用，请稍后再试</h3>", 500));

    public IResult ToResult(string traceId) => buildResult();

    public static BuyerHtmlOutcome FromPage(BuyerPageModel page)
    {
        if (page.JsonOverride is not null)
        {
            return new BuyerHtmlOutcome(() => HttpOutcome.NoStoreJson(page.JsonOverride).ToResult(""));
        }

        var html = BuyerHtmlRenderer.Render(page.Account, page.Settings, page.SsrData, page.BannerMessage, page.StatusCode);
        return new BuyerHtmlOutcome(() => new SecureHtmlResult(html, page.StatusCode));
    }

    public static BuyerHtmlOutcome FromError(BuyerPageError err)
    {
        if (err.Settings is null)
        {
            return new BuyerHtmlOutcome(() => new SecureHtmlResult(
                $"<h3>{err.Error.StatusCode} · {err.Error.Title}</h3>",
                err.Error.StatusCode));
        }

        var html = BuyerHtmlRenderer.Render(
            err.Account,
            err.Settings,
            null,
            err.Error.Detail ?? err.Error.Title,
            err.Error.StatusCode);
        return new BuyerHtmlOutcome(() => new SecureHtmlResult(html, err.Error.StatusCode));
    }

    private sealed class SecureHtmlResult(string html, int statusCode) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
            httpContext.Response.Headers.CacheControl = "no-store";
            httpContext.Response.Headers["Content-Security-Policy"] =
                "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'";
            return Microsoft.AspNetCore.Http.Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, statusCode)
                .ExecuteAsync(httpContext);
        }
    }
}
