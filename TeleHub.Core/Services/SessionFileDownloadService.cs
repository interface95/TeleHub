using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using CSharpFunctionalExtensions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Results;
using TeleHub.Core.Sessions;

namespace TeleHub.Core.Services;

public sealed record SessionFileDownloadResult(string FileName, byte[] ZipContent);

public sealed class SessionFileDownloadService(
    AccountRepository accounts,
    SettingsRepository settingsRepo,
    PullRecordRepository pullRecords,
    SessionStorageService storage,
    RateLimitAndCacheService rateLimiter,
    TimeProvider? timeProvider = null)
{
    public Result<SessionFileDownloadResult, TeleHubError> DownloadBuyerArchiveResult(
        string prefix,
        string guid,
        string callerIp)
    {
        var sys = settingsRepo.GetSystemSettings();
        if (!string.Equals(prefix, sys.LinkPrefix, StringComparison.Ordinal))
        {
            return Result.Failure<SessionFileDownloadResult, TeleHubError>(
                TeleHubError.NotFound("PREFIX_NOT_FOUND", "接码路径不存在"));
        }

        return DownloadArchiveResult(guid, callerIp);
    }

    public Result<SessionFileDownloadResult, TeleHubError> DownloadArchiveResult(string guid, string callerIp)
    {
        var sw = Stopwatch.StartNew();
        var clock = timeProvider ?? TimeProvider.System;
        var sys = settingsRepo.GetSystemSettings();

        var rateCheck = rateLimiter.CheckPublicEndpointNotAbusedResult(callerIp);
        if (rateCheck.IsFailure)
        {
            return Result.Failure<SessionFileDownloadResult, TeleHubError>(rateCheck.Error);
        }

        if (!sys.PublicApiEnabled)
        {
            return Result.Failure<SessionFileDownloadResult, TeleHubError>(
                TeleHubError.ServiceUnavailable("MAINTENANCE_MODE", "系统维护中，请稍后再试"));
        }

        var (account, revoked) = accounts.GetByGuid(guid);
        if (account is null)
        {
            rateLimiter.RecordPublicInvalidAccess(callerIp);
            return Result.Failure<SessionFileDownloadResult, TeleHubError>(
                TeleHubError.NotFound("GUID_NOT_FOUND", revoked ? "接码链接已重置作废" : "接码 GUID 不存在"));
        }

        var policyCheck = ValidateAccountForDownloadResult(account, clock.GetUtcNow(), sys, callerIp);
        if (policyCheck.IsFailure)
        {
            return Result.Failure<SessionFileDownloadResult, TeleHubError>(policyCheck.Error);
        }

        var sessionBytesResult = ReadSessionBytesResult(account);
        if (sessionBytesResult.IsFailure)
        {
            return Result.Failure<SessionFileDownloadResult, TeleHubError>(sessionBytesResult.Error);
        }

        var jsonBytes = BuildMetadataJson(account);
        var zipBytes = BuildZipArchive(account.Phone, sessionBytesResult.Value, jsonBytes);

        accounts.IncrementFileDownloadCount(account.Id);
        sw.Stop();

        pullRecords.Insert(new PullRecordInsert(
            account.Guid,
            account.Name,
            account.Phone,
            PullActionType.FileDownload,
            PullResultKind.Success,
            null,
            null,
            $"已下载原始文件 {account.Phone}.zip",
            callerIp,
            null,
            account.CountryCode,
            false,
            (int)sw.ElapsedMilliseconds));

        return Result.Success<SessionFileDownloadResult, TeleHubError>(
            new SessionFileDownloadResult($"{account.Phone}.zip", zipBytes));
    }

    private UnitResult<TeleHubError> ValidateAccountForDownloadResult(
        AccountEntity account,
        DateTimeOffset now,
        SystemSettingsEntity sys,
        string callerIp)
    {
        if (account.Status == AccountStatus.Archived)
        {
            return UnitResult.Failure(
                TeleHubError.Gone("SESSION_ARCHIVED", "账号已结单归档（后台 Session 已销毁）"));
        }

        if (account.Status == AccountStatus.Invalid)
        {
            return UnitResult.Failure(
                TeleHubError.Gone("ACCOUNT_INVALID", "账号已失效（死号已熔断）"));
        }

        if (!account.LinkEnabled)
        {
            rateLimiter.RecordPublicInvalidAccess(callerIp);
            return UnitResult.Failure(
                TeleHubError.Forbidden("LINK_DISABLED", "接码链接已停用"));
        }

        if (account.LinkExpiresAt is { } exp && now >= exp)
        {
            return UnitResult.Failure(
                TeleHubError.Gone("LINK_EXPIRED", "接码链接已过期"));
        }

        var effectiveLimit = account.MaxFileDownloads ?? sys.DefaultMaxFileDownloads;
        if (effectiveLimit == 0)
        {
            return UnitResult.Failure(
                TeleHubError.Forbidden("FILE_DOWNLOAD_DISABLED", "原始文件下载已停用"));
        }

        if (effectiveLimit is > 0 && account.FileDownloadCount >= effectiveLimit.Value)
        {
            return UnitResult.Failure(
                TeleHubError.Forbidden("FILE_QUOTA_EXCEEDED", "已达原始文件下载次数上限"));
        }

        return UnitResult.Success<TeleHubError>();
    }

    private Result<byte[], TeleHubError> ReadSessionBytesResult(AccountEntity account)
    {
        var path = !string.IsNullOrWhiteSpace(account.SessionPath)
            ? account.SessionPath
            : storage.GetSessionFilePath(account.Id);
        if (File.Exists(path))
        {
            return Result.Success<byte[], TeleHubError>(File.ReadAllBytes(path));
        }

        if (account.SessionPayload is not null)
        {
            return Result.Success<byte[], TeleHubError>(
                WTelegramSessionCodec.BuildEncryptedMemorySession(account.SessionPayload));
        }

        return Result.Failure<byte[], TeleHubError>(
            TeleHubError.Gone("SESSION_MISSING", "账号会话文件缺失或已销毁"));
    }

    private byte[] BuildMetadataJson(AccountEntity account)
    {
        var rawJsonPath = storage.GetJsonFilePath(account.Id);
        if (File.Exists(rawJsonPath))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllBytes(rawJsonPath));
                if (node is JsonObject obj)
                {
                    if (!string.IsNullOrWhiteSpace(account.TwoFactorPassword))
                    {
                        obj["twoFA"] = account.TwoFactorPassword;
                    }

                    return JsonSerializer.SerializeToUtf8Bytes(obj, new JsonSerializerOptions
                    {
                        WriteIndented = true,
                    });
                }
            }
            catch
            {
                // 原 JSON 解析失败时回退生成标准协议 JSON
            }
        }

        var profile = account.SessionPayload?.DeviceProfile ?? AccountDeviceProfile.ForApiId(TelegramDcEndpoints.DefaultDesktopApiId);
        var payload = new
        {
            phone = account.Phone,
            twoFA = account.TwoFactorPassword,
            country = account.CountryCode,
            user_id = account.SessionPayload?.UserId ?? 0,
            app_id = account.SessionPayload?.ApiId ?? TelegramDcEndpoints.DefaultDesktopApiId,
            app_hash = account.SessionPayload?.ApiHash ?? TelegramDcEndpoints.DefaultDesktopApiHash,
            device = profile.DeviceModel,
            sdk = profile.SystemVersion,
            app_version = profile.AppVersion,
            lang_pack = profile.LangPack,
            lang_code = profile.LangCode,
            system_lang_code = profile.SystemLangCode,
            tz_offset = profile.TimeZoneOffset,
            perf_cat = profile.PerfCategory,
        };
        return JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
    }

    private static byte[] BuildZipArchive(string phone, byte[] sessionBytes, byte[] jsonBytes)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var sessionEntry = archive.CreateEntry($"{phone}/{phone}.session", CompressionLevel.Optimal);
            using (var s = sessionEntry.Open())
            {
                s.Write(sessionBytes, 0, sessionBytes.Length);
            }

            var jsonEntry = archive.CreateEntry($"{phone}/{phone}.json", CompressionLevel.Optimal);
            using (var j = jsonEntry.Open())
            {
                j.Write(jsonBytes, 0, jsonBytes.Length);
            }
        }

        return ms.ToArray();
    }
}
