using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Mvc;
using MinimalEndpoints.Abstractions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Results;
using TeleHub.Core.Services;
using TeleHub.Web.EndpointFilters;
using TeleHub.Web.Entities;
using TeleHub.Web.Functional;
using TeleHub.Web.Security;

namespace TeleHub.Web.Endpoints;

internal sealed class SystemEndpoint : ApiEndpointBase
{
    public override void Register(IEndpointRouteBuilder routes)
    {
        var adminFilter = routes.ServiceProvider.GetRequiredService<AdminAuthEndpointFilter>();
        var protectedGroup = routes.MapGroup("/api")
            .AddEndpointFilter(adminFilter);

        Health(routes);
        AuthStatus(routes);
        AuthSetup(routes);
        AuthLogin(routes);
        AuthLogout(routes);

        CurrentSession(protectedGroup);
        ChangePassword(protectedGroup);
        GetSettings(protectedGroup);
        UpdateSettings(protectedGroup);
    }

    private static void Health(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/health", (HttpContext ctx, CancellationToken ct) =>
            ApiCommand.From(() => Result.Success<HealthResponse, TeleHubError>(new HealthResponse("ok")))
                .Match(HttpOutcome.Ok, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void AuthStatus(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/auth/status", (
            HttpContext ctx,
            AdminAuthRepository authRepo,
            AdminSessionAuth sessionAuth,
            CancellationToken ct) =>
            ApiCommand.From(() =>
            {
                var initialized = authRepo.IsInitialized();
                var session = initialized ? sessionAuth.TryValidateRequest(ctx, requireCsrf: false) : null;
                return Result.Success<AuthStatusResponse, TeleHubError>(new AuthStatusResponse(
                    initialized,
                    session is not null,
                    session?.Name,
                    session?.CsrfToken));
            })
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void AuthSetup(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/auth/setup", (
            [FromBody] AuthSetupRequest request,
            HttpContext ctx,
            AdminAuthRepository authRepo,
            AdminSessionAuth sessionAuth,
            CancellationToken ct) =>
            ApiCommand.From(() => authRepo.InitializePasswordResult(request.Password)
                .Map(stamp =>
                {
                    var session = sessionAuth.IssueCookie(ctx, stamp);
                    return new AdminSessionResponse(session.Name, session.CsrfToken);
                }))
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void AuthLogin(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/auth/login", (
            [FromBody] AuthLoginRequest request,
            HttpContext ctx,
            AdminAuthRepository authRepo,
            SettingsRepository settingsRepo,
            RateLimitAndCacheService rateLimiter,
            AdminSessionAuth sessionAuth,
            CancellationToken ct) =>
            ApiCommand.From(() =>
            {
                var sys = settingsRepo.GetSystemSettings();
                var callerIp = ctx.ResolveCallerIp(sys.TrustProxyHeaders);
                var lockCheck = rateLimiter.CheckLoginNotLockedResult(callerIp);
                if (lockCheck.IsFailure)
                {
                    return Result.Failure<AdminSessionResponse, TeleHubError>(lockCheck.Error);
                }

                var stamp = authRepo.VerifyPassword(request.Password ?? "");
                if (stamp is null)
                {
                    rateLimiter.RecordLoginFailure(callerIp);
                    return Result.Failure<AdminSessionResponse, TeleHubError>(
                        TeleHubError.Unauthorized("INVALID_CREDENTIALS", "管理员密码错误"));
                }

                rateLimiter.ClearLoginFailures(callerIp);
                var session = sessionAuth.IssueCookie(ctx, stamp);
                return Result.Success<AdminSessionResponse, TeleHubError>(
                    new AdminSessionResponse(session.Name, session.CsrfToken));
            })
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void AuthLogout(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/auth/logout", (
            HttpContext ctx,
            AdminSessionAuth sessionAuth,
            CancellationToken ct) =>
            ApiCommand.From(() =>
            {
                sessionAuth.ClearCookie(ctx);
                return Result.Success<bool, TeleHubError>(true);
            })
                .Match(_ => HttpOutcome.NoContent(), HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void CurrentSession(RouteGroupBuilder group)
    {
        group.MapGet("/session", (HttpContext ctx, CancellationToken ct) =>
            ApiCommand.From(() =>
            {
                var session = ctx.GetAdminSession();
                return session is null
                    ? Result.Failure<AdminSessionResponse, TeleHubError>(
                        TeleHubError.Unauthorized("UNAUTHORIZED", "请先登录管理后台"))
                    : Result.Success<AdminSessionResponse, TeleHubError>(
                        new AdminSessionResponse(session.Name, session.CsrfToken));
            })
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void ChangePassword(RouteGroupBuilder group)
    {
        group.MapPost("/auth/change-password", (
            [FromBody] ChangePasswordRequest request,
            HttpContext ctx,
            AdminAuthRepository authRepo,
            AdminSessionAuth sessionAuth,
            CancellationToken ct) =>
            ApiCommand.From(() => authRepo.ChangePasswordResult(request.CurrentPassword, request.NewPassword)
                .Tap(newStamp => sessionAuth.IssueCookie(ctx, newStamp)))
                .Match(_ => HttpOutcome.NoContent(), HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void GetSettings(RouteGroupBuilder group)
    {
        group.MapGet("/settings", (HttpContext ctx, SettingsRepository repo, CancellationToken ct) =>
            ApiCommand.From(() => Result.Success<SystemSettingsView, TeleHubError>(
                    SettingsRepository.ToView(repo.GetSystemSettings())))
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void UpdateSettings(RouteGroupBuilder group)
    {
        group.MapPut("/settings", (
            [FromBody] SystemSettingsUpdateRequest request,
            HttpContext ctx,
            SettingsRepository repo,
            CancellationToken ct) =>
            ApiCommand.From(() => repo.UpdateSystemSettingsResult(request).Map(SettingsRepository.ToView))
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }
}
