using System.Text;
using CSharpFunctionalExtensions;
using MinimalEndpoints.Abstractions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Results;
using TeleHub.Web.EndpointFilters;
using TeleHub.Web.Entities;
using TeleHub.Web.Functional;

namespace TeleHub.Web.Endpoints;

internal sealed class HistoryEndpoint : ApiEndpointBase
{
    public override void Register(IEndpointRouteBuilder routes)
    {
        var adminFilter = routes.ServiceProvider.GetRequiredService<AdminAuthEndpointFilter>();
        var group = routes.MapGroup("/api/pull-records")
            .AddEndpointFilter(adminFilter);

        ListPullRecords(group);
        ExportPullRecords(group);
    }

    private static void ListPullRecords(RouteGroupBuilder group)
    {
        group.MapGet("/", (
            [AsParameters] PullRecordListRequest request,
            HttpContext ctx,
            PullRecordRepository repo,
            CancellationToken ct) =>
            ApiCommand.From(() => Result.Success<PullRecordsResponse, TeleHubError>(
                    repo.Query(request.ToQuery())))
                .Match(HttpOutcome.Ok, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void ExportPullRecords(RouteGroupBuilder group)
    {
        group.MapGet("/export", (
            [AsParameters] PullRecordExportRequest request,
            HttpContext ctx,
            PullRecordRepository repo,
            CancellationToken ct) =>
            ApiCommand.From(() => Result.Success<byte[], TeleHubError>(
                    Encoding.UTF8.GetBytes(repo.ExportCsv(request.ToQuery()))))
                .Match(bytes => HttpOutcome.CsvFile(bytes, "TeleHub-pull-records.csv"), HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }
}
