using System.Text.Json.Serialization;

namespace TeleHub.Core.Models;

public sealed record ProblemResponse(
    int Status,
    string Title,
    string? Detail,
    string Code,
    string TraceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RetryAfterSeconds = null);

public sealed record AuthStatusResponse(
    bool Initialized,
    bool Authenticated,
    string? Name,
    string? CsrfToken);

public sealed record AdminSessionResponse(
    string Name,
    string CsrfToken);

public sealed record AuthSetupRequest(string Password);

public sealed record AuthLoginRequest(string Password);

public sealed record ChangePasswordRequest(
    string CurrentPassword,
    string NewPassword);

public sealed record GroupDto(long Id, string Name);

public sealed record CreateGroupRequest(string Name);

public sealed record TargetItem(long Id, int Version);

public sealed record CountryStockSummaryItem(
    string CountryCode,
    int ReadyInStock,
    int IdleInStock,
    int Exported,
    int Total);

public sealed record AccountCountsDto(
    int All,
    int Ready,
    int Idle,
    int Cooldown,
    int Invalid,
    int Archived,
    int InStock,
    int Exported);

public sealed record AccountDto(
    long Id,
    int Version,
    string Guid,
    string Name,
    string MaskedPhone,
    string CountryCode,
    bool HasTwoFa,
    GroupDto Group,
    long? StaticProxyId,
    string Status,
    DateTimeOffset? CooldownUntil,
    string StockState,
    DateTimeOffset? ExportedAt,
    string? ExportNote,
    bool LinkEnabled,
    int? MaxSuccessPulls,
    int SuccessPullCount,
    DateTimeOffset? LinkExpiresAt,
    string? LastCode,
    DateTimeOffset? LastPulledAt,
    int? MaxFileDownloads = null,
    int FileDownloadCount = 0);

public sealed record AccountDetailDto(
    long Id,
    int Version,
    string Guid,
    string Name,
    string MaskedPhone,
    string CountryCode,
    bool HasTwoFa,
    GroupDto Group,
    long? StaticProxyId,
    string Status,
    DateTimeOffset? CooldownUntil,
    string StockState,
    DateTimeOffset? ExportedAt,
    string? ExportNote,
    bool LinkEnabled,
    int? MaxSuccessPulls,
    int SuccessPullCount,
    DateTimeOffset? LinkExpiresAt,
    string? LastCode,
    DateTimeOffset? LastPulledAt,
    string Phone,
    string? TwoFactorPassword,
    string CodeUrl,
    string ApiUrl,
    string? DeviceSummary,
    int? MaxFileDownloads = null,
    int FileDownloadCount = 0);

public sealed record AccountListResponse(
    int Total,
    int Page,
    int PageSize,
    AccountCountsDto Counts,
    IReadOnlyList<AccountDto> Items);

public sealed record AccountUpdateRequest(
    int Version,
    string? Name,
    string? CountryCode,
    string? TwoFactorPassword,
    long? StaticProxyId,
    bool? LinkEnabled,
    int? MaxSuccessPulls,
    DateTimeOffset? LinkExpiresAt,
    string? StockState,
    string? ExportNote,
    [property: JsonIgnore] bool HasTwoFactorField = false,
    [property: JsonIgnore] bool HasStaticProxyField = false,
    [property: JsonIgnore] bool HasMaxPullsField = false,
    [property: JsonIgnore] bool HasExpiresAtField = false,
    [property: JsonIgnore] bool HasExportNoteField = false,
    int? MaxFileDownloads = null,
    [property: JsonIgnore] bool HasMaxFileDownloadsField = false);

public sealed record ImportFailureItem(string FileName, string Reason);

public sealed record ImportSessionsResponse(
    int ImportedCount,
    int FailedCount,
    IReadOnlyList<AccountDto> Imported,
    IReadOnlyList<ImportFailureItem> Failures);

public sealed record BatchAccountsRequest(
    string Action,
    IReadOnlyList<TargetItem> Targets,
    long? GroupId = null,
    bool? LinkEnabled = null,
    int? MaxSuccessPulls = null,
    int? LinkExpiresInHours = null,
    string? TwoFactorPassword = null,
    bool? RotateGuid = null,
    int? MaxFileDownloads = null);

public sealed record BatchAccountsResponse(
    int Affected,
    IReadOnlyList<AccountDto> Items);

public sealed record PreExportCheckRequest(IReadOnlyList<TargetItem> Targets);

public sealed record PreExportCheckItemDto(
    long Id,
    int Version,
    string Guid,
    string Name,
    bool Exportable,
    string Status,
    string? Reason,
    DateTimeOffset CheckedAt);

public sealed record PreExportCheckSummaryDto(int Total, int Ready, int Unavailable);

public sealed record PreExportCheckResponse(
    DateTimeOffset CheckedAt,
    PreExportCheckSummaryDto Summary,
    IReadOnlyList<PreExportCheckItemDto> Items);

public sealed record ExportAccountsRequest(
    string Kind,
    string Format,
    IReadOnlyList<TargetItem> Targets,
    bool? MarkExported = null,
    string? ExportNote = null,
    bool? UseBackupDomain = null);

public sealed record AccountExportRow(
    string Name,
    string Phone,
    string? TwoFactorPassword,
    string CountryCode,
    string Guid,
    string Group,
    string Status,
    DateTimeOffset? LastPulledAt);

public sealed record RecentCodeItemDto(
    string Code,
    DateTimeOffset ReceivedAt,
    int AgeSeconds);

public sealed record CodePullResponse(
    string Guid,
    string Status,
    string? CodeType,
    string Phone,
    string? Code,
    string? TwoFactorPassword,
    int? MessageId,
    DateTimeOffset? ReceivedAt,
    int? AgeSeconds,
    IReadOnlyList<RecentCodeItemDto> RecentCodes,
    bool CacheHit,
    int? RemainingPulls,
    DateTimeOffset? LinkExpiresAt,
    int? RemainingDownloads = null);

public sealed record PullRecordDto(
    long Id,
    string Guid,
    bool GuidActive,
    string AccountName,
    string? MaskedPhone,
    string ActionType,
    string Result,
    string? CodeValue,
    string? ErrorCode,
    string? ErrorDetail,
    string CallerIp,
    string? ProxyExitIp,
    string? ProxyCountry,
    bool CacheHit,
    int DurationMs,
    DateTimeOffset CheckedAt);

public sealed record PullRecordSummaryDto(int Total, int Success, int NoCode, int Error);

public sealed record PullRecordsResponse(
    int Total,
    int Page,
    int PageSize,
    PullRecordSummaryDto Summary,
    IReadOnlyList<PullRecordDto> Items);

public sealed record SystemSettingsView(
    int Version,
    bool PublicApiEnabled,
    string PublicBaseUrl,
    string? BackupBaseUrl,
    string LinkPrefix,
    string HtmlFetchMode,
    string TrustProxyHeaders,
    int? DefaultApiId,
    bool HasDefaultApiHash,
    int MinIntervalSeconds,
    int PerMinute,
    int DailyLimit,
    int CacheSeconds,
    int MaxCodeAgeSeconds,
    int CheckConcurrency,
    int RecordRetentionDays,
    int? DefaultMaxCodePulls = null,
    int? DefaultMaxFileDownloads = null);

public sealed record SystemSettingsUpdateRequest(
    int Version,
    bool PublicApiEnabled,
    string PublicBaseUrl,
    string? BackupBaseUrl,
    string LinkPrefix,
    string HtmlFetchMode,
    string TrustProxyHeaders,
    int? DefaultApiId,
    string? DefaultApiHash,
    int MinIntervalSeconds,
    int PerMinute,
    int DailyLimit,
    int CacheSeconds,
    int MaxCodeAgeSeconds,
    int CheckConcurrency,
    int RecordRetentionDays,
    int? DefaultMaxCodePulls = null,
    int? DefaultMaxFileDownloads = null);

public sealed record DuckIpSettingsView(
    string ApiBase,
    bool HasAppKey,
    string MaskedAppKey,
    string CountryCode,
    string RotationMode,
    int LifeMinutes,
    int ProductType,
    string? ServerPublicIp,
    bool CircuitOpen,
    string? CircuitReason);

public sealed record DuckIpSettingsUpdateRequest(
    string ApiBase,
    string? AppKey,
    string CountryCode,
    string RotationMode,
    int LifeMinutes,
    int ProductType);

public sealed record DuckIpTestRequest(string? CountryCode);

public sealed record DuckIpTestResponse(
    bool Ok,
    string TargetCountry,
    string? ProxyNode,
    string? ExitIp,
    string? ExitCountry,
    int DurationMs,
    string? ErrorDetail);

public sealed record StaticProxyDto(
    long Id,
    int Version,
    string Name,
    string Protocol,
    string Host,
    int Port,
    string? Username,
    bool HasCredentials,
    bool Enabled);

public sealed record StaticProxyUpsertRequest(
    int? Version,
    string Name,
    string Protocol,
    string Host,
    int Port,
    string? Username,
    string? Password,
    bool Enabled);

public sealed record ListAccountsQuery(
    int? Page = null,
    int? PageSize = null,
    string? Q = null,
    string? Phones = null,
    long? GroupId = null,
    string? CountryCode = null,
    string? Status = null,
    string? StockState = null);

public sealed record PullRecordsQuery(
    int? Page = null,
    int? PageSize = null,
    string? Q = null,
    int? Minutes = null,
    string? Result = null,
    string? ActionType = null);

public sealed record ExportPullRecordsQuery(
    string? Q = null,
    int? Minutes = null,
    string? Result = null,
    string? ActionType = null);

public sealed class TeleHubException(
    int statusCode,
    string code,
    string title,
    string? detail = null,
    int? retryAfterSeconds = null) : Exception(detail ?? title)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
    public string Title { get; } = title;
    public string? Detail { get; } = detail;
    public int? RetryAfterSeconds { get; } = retryAfterSeconds;
}
