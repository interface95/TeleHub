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
}
