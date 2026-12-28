using System.Text.Json;
using CSharpFunctionalExtensions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Proxies;
using TeleHub.Core.Results;
using TeleHub.Core.Sessions;
using TeleHub.Core.Telegram;

namespace TeleHub.Core.Services;

public sealed record ImportAccountsCommand(
    IReadOnlyList<UploadedSessionFile> Files,
    long GroupId,
    long? StaticProxyId,
    int? MaxSuccessPulls,
    int? LinkExpiresInHours,
    string? DefaultTwoFa);

public sealed class AccountManagementService(
    AccountRepository accounts,
    SettingsRepository settingsRepo,
    StaticProxyRepository staticProxies,
    DuckIpStickyPool duckIpPool,
    ITelegramAccountInspector telegramInspector,
    SessionStorageService storage,
    RateLimitAndCacheService rateLimiter)
{
    public AccountListResponse ListAccounts(ListAccountsQuery query)
    {
        var validSize = query.PageSize is 8 or 16 or 32 ? query.PageSize.Value : 8;
        List<string>? phoneList = null;
        if (!string.IsNullOrWhiteSpace(query.Phones))
        {
            phoneList = query.Phones
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(AccountMetadataJsonParser.NormalizePhoneDigits)
                .Where(p => p.Length >= 7)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        AccountStatus? statusFilter = query.Status?.ToLowerInvariant() switch
        {
            "ready" => AccountStatus.Ready,
            "idle" => AccountStatus.Idle,
            "cooldown" => AccountStatus.Cooldown,
            "invalid" => AccountStatus.Invalid,
            "archived" => AccountStatus.Archived,
            _ => null,
        };

        StockState? stockFilter = query.StockState?.ToLowerInvariant() switch
        {
            "in_stock" => StockState.InStock,
            "exported" => StockState.Exported,
            _ => null,
        };

        var currentPage = Math.Max(1, query.Page ?? 1);
        var (total, counts, items) = accounts.QueryAccounts(new AccountQueryFilter(
            currentPage,
            validSize,
            query.Q,
            phoneList,
            query.GroupId,
            query.CountryCode,
            statusFilter,
            stockFilter));

        return new AccountListResponse(
            total,
            currentPage,
            validSize,
            counts,
            items.Select(AccountRepository.ToDto).ToList());
    }

    public Result<AccountDetailDto, TeleHubError> GetAccountDetailResult(long id)
    {
        var acc = accounts.GetById(id);
        if (acc is null)
        {
            return Result.Failure<AccountDetailDto, TeleHubError>(
                TeleHubError.NotFound("ACCOUNT_NOT_FOUND", "账号不存在"));
        }

        return Result.Success<AccountDetailDto, TeleHubError>(
            AccountRepository.ToDetailDto(acc, settingsRepo.GetSystemSettings()));
    }

    public AccountDetailDto GetAccountDetail(long id)
    {
        var acc = accounts.GetById(id)
            ?? throw new TeleHubException(404, "ACCOUNT_NOT_FOUND", "账号不存在");
        return AccountRepository.ToDetailDto(acc, settingsRepo.GetSystemSettings());
    }

    public async Task<Result<AccountDetailDto, TeleHubError>> UpdateAccountResultAsync(long id, Stream requestBody, CancellationToken ct)
    {
        JsonDocument doc;
        try
        {
            doc = await JsonDocument.ParseAsync(requestBody, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return Result.Failure<AccountDetailDto, TeleHubError>(
                TeleHubError.BadRequest("INVALID_JSON", "请求体 JSON 格式无效"));
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("version", out var verEl) || !verEl.TryGetInt32(out var version))
            {
                return Result.Failure<AccountDetailDto, TeleHubError>(
                    TeleHubError.BadRequest("VERSION_REQUIRED", "缺少 version 字段"));
            }

            var req = new AccountUpdateRequest(
                Version: version,
                Name: root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null,
                CountryCode: root.TryGetProperty("countryCode", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null,
                TwoFactorPassword: root.TryGetProperty("twoFactorPassword", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null,
                StaticProxyId: root.TryGetProperty("staticProxyId", out var sp) && sp.ValueKind == JsonValueKind.Number ? sp.GetInt64() : null,
                LinkEnabled: root.TryGetProperty("linkEnabled", out var le) && le.ValueKind is JsonValueKind.True or JsonValueKind.False ? le.GetBoolean() : null,
                MaxSuccessPulls: root.TryGetProperty("maxSuccessPulls", out var mp) && mp.ValueKind == JsonValueKind.Number ? mp.GetInt32() : null,
                LinkExpiresAt: root.TryGetProperty("linkExpiresAt", out var exp) && exp.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(exp.GetString(), out var dto) ? dto : null,
                StockState: root.TryGetProperty("stockState", out var ss) && ss.ValueKind == JsonValueKind.String ? ss.GetString() : null,
                ExportNote: root.TryGetProperty("exportNote", out var en) && en.ValueKind == JsonValueKind.String ? en.GetString() : null,
                HasTwoFactorField: root.TryGetProperty("twoFactorPassword", out _),
                HasStaticProxyField: root.TryGetProperty("staticProxyId", out _),
                HasMaxPullsField: root.TryGetProperty("maxSuccessPulls", out _),
                HasExpiresAtField: root.TryGetProperty("linkExpiresAt", out _),
                HasExportNoteField: root.TryGetProperty("exportNote", out _),
                MaxFileDownloads: root.TryGetProperty("maxFileDownloads", out var mfd) && mfd.ValueKind == JsonValueKind.Number ? mfd.GetInt32() : null,
                HasMaxFileDownloadsField: root.TryGetProperty("maxFileDownloads", out _));

            return accounts.UpdateAccountResult(id, req)
                .Tap(_ => rateLimiter.InvalidateAccountCache(id))
                .Map(updated => AccountRepository.ToDetailDto(updated, settingsRepo.GetSystemSettings()));
        }
    }

    public Result<ImportSessionsResponse, TeleHubError> ImportUploadedResult(ImportAccountsCommand command)
    {
        if (!accounts.GroupExists(command.GroupId))
        {
            return Result.Failure<ImportSessionsResponse, TeleHubError>(
                TeleHubError.BadRequest("GROUP_NOT_FOUND", "指定的导入分组不存在"));
        }

        if (command.StaticProxyId is { } proxyId && staticProxies.GetById(proxyId) is null)
        {
            return Result.Failure<ImportSessionsResponse, TeleHubError>(
                TeleHubError.BadRequest("PROXY_NOT_FOUND", "指定的静态代理不存在"));
        }

        return Result.Success<ImportSessionsResponse, TeleHubError>(ImportUploaded(command));
    }

    public ImportSessionsResponse ImportUploaded(ImportAccountsCommand command)
    {
        DateTimeOffset? expiresAt = command.LinkExpiresInHours is > 0
            ? DateTimeOffset.UtcNow.AddHours(command.LinkExpiresInHours.Value)
            : null;

        var sys = settingsRepo.GetSystemSettings();
        var parsed = SessionArchiveImporter.ParseUploadedFiles(
            command.Files,
            sys.DefaultApiId,
            sys.DefaultApiHash,
            command.DefaultTwoFa);

        var imported = new List<AccountDto>();
        var failures = new List<ImportFailureItem>(parsed.Failures);

        foreach (var candidate in parsed.Candidates)
        {
            if (accounts.PhoneExists(candidate.PhoneDigits))
            {
                failures.Add(new ImportFailureItem(
                    candidate.FileName,
                    $"手机号 {candidate.PhoneDigits} 已存在于库中，已跳过以保护现有 GUID"));
                continue;
            }

            var created = accounts.CreateAccount(
                candidate.Name,
                candidate.PhoneDigits,
                candidate.CountryCode,
                candidate.TwoFactorPassword,
                candidate.SessionPayload,
                command.GroupId,
                command.StaticProxyId,
                command.MaxSuccessPulls,
                expiresAt,
                id => storage.SaveAccountFiles(id, candidate.RawSessionBytes, candidate.RawJsonBytes));

            imported.Add(AccountRepository.ToDto(created));
        }

        return new ImportSessionsResponse(imported.Count, failures.Count, imported, failures);
    }

    public async Task<Result<BatchAccountsResponse, TeleHubError>> BatchExecuteResultAsync(
        BatchAccountsRequest request,
        CancellationToken ct)
    {
        if (request.Targets.Count == 0)
        {
            return Result.Failure<BatchAccountsResponse, TeleHubError>(
                TeleHubError.BadRequest("EMPTY_TARGETS", "请至少选择一个账号"));
        }

        if (string.Equals(request.Action, "archiveSession", StringComparison.Ordinal))
        {
            var targetsResult = accounts.GetByTargetsResult(request.Targets);
            if (targetsResult.IsFailure)
            {
                return Result.Failure<BatchAccountsResponse, TeleHubError>(targetsResult.Error);
            }

            await TryLogOutArchivedAccountsAsync(targetsResult.Value, ct).ConfigureAwait(false);
        }

        var updatedResult = accounts.ExecuteBatchResult(request, acc =>
        {
            storage.DeleteSessionFile(acc.SessionPath, acc.Id);
            rateLimiter.InvalidateAccountCache(acc.Id);
        });
        if (updatedResult.IsFailure)
        {
            return Result.Failure<BatchAccountsResponse, TeleHubError>(updatedResult.Error);
        }

        var updated = updatedResult.Value;
        foreach (var acc in updated)
        {
            rateLimiter.InvalidateAccountCache(acc.Id);
        }

        var affectedCount = string.Equals(request.Action, "delete", StringComparison.Ordinal)
            ? request.Targets.Count
            : updated.Count;

        return Result.Success<BatchAccountsResponse, TeleHubError>(new BatchAccountsResponse(
            affectedCount,
            updated.Select(AccountRepository.ToDto).ToList()));
    }

    private async Task TryLogOutArchivedAccountsAsync(
        IReadOnlyList<AccountEntity> targets,
        CancellationToken ct)
    {
        var duck = settingsRepo.GetDuckIpSettings();
        foreach (var acc in targets)
        {
            if (acc.Status == AccountStatus.Archived || acc.SessionPayload is not { } session)
            {
                continue;
            }

            // 尽力通过原代理发送 auth.logOut 注销后台设备；失败不阻塞本地销毁
            try
            {
                var proxy = await ResolveLogoutProxyAsync(acc, duck, ct).ConfigureAwait(false);
                if (proxy is not null)
                {
                    await telegramInspector.LogOutAsync(session, proxy, ct).ConfigureAwait(false);
                }
            }
            catch
            {
                // 忽略远端注销异常，确保本地 Session 销毁成功
            }
        }
    }

    private async Task<ProxyEndpoint?> ResolveLogoutProxyAsync(
        AccountEntity acc,
        DuckIpSettingsEntity duck,
        CancellationToken ct)
    {
        if (acc.StaticProxyId is { } spId && staticProxies.GetById(spId) is { Enabled: true } sp)
        {
            return new ProxyEndpoint(sp.Protocol, sp.Host, sp.Port, sp.Username, sp.Password);
        }

        if (string.IsNullOrWhiteSpace(duck.AppKey))
        {
            return null;
        }

        var country = CountryDialCatalog.ResolveTargetCountry(duck.CountryCode, acc.CountryCode);
        var lease = await duckIpPool.AcquireAsync(duck, country, forceRefresh: false, ct).ConfigureAwait(false);
        return lease.Proxy;
    }
}
