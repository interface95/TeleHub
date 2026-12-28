using TeleHub.Core.Models;

namespace TeleHub.Core.Results;

public sealed record TeleHubError(
    int StatusCode,
    string Code,
    string Title,
    string? Detail = null,
    int? RetryAfterSeconds = null)
{
    public static TeleHubError BadRequest(string code, string title, string? detail = null) =>
        new(400, code, title, detail);

    public static TeleHubError Unauthorized(string code, string title, string? detail = null) =>
        new(401, code, title, detail);

    public static TeleHubError Forbidden(string code, string title, string? detail = null) =>
        new(403, code, title, detail);

    public static TeleHubError NotFound(string code, string title, string? detail = null) =>
        new(404, code, title, detail);

    public static TeleHubError Conflict(string code, string title, string? detail = null) =>
        new(409, code, title, detail);

    public static TeleHubError Gone(string code, string title, string? detail = null) =>
        new(410, code, title, detail);

    public static TeleHubError TooManyRequests(string code, string title, int retryAfterSeconds, string? detail = null) =>
        new(429, code, title, detail ?? $"请 {retryAfterSeconds} 秒后再试", retryAfterSeconds);

    public static TeleHubError ServiceUnavailable(string code, string title, string? detail = null) =>
        new(503, code, title, detail);

    public static TeleHubError FromException(TeleHubException ex) =>
        new(ex.StatusCode, ex.Code, ex.Title, ex.Detail, ex.RetryAfterSeconds);
}
