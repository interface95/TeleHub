using System.Security.Cryptography;
using TeleHub.Core.Data;
using TeleHub.Core.Proxies;
using TeleHub.Core.Services;
using TeleHub.Core.Telegram;
using TeleHub.Web.EndpointFilters;
using TeleHub.Web.Functional;
using TeleHub.Web.Security;

namespace TeleHub.Web.Configures;

public static class TeleHubServiceCollectionExtensions
{
    public static IServiceCollection AddTeleHubServices(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        var dataDirConfig = configuration["TeleHub:DataDir"] ?? "data";
        var dataDir = Path.IsPathRooted(dataDirConfig)
            ? dataDirConfig
            : Path.GetFullPath(Path.Combine(environment.ContentRootPath, dataDirConfig));

        Directory.CreateDirectory(dataDir);
        var dbPath = Path.Combine(dataDir, "telehub.db");
        var sessionsDir = Path.Combine(dataDir, "sessions");
        var signingKeyPath = Path.Combine(dataDir, "cookie.key");
        var signingKey = LoadOrCreateSigningKey(signingKeyPath);

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new TeleHubDb(dbPath));
        services.AddSingleton(new SessionStorageService(sessionsDir));
        services.AddSingleton<AdminAuthRepository>();
        services.AddSingleton<SettingsRepository>();
        services.AddSingleton<StaticProxyRepository>();
        services.AddSingleton<AccountRepository>();
        services.AddSingleton<PullRecordRepository>();
        services.AddSingleton<RateLimitAndCacheService>();
        services.AddSingleton<AccountMutexRegistry>();
        services.AddSingleton<ITelegramAccountInspector, WTelegramAccountInspector>();
        services.AddSingleton<HttpClient>(_ => new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
        });
        services.AddSingleton<IDuckIpClient>(sp => new DuckIpClient(
            sp.GetRequiredService<HttpClient>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<DuckIpStickyPool>();
        services.AddSingleton<CodePullOrchestrator>();
        services.AddSingleton<PreExportCheckService>();
        services.AddSingleton<ExportService>();
        services.AddSingleton<AccountManagementService>();
        services.AddSingleton<SessionFileDownloadService>();
        services.AddSingleton<BuyerPageQuery>();
        services.AddSingleton(sp => new AdminSessionAuth(
            sp.GetRequiredService<AdminAuthRepository>(),
            signingKey,
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<AdminAuthEndpointFilter>();
        services.AddHostedService<RecordRetentionHostedService>();

        return services;
    }

    public static WebApplication EnsureInitialAdminPassword(this WebApplication app)
    {
        var envInitialPassword = Environment.GetEnvironmentVariable("TELEHUB_INITIAL_ADMIN_PASSWORD");
        if (string.IsNullOrWhiteSpace(envInitialPassword))
        {
            return app;
        }

        var authRepo = app.Services.GetRequiredService<AdminAuthRepository>();
        if (!authRepo.IsInitialized())
        {
            authRepo.InitializePasswordResult(envInitialPassword.Trim());
        }

        return app;
    }

    private static byte[] LoadOrCreateSigningKey(string signingKeyPath)
    {
        if (File.Exists(signingKeyPath))
        {
            return File.ReadAllBytes(signingKeyPath);
        }

        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(signingKeyPath, key);
        return key;
    }
}

internal sealed class RecordRetentionHostedService(
    PullRecordRepository records,
    SettingsRepository settingsRepo) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var sys = settingsRepo.GetSystemSettings();
                records.DeleteOlderThanDays(sys.RecordRetentionDays);
            }
            catch
            {
                // 忽略后台清理异常
            }

            await Task.Delay(TimeSpan.FromHours(6), stoppingToken).ConfigureAwait(false);
        }
    }
}
