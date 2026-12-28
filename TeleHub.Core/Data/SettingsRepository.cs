using CSharpFunctionalExtensions;
using TeleHub.Core.Models;
using TeleHub.Core.Proxies;
using TeleHub.Core.Results;

namespace TeleHub.Core.Data;

public sealed class SettingsRepository(TeleHubDb db, TimeProvider? timeProvider = null)
{
    public SystemSettingsEntity GetSystemSettings()
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT version, public_api_enabled, public_base_url, backup_base_url, link_prefix,
                   html_fetch_mode, trust_proxy_headers, default_api_id, default_api_hash,
                   min_interval_sec, per_minute, daily_limit, cache_seconds,
                   max_code_age_seconds, check_concurrency, record_retention_days,
                   default_max_code_pulls, default_max_file_downloads, updated_at
            FROM system_settings WHERE id = 1;
            """;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException("system_settings 表缺少默认记录");
        }

        return new SystemSettingsEntity(
            Version: reader.GetInt32(0),
            PublicApiEnabled: reader.GetInt32(1) != 0,
            PublicBaseUrl: reader.GetString(2),
            BackupBaseUrl: reader.IsDBNull(3) ? null : reader.GetString(3),
            LinkPrefix: reader.GetString(4),
            HtmlFetchMode: ParseHtmlFetchMode(reader.GetString(5)),
            TrustProxyHeaders: ParseTrustProxyMode(reader.GetString(6)),
            DefaultApiId: reader.IsDBNull(7) ? null : reader.GetInt32(7),
            DefaultApiHash: reader.IsDBNull(8) ? null : reader.GetString(8),
            MinIntervalSeconds: reader.GetInt32(9),
            PerMinute: reader.GetInt32(10),
            DailyLimit: reader.GetInt32(11),
            CacheSeconds: reader.GetInt32(12),
            MaxCodeAgeSeconds: reader.GetInt32(13),
            CheckConcurrency: reader.GetInt32(14),
            RecordRetentionDays: reader.GetInt32(15),
            DefaultMaxCodePulls: reader.IsDBNull(16) ? null : reader.GetInt32(16),
            DefaultMaxFileDownloads: reader.IsDBNull(17) ? null : reader.GetInt32(17),
            UpdatedAt: DateTimeOffset.Parse(reader.GetString(18)));
    }

    public SystemSettingsEntity UpdateSystemSettings(SystemSettingsUpdateRequest request)
    {
        var result = UpdateSystemSettingsResult(request);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<SystemSettingsEntity, TeleHubError> UpdateSystemSettingsResult(SystemSettingsUpdateRequest request)
    {
        var prefix = (request.LinkPrefix ?? "ly").Trim();
        if (prefix.Length is < 1 or > 24 || !prefix.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return Result.Failure<SystemSettingsEntity, TeleHubError>(
                TeleHubError.BadRequest("INVALID_LINK_PREFIX", "路径前缀格式无效", "仅允许 1-24 位字母、数字、下划线或连字符"));
        }

        var publicBase = (request.PublicBaseUrl ?? "").Trim().TrimEnd('/');
        if (!Uri.TryCreate(publicBase, UriKind.Absolute, out var pubUri) || pubUri.Scheme is not ("http" or "https"))
        {
            return Result.Failure<SystemSettingsEntity, TeleHubError>(
                TeleHubError.BadRequest("INVALID_PUBLIC_URL", "主对外接码域名无效"));
        }

        string? backupBase = null;
        if (!string.IsNullOrWhiteSpace(request.BackupBaseUrl))
        {
            backupBase = request.BackupBaseUrl.Trim().TrimEnd('/');
            if (!Uri.TryCreate(backupBase, UriKind.Absolute, out var bakUri) || bakUri.Scheme is not ("http" or "https"))
            {
                return Result.Failure<SystemSettingsEntity, TeleHubError>(
                    TeleHubError.BadRequest("INVALID_BACKUP_URL", "备用对外接码域名无效"));
            }
        }

        if (request.DefaultMaxCodePulls is < 0 || request.DefaultMaxFileDownloads is < 0)
        {
            return Result.Failure<SystemSettingsEntity, TeleHubError>(
                TeleHubError.BadRequest("INVALID_LIMIT", "默认次数上限不能为负数"));
        }

        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");
        var current = GetSystemSettings();
        var nextApiHash = !string.IsNullOrWhiteSpace(request.DefaultApiHash)
            ? request.DefaultApiHash.Trim()
            : current.DefaultApiHash;

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE system_settings
            SET public_api_enabled = @enabled,
                public_base_url = @pub,
                backup_base_url = @bak,
                link_prefix = @prefix,
                html_fetch_mode = @htmlMode,
                trust_proxy_headers = @trustProxy,
                default_api_id = @apiId,
                default_api_hash = @apiHash,
                min_interval_sec = @minInterval,
                per_minute = @perMin,
                daily_limit = @daily,
                cache_seconds = @cache,
                max_code_age_seconds = @maxAge,
                check_concurrency = @concurrency,
                record_retention_days = @retention,
                default_max_code_pulls = @defCodePulls,
                default_max_file_downloads = @defFileDownloads,
                version = version + 1,
                updated_at = @now
            WHERE id = 1 AND version = @version;
            """;
        cmd.Parameters.AddWithValue("@enabled", request.PublicApiEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@pub", publicBase);
        cmd.Parameters.AddWithValue("@bak", (object?)backupBase ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@prefix", prefix);
        cmd.Parameters.AddWithValue("@htmlMode", request.HtmlFetchMode == "ssr_direct" ? "ssr_direct" : "on_click");
        cmd.Parameters.AddWithValue("@trustProxy", request.TrustProxyHeaders switch
        {
            "nginx" => "nginx",
            "cloudflare" => "cloudflare",
            _ => "none",
        });
        cmd.Parameters.AddWithValue("@apiId", (object?)request.DefaultApiId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@apiHash", (object?)nextApiHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@minInterval", Math.Clamp(request.MinIntervalSeconds, 1, 3600));
        cmd.Parameters.AddWithValue("@perMin", Math.Clamp(request.PerMinute, 1, 60));
        cmd.Parameters.AddWithValue("@daily", Math.Clamp(request.DailyLimit, 1, 10000));
        cmd.Parameters.AddWithValue("@cache", Math.Clamp(request.CacheSeconds, 0, 300));
        cmd.Parameters.AddWithValue("@maxAge", Math.Clamp(request.MaxCodeAgeSeconds, 30, 3600));
        cmd.Parameters.AddWithValue("@concurrency", Math.Clamp(request.CheckConcurrency, 1, 10));
        cmd.Parameters.AddWithValue("@retention", Math.Clamp(request.RecordRetentionDays, 7, 180));
        cmd.Parameters.AddWithValue("@defCodePulls", (object?)request.DefaultMaxCodePulls ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@defFileDownloads", (object?)request.DefaultMaxFileDownloads ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@version", request.Version);

        if (cmd.ExecuteNonQuery() == 0)
        {
            return Result.Failure<SystemSettingsEntity, TeleHubError>(
                TeleHubError.Conflict("VERSION_CONFLICT", "系统配置已被其他请求修改，请刷新后重试"));
        }

        return Result.Success<SystemSettingsEntity, TeleHubError>(GetSystemSettings());
    }

    public DuckIpSettingsEntity GetDuckIpSettings()
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT api_base, app_key, country_code, rotation_mode, life_minutes, product_type, updated_at
            FROM duckip_settings WHERE id = 1;
            """;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException("duckip_settings 表缺少默认记录");
        }

        return new DuckIpSettingsEntity(
            ApiBase: reader.GetString(0),
            AppKey: reader.GetString(1),
            CountryCode: reader.GetString(2),
            RotationMode: string.Equals(reader.GetString(3), "OnFailure", StringComparison.OrdinalIgnoreCase)
                ? DuckIpRotationMode.OnFailure
                : DuckIpRotationMode.PerAccount,
            LifeMinutes: reader.GetInt32(4),
            ProductType: reader.GetInt32(5),
            UpdatedAt: DateTimeOffset.Parse(reader.GetString(6)));
    }

    public DuckIpSettingsEntity UpdateDuckIpSettings(DuckIpSettingsUpdateRequest request)
    {
        var result = UpdateDuckIpSettingsResult(request);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<DuckIpSettingsEntity, TeleHubError> UpdateDuckIpSettingsResult(DuckIpSettingsUpdateRequest request)
    {
        var apiBase = (request.ApiBase ?? "").Trim();
        if (!Uri.TryCreate(apiBase, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return Result.Failure<DuckIpSettingsEntity, TeleHubError>(
                TeleHubError.BadRequest("INVALID_DUCKIP_API", "达可云提取接口须为合法 HTTP/HTTPS 地址，且不得在 URL 中携带凭据"));
        }

        var country = (request.CountryCode ?? "AUTO").Trim().ToUpperInvariant();
        if (!string.Equals(country, "AUTO", StringComparison.Ordinal) && !CountryDialCatalog.IsTwoLetterAsciiUpper(country))
        {
            return Result.Failure<DuckIpSettingsEntity, TeleHubError>(
                TeleHubError.BadRequest("INVALID_COUNTRY", "代理国家须为 AUTO 或两位大写国家代码"));
        }

        var current = GetDuckIpSettings();
        var nextKey = !string.IsNullOrWhiteSpace(request.AppKey) ? request.AppKey.Trim() : current.AppKey;
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE duckip_settings
            SET api_base = @apiBase,
                app_key = @appKey,
                country_code = @country,
                rotation_mode = @rotation,
                life_minutes = @life,
                product_type = @pt,
                updated_at = @now
            WHERE id = 1;
            """;
        cmd.Parameters.AddWithValue("@apiBase", apiBase);
        cmd.Parameters.AddWithValue("@appKey", nextKey);
        cmd.Parameters.AddWithValue("@country", country);
        cmd.Parameters.AddWithValue("@rotation", request.RotationMode == "OnFailure" ? "OnFailure" : "PerAccount");
        cmd.Parameters.AddWithValue("@life", Math.Clamp(request.LifeMinutes, 5, 1440));
        cmd.Parameters.AddWithValue("@pt", Math.Max(1, request.ProductType));
        cmd.Parameters.AddWithValue("@now", now);
        cmd.ExecuteNonQuery();

        return Result.Success<DuckIpSettingsEntity, TeleHubError>(GetDuckIpSettings());
    }

    public static SystemSettingsView ToView(SystemSettingsEntity e)
    {
        return new SystemSettingsView(
            e.Version,
            e.PublicApiEnabled,
            e.PublicBaseUrl,
            e.BackupBaseUrl,
            e.LinkPrefix,
            e.HtmlFetchMode == HtmlFetchMode.SsrDirect ? "ssr_direct" : "on_click",
            e.TrustProxyHeaders switch
            {
                TrustProxyMode.Nginx => "nginx",
                TrustProxyMode.Cloudflare => "cloudflare",
                _ => "none",
            },
            e.DefaultApiId,
            !string.IsNullOrWhiteSpace(e.DefaultApiHash),
            e.MinIntervalSeconds,
            e.PerMinute,
            e.DailyLimit,
            e.CacheSeconds,
            e.MaxCodeAgeSeconds,
            e.CheckConcurrency,
            e.RecordRetentionDays,
            e.DefaultMaxCodePulls,
            e.DefaultMaxFileDownloads);
    }

    public static string MaskAppKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "";
        }

        var trimmed = key.Trim();
        if (trimmed.Length <= 8)
        {
            return new string('*', trimmed.Length);
        }

        return $"{trimmed[..4]}****{trimmed[^4..]}";
    }

    private static HtmlFetchMode ParseHtmlFetchMode(string raw) =>
        string.Equals(raw, "ssr_direct", StringComparison.OrdinalIgnoreCase)
            ? HtmlFetchMode.SsrDirect
            : HtmlFetchMode.OnClick;

    private static TrustProxyMode ParseTrustProxyMode(string raw) => raw.ToLowerInvariant() switch
    {
        "nginx" => TrustProxyMode.Nginx,
        "cloudflare" => TrustProxyMode.Cloudflare,
        _ => TrustProxyMode.None,
    };
}
