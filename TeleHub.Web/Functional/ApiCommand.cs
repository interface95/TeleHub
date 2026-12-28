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

    public static ApiUnitQuery<TError> From<TError>(
        Func<CancellationToken, Task<UnitResult<TError>>> execute) =>
        new(execute);

    public static ApiUnitQuery<TError> From<TError>(
        Func<UnitResult<TError>> execute) =>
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
    public ApiQuery<TNext, TError> Bind<TNext>(Func<T, Result<TNext, TError>> next) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return result.Bind(next);
        });

    public ApiQuery<TNext, TError> Bind<TNext>(Func<T, CancellationToken, Task<Result<TNext, TError>>> next) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return await result.Bind(value => next(value, token)).ConfigureAwait(false);
        });

    public ApiQuery<TNext, TError> Map<TNext>(Func<T, TNext> mapper) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return result.Map(mapper);
        });

    public ApiQuery<TNext, TError> Map<TNext>(Func<T, CancellationToken, Task<TNext>> mapper) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return await result.Map(value => mapper(value, token)).ConfigureAwait(false);
        });

    public ApiQuery<T, TError> Ensure(Func<T, bool> predicate, TError error) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return result.Ensure(predicate, error);
        });

    public ApiQuery<T, TError> Check(Func<T, UnitResult<TError>> check) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return result.Check(check);
        });

    public ApiQuery<T, TError> Tap(Action<T> action) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return result.Tap(action);
        });

    public ApiQuery<T, TError> TapError(Action<TError> action) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return result.TapError(action);
        });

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

public sealed class ApiUnitQuery<TError>(Func<CancellationToken, Task<UnitResult<TError>>> execute)
{
    public ApiUnitQuery<TError> Tap(Action action) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return result.Tap(action);
        });

    public ApiUnitQuery<TError> TapError(Action<TError> action) =>
        new(async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            return result.TapError(action);
        });

    public Func<CancellationToken, Task<TOutcome>> Match<TOutcome>(
        Func<TOutcome> onSuccess,
        Func<TError, TOutcome> onFailure) =>
        async token =>
        {
            var result = await execute(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result.IsSuccess ? onSuccess() : onFailure(result.Error);
        };
}
