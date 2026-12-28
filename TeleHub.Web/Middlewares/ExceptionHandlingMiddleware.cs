using TeleHub.Core.Models;
using TeleHub.Web.Entities;

namespace TeleHub.Web.Middlewares;

public sealed class ExceptionHandlingMiddleware(
    RequestDelegate next,
    ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (TeleHubException ex)
        {
            if (context.Response.HasStarted)
            {
                throw;
            }

            context.Response.StatusCode = ex.StatusCode;
            if (ex.RetryAfterSeconds is > 0)
            {
                context.Response.Headers.RetryAfter = ex.RetryAfterSeconds.Value.ToString();
                context.Response.Headers.CacheControl = "no-store";
            }

            await context.Response.WriteAsJsonAsync(
                new ProblemResponse(
                    ex.StatusCode,
                    ex.Title,
                    ex.Detail,
                    ex.Code,
                    context.TraceIdentifier,
                    ex.RetryAfterSeconds),
                AppJsonSerializerContext.Default.ProblemResponse,
                contentType: "application/problem+json").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 499;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled error processing {Method} {Path}", context.Request.Method, context.Request.Path);
            if (context.Response.HasStarted)
            {
                throw;
            }

            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(
                new ProblemResponse(500, "服务器内部错误", "请求处理失败，请稍后重试", "INTERNAL_ERROR", context.TraceIdentifier),
                AppJsonSerializerContext.Default.ProblemResponse,
                contentType: "application/problem+json").ConfigureAwait(false);
        }
    }
}
