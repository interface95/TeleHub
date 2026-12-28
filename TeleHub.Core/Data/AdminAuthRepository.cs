using System.Security.Cryptography;
using CSharpFunctionalExtensions;
using TeleHub.Core.Models;
using TeleHub.Core.Results;

namespace TeleHub.Core.Data;

public sealed record AdminCredentialRecord(
    string PasswordHash,
    string SecurityStamp,
    DateTimeOffset CreatedAt,
    DateTimeOffset PasswordChangedAt);

public sealed class AdminAuthRepository(TeleHubDb db, TimeProvider? timeProvider = null)
{
    private const int Pbkdf2Iterations = 210_000;

    public bool IsInitialized()
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM admin_credential WHERE id = 1;";
        var count = Convert.ToInt64(cmd.ExecuteScalar());
        return count > 0;
    }

    public AdminCredentialRecord? GetCredential()
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT password_hash, security_stamp, created_at, password_changed_at
            FROM admin_credential WHERE id = 1;
            """;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new AdminCredentialRecord(
            reader.GetString(0),
            reader.GetString(1),
            DateTimeOffset.Parse(reader.GetString(2)),
            DateTimeOffset.Parse(reader.GetString(3)));
    }

    public string InitializePassword(string password)
    {
        var result = InitializePasswordResult(password);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<string, TeleHubError> InitializePasswordResult(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 12 || password.Length > 128)
        {
            return Result.Failure<string, TeleHubError>(
                TeleHubError.BadRequest("INVALID_PASSWORD", "密码不符合长度要求", "管理员密码长度须在 12 到 128 位之间"));
        }

        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");
        var hash = HashPassword(password);
        var stamp = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO admin_credential (id, password_hash, security_stamp, created_at, password_changed_at)
            SELECT 1, @hash, @stamp, @now, @now
            WHERE NOT EXISTS (SELECT 1 FROM admin_credential WHERE id = 1);
            """;
        cmd.Parameters.AddWithValue("@hash", hash);
        cmd.Parameters.AddWithValue("@stamp", stamp);
        cmd.Parameters.AddWithValue("@now", now);

        var rows = cmd.ExecuteNonQuery();
        if (rows == 0)
        {
            return Result.Failure<string, TeleHubError>(
                TeleHubError.Conflict("ALREADY_INITIALIZED", "管理员密码已初始化", "请直接登录后台"));
        }

        return Result.Success<string, TeleHubError>(stamp);
    }

    public string? VerifyPassword(string password)
    {
        var record = GetCredential();
        if (record is null)
        {
            return null;
        }

        return VerifyPasswordHash(password, record.PasswordHash) ? record.SecurityStamp : null;
    }

    public string ChangePassword(string currentPassword, string newPassword)
    {
        var result = ChangePasswordResult(currentPassword, newPassword);
        if (result.IsFailure)
        {
            throw new TeleHubException(result.Error.StatusCode, result.Error.Code, result.Error.Title, result.Error.Detail);
        }

        return result.Value;
    }

    public Result<string, TeleHubError> ChangePasswordResult(string currentPassword, string newPassword)
    {
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 12 || newPassword.Length > 128)
        {
            return Result.Failure<string, TeleHubError>(
                TeleHubError.BadRequest("INVALID_PASSWORD", "新密码不符合长度要求", "新密码长度须在 12 到 128 位之间"));
        }

        var record = GetCredential();
        if (record is null)
        {
            return Result.Failure<string, TeleHubError>(
                TeleHubError.Unauthorized("NOT_INITIALIZED", "尚未初始化管理员密码"));
        }

        if (!VerifyPasswordHash(currentPassword, record.PasswordHash))
        {
            return Result.Failure<string, TeleHubError>(
                TeleHubError.Unauthorized("INVALID_CREDENTIALS", "当前密码错误"));
        }

        var clock = timeProvider ?? TimeProvider.System;
        var now = clock.GetUtcNow().ToString("O");
        var newHash = HashPassword(newPassword);
        var newStamp = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE admin_credential
            SET password_hash = @hash, security_stamp = @stamp, password_changed_at = @now
            WHERE id = 1;
            """;
        cmd.Parameters.AddWithValue("@hash", newHash);
        cmd.Parameters.AddWithValue("@stamp", newStamp);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.ExecuteNonQuery();

        return Result.Success<string, TeleHubError>(newStamp);
    }

    private static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var derived = Rfc2898DeriveBytes.Pbkdf2(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        return $"{Pbkdf2Iterations}:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(derived)}";
    }

    private static bool VerifyPasswordHash(string password, string stored)
    {
        var parts = stored.Split(':', 3);
        if (parts.Length != 3 || !int.TryParse(parts[0], out var iterations))
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[1]);
            var expected = Convert.FromBase64String(parts[2]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
