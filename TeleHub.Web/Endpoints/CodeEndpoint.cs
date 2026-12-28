using MinimalEndpoints.Abstractions;
using TeleHub.Core.Data;
using TeleHub.Core.Services;
using TeleHub.Web.Entities;
using TeleHub.Web.Functional;
using TeleHub.Web.Security;

namespace TeleHub.Web.Endpoints;

internal sealed class CodeEndpoint : ApiEndpointBase
{
    public override void Register(IEndpointRouteBuilder routes)
    {
        PullCodeV1(routes);
        DownloadFileV1(routes);
        BuyerGetCode(routes);
        BuyerGetFile(routes);
        BuyerGetHtml(routes);
    }

    private static void PullCodeV1(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/v1/code/{guid}", (
            [AsParameters] CodePullV1Request request,
            HttpContext ctx,
            CodePullOrchestrator orchestrator,
            SettingsRepository settingsRepo,
            AdminSessionAuth sessionAuth,
            CancellationToken ct) =>
            ApiCommand.From(token => orchestrator.PullCodeResultAsync(
                    request.Guid,
                    ctx.ResolveCallerIp(settingsRepo.GetSystemSettings().TrustProxyHeaders),
                    request.AfterMessageId,
                    Math.Clamp(request.WaitSeconds ?? 0, 0, 15),
                    request.Preview is not null && sessionAuth.TryValidateRequest(ctx, requireCsrf: false) is not null,
                    token))
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void DownloadFileV1(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/v1/code/{guid}/file", (
            string guid,
            HttpContext ctx,
            SessionFileDownloadService downloadService,
            SettingsRepository settingsRepo,
            CancellationToken ct) =>
            ApiCommand.From(() => downloadService.DownloadArchiveResult(
                    guid,
                    ctx.ResolveCallerIp(settingsRepo.GetSystemSettings().TrustProxyHeaders)))
                .Match(file => HttpOutcome.ZipFile(file.ZipContent, file.FileName), HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void BuyerGetCode(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/{prefix}/{guid}/GetCode", (
            [AsParameters] BuyerGetCodeRequest request,
            HttpContext ctx,
            CodePullOrchestrator orchestrator,
            SettingsRepository settingsRepo,
            CancellationToken ct) =>
            ApiCommand.From(token => orchestrator.PullBuyerCodeResultAsync(
                    request.Prefix,
                    request.Guid,
                    request.AfterMessageId,
                    request.WaitSeconds,
                    ctx.ResolveCallerIp(settingsRepo.GetSystemSettings().TrustProxyHeaders),
                    token))
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void BuyerGetFile(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/{prefix}/{guid}/GetFile", (
            [AsParameters] BuyerGetFileRequest request,
            HttpContext ctx,
            SessionFileDownloadService downloadService,
            SettingsRepository settingsRepo,
            CancellationToken ct) =>
            ApiCommand.From(() => downloadService.DownloadBuyerArchiveResult(
                    request.Prefix,
                    request.Guid,
                    ctx.ResolveCallerIp(settingsRepo.GetSystemSettings().TrustProxyHeaders)))
                .Match(file => HttpOutcome.ZipFile(file.ZipContent, file.FileName), HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void BuyerGetHtml(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/{prefix}/{guid}/GetHTML", (
            [AsParameters] BuyerGetHtmlRequest request,
            HttpContext ctx,
            BuyerPageQuery query,
            CancellationToken ct) =>
            ApiCommand.From(token => query.ExecuteAsync(request, ctx, token))
                .Match(BuyerHtmlOutcome.FromPage, BuyerHtmlOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }
}
