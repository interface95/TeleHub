using System.Diagnostics;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Mvc;
using MinimalEndpoints.Abstractions;
using TeleHub.Core.Data;
using TeleHub.Core.Models;
using TeleHub.Core.Proxies;
using TeleHub.Core.Results;
using TeleHub.Web.EndpointFilters;
using TeleHub.Web.Functional;

namespace TeleHub.Web.Endpoints;

internal sealed class ProxyEndpoint : ApiEndpointBase
{
    public override void Register(IEndpointRouteBuilder routes)
    {
        var adminFilter = routes.ServiceProvider.GetRequiredService<AdminAuthEndpointFilter>();
        var group = routes.MapGroup("/api/proxies")
            .AddEndpointFilter(adminFilter);

        GetDuckIp(group);
        UpdateDuckIp(group);
        TestDuckIp(group);
        ListStaticProxies(group);
        CreateStaticProxy(group);
        UpdateStaticProxy(group);
        DeleteStaticProxy(group);
    }

    private static void GetDuckIp(RouteGroupBuilder group)
    {
        group.MapGet("/duckip", (
            HttpContext ctx,
            SettingsRepository settingsRepo,
            IDuckIpClient duckClient,
            CancellationToken ct) =>
            ApiCommand.From(async token =>
            {
                var settings = settingsRepo.GetDuckIpSettings();
                var (circuitOpen, circuitReason) = duckClient.GetCircuitState();
                var publicIp = await duckClient.GetServerPublicIpAsync(token).ConfigureAwait(false);
                return Result.Success<DuckIpSettingsView, TeleHubError>(
                    BuildDuckIpView(settings, publicIp, circuitOpen, circuitReason));
            })
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void UpdateDuckIp(RouteGroupBuilder group)
    {
        group.MapPut("/duckip", (
            [FromBody] DuckIpSettingsUpdateRequest request,
            HttpContext ctx,
            SettingsRepository settingsRepo,
            IDuckIpClient duckClient,
            CancellationToken ct) =>
            ApiCommand.From(() => settingsRepo.UpdateDuckIpSettingsResult(request))
                .Map(async (updated, token) =>
                {
                    var (circuitOpen, circuitReason) = duckClient.GetCircuitState();
                    var publicIp = await duckClient.GetServerPublicIpAsync(token).ConfigureAwait(false);
                    return BuildDuckIpView(updated, publicIp, circuitOpen, circuitReason);
                })
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void TestDuckIp(RouteGroupBuilder group)
    {
        group.MapPost("/duckip/test", (
            [FromBody] DuckIpTestRequest? request,
            HttpContext ctx,
            SettingsRepository settingsRepo,
            IDuckIpClient duckClient,
            CancellationToken ct) =>
            ApiCommand.From(async token =>
            {
                var settings = settingsRepo.GetDuckIpSettings();
                var targetCountry = !string.IsNullOrWhiteSpace(request?.CountryCode)
                    ? request.CountryCode.Trim().ToUpperInvariant()
                    : (string.Equals(settings.CountryCode, "AUTO", StringComparison.OrdinalIgnoreCase) ? "US" : settings.CountryCode);

                var sw = Stopwatch.StartNew();
                try
                {
                    duckClient.ResetCircuit();
                    var leaseResult = await duckClient.AcquireVerifiedNodeAsync(settings, targetCountry, token).ConfigureAwait(false);
                    sw.Stop();
                    var elapsed = (int)sw.ElapsedMilliseconds;
                    return Result.Success<DuckIpTestResponse, TeleHubError>(leaseResult.Match(
                        lease => new DuckIpTestResponse(
                            true,
                            targetCountry,
                            $"{lease.Proxy.Host}:{lease.Proxy.Port}",
                            lease.ExitIp,
                            lease.CountryCode,
                            elapsed,
                            null),
                        err => new DuckIpTestResponse(
                            false,
                            targetCountry,
                            null,
                            null,
                            null,
                            elapsed,
                            err.Detail ?? err.Title)));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    sw.Stop();
                    return Result.Success<DuckIpTestResponse, TeleHubError>(new DuckIpTestResponse(
                        false,
                        targetCountry,
                        null,
                        null,
                        null,
                        (int)sw.ElapsedMilliseconds,
                        ex.Message));
                }
            })
                .Match(HttpOutcome.NoStoreJson, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void ListStaticProxies(RouteGroupBuilder group)
    {
        group.MapGet("/static", (HttpContext ctx, StaticProxyRepository repo, CancellationToken ct) =>
            ApiCommand.From(() => Result.Success<IReadOnlyList<StaticProxyDto>, TeleHubError>(
                    repo.ListAll().Select(StaticProxyRepository.ToDto).ToList()))
                .Match(HttpOutcome.Ok, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void CreateStaticProxy(RouteGroupBuilder group)
    {
        group.MapPost("/static", (
            [FromBody] StaticProxyUpsertRequest request,
            HttpContext ctx,
            StaticProxyRepository repo,
            CancellationToken ct) =>
            ApiCommand.From(() => repo.CreateResult(request).Map(StaticProxyRepository.ToDto))
                .Match(dto => HttpOutcome.Created($"/api/proxies/static/{dto.Id}", dto), HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void UpdateStaticProxy(RouteGroupBuilder group)
    {
        group.MapPut("/static/{id:long}", (
            [FromRoute] long id,
            [FromBody] StaticProxyUpsertRequest request,
            HttpContext ctx,
            StaticProxyRepository repo,
            CancellationToken ct) =>
            ApiCommand.From(() => repo.UpdateResult(id, request).Map(StaticProxyRepository.ToDto))
                .Match(HttpOutcome.Ok, HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static void DeleteStaticProxy(RouteGroupBuilder group)
    {
        group.MapDelete("/static/{id:long}", (
            [FromRoute] long id,
            HttpContext ctx,
            StaticProxyRepository repo,
            CancellationToken ct) =>
            ApiCommand.From(() => repo.DeleteResult(id))
                .Match(_ => HttpOutcome.NoContent(), HttpOutcome.FromError)
                .ExecuteAsync(ctx, ct));
    }

    private static DuckIpSettingsView BuildDuckIpView(
        DuckIpSettingsEntity settings,
        string? publicIp,
        bool circuitOpen,
        string? circuitReason)
    {
        return new DuckIpSettingsView(
            settings.ApiBase,
            !string.IsNullOrWhiteSpace(settings.AppKey),
            SettingsRepository.MaskAppKey(settings.AppKey),
            settings.CountryCode,
            settings.RotationMode == DuckIpRotationMode.OnFailure ? "OnFailure" : "PerAccount",
            settings.LifeMinutes,
            settings.ProductType,
            publicIp,
            circuitOpen,
            circuitReason);
    }
}
