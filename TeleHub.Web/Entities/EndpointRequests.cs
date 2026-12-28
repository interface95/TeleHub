using Microsoft.AspNetCore.Mvc;
using TeleHub.Core.Models;

namespace TeleHub.Web.Entities;

public sealed record AccountListRequest(
    [FromQuery] int? Page,
    [FromQuery] int? PageSize,
    [FromQuery] string? Q,
    [FromQuery] string? Phones,
    [FromQuery] long? GroupId,
    [FromQuery] string? CountryCode,
    [FromQuery] string? Status,
    [FromQuery] string? StockState)
{
    public ListAccountsQuery ToQuery() =>
        new(Page, PageSize, Q, Phones, GroupId, CountryCode, Status, StockState);
}

public sealed record PullRecordListRequest(
    [FromQuery] int? Page,
    [FromQuery] int? PageSize,
    [FromQuery] string? Q,
    [FromQuery] int? Minutes,
    [FromQuery] string? Result,
    [FromQuery] string? ActionType)
{
    public PullRecordsQuery ToQuery() =>
        new(Page, PageSize, Q, Minutes, Result, ActionType);
}

public sealed record PullRecordExportRequest(
    [FromQuery] string? Q,
    [FromQuery] int? Minutes,
    [FromQuery] string? Result,
    [FromQuery] string? ActionType)
{
    public ExportPullRecordsQuery ToQuery() =>
        new(Q, Minutes, Result, ActionType);
}

public sealed record CodePullV1Request(
    [FromRoute] string Guid,
    [FromQuery] int? AfterMessageId,
    [FromQuery] int? WaitSeconds,
    [FromQuery] int? Preview);

public sealed record BuyerGetCodeRequest(
    [FromRoute] string Prefix,
    [FromRoute] string Guid,
    [FromQuery] int? AfterMessageId,
    [FromQuery] int? WaitSeconds);

public sealed record BuyerGetFileRequest(
    [FromRoute] string Prefix,
    [FromRoute] string Guid);

public sealed record BuyerGetHtmlRequest(
    [FromRoute] string Prefix,
    [FromRoute] string Guid,
    [FromQuery] int? Auto,
    [FromQuery] int? AfterMessageId,
    [FromQuery] int? WaitSeconds);
