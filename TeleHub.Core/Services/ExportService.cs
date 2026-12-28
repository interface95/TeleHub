using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Results;

namespace TeleHub.Core.Services;

public sealed record ExportFileResult(string FileName, string ContentType, byte[] Content);

public sealed class ExportService(AccountRepository accounts, SettingsRepository settingsRepo)
{
    public Result<ExportFileResult, TeleHubError> ExportResult(ExportAccountsRequest request)
    {
        if (request.Targets.Count == 0)
        {
            return Result.Failure<ExportFileResult, TeleHubError>(
                TeleHubError.BadRequest("EMPTY_TARGETS", "请至少选择一个账号"));
        }

        var itemsResult = accounts.GetByTargetsResult(request.Targets);
        if (itemsResult.IsFailure)
        {
            return Result.Failure<ExportFileResult, TeleHubError>(itemsResult.Error);
        }

        var items = itemsResult.Value;
        var sys = settingsRepo.GetSystemSettings();

        if (string.Equals(request.Kind, "accounts", StringComparison.OrdinalIgnoreCase))
        {
            return Result.Success<ExportFileResult, TeleHubError>(ExportAccountsFile(items, request.Format));
        }

        if (string.Equals(request.Kind, "api", StringComparison.OrdinalIgnoreCase))
        {
            var result = ExportApiLinks(items, sys, request.Format, request.UseBackupDomain ?? false);
            if (request.MarkExported ?? true)
            {
                accounts.MarkExported(items.Select(i => i.Id).ToList(), request.ExportNote);
            }

            return Result.Success<ExportFileResult, TeleHubError>(result);
        }

        return Result.Failure<ExportFileResult, TeleHubError>(
            TeleHubError.BadRequest("INVALID_EXPORT_KIND", "不支持的导出类型"));
    }

    private static ExportFileResult ExportAccountsFile(IReadOnlyList<AccountEntity> items, string format)
    {
        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            var rows = items.Select(a => new AccountExportRow(
                a.Name,
                a.Phone,
                a.TwoFactorPassword,
                a.CountryCode,
                a.Guid,
                a.GroupName,
                a.Status switch
                {
                    AccountStatus.Ready => "可接码",
                    AccountStatus.Invalid or AccountStatus.Archived => "已失效",
                    _ => "未检测",
                },
                a.LastPulledAt)).ToList();

            var json = JsonSerializer.Serialize(rows, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                WriteIndented = true,
            });
            return new ExportFileResult(
                $"TeleHub-accounts-{items.Count}.json",
                "application/json; charset=utf-8",
                Encoding.UTF8.GetBytes(json));
        }

        var sb = new StringBuilder();
        sb.Append('\uFEFF');
        sb.AppendLine("账号名称,完整手机号,2FA密码,国家,GUID,分组,接码状态,上次拉取时间(UTC)");
        foreach (var a in items)
        {
            var statusText = a.Status switch
            {
                AccountStatus.Ready => "可接码",
                AccountStatus.Cooldown => "限流冷却",
                AccountStatus.Invalid => "已失效",
                AccountStatus.Archived => "已结单",
                _ => "未检测",
            };
            sb.Append(CsvCell(a.Name)).Append(',')
              .Append(CsvCell(a.Phone)).Append(',')
              .Append(CsvCell(a.TwoFactorPassword ?? "")).Append(',')
              .Append(CsvCell(a.CountryCode)).Append(',')
              .Append(CsvCell(a.Guid)).Append(',')
              .Append(CsvCell(a.GroupName)).Append(',')
              .Append(CsvCell(statusText)).Append(',')
              .Append(CsvCell(a.LastPulledAt?.ToString("O") ?? "")).AppendLine();
        }

        return new ExportFileResult(
            $"TeleHub-accounts-{items.Count}.csv",
            "text/csv; charset=utf-8",
            Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static ExportFileResult ExportApiLinks(
        IReadOnlyList<AccountEntity> items,
        SystemSettingsEntity sys,
        string format,
        bool useBackupDomain)
    {
        var rawBase = useBackupDomain && !string.IsNullOrWhiteSpace(sys.BackupBaseUrl)
            ? sys.BackupBaseUrl
            : sys.PublicBaseUrl;
        var baseUrl = rawBase.TrimEnd('/');
        var prefix = sys.LinkPrefix.Trim('/');

        string BuildUrl(AccountEntity a) => $"{baseUrl}/{prefix}/{a.Guid}/GetHTML";

        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            var sb = new StringBuilder();
            sb.Append('\uFEFF');
            sb.AppendLine("账号名称,纯数字手机号,2FA密码,GUID,买家接码链接");
            foreach (var a in items)
            {
                sb.Append(CsvCell(a.Name)).Append(',')
                  .Append(CsvCell(a.Phone)).Append(',')
                  .Append(CsvCell(a.TwoFactorPassword ?? "")).Append(',')
                  .Append(CsvCell(a.Guid)).Append(',')
                  .Append(CsvCell(BuildUrl(a))).AppendLine();
            }

            return new ExportFileResult(
                $"TeleHub-api-links-{items.Count}.csv",
                "text/csv; charset=utf-8",
                Encoding.UTF8.GetBytes(sb.ToString()));
        }

        var lines = new List<string>(items.Count);
        foreach (var a in items)
        {
            var url = BuildUrl(a);
            lines.Add(format.ToLowerInvariant() switch
            {
                "pipe" => $"{a.Phone}|{url}",
                "pipe_2fa" => $"{a.Phone}|{url}|{a.TwoFactorPassword ?? ""}",
                _ => url,
            });
        }

        var content = string.Join("\r\n", lines) + "\r\n";
        return new ExportFileResult(
            $"TeleHub-api-links-{items.Count}.txt",
            "text/plain; charset=utf-8",
            Encoding.UTF8.GetBytes(content));
    }

    private static string CsvCell(string value)
    {
        var text = value ?? "";
        var safe = text.Length > 0 && text[0] is '=' or '+' or '-' or '@' ? "'" + text : text;
        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
