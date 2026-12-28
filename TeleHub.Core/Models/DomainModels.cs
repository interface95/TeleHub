namespace TeleHub.Core.Models;

public enum AccountStatus
{
    Idle,
    Ready,
    Cooldown,
    Invalid,
    Archived,
}

public enum StockState
{
    InStock,
    Exported,
}

public enum ProxyProtocol
{
    Socks5,
    Http,
}

public enum DuckIpRotationMode
{
    PerAccount,
    OnFailure,
}

public enum HtmlFetchMode
{
    OnClick,
    SsrDirect,
}

public enum TrustProxyMode
{
    None,
    Nginx,
    Cloudflare,
}

public enum PullActionType
{
    CodePull,
    PreExportCheck,
    FileDownload,
}

public enum PullResultKind
{
    Success,
    NoCode,
    Error,
}

public enum TelegramCodeType
{
    AppLoginCode,
    WebLoginCode,
}

public sealed record AccountDeviceProfile(
    string DeviceModel,
    string SystemVersion,
    string AppVersion,
    string LangPack,
    string SystemLangCode,
    string LangCode,
    int TimeZoneOffset,
    int PerfCategory,
    string? InitParamsJson)
{
    public static AccountDeviceProfile ForApiId(int apiId)
    {
        return apiId switch
        {
            4 or 6 => new(
                "Samsung SM-A155M",
                "SDK 34",
                "13.4.6 (74211)",
                "android",
                "en-us",
                "en",
                -18000,
                2,
                null),
            8 => new(
                "iPhone 15 Pro",
                "17.4.1",
                "11.8 (30445)",
                "ios",
                "en-US",
                "en",
                28800,
                2,
                null),
            2040 => new(
                "Desktop",
                "Windows 11",
                "5.10.3 x64",
                "tdesktop",
                "en",
                "en",
                28800,
                2,
                null),
            2496 => new(
                "Win32",
                "Win32",
                "2.1.0 K",
                "webk",
                "en-US",
                "en",
                28800,
                0,
                null),
            21724 => new(
                "Pixel 8 Pro",
                "SDK 34",
                "0.27.5.1747-arm64-v8a",
                "android_x",
                "en-us",
                "en",
                28800,
                2,
                null),
            _ => new(
                "PC 64bit",
                "Windows 11",
                "1.0",
                "",
                "en",
                "en",
                28800,
                2,
                null),
        };
    }

    public string ToSummaryText()
    {
        return string.Join(" · ", new[] { DeviceModel, SystemVersion, AppVersion }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
    }
}

public sealed record StoredSessionPayload(
    int ApiId,
    string ApiHash,
    long UserId,
    int DcId,
    string DcIp,
    int DcPort,
    byte[] AuthKey,
    string AuthKeySha1Hex,
    AccountDeviceProfile DeviceProfile);

public sealed record AccountEntity(
    long Id,
    int Version,
    string Guid,
    string Name,
    string Phone,
    string CountryCode,
    string? TwoFactorPassword,
    string? SessionPath,
    StoredSessionPayload? SessionPayload,
    long GroupId,
    string GroupName,
    long? StaticProxyId,
    AccountStatus Status,
    DateTimeOffset? CooldownUntil,
    StockState StockState,
    DateTimeOffset? ExportedAt,
    string? ExportNote,
    string? LastCode,
    DateTimeOffset? LastPulledAt,
    bool LinkEnabled,
    int? MaxSuccessPulls,
    int SuccessPullCount,
    int? MaxFileDownloads,
    int FileDownloadCount,
    DateTimeOffset? LinkExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeletedAt);

public sealed record SystemSettingsEntity(
    int Version,
    bool PublicApiEnabled,
    string PublicBaseUrl,
    string? BackupBaseUrl,
    string LinkPrefix,
    HtmlFetchMode HtmlFetchMode,
    TrustProxyMode TrustProxyHeaders,
    int? DefaultApiId,
    string? DefaultApiHash,
    int MinIntervalSeconds,
    int PerMinute,
    int DailyLimit,
    int CacheSeconds,
    int MaxCodeAgeSeconds,
    int CheckConcurrency,
    int RecordRetentionDays,
    int? DefaultMaxCodePulls,
    int? DefaultMaxFileDownloads,
    DateTimeOffset UpdatedAt);

public sealed record DuckIpSettingsEntity(
    string ApiBase,
    string AppKey,
    string CountryCode,
    DuckIpRotationMode RotationMode,
    int LifeMinutes,
    int ProductType,
    DateTimeOffset UpdatedAt);

public sealed record StaticProxyEntity(
    long Id,
    int Version,
    string Name,
    ProxyProtocol Protocol,
    string Host,
    int Port,
    string? Username,
    string? Password,
    bool Enabled,
    DateTimeOffset UpdatedAt);

public sealed record ProxyEndpoint(
    ProxyProtocol Protocol,
    string Host,
    int Port,
    string? Username,
    string? Password,
    string? ExitIp = null,
    string? CountryCode = null);
