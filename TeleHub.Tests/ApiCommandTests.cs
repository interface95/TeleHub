using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TeleHub.Core.Results;
using TeleHub.Web.Functional;

namespace TeleHub.Tests;

public sealed class ApiCommandTests
{
    private static DefaultHttpContext CreateHttpContext()
    {
        var services = new ServiceCollection()
            .AddLogging()
            .BuildServiceProvider();
        return new DefaultHttpContext
        {
            RequestServices = services,
        };
    }

    [Fact]
    public async Task SynchronousFactoryExceptionPublishesFailedOutcomeAsync()
    {
        var ctx = CreateHttpContext();

        var result = await ApiCommand.From<int, TeleHubError>(_ => throw new InvalidOperationException("boom"))
            .Match(HttpOutcome.Ok, HttpOutcome.FromError)
            .ExecuteAsync(ctx, CancellationToken.None);

        await result.ExecuteAsync(ctx);
        Assert.Equal(500, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task PreCanceledCommandSkipsFactoryAndReturns499Async()
    {
        var ctx = CreateHttpContext();
        var called = false;
        var canceled = new CancellationToken(canceled: true);

        var result = await ApiCommand.From<int, TeleHubError>(_ =>
        {
            called = true;
            return Task.FromResult(Result.Success<int, TeleHubError>(1));
        })
            .Match(HttpOutcome.Ok, HttpOutcome.FromError)
            .ExecuteAsync(ctx, canceled);

        await result.ExecuteAsync(ctx);
        Assert.False(called);
        Assert.Equal(499, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task UnrelatedCancellationPublishesFailedOutcomeAsync()
    {
        var ctx = CreateHttpContext();
        var unrelated = new CancellationToken(canceled: true);

        var result = await ApiCommand.From<int, TeleHubError>(_ =>
                Task.FromCanceled<Result<int, TeleHubError>>(unrelated))
            .Match(HttpOutcome.Ok, HttpOutcome.FromError)
            .ExecuteAsync(ctx, CancellationToken.None);

        await result.ExecuteAsync(ctx);
        Assert.Equal(500, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task MapperExceptionPublishesFailedOutcomeAsync()
    {
        var ctx = CreateHttpContext();

        var result = await ApiCommand.From<int, TeleHubError>(_ =>
                Task.FromResult(Result.Success<int, TeleHubError>(1)))
            .Match<HttpOutcome>(_ => throw new InvalidOperationException("map boom"), HttpOutcome.FromError)
            .ExecuteAsync(ctx, CancellationToken.None);

        await result.ExecuteAsync(ctx);
        Assert.Equal(500, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task DomainErrorMapsToProblemResponseWithRetryAfterAsync()
    {
        var ctx = CreateHttpContext();
        var error = TeleHubError.TooManyRequests("ACCOUNT_MIN_INTERVAL", "单号请求过于频繁", 12);

        var result = await ApiCommand.From(() => Result.Failure<int, TeleHubError>(error))
            .Match(HttpOutcome.Ok, HttpOutcome.FromError)
            .ExecuteAsync(ctx, CancellationToken.None);

        await result.ExecuteAsync(ctx);
        Assert.Equal(429, ctx.Response.StatusCode);
        Assert.Equal("12", ctx.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task UnitResultFromSupportsNoContentAndErrorAsync()
    {
        var okCtx = CreateHttpContext();
        var okResult = await ApiCommand.From(() => UnitResult.Success<TeleHubError>())
            .Match(HttpOutcome.NoContent, HttpOutcome.FromError)
            .ExecuteAsync(okCtx, CancellationToken.None);

        await okResult.ExecuteAsync(okCtx);
        Assert.Equal(204, okCtx.Response.StatusCode);

        var errCtx = CreateHttpContext();
        var errResult = await ApiCommand.From(() =>
                UnitResult.Failure(TeleHubError.BadRequest("BAD_INPUT", "参数无效")))
            .Match(HttpOutcome.NoContent, HttpOutcome.FromError)
            .ExecuteAsync(errCtx, CancellationToken.None);

        await errResult.ExecuteAsync(errCtx);
        Assert.Equal(400, errCtx.Response.StatusCode);
    }

    [Fact]
    public async Task ApiQueryCombinatorsChainCleanlyAsync()
    {
        var ctx = CreateHttpContext();
        var tapped = 0;

        var result = await ApiCommand.From(() => Result.Success<int, TeleHubError>(2))
            .Ensure(v => v > 0, TeleHubError.BadRequest("NON_POSITIVE", "必须大于零"))
            .Bind(v => Result.Success<int, TeleHubError>(v * 3))
            .Tap(v => tapped = v)
            .Map(v => new { Value = v })
            .Match(HttpOutcome.Ok, HttpOutcome.FromError)
            .ExecuteAsync(ctx, CancellationToken.None);

        await result.ExecuteAsync(ctx);
        Assert.Equal(200, ctx.Response.StatusCode);
        Assert.Equal(6, tapped);
    }
}
