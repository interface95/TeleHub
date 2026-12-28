using CSharpFunctionalExtensions;
using Microsoft.Data.Sqlite;
using TeleHub.Core.Models;
using TeleHub.Core.Results;

namespace TeleHub.Core.Data;

public sealed class StaticProxyRepository(TeleHubDb db, TimeProvider? timeProvider = null)
{
    public IReadOnlyList<StaticProxyEntity> ListAll()
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, version, name, protocol, host, port, username, password, enabled, updated_at
            FROM static_proxies
            ORDER BY id ASC;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<StaticProxyEntity>();
        while (reader.Read())
        {
            list.Add(ReadEntity(reader));
        }

        return list;
    }

    public StaticProxyEntity? GetById(long id)
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, version, name, protocol, host, port, username, password, enabled, updated_at
            FROM static_proxies
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadEntity(reader) : null;
    }

    public StaticProxyEntity Create(StaticProxyUpsertRequest request)
    {
        var result = CreateResult(request);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<StaticProxyEntity, TeleHubError> CreateResult(StaticProxyUpsertRequest request)
    {
        var validation = ValidateRequestResult(request);
        if (validation.IsFailure)
        {
            return Result.Failure<StaticProxyEntity, TeleHubError>(validation.Error);
        }

        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO static_proxies (name, protocol, host, port, username, password, enabled, version, updated_at)
            VALUES (@name, @proto, @host, @port, @user, @pass, @enabled, 1, @now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("@name", request.Name.Trim());
        cmd.Parameters.AddWithValue("@proto", NormalizeProtocol(request.Protocol));
        cmd.Parameters.AddWithValue("@host", request.Host.Trim());
        cmd.Parameters.AddWithValue("@port", request.Port);
        cmd.Parameters.AddWithValue("@user", NullIfEmpty(request.Username) ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@pass", NullIfEmpty(request.Password) ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@enabled", request.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@now", now);

        try
        {
            var id = Convert.ToInt64(cmd.ExecuteScalar());
            return Result.Success<StaticProxyEntity, TeleHubError>(GetById(id)!);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return Result.Failure<StaticProxyEntity, TeleHubError>(
                TeleHubError.Conflict("DUPLICATE_PROXY_NAME", "已存在同名静态代理"));
        }
    }

    public StaticProxyEntity Update(long id, StaticProxyUpsertRequest request)
    {
        var result = UpdateResult(id, request);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<StaticProxyEntity, TeleHubError> UpdateResult(long id, StaticProxyUpsertRequest request)
    {
        var validation = ValidateRequestResult(request);
        if (validation.IsFailure)
        {
            return Result.Failure<StaticProxyEntity, TeleHubError>(validation.Error);
        }

        var existing = GetById(id);
        if (existing is null)
        {
            return Result.Failure<StaticProxyEntity, TeleHubError>(
                TeleHubError.NotFound("PROXY_NOT_FOUND", "静态代理不存在"));
        }

        var expectedVersion = request.Version ?? existing.Version;
        var nextPassword = !string.IsNullOrWhiteSpace(request.Password) ? request.Password : existing.Password;
        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");

        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE static_proxies
            SET name = @name,
                protocol = @proto,
                host = @host,
                port = @port,
                username = @user,
                password = @pass,
                enabled = @enabled,
                version = version + 1,
                updated_at = @now
            WHERE id = @id AND version = @version;
            """;
        cmd.Parameters.AddWithValue("@name", request.Name.Trim());
        cmd.Parameters.AddWithValue("@proto", NormalizeProtocol(request.Protocol));
        cmd.Parameters.AddWithValue("@host", request.Host.Trim());
        cmd.Parameters.AddWithValue("@port", request.Port);
        cmd.Parameters.AddWithValue("@user", NullIfEmpty(request.Username) ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@pass", (object?)nextPassword ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@enabled", request.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@version", expectedVersion);

        try
        {
            if (cmd.ExecuteNonQuery() == 0)
            {
                return Result.Failure<StaticProxyEntity, TeleHubError>(
                    TeleHubError.Conflict("VERSION_CONFLICT", "静态代理已被其他请求修改"));
            }
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return Result.Failure<StaticProxyEntity, TeleHubError>(
                TeleHubError.Conflict("DUPLICATE_PROXY_NAME", "已存在同名静态代理"));
        }

        // 若静态代理被停用，自动解除原绑定账号的静态覆盖，安全回退至达可云通道（绝不回退直连）
        if (!request.Enabled)
        {
            using var unbindCmd = conn.CreateCommand();
            unbindCmd.Transaction = tx;
            unbindCmd.CommandText = "UPDATE accounts SET static_proxy_id = NULL WHERE static_proxy_id = @id;";
            unbindCmd.Parameters.AddWithValue("@id", id);
            unbindCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return Result.Success<StaticProxyEntity, TeleHubError>(GetById(id)!);
    }

    public void Delete(long id)
    {
        var result = DeleteResult(id);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }
    }

    public Result<bool, TeleHubError> DeleteResult(long id)
    {
        using var conn = db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var unbindCmd = conn.CreateCommand())
        {
            unbindCmd.Transaction = tx;
            unbindCmd.CommandText = "UPDATE accounts SET static_proxy_id = NULL WHERE static_proxy_id = @id;";
            unbindCmd.Parameters.AddWithValue("@id", id);
            unbindCmd.ExecuteNonQuery();
        }

        using var delCmd = conn.CreateCommand();
        delCmd.Transaction = tx;
        delCmd.CommandText = "DELETE FROM static_proxies WHERE id = @id;";
        delCmd.Parameters.AddWithValue("@id", id);
        if (delCmd.ExecuteNonQuery() == 0)
        {
            return Result.Failure<bool, TeleHubError>(
                TeleHubError.NotFound("PROXY_NOT_FOUND", "静态代理不存在"));
        }

        tx.Commit();
        return Result.Success<bool, TeleHubError>(true);
    }

    public static StaticProxyDto ToDto(StaticProxyEntity e)
    {
        return new StaticProxyDto(
            e.Id,
            e.Version,
            e.Name,
            e.Protocol == ProxyProtocol.Http ? "HTTP" : "SOCKS5",
            e.Host,
            e.Port,
            e.Username,
            !string.IsNullOrEmpty(e.Username) || !string.IsNullOrEmpty(e.Password),
            e.Enabled);
    }

    private static StaticProxyEntity ReadEntity(SqliteDataReader r)
    {
        return new StaticProxyEntity(
            Id: r.GetInt64(0),
            Version: r.GetInt32(1),
            Name: r.GetString(2),
            Protocol: string.Equals(r.GetString(3), "HTTP", StringComparison.OrdinalIgnoreCase)
                ? ProxyProtocol.Http
                : ProxyProtocol.Socks5,
            Host: r.GetString(4),
            Port: r.GetInt32(5),
            Username: r.IsDBNull(6) ? null : r.GetString(6),
            Password: r.IsDBNull(7) ? null : r.GetString(7),
            Enabled: r.GetInt32(8) != 0,
            UpdatedAt: DateTimeOffset.Parse(r.GetString(9)));
    }

    private static UnitResult<TeleHubError> ValidateRequestResult(StaticProxyUpsertRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Host) || req.Port is < 1 or > 65535)
        {
            return UnitResult.Failure(TeleHubError.BadRequest("INVALID_PROXY", "代理名称、主机地址或端口无效"));
        }

        return UnitResult.Success<TeleHubError>();
    }

    private static string NormalizeProtocol(string protocol) =>
        string.Equals(protocol, "HTTP", StringComparison.OrdinalIgnoreCase) ? "HTTP" : "SOCKS5";

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
