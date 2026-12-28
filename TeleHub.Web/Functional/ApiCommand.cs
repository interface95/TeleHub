using CSharpFunctionalExtensions;

namespace TeleHub.Web.Functional;

public interface IApiOutcome<TSelf>
    where TSelf : IApiOutcome<TSelf>
{
    static abstract TSelf Canceled { get; }

    static abstract TSelf Failed { get; }

    Microsoft.AspNetCore.Http.IResult ToResult(string traceId);
}

public static class ApiCommand
{
    public static ApiQuery<T, TError> From<T, TError>(
        Func<CancellationToken, Task<Result<T, TError>>> execute) =>
        new(execute);

    public static ApiQuery<T, TError> From<T, TError>(
        Func<Result<T, TError>> execute) =>
        new(_ => Task.FromResult(execute()));

    public static async Task<Microsoft.AspNetCore.Http.IResult> ExecuteAsync<TOutcome>(
        this Func<CancellationToken, Task<TOutcome>> execute,
        HttpContext httpContext,
        CancellationToken cancellationToken)
        where TOutcome : IApiOutcome<TOutcome>
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return TOutcome.Canceled.ToResult(httpContext.TraceIdentifier);
        }

        TOutcome outcome;
        try
        {
            outcome = await execute(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = TOutcome.Canceled;
        }
        catch (Exception ex)
        {
            var logger = httpContext.RequestServices?
                .GetService<ILoggerFactory>()
                ?.CreateLogger(typeof(ApiCommand));
            logger?.LogError(ex, "API 命令执行异常: {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
            outcome = TOutcome.Failed;
        }

        var finalOutcome = cancellationToken.IsCancellationRequested
            ? TOutcome.Canceled
            : outcome;
        return finalOutcome.ToResult(httpContext.TraceIdentifier);
    }
}

public sealed class ApiQuery<T, TError>(Func<CancellationToken, Task<Result<T, TError>>> execute)
{
    public Func<CancellationToken, Task<TOutcome>> Match<TOutcome>(
        Func<T, TOutcome> onSuccess,
        Func<TError, TOutcome> onFailure) =>
        async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result.Match(onSuccess, onFailure);
        };
}
