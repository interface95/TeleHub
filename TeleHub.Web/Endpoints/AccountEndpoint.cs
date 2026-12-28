using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Mvc;
using MinimalEndpoints.Abstractions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Results;
using TeleHub.Core.Services;
using TeleHub.Core.Sessions;
using TeleHub.Web.EndpointFilters;
using TeleHub.Web.Entities;
using TeleHub.Web.Functional;

namespace TeleHub.Web.Endpoints;

internal sealed class AccountEndpoint : ApiEndpointBase
{
    private const long MaxUploadBytes = 64L * 1024 * 1024;

    public override void Register(IEndpointRouteBuilder routes)
    {
        var adminFilter = routes.ServiceProvider.GetRequiredService<AdminAuthEndpointFilter>();
        var group = routes.MapGroup("/api")
            .AddEndpointFilter(adminFilter);

        ListGroups(group);
        CreateGroup(group);
        StockSummary(group);
        ListAccounts(group);
        GetAccount(group);
        UpdateAccount(group);
        ImportAccounts(group);
        BatchAccounts(group);
        PreExportCheck(group);
        ExportAccounts(group);
    }

    private static void ListGroups(RouteGroupBuilder group)
    {
        group.MapGet("/groups", (HttpContext ctx, AccountRepository repo, CancellationToken ct) =>
            ApiCommand.From(() => Result.Success<IReadOnlyList<GroupDto>, TeleHubError>(repo.ListGroups()))
                .Match(HttpOutcome.Ok, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void CreateGroup(RouteGroupBuilder group)
    {
        group.MapPost("/groups", (
            [FromBody] CreateGroupRequest request,
            HttpContext ctx,
            AccountRepository repo,
            CancellationToken ct) =>
            ApiCommand.From(() => repo.CreateGroupResult(request.Name))
                .Match(created => HttpOutcome.Created($"/api/groups/{created.Id}", created), HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void StockSummary(RouteGroupBuilder group)
    {
        group.MapGet("/accounts/stock-summary", (HttpContext ctx, AccountRepository repo, CancellationToken ct) =>
            ApiCommand.From(() => Result.Success<IReadOnlyList<CountryStockSummaryItem>, TeleHubError>(
                    repo.GetCountryStockSummary()))
                .Match(HttpOutcome.Ok, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void ListAccounts(RouteGroupBuilder group)
    {
        group.MapGet("/accounts", (
            [AsParameters] AccountListRequest request,
            HttpContext ctx,
            AccountManagementService service,
            CancellationToken ct) =>
            ApiCommand.From(() => Result.Success<AccountListResponse, TeleHubError>(
                    service.ListAccounts(request.ToQuery())))
                .Match(HttpOutcome.Ok, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void GetAccount(RouteGroupBuilder group)
    {
        group.MapGet("/accounts/{id:long}", (
            [FromRoute] long id,
            HttpContext ctx,
            AccountManagementService service,
            CancellationToken ct) =>
            ApiCommand.From(() => service.GetAccountDetailResult(id))
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void UpdateAccount(RouteGroupBuilder group)
    {
        group.MapPatch("/accounts/{id:long}", (
            [FromRoute] long id,
            HttpContext ctx,
            AccountManagementService service,
            CancellationToken ct) =>
            ApiCommand.From(token => service.UpdateAccountResultAsync(id, ctx.Request.Body, token))
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void ImportAccounts(RouteGroupBuilder group)
    {
        group.MapPost("/accounts/import", (
            HttpContext ctx,
            AccountManagementService service,
            CancellationToken ct) =>
            ApiCommand.From(async token =>
            {
                if (!ctx.Request.HasFormContentType)
                {
                    return Result.Failure<ImportSessionsResponse, TeleHubError>(
                        TeleHubError.BadRequest("FORM_REQUIRED", "请使用 multipart/form-data 上传会话文件"));
                }

                var form = await ctx.Request.ReadFormAsync(token).ConfigureAwait(false);
                if (!long.TryParse(form["groupId"], out var groupId) || groupId <= 0)
                {
                    return Result.Failure<ImportSessionsResponse, TeleHubError>(
                        TeleHubError.BadRequest("GROUP_REQUIRED", "请选择导入分组"));
                }

                if (form.Files.Count == 0)
                {
                    return Result.Failure<ImportSessionsResponse, TeleHubError>(
                        TeleHubError.BadRequest("EMPTY_FILES", "未选择任何会话文件"));
                }

                var uploadedResult = await ReadUploadedFilesResultAsync(form, token).ConfigureAwait(false);
                if (uploadedResult.IsFailure)
                {
                    return Result.Failure<ImportSessionsResponse, TeleHubError>(uploadedResult.Error);
                }

                long? staticProxyId = long.TryParse(form["staticProxyId"], out var spId) && spId > 0 ? spId : null;
                int? maxPulls = int.TryParse(form["maxSuccessPulls"], out var mp) && mp > 0 ? mp : null;
                int? expiresInHours = int.TryParse(form["linkExpiresInHours"], out var hrs) && hrs > 0 ? hrs : null;

                return service.ImportUploadedResult(new ImportAccountsCommand(
                    uploadedResult.Value,
                    groupId,
                    staticProxyId,
                    maxPulls,
                    expiresInHours,
                    form["defaultTwoFa"].ToString()));
            })
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void BatchAccounts(RouteGroupBuilder group)
    {
        group.MapPost("/accounts/batch", (
            [FromBody] BatchAccountsRequest request,
            HttpContext ctx,
            AccountManagementService service,
            CancellationToken ct) =>
            ApiCommand.From(token => service.BatchExecuteResultAsync(request, token))
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void PreExportCheck(RouteGroupBuilder group)
    {
        group.MapPost("/accounts/pre-export-check", (
            [FromBody] PreExportCheckRequest request,
            HttpContext ctx,
            PreExportCheckService checkService,
            SettingsRepository settingsRepo,
            CancellationToken ct) =>
            ApiCommand.From(token =>
            {
                var sys = settingsRepo.GetSystemSettings();
                var callerIp = ctx.ResolveCallerIp(sys.TrustProxyHeaders);
                return checkService.CheckResultAsync(request.Targets, callerIp, token);
            })
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void ExportAccounts(RouteGroupBuilder group)
    {
        group.MapPost("/accounts/export", (
            [FromBody] ExportAccountsRequest request,
            HttpContext ctx,
            ExportService exportService,
            CancellationToken ct) =>
            ApiCommand.From(() => exportService.ExportResult(request))
                .Match(file => HttpOutcome.File(file.Content, file.ContentType, file.FileName), HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static async Task<Result<List<UploadedSessionFile>, TeleHubError>> ReadUploadedFilesResultAsync(
        IFormCollection form,
        CancellationToken ct)
    {
        long totalSize = 0;
        var files = form.Files;
        var paths = form["paths"];
        var uploaded = new List<UploadedSessionFile>(files.Count);

        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            if (file.Length == 0)
            {
                continue;
            }

            totalSize += file.Length;
            if (totalSize > MaxUploadBytes)
            {
                return Result.Failure<List<UploadedSessionFile>, TeleHubError>(
                    TeleHubError.BadRequest("FILE_TOO_LARGE", "单次上传总大小不能超过 64 MB"));
            }

            var fileName = i < paths.Count && !string.IsNullOrWhiteSpace(paths[i])
                ? paths[i]!
                : file.FileName;

            using var ms = new MemoryStream((int)file.Length);
            await file.CopyToAsync(ms, ct).ConfigureAwait(false);
            uploaded.Add(new UploadedSessionFile(fileName, ms.ToArray()));
        }

        return Result.Success<List<UploadedSessionFile>, TeleHubError>(uploaded);
    }
}
