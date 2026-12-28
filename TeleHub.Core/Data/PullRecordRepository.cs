using System.Text;
using Microsoft.Data.Sqlite;
using TeleHub.Core.Models;

namespace TeleHub.Core.Data;

public sealed record PullRecordInsert(
    string PublicGuid,
    string AccountName,
    string? PhoneSnapshot,
    PullActionType ActionType,
    PullResultKind Result,
    string? CodeValue,
    string? ErrorCode,
    string? ErrorDetail,
    string CallerIp,
    string? ProxyExitIp,
    string? ProxyCountry,
    bool CacheHit,
    int DurationMs);

public sealed class PullRecordRepository(TeleHubDb db, TimeProvider? timeProvider = null)
{
    public void Insert(PullRecordInsert entry)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO pull_records (
                public_guid, account_name, phone_snapshot, action_type, result,
                code_value, error_code, error_detail, caller_ip, proxy_exit_ip,
                proxy_country, cache_hit, duration_ms, checked_at
            ) VALUES (
                @guid, @name, @phone, @action, @result,
                @code, @errCode, @errDetail, @ip, @exitIp,
                @country, @cacheHit, @duration, @at
            );
            """;
        cmd.Parameters.AddWithValue("@guid", entry.PublicGuid);
        cmd.Parameters.AddWithValue("@name", entry.AccountName);
        cmd.Parameters.AddWithValue("@phone", (object?)entry.PhoneSnapshot ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@action", entry.ActionType switch
        {
            PullActionType.PreExportCheck => "pre_export_check",
            PullActionType.FileDownload => "file_download",
            _ => "code_pull",
        });
        cmd.Parameters.AddWithValue("@result", entry.Result switch
        {
            PullResultKind.Success => "success",
            PullResultKind.NoCode => "no_code",
            _ => "error",
        });
        cmd.Parameters.AddWithValue("@code", (object?)entry.CodeValue ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@errCode", (object?)entry.ErrorCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@errDetail", (object?)entry.ErrorDetail ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ip", entry.CallerIp);
        cmd.Parameters.AddWithValue("@exitIp", (object?)entry.ProxyExitIp ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@country", (object?)entry.ProxyCountry ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@cacheHit", entry.CacheHit ? 1 : 0);
        cmd.Parameters.AddWithValue("@duration", Math.Max(0, entry.DurationMs));
        cmd.Parameters.AddWithValue("@at", now);
        cmd.ExecuteNonQuery();
    }

    public PullRecordsResponse Query(PullRecordsQuery query)
    {
        var page = Math.Max(1, query.Page ?? 1);
        var pageSize = query.PageSize is 8 or 16 or 32 ? query.PageSize.Value : 8;
        var minutes = query.Minutes ?? 0;

        using var conn = db.OpenConnection();
        using var sumCmd = conn.CreateCommand();
        using var listCmd = conn.CreateCommand();
        var where = BuildFilterWhere(query.Q, minutes, query.Result, query.ActionType, sumCmd, listCmd);

        sumCmd.CommandText = $"""
            SELECT
                COUNT(1),
                SUM(CASE WHEN r.result = 'success' THEN 1 ELSE 0 END),
                SUM(CASE WHEN r.result = 'no_code' THEN 1 ELSE 0 END),
                SUM(CASE WHEN r.result = 'error' THEN 1 ELSE 0 END)
            FROM pull_records r
            WHERE {where};
            """;

        PullRecordSummaryDto summary;
        using (var sr = sumCmd.ExecuteReader())
        {
            summary = sr.Read()
                ? new PullRecordSummaryDto(
                    sr.IsDBNull(0) ? 0 : sr.GetInt32(0),
                    sr.IsDBNull(1) ? 0 : sr.GetInt32(1),
                    sr.IsDBNull(2) ? 0 : sr.GetInt32(2),
                    sr.IsDBNull(3) ? 0 : sr.GetInt32(3))
                : new PullRecordSummaryDto(0, 0, 0, 0);
        }

        var offset = (Math.Max(1, page) - 1) * pageSize;
        listCmd.CommandText = $"""
            SELECT r.id, r.public_guid,
                   CASE WHEN EXISTS (
                       SELECT 1 FROM public_ids p
                       JOIN accounts a ON a.id = p.account_id
                       WHERE p.guid = r.public_guid AND p.revoked_at IS NULL AND a.deleted_at IS NULL
                   ) THEN 1 ELSE 0 END AS guid_active,
                   r.account_name, r.phone_snapshot, r.action_type, r.result,
                   r.code_value, r.error_code, r.error_detail, r.caller_ip,
                   r.proxy_exit_ip, r.proxy_country, r.cache_hit, r.duration_ms, r.checked_at
            FROM pull_records r
            WHERE {where}
            ORDER BY r.id DESC
            LIMIT @limit OFFSET @offset;
            """;
        listCmd.Parameters.AddWithValue("@limit", pageSize);
        listCmd.Parameters.AddWithValue("@offset", offset);

        var items = new List<PullRecordDto>();
        using var lr = listCmd.ExecuteReader();
        while (lr.Read())
        {
            items.Add(ReadDto(lr));
        }

        return new PullRecordsResponse(summary.Total, Math.Max(1, page), pageSize, summary, items);
    }

    public string ExportCsv(ExportPullRecordsQuery query)
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        var where = BuildFilterWhere(query.Q, query.Minutes ?? 0, query.Result, query.ActionType, cmd, null);
        cmd.CommandText = $"""
            SELECT r.id, r.public_guid, 1, r.account_name, r.phone_snapshot, r.action_type, r.result,
                   r.code_value, r.error_code, r.error_detail, r.caller_ip,
                   r.proxy_exit_ip, r.proxy_country, r.cache_hit, r.duration_ms, r.checked_at
            FROM pull_records r
            WHERE {where}
            ORDER BY r.id DESC
            LIMIT 10000;
            """;

        var sb = new StringBuilder();
        sb.Append('\uFEFF');
        sb.AppendLine("时间(UTC),账号名称,手机号,GUID,操作类型,结果,验证码,错误码,说明,来源IP,出口代理IP,国家,缓存命中,耗时(ms)");

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var dto = ReadDto(r);
            sb.Append(CsvCell(dto.CheckedAt.ToString("O"))).Append(',')
              .Append(CsvCell(dto.AccountName)).Append(',')
              .Append(CsvCell(dto.MaskedPhone ?? "")).Append(',')
              .Append(CsvCell(dto.Guid)).Append(',')
              .Append(CsvCell(dto.ActionType switch
              {
                  "pre_export_check" => "出库查号",
                  "file_download" => "文件下载",
                  _ => "买家接码",
              })).Append(',')
              .Append(CsvCell(dto.Result)).Append(',')
              .Append(CsvCell(dto.CodeValue ?? "")).Append(',')
              .Append(CsvCell(dto.ErrorCode ?? "")).Append(',')
              .Append(CsvCell(dto.ErrorDetail ?? "")).Append(',')
              .Append(CsvCell(dto.CallerIp)).Append(',')
              .Append(CsvCell(dto.ProxyExitIp ?? "")).Append(',')
              .Append(CsvCell(dto.ProxyCountry ?? "")).Append(',')
              .Append(dto.CacheHit ? "是" : "否").Append(',')
              .Append(dto.DurationMs).AppendLine();
        }

        return sb.ToString();
    }

    public int DeleteOlderThanDays(int retentionDays)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var cutoff = clock.GetUtcNow().AddDays(-Math.Clamp(retentionDays, 7, 180)).ToString("O");
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM pull_records WHERE checked_at < @cutoff;";
        cmd.Parameters.AddWithValue("@cutoff", cutoff);
        return cmd.ExecuteNonQuery();
    }

    private string BuildFilterWhere(
        string? search,
        int minutes,
        string? result,
        string? actionType,
        SqliteCommand cmdA,
        SqliteCommand? cmdB)
    {
        var where = new StringBuilder("1 = 1");
        if (minutes > 0)
        {
            var clock = timeProvider ?? TimeProvider.System;
            var since = clock.GetUtcNow().AddMinutes(-minutes).ToString("O");
            where.Append(" AND r.checked_at >= @since");
            AddParam(cmdA, cmdB, "@since", since);
        }

        if (!string.IsNullOrWhiteSpace(result))
        {
            where.Append(" AND r.result = @res");
            AddParam(cmdA, cmdB, "@res", result.Trim());
        }

        if (!string.IsNullOrWhiteSpace(actionType))
        {
            where.Append(" AND r.action_type = @act");
            AddParam(cmdA, cmdB, "@act", actionType.Trim());
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            where.Append("""
                 AND (r.account_name LIKE @q
                      OR COALESCE(r.phone_snapshot, '') LIKE @q
                      OR r.public_guid LIKE @q
                      OR COALESCE(r.code_value, '') LIKE @q
                      OR r.caller_ip LIKE @q
                      OR COALESCE(r.error_detail, '') LIKE @q)
                """);
            AddParam(cmdA, cmdB, "@q", $"%{search.Trim()}%");
        }

        return where.ToString();
    }

    private static void AddParam(SqliteCommand a, SqliteCommand? b, string name, object value)
    {
        a.Parameters.AddWithValue(name, value);
        b?.Parameters.AddWithValue(name, value);
    }

    private static PullRecordDto ReadDto(SqliteDataReader r)
    {
        var phone = r.IsDBNull(4) ? null : r.GetString(4);
        return new PullRecordDto(
            Id: r.GetInt64(0),
            Guid: r.GetString(1),
            GuidActive: r.GetInt32(2) != 0,
            AccountName: r.GetString(3),
            MaskedPhone: phone is null ? null : AccountRepository.MaskPhone(phone),
            ActionType: r.GetString(5),
            Result: r.GetString(6),
            CodeValue: r.IsDBNull(7) ? null : r.GetString(7),
            ErrorCode: r.IsDBNull(8) ? null : r.GetString(8),
            ErrorDetail: r.IsDBNull(9) ? null : r.GetString(9),
            CallerIp: r.GetString(10),
            ProxyExitIp: r.IsDBNull(11) ? null : r.GetString(11),
            ProxyCountry: r.IsDBNull(12) ? null : r.GetString(12),
            CacheHit: r.GetInt32(13) != 0,
            DurationMs: r.GetInt32(14),
            CheckedAt: DateTimeOffset.Parse(r.GetString(15)));
    }

    private static string CsvCell(string value)
    {
        var text = value ?? "";
        var safe = text.Length > 0 && text[0] is '=' or '+' or '-' or '@' ? "'" + text : text;
        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
