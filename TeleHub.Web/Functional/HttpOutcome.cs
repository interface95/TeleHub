using TeleHub.Core.Models;
using TeleHub.Core.Results;
using TeleHub.Core.Services;
using TeleHub.Web.Entities;

namespace TeleHub.Web.Functional;

public static class HttpContextClientIpExtensions
{
    extension(HttpContext ctx)
    {
        public string ResolveCallerIp(TrustProxyMode mode) =>
            ClientIpResolver.Resolve(
                ctx.Connection.RemoteIpAddress?.ToString(),
                ctx.Request.Headers["CF-Connecting-IP"].FirstOrDefault(),
                ctx.Request.Headers["X-Real-IP"].FirstOrDefault(),
                ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault(),
                mode);
    }
}

public sealed class HttpOutcome(Func<string, IResult> buildResult) : IApiOutcome<HttpOutcome>
{
    public static HttpOutcome Canceled { get; } = new(_ => Microsoft.AspNetCore.Http.Results.StatusCode(499));

    public static HttpOutcome Failed { get; } = new(traceId =>
        Microsoft.AspNetCore.Http.Results.Json(
            new ProblemResponse(500, "服务器内部错误", "请求处理失败，请稍后重试", "INTERNAL_ERROR", traceId),
            AppJsonSerializerContext.Default.ProblemResponse,
            contentType: "application/problem+json",
            statusCode: 500));

    public IResult ToResult(string traceId) => buildResult(traceId);

    public static HttpOutcome Ok<T>(T value) =>
        new(_ => Microsoft.AspNetCore.Http.Results.Ok(value));

    public static HttpOutcome NoStoreJson<T>(T value) =>
        new(_ => new NoStoreJsonResult<T>(value));

    public static HttpOutcome Created<T>(string uri, T value) =>
        new(_ => Microsoft.AspNetCore.Http.Results.Created(uri, value));

    public static HttpOutcome NoContent() =>
        new(_ => Microsoft.AspNetCore.Http.Results.NoContent());

    public static HttpOutcome ZipFile(byte[] content, string fileName) =>
        new(_ => new NoStoreFileResult(content, "application/zip", fileName));

    public static HttpOutcome CsvFile(byte[] content, string fileName) =>
        new(_ => new NoStoreFileResult(content, "text/csv; charset=utf-8", fileName));

    public static HttpOutcome File(byte[] content, string contentType, string fileName) =>
        new(_ => new NoStoreFileResult(content, contentType, fileName));

    public static HttpOutcome FromError(TeleHubError error)
    {
        return new HttpOutcome(traceId => new ProblemOutcomeResult(error, traceId));
    }

    private sealed class NoStoreJsonResult<T>(T value) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.CacheControl = "no-store";
            return httpContext.Response.WriteAsJsonAsync(value);
        }
    }

    private sealed class NoStoreFileResult(byte[] content, string contentType, string fileName) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.CacheControl = "no-store";
            return Microsoft.AspNetCore.Http.Results.File(content, contentType, fileName).ExecuteAsync(httpContext);
        }
    }

    private sealed class ProblemOutcomeResult(TeleHubError error, string traceId) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = error.StatusCode;
            if (error.RetryAfterSeconds is > 0)
            {
                httpContext.Response.Headers.RetryAfter = error.RetryAfterSeconds.Value.ToString();
                httpContext.Response.Headers.CacheControl = "no-store";
            }

            return httpContext.Response.WriteAsJsonAsync(
                new ProblemResponse(
                    error.StatusCode,
                    error.Title,
                    error.Detail,
                    error.Code,
                    traceId,
                    error.RetryAfterSeconds),
                AppJsonSerializerContext.Default.ProblemResponse,
                contentType: "application/problem+json");
        }
    }
}
