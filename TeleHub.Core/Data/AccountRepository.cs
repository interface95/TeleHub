using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.Data.Sqlite;
using TeleHub.Core.Models;
using TeleHub.Core.Results;

namespace TeleHub.Core.Data;

public sealed record AccountQueryFilter(
    int Page,
    int PageSize,
    string? Search,
    IReadOnlyList<string>? Phones,
    long? GroupId,
    string? CountryCode,
    AccountStatus? Status,
    StockState? StockState);

public sealed class AccountRepository(TeleHubDb db, TimeProvider? timeProvider = null)
{
    public IReadOnlyList<GroupDto> ListGroups()
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name FROM account_groups ORDER BY sort_order ASC, id ASC;";
        using var reader = cmd.ExecuteReader();
        var list = new List<GroupDto>();
        while (reader.Read())
        {
            list.Add(new GroupDto(reader.GetInt64(0), reader.GetString(1)));
        }

        return list;
    }

    public bool GroupExists(long groupId)
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM account_groups WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", groupId);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    public GroupDto CreateGroup(string name)
    {
        var result = CreateGroupResult(name);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<GroupDto, TeleHubError> CreateGroupResult(string name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length is < 1 or > 32)
        {
            return Result.Failure<GroupDto, TeleHubError>(
                TeleHubError.BadRequest("INVALID_GROUP_NAME", "分组名称长度须在 1-32 字之间"));
        }

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO account_groups (name, sort_order)
            VALUES (@name, COALESCE((SELECT MAX(sort_order) + 1 FROM account_groups), 1));
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("@name", trimmed);
        try
        {
            var id = Convert.ToInt64(cmd.ExecuteScalar());
            return Result.Success<GroupDto, TeleHubError>(new GroupDto(id, trimmed));
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return Result.Failure<GroupDto, TeleHubError>(
                TeleHubError.Conflict("DUPLICATE_GROUP", $"分组「{trimmed}」已存在"));
        }
    }

    public IReadOnlyList<CountryStockSummaryItem> GetCountryStockSummary()
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT country_code,
                   SUM(CASE WHEN stock_state = 'in_stock' AND status = 'ready' AND link_enabled = 1 THEN 1 ELSE 0 END) AS ready_in_stock,
                   SUM(CASE WHEN stock_state = 'in_stock' AND status = 'idle' THEN 1 ELSE 0 END) AS idle_in_stock,
                   SUM(CASE WHEN stock_state = 'exported' THEN 1 ELSE 0 END) AS exported,
                   COUNT(1) AS total
            FROM accounts
            WHERE deleted_at IS NULL
            GROUP BY country_code
            ORDER BY ready_in_stock DESC, total DESC, country_code ASC;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<CountryStockSummaryItem>();
        while (reader.Read())
        {
            list.Add(new CountryStockSummaryItem(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetInt32(4)));
        }

        return list;
    }

    public (int Total, AccountCountsDto Counts, IReadOnlyList<AccountEntity> Items) QueryAccounts(AccountQueryFilter filter)
    {
        using var conn = db.OpenConnection();
        ReleaseExpiredCooldowns(conn);
        var counts = ReadGlobalCounts(conn);

        var where = new StringBuilder("a.deleted_at IS NULL");
        using var countCmd = conn.CreateCommand();
        using var listCmd = conn.CreateCommand();

        if (filter.GroupId is > 0)
        {
            where.Append(" AND a.group_id = @groupId");
            AddParam(countCmd, listCmd, "@groupId", filter.GroupId.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.CountryCode))
        {
            where.Append(" AND a.country_code = @country");
            AddParam(countCmd, listCmd, "@country", filter.CountryCode.Trim().ToUpperInvariant());
        }

        if (filter.Status is { } st)
        {
            where.Append(" AND a.status = @status");
            AddParam(countCmd, listCmd, "@status", StatusToDb(st));
        }

        if (filter.StockState is { } ss)
        {
            where.Append(" AND a.stock_state = @stock");
            AddParam(countCmd, listCmd, "@stock", ss == StockState.Exported ? "exported" : "in_stock");
        }

        if (filter.Phones is { Count: > 0 })
        {
            var phoneParams = new List<string>(filter.Phones.Count);
            for (var i = 0; i < filter.Phones.Count; i++)
            {
                var pname = $"@ph{i}";
                phoneParams.Add(pname);
                AddParam(countCmd, listCmd, pname, filter.Phones[i]);
            }

            where.Append($" AND a.phone IN ({string.Join(", ", phoneParams)})");
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var q = $"%{filter.Search.Trim()}%";
            where.Append("""
                 AND (a.name LIKE @q
                      OR a.phone LIKE @q
                      OR a.country_code LIKE @q
                      OR COALESCE(a.export_note, '') LIKE @q
                      OR p.guid LIKE @q)
                """);
            AddParam(countCmd, listCmd, "@q", q);
        }

        countCmd.CommandText = $"""
            SELECT COUNT(1)
            FROM accounts a
            JOIN public_ids p ON p.account_id = a.id AND p.revoked_at IS NULL
            WHERE {where};
            """;
        var total = Convert.ToInt32(countCmd.ExecuteScalar());

        var offset = (Math.Max(1, filter.Page) - 1) * filter.PageSize;
        listCmd.CommandText = $"""
            SELECT {AccountSelectColumns}
            FROM accounts a
            JOIN account_groups g ON g.id = a.group_id
            JOIN public_ids p ON p.account_id = a.id AND p.revoked_at IS NULL
            WHERE {where}
            ORDER BY a.id DESC
            LIMIT @limit OFFSET @offset;
            """;
        listCmd.Parameters.AddWithValue("@limit", filter.PageSize);
        listCmd.Parameters.AddWithValue("@offset", offset);

        var items = new List<AccountEntity>();
        using var reader = listCmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(ReadAccount(reader));
        }

        return (total, counts, items);
    }

    public AccountEntity? GetById(long id)
    {
        using var conn = db.OpenConnection();
        ReleaseExpiredCooldowns(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {AccountSelectColumns}
            FROM accounts a
            JOIN account_groups g ON g.id = a.group_id
            JOIN public_ids p ON p.account_id = a.id AND p.revoked_at IS NULL
            WHERE a.id = @id AND a.deleted_at IS NULL;
            """;
        cmd.Parameters.AddWithValue("@id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadAccount(reader) : null;
    }

    public (AccountEntity? Account, bool GuidRevoked) GetByGuid(string guid)
    {
        if (!Guid.TryParse(guid, out var parsed))
        {
            return (null, false);
        }

        var normalized = parsed.ToString("D");
        using var conn = db.OpenConnection();
        ReleaseExpiredCooldowns(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {AccountSelectColumns}, p.revoked_at
            FROM public_ids p
            JOIN accounts a ON a.id = p.account_id
            JOIN account_groups g ON g.id = a.group_id
            WHERE p.guid = @guid AND a.deleted_at IS NULL;
            """;
        cmd.Parameters.AddWithValue("@guid", normalized);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return (null, false);
        }

        var revoked = !reader.IsDBNull(reader.GetOrdinal("revoked_at"));
        if (revoked)
        {
            return (null, true);
        }

        return (ReadAccount(reader), false);
    }

    public bool PhoneExists(string phoneDigits)
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM accounts WHERE phone = @phone AND deleted_at IS NULL;";
        cmd.Parameters.AddWithValue("@phone", phoneDigits);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    public AccountEntity CreateAccount(
        string name,
        string phoneDigits,
        string countryCode,
        string? twoFactorPassword,
        StoredSessionPayload sessionPayload,
        long groupId,
        long? staticProxyId,
        int? maxSuccessPulls,
        DateTimeOffset? linkExpiresAt,
        Func<long, string> sessionPathFactory)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");
        var guid = Guid.NewGuid().ToString("D");
        var deviceJson = JsonSerializer.Serialize(sessionPayload);

        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using var insertCmd = conn.CreateCommand();
        insertCmd.Transaction = tx;
        insertCmd.CommandText = """
            INSERT INTO accounts (
                name, phone, country_code, two_fa, session_path, device_json,
                group_id, static_proxy_id, status, stock_state, link_enabled,
                max_success_pulls, success_pull_count, link_expires_at, version, created_at
            ) VALUES (
                @name, @phone, @country, @twoFa, NULL, @deviceJson,
                @groupId, @proxyId, 'idle', 'in_stock', 1,
                @maxPulls, 0, @expiresAt, 1, @now
            );
            SELECT last_insert_rowid();
            """;
        insertCmd.Parameters.AddWithValue("@name", name);
        insertCmd.Parameters.AddWithValue("@phone", phoneDigits);
        insertCmd.Parameters.AddWithValue("@country", countryCode);
        insertCmd.Parameters.AddWithValue("@twoFa", (object?)twoFactorPassword ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("@deviceJson", deviceJson);
        insertCmd.Parameters.AddWithValue("@groupId", groupId);
        insertCmd.Parameters.AddWithValue("@proxyId", (object?)staticProxyId ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("@maxPulls", (object?)maxSuccessPulls ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("@expiresAt", linkExpiresAt?.ToString("O") ?? (object)DBNull.Value);
        insertCmd.Parameters.AddWithValue("@now", now);

        var accountId = Convert.ToInt64(insertCmd.ExecuteScalar());
        var sessionPath = sessionPathFactory(accountId);

        using (var pathCmd = conn.CreateCommand())
        {
            pathCmd.Transaction = tx;
            pathCmd.CommandText = "UPDATE accounts SET session_path = @path WHERE id = @id;";
            pathCmd.Parameters.AddWithValue("@path", sessionPath);
            pathCmd.Parameters.AddWithValue("@id", accountId);
            pathCmd.ExecuteNonQuery();
        }

        using (var guidCmd = conn.CreateCommand())
        {
            guidCmd.Transaction = tx;
            guidCmd.CommandText = """
                INSERT INTO public_ids (guid, account_id, issued_at, revoked_at)
                VALUES (@guid, @accountId, @now, NULL);
                """;
            guidCmd.Parameters.AddWithValue("@guid", guid);
            guidCmd.Parameters.AddWithValue("@accountId", accountId);
            guidCmd.Parameters.AddWithValue("@now", now);
            guidCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return GetById(accountId)!;
    }

    public AccountEntity UpdateAccount(long id, AccountUpdateRequest req)
    {
        var result = UpdateAccountResult(id, req);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<AccountEntity, TeleHubError> UpdateAccountResult(long id, AccountUpdateRequest req)
    {
        var existing = GetById(id);
        if (existing is null)
        {
            return Result.Failure<AccountEntity, TeleHubError>(
                TeleHubError.NotFound("ACCOUNT_NOT_FOUND", "账号不存在"));
        }

        if (existing.Status == AccountStatus.Archived && req.LinkEnabled == true)
        {
            return Result.Failure<AccountEntity, TeleHubError>(
                TeleHubError.Conflict("SESSION_ARCHIVED", "已结单销毁 Session 的账号不可重新启用链接"));
        }

        var nextName = !string.IsNullOrWhiteSpace(req.Name) ? req.Name.Trim() : existing.Name;
        var nextCountry = !string.IsNullOrWhiteSpace(req.CountryCode) ? req.CountryCode.Trim().ToUpperInvariant() : existing.CountryCode;
        var nextTwoFa = req.HasTwoFactorField ? (string.IsNullOrWhiteSpace(req.TwoFactorPassword) ? null : req.TwoFactorPassword.Trim()) : existing.TwoFactorPassword;
        var nextProxyId = req.HasStaticProxyField ? req.StaticProxyId : existing.StaticProxyId;
        var nextLinkEnabled = req.LinkEnabled ?? existing.LinkEnabled;
        var nextMaxPulls = req.HasMaxPullsField ? req.MaxSuccessPulls : existing.MaxSuccessPulls;
        var nextMaxFiles = req.HasMaxFileDownloadsField ? req.MaxFileDownloads : existing.MaxFileDownloads;
        var nextExpiresAt = req.HasExpiresAtField ? req.LinkExpiresAt : existing.LinkExpiresAt;
        var nextStockState = req.StockState is "exported" ? StockState.Exported : req.StockState is "in_stock" ? StockState.InStock : existing.StockState;
        var nextExportNote = req.HasExportNoteField ? (string.IsNullOrWhiteSpace(req.ExportNote) ? null : req.ExportNote.Trim()) : existing.ExportNote;
        var nextExportedAt = nextStockState == StockState.Exported
            ? (existing.ExportedAt ?? (timeProvider ?? TimeProvider.System).GetUtcNow())
            : (DateTimeOffset?)null;

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE accounts
            SET name = @name,
                country_code = @country,
                two_fa = @twoFa,
                static_proxy_id = @proxyId,
                link_enabled = @linkEnabled,
                max_success_pulls = @maxPulls,
                max_file_downloads = @maxFiles,
                link_expires_at = @expiresAt,
                stock_state = @stockState,
                exported_at = @exportedAt,
                export_note = @exportNote,
                version = version + 1
            WHERE id = @id AND version = @version AND deleted_at IS NULL;
            """;
        cmd.Parameters.AddWithValue("@name", nextName);
        cmd.Parameters.AddWithValue("@country", nextCountry);
        cmd.Parameters.AddWithValue("@twoFa", (object?)nextTwoFa ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@proxyId", (object?)nextProxyId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@linkEnabled", nextLinkEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@maxPulls", (object?)nextMaxPulls ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@maxFiles", (object?)nextMaxFiles ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@expiresAt", nextExpiresAt?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@stockState", nextStockState == StockState.Exported ? "exported" : "in_stock");
        cmd.Parameters.AddWithValue("@exportedAt", nextExportedAt?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@exportNote", (object?)nextExportNote ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@version", req.Version);

        if (cmd.ExecuteNonQuery() == 0)
        {
            return Result.Failure<AccountEntity, TeleHubError>(
                TeleHubError.Conflict("VERSION_CONFLICT", "账号已被其他请求修改，请刷新后重试"));
        }

        return Result.Success<AccountEntity, TeleHubError>(GetById(id)!);
    }

    public IReadOnlyList<AccountEntity> GetByTargets(IReadOnlyList<TargetItem> targets)
    {
        var result = GetByTargetsResult(targets);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<IReadOnlyList<AccountEntity>, TeleHubError> GetByTargetsResult(IReadOnlyList<TargetItem> targets)
    {
        var result = new List<AccountEntity>(targets.Count);
        foreach (var t in targets)
        {
            var acc = GetById(t.Id);
            if (acc is null)
            {
                return Result.Failure<IReadOnlyList<AccountEntity>, TeleHubError>(
                    TeleHubError.NotFound("ACCOUNT_NOT_FOUND", $"账号 #{t.Id} 不存在"));
            }

            if (acc.Version != t.Version)
            {
                return Result.Failure<IReadOnlyList<AccountEntity>, TeleHubError>(
                    TeleHubError.Conflict("VERSION_CONFLICT", $"账号「{acc.Name}」已被修改，请刷新后重试"));
            }

            result.Add(acc);
        }

        return Result.Success<IReadOnlyList<AccountEntity>, TeleHubError>(result);
    }

    public void MarkCheckResult(long accountId, AccountStatus status, int? floodWaitSeconds)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        var cooldownUntil = status == AccountStatus.Cooldown && floodWaitSeconds is > 0
            ? now.AddSeconds(floodWaitSeconds.Value).ToString("O")
            : null;

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE accounts
            SET status = @status,
                cooldown_until = @cooldown,
                last_pulled_at = @now,
                version = version + 1
            WHERE id = @id AND deleted_at IS NULL AND status != 'archived';
            """;
        cmd.Parameters.AddWithValue("@status", StatusToDb(status));
        cmd.Parameters.AddWithValue("@cooldown", (object?)cooldownUntil ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@now", now.ToString("O"));
        cmd.Parameters.AddWithValue("@id", accountId);
        cmd.ExecuteNonQuery();
    }

    public void MarkCodePullOutcome(
        long accountId,
        AccountStatus status,
        string? latestCode,
        int? floodWaitSeconds,
        bool incrementSuccessPull)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        var cooldownUntil = status == AccountStatus.Cooldown && floodWaitSeconds is > 0
            ? now.AddSeconds(floodWaitSeconds.Value).ToString("O")
            : null;

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE accounts
            SET status = @status,
                cooldown_until = @cooldown,
                last_code = COALESCE(@code, last_code),
                last_pulled_at = @now,
                success_pull_count = success_pull_count + @inc,
                version = version + 1
            WHERE id = @id AND deleted_at IS NULL AND status != 'archived';
            """;
        cmd.Parameters.AddWithValue("@status", StatusToDb(status));
        cmd.Parameters.AddWithValue("@cooldown", (object?)cooldownUntil ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@code", (object?)latestCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@now", now.ToString("O"));
        cmd.Parameters.AddWithValue("@inc", incrementSuccessPull ? 1 : 0);
        cmd.Parameters.AddWithValue("@id", accountId);
        cmd.ExecuteNonQuery();
    }

    public void MarkExported(IReadOnlyList<long> accountIds, string? exportNote)
    {
        if (accountIds.Count == 0)
        {
            return;
        }

        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");
        var note = string.IsNullOrWhiteSpace(exportNote) ? null : exportNote.Trim();

        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var id in accountIds)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE accounts
                SET stock_state = 'exported',
                    exported_at = @now,
                    export_note = COALESCE(@note, export_note),
                    version = version + 1
                WHERE id = @id AND deleted_at IS NULL;
                """;
            cmd.Parameters.AddWithValue("@now", now);
            cmd.Parameters.AddWithValue("@note", (object?)note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public IReadOnlyList<AccountEntity> ExecuteBatch(
        BatchAccountsRequest req,
        Action<AccountEntity>? onSessionDestroy = null)
    {
        var result = ExecuteBatchResult(req, onSessionDestroy);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<IReadOnlyList<AccountEntity>, TeleHubError> ExecuteBatchResult(
        BatchAccountsRequest req,
        Action<AccountEntity>? onSessionDestroy = null)
    {
        var targetsResult = GetByTargetsResult(req.Targets);
        if (targetsResult.IsFailure)
        {
            return Result.Failure<IReadOnlyList<AccountEntity>, TeleHubError>(targetsResult.Error);
        }

        var targets = targetsResult.Value;
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        var nowIso = now.ToString("O");

        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();
        var affectedIds = new List<long>(targets.Count);

        foreach (var acc in targets)
        {
            switch (req.Action)
            {
                case "move":
                    if (req.GroupId is not > 0)
                    {
                        return Result.Failure<IReadOnlyList<AccountEntity>, TeleHubError>(
                            TeleHubError.BadRequest("INVALID_GROUP", "缺少目标分组"));
                    }

                    ExecuteNonQuery(conn, tx,
                        "UPDATE accounts SET group_id = @gid, version = version + 1 WHERE id = @id;",
                        ("@gid", req.GroupId.Value), ("@id", acc.Id));
                    affectedIds.Add(acc.Id);
                    break;

                case "setLinkEnabled":
                    if (acc.Status == AccountStatus.Archived)
                    {
                        continue;
                    }

                    ExecuteNonQuery(conn, tx,
                        "UPDATE accounts SET link_enabled = @en, version = version + 1 WHERE id = @id;",
                        ("@en", req.LinkEnabled == true ? 1 : 0), ("@id", acc.Id));
                    affectedIds.Add(acc.Id);
                    break;

                case "setLinkPolicy":
                    if (acc.Status == AccountStatus.Archived)
                    {
                        continue;
                    }

                    var expires = req.LinkExpiresInHours is > 0
                        ? now.AddHours(req.LinkExpiresInHours.Value).ToString("O")
                        : acc.LinkExpiresAt?.ToString("O");
                    ExecuteNonQuery(conn, tx, """
                        UPDATE accounts
                        SET link_enabled = COALESCE(@en, link_enabled),
                            max_success_pulls = COALESCE(@maxPulls, max_success_pulls),
                            max_file_downloads = COALESCE(@maxFiles, max_file_downloads),
                            link_expires_at = @exp,
                            two_fa = COALESCE(@twoFa, two_fa),
                            version = version + 1
                        WHERE id = @id;
                        """,
                        ("@en", req.LinkEnabled.HasValue ? (req.LinkEnabled.Value ? 1 : 0) : (object)DBNull.Value),
                        ("@maxPulls", (object?)req.MaxSuccessPulls ?? DBNull.Value),
                        ("@maxFiles", (object?)req.MaxFileDownloads ?? DBNull.Value),
                        ("@exp", (object?)expires ?? DBNull.Value),
                        ("@twoFa", string.IsNullOrWhiteSpace(req.TwoFactorPassword) ? DBNull.Value : req.TwoFactorPassword.Trim()),
                        ("@id", acc.Id));
                    affectedIds.Add(acc.Id);
                    break;

                case "returnToStock":
                    if (acc.Status == AccountStatus.Archived)
                    {
                        continue;
                    }

                    var nextLinkEnabled = acc.Status != AccountStatus.Invalid ? 1 : (acc.LinkEnabled ? 1 : 0);
                    ExecuteNonQuery(conn, tx, """
                        UPDATE accounts
                        SET stock_state = 'in_stock',
                            exported_at = NULL,
                            export_note = NULL,
                            success_pull_count = 0,
                            file_download_count = 0,
                            link_expires_at = NULL,
                            link_enabled = @en,
                            version = version + 1
                        WHERE id = @id;
                        """,
                        ("@en", nextLinkEnabled), ("@id", acc.Id));

                    if (req.RotateGuid ?? true)
                    {
                        RotateGuidInternal(conn, tx, acc.Id, nowIso);
                    }

                    affectedIds.Add(acc.Id);
                    break;

                case "rotateGuid":
                    if (acc.Status == AccountStatus.Archived)
                    {
                        continue;
                    }

                    RotateGuidInternal(conn, tx, acc.Id, nowIso);
                    ExecuteNonQuery(conn, tx,
                        "UPDATE accounts SET version = version + 1 WHERE id = @id;",
                        ("@id", acc.Id));
                    affectedIds.Add(acc.Id);
                    break;

                case "archiveSession":
                    ExecuteNonQuery(conn, tx, """
                        UPDATE accounts
                        SET status = 'archived',
                            link_enabled = 0,
                            last_code = NULL,
                            device_json = NULL,
                            session_path = NULL,
                            version = version + 1
                        WHERE id = @id;
                        """, ("@id", acc.Id));
                    onSessionDestroy?.Invoke(acc);
                    affectedIds.Add(acc.Id);
                    break;

                case "delete":
                    ExecuteNonQuery(conn, tx, """
                        UPDATE accounts
                        SET deleted_at = @now,
                            link_enabled = 0,
                            device_json = NULL,
                            session_path = NULL,
                            version = version + 1
                        WHERE id = @id;
                        """, ("@now", nowIso), ("@id", acc.Id));
                    ExecuteNonQuery(conn, tx,
                        "UPDATE public_ids SET revoked_at = @now WHERE account_id = @id AND revoked_at IS NULL;",
                        ("@now", nowIso), ("@id", acc.Id));
                    onSessionDestroy?.Invoke(acc);
                    affectedIds.Add(acc.Id);
                    break;

                default:
                    return Result.Failure<IReadOnlyList<AccountEntity>, TeleHubError>(
                        TeleHubError.BadRequest("INVALID_ACTION", $"不支持的批量操作：{req.Action}"));
            }
        }

        if (affectedIds.Count == 0)
        {
            return Result.Failure<IReadOnlyList<AccountEntity>, TeleHubError>(
                TeleHubError.Conflict("SESSION_ARCHIVED", "选中的账号均已结单销毁 Session，无法执行此操作"));
        }

        tx.Commit();

        if (req.Action == "delete")
        {
            return Result.Success<IReadOnlyList<AccountEntity>, TeleHubError>([]);
        }

        var updated = new List<AccountEntity>(affectedIds.Count);
        foreach (var id in affectedIds)
        {
            var fresh = GetById(id);
            if (fresh is not null)
            {
                updated.Add(fresh);
            }
        }

        return Result.Success<IReadOnlyList<AccountEntity>, TeleHubError>(updated);
    }

    public void IncrementFileDownloadCount(long accountId)
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE accounts
            SET file_download_count = file_download_count + 1,
                version = version + 1
            WHERE id = @id AND deleted_at IS NULL;
            """;
        cmd.Parameters.AddWithValue("@id", accountId);
        cmd.ExecuteNonQuery();
    }

    public static AccountDto ToDto(AccountEntity e)
    {
        return new AccountDto(
            e.Id,
            e.Version,
            e.Guid,
            e.Name,
            MaskPhone(e.Phone),
            e.CountryCode,
            !string.IsNullOrEmpty(e.TwoFactorPassword),
            new GroupDto(e.GroupId, e.GroupName),
            e.StaticProxyId,
            StatusToDb(e.Status),
            e.CooldownUntil,
            e.StockState == StockState.Exported ? "exported" : "in_stock",
            e.ExportedAt,
            e.ExportNote,
            e.LinkEnabled,
            e.MaxSuccessPulls,
            e.SuccessPullCount,
            e.LinkExpiresAt,
            e.LastCode,
            e.LastPulledAt,
            e.MaxFileDownloads,
            e.FileDownloadCount);
    }

    public static AccountDetailDto ToDetailDto(AccountEntity e, SystemSettingsEntity settings)
    {
        var baseUrl = settings.PublicBaseUrl.TrimEnd('/');
        var prefix = settings.LinkPrefix.Trim('/');
        return new AccountDetailDto(
            e.Id,
            e.Version,
            e.Guid,
            e.Name,
            MaskPhone(e.Phone),
            e.CountryCode,
            !string.IsNullOrEmpty(e.TwoFactorPassword),
            new GroupDto(e.GroupId, e.GroupName),
            e.StaticProxyId,
            StatusToDb(e.Status),
            e.CooldownUntil,
            e.StockState == StockState.Exported ? "exported" : "in_stock",
            e.ExportedAt,
            e.ExportNote,
            e.LinkEnabled,
            e.MaxSuccessPulls,
            e.SuccessPullCount,
            e.LinkExpiresAt,
            e.LastCode,
            e.LastPulledAt,
            e.Phone,
            e.TwoFactorPassword,
            $"{baseUrl}/{prefix}/{e.Guid}/GetHTML",
            $"{baseUrl}/api/v1/code/{e.Guid}",
            e.SessionPayload?.DeviceProfile.ToSummaryText(),
            e.MaxFileDownloads,
            e.FileDownloadCount);
    }

    public static string MaskPhone(string phone)
    {
        var digits = phone ?? "";
        if (digits.Length < 8)
        {
            return digits;
        }

        return $"{digits[..5]}****{digits[^4..]}";
    }

    public static string StatusToDb(AccountStatus s) => s switch
    {
        AccountStatus.Ready => "ready",
        AccountStatus.Cooldown => "cooldown",
        AccountStatus.Invalid => "invalid",
        AccountStatus.Archived => "archived",
        _ => "idle",
    };

    private static AccountStatus DbToStatus(string s) => s.ToLowerInvariant() switch
    {
        "ready" => AccountStatus.Ready,
        "cooldown" => AccountStatus.Cooldown,
        "invalid" => AccountStatus.Invalid,
        "archived" => AccountStatus.Archived,
        _ => AccountStatus.Idle,
    };

    private void ReleaseExpiredCooldowns(SqliteConnection conn)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE accounts
            SET status = 'ready', cooldown_until = NULL
            WHERE status = 'cooldown' AND cooldown_until IS NOT NULL AND cooldown_until <= @now AND deleted_at IS NULL;
            """;
        cmd.Parameters.AddWithValue("@now", now);
        cmd.ExecuteNonQuery();
    }

    private static void RotateGuidInternal(SqliteConnection conn, SqliteTransaction tx, long accountId, string nowIso)
    {
        ExecuteNonQuery(conn, tx,
            "UPDATE public_ids SET revoked_at = @now WHERE account_id = @id AND revoked_at IS NULL;",
            ("@now", nowIso), ("@id", accountId));
        ExecuteNonQuery(conn, tx,
            "INSERT INTO public_ids (guid, account_id, issued_at, revoked_at) VALUES (@guid, @id, @now, NULL);",
            ("@guid", Guid.NewGuid().ToString("D")), ("@id", accountId), ("@now", nowIso));
    }

    private static void ExecuteNonQuery(
        SqliteConnection conn,
        SqliteTransaction tx,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        cmd.ExecuteNonQuery();
    }

    private static AccountCountsDto ReadGlobalCounts(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                COUNT(1),
                SUM(CASE WHEN status = 'ready' THEN 1 ELSE 0 END),
                SUM(CASE WHEN status = 'idle' THEN 1 ELSE 0 END),
                SUM(CASE WHEN status = 'cooldown' THEN 1 ELSE 0 END),
                SUM(CASE WHEN status = 'invalid' THEN 1 ELSE 0 END),
                SUM(CASE WHEN status = 'archived' THEN 1 ELSE 0 END),
                SUM(CASE WHEN stock_state = 'in_stock' THEN 1 ELSE 0 END),
                SUM(CASE WHEN stock_state = 'exported' THEN 1 ELSE 0 END)
            FROM accounts
            WHERE deleted_at IS NULL;
            """;
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            return new AccountCountsDto(0, 0, 0, 0, 0, 0, 0, 0);
        }

        return new AccountCountsDto(
            r.IsDBNull(0) ? 0 : r.GetInt32(0),
            r.IsDBNull(1) ? 0 : r.GetInt32(1),
            r.IsDBNull(2) ? 0 : r.GetInt32(2),
            r.IsDBNull(3) ? 0 : r.GetInt32(3),
            r.IsDBNull(4) ? 0 : r.GetInt32(4),
            r.IsDBNull(5) ? 0 : r.GetInt32(5),
            r.IsDBNull(6) ? 0 : r.GetInt32(6),
            r.IsDBNull(7) ? 0 : r.GetInt32(7));
    }

    private static void AddParam(SqliteCommand a, SqliteCommand b, string name, object value)
    {
        a.Parameters.AddWithValue(name, value);
        b.Parameters.AddWithValue(name, value);
    }

    private const string AccountSelectColumns = """
        a.id, a.version, p.guid, a.name, a.phone, a.country_code, a.two_fa,
        a.session_path, a.device_json, a.group_id, g.name, a.static_proxy_id,
        a.status, a.cooldown_until, a.stock_state, a.exported_at, a.export_note,
        a.last_code, a.last_pulled_at, a.link_enabled, a.max_success_pulls,
        a.success_pull_count, a.link_expires_at, a.created_at, a.deleted_at,
        a.max_file_downloads, a.file_download_count
        """;

    private static AccountEntity ReadAccount(SqliteDataReader r)
    {
        StoredSessionPayload? payload = null;
        if (!r.IsDBNull(8))
        {
            try
            {
                payload = JsonSerializer.Deserialize<StoredSessionPayload>(r.GetString(8));
            }
            catch
            {
                payload = null;
            }
        }

        return new AccountEntity(
            Id: r.GetInt64(0),
            Version: r.GetInt32(1),
            Guid: r.GetString(2),
            Name: r.GetString(3),
            Phone: r.GetString(4),
            CountryCode: r.GetString(5),
            TwoFactorPassword: r.IsDBNull(6) ? null : r.GetString(6),
            SessionPath: r.IsDBNull(7) ? null : r.GetString(7),
            SessionPayload: payload,
            GroupId: r.GetInt64(9),
            GroupName: r.GetString(10),
            StaticProxyId: r.IsDBNull(11) ? null : r.GetInt64(11),
            Status: DbToStatus(r.GetString(12)),
            CooldownUntil: r.IsDBNull(13) ? null : DateTimeOffset.Parse(r.GetString(13)),
            StockState: string.Equals(r.GetString(14), "exported", StringComparison.OrdinalIgnoreCase)
                ? StockState.Exported
                : StockState.InStock,
            ExportedAt: r.IsDBNull(15) ? null : DateTimeOffset.Parse(r.GetString(15)),
            ExportNote: r.IsDBNull(16) ? null : r.GetString(16),
            LastCode: r.IsDBNull(17) ? null : r.GetString(17),
            LastPulledAt: r.IsDBNull(18) ? null : DateTimeOffset.Parse(r.GetString(18)),
            LinkEnabled: r.GetInt32(19) != 0,
            MaxSuccessPulls: r.IsDBNull(20) ? null : r.GetInt32(20),
            SuccessPullCount: r.GetInt32(21),
            MaxFileDownloads: r.IsDBNull(25) ? null : r.GetInt32(25),
            FileDownloadCount: r.GetInt32(26),
            LinkExpiresAt: r.IsDBNull(22) ? null : DateTimeOffset.Parse(r.GetString(22)),
            CreatedAt: DateTimeOffset.Parse(r.GetString(23)),
            DeletedAt: r.IsDBNull(24) ? null : DateTimeOffset.Parse(r.GetString(24)));
    }
}
