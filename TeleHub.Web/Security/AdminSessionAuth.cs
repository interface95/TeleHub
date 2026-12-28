using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Http;
using TeleHub.Core.Data;
using TeleHub.Core.Results;

namespace TeleHub.Web.Security;

public sealed class AdminSessionAuth(AdminAuthRepository authRepo, byte[] signingKey, TimeProvider? timeProvider = null)
{
    public const string CookieName = "telehub_admin";
    public const string CsrfHeaderName = "X-CSRF-TOKEN";
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(7);

    public sealed record SessionPayload(string Name, string SecurityStamp, string CsrfToken, long ExpiresAtUnix);

    public SessionPayload? TryValidateRequest(HttpContext context, bool requireCsrf)
    {
        var result = ValidateRequestResult(context, requireCsrf);
        return result.IsSuccess ? result.Value : null;
    }

    public Result<SessionPayload, TeleHubError> ValidateRequestResult(HttpContext context, bool requireCsrf)
    {
        if (!context.Request.Cookies.TryGetValue(CookieName, out var rawCookie) || string.IsNullOrWhiteSpace(rawCookie))
        {
            return Result.Failure<SessionPayload, TeleHubError>(
                TeleHubError.Unauthorized("UNAUTHORIZED", "管理会话已失效或未登录", "请重新登录管理后台"));
        }

        var payload = VerifyToken(rawCookie);
        if (payload is null)
        {
            return Result.Failure<SessionPayload, TeleHubError>(
                TeleHubError.Unauthorized("UNAUTHORIZED", "管理会话已失效或未登录", "请重新登录管理后台"));
        }

        var clock = timeProvider ?? TimeProvider.System;
        if (payload.ExpiresAtUnix <= clock.GetUtcNow().ToUnixTimeSeconds())
        {
            return Result.Failure<SessionPayload, TeleHubError>(
                TeleHubError.Unauthorized("UNAUTHORIZED", "管理会话已失效或未登录", "请重新登录管理后台"));
        }

        var cred = authRepo.GetCredential();
        if (cred.HasNoValue || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(cred.Value.SecurityStamp),
                Encoding.UTF8.GetBytes(payload.SecurityStamp)))
        {
            return Result.Failure<SessionPayload, TeleHubError>(
                TeleHubError.Unauthorized("UNAUTHORIZED", "管理会话已失效或未登录", "请重新登录管理后台"));
        }

        if (!requireCsrf)
        {
            return Result.Success<SessionPayload, TeleHubError>(payload);
        }

        var headerToken = context.Request.Headers[CsrfHeaderName].ToString();
        if (string.IsNullOrEmpty(headerToken) || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(payload.CsrfToken),
                Encoding.UTF8.GetBytes(headerToken)))
        {
            return Result.Failure<SessionPayload, TeleHubError>(
                TeleHubError.Forbidden("CSRF_INVALID", "CSRF 令牌无效或缺失"));
        }

        return Result.Success<SessionPayload, TeleHubError>(payload);
    }

    public SessionPayload IssueCookie(HttpContext context, string securityStamp)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var expires = clock.GetUtcNow().Add(SessionLifetime);
        var csrf = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var payload = new SessionPayload("admin", securityStamp, csrf, expires.ToUnixTimeSeconds());

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var dataB64 = Base64UrlEncode(jsonBytes);
        var sigB64 = Base64UrlEncode(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(dataB64)));
        var token = $"{dataB64}.{sigB64}";

        context.Response.Cookies.Append(CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = expires,
            IsEssential = true,
        });

        return payload;
    }

    public void ClearCookie(HttpContext context)
    {
        context.Response.Cookies.Delete(CookieName, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
        });
    }

    private SessionPayload? VerifyToken(string token)
    {
        var dot = token.IndexOf('.');
        if (dot <= 0 || dot >= token.Length - 1)
        {
            return null;
        }

        var dataPart = token[..dot];
        var sigPart = token[(dot + 1)..];
        var expectedSig = Base64UrlEncode(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(dataPart)));
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expectedSig),
                Encoding.UTF8.GetBytes(sigPart)))
        {
            return null;
        }

        try
        {
            var jsonBytes = Base64UrlDecode(dataPart);
            return JsonSerializer.Deserialize<SessionPayload>(jsonBytes);
        }
        catch
        {
            return null;
        }
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2:
                s += "==";
                break;
            case 3:
                s += "=";
                break;
        }

        return Convert.FromBase64String(s);
    }
}
