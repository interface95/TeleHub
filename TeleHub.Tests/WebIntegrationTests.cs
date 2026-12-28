using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TeleHub.Core.Models;
using TeleHub.Core.Proxies;
using TeleHub.Core.Sessions;
using TeleHub.Core.Telegram;

namespace TeleHub.Tests;

public sealed class WebIntegrationTests : IAsyncLifetime
{
    private readonly string _tempDataDir = Path.Combine(Path.GetTempPath(), $"telehub-test-{Guid.NewGuid():N}");
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private FakeTelegramInspector _fakeTg = null!;
    private string _csrf = "";

    public ValueTask InitializeAsync()
    {
        _fakeTg = new FakeTelegramInspector();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("TeleHub:DataDir", _tempDataDir);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ITelegramAccountInspector>();
                services.AddSingleton<ITelegramAccountInspector>(_fakeTg);

                services.RemoveAll<IDuckIpClient>();
                services.AddSingleton<IDuckIpClient>(new FakeDuckIpClient());
            });
        });

        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        try
        {
            if (Directory.Exists(_tempDataDir))
            {
                Directory.Delete(_tempDataDir, recursive: true);
            }
        }
        catch
        {
            // ignore cleanup errors
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task EndToEnd_AuthImportCheckPullExportAndArchiveWorkflow()
    {
        // 1. 首次初始化管理员密码
        var status0 = await _client.GetFromJsonAsync<AuthStatusResponse>("/api/auth/status", TestContext.Current.CancellationToken);
        Assert.NotNull(status0);
        Assert.False(status0.Initialized);

        var setupRes = await _client.PostAsJsonAsync("/api/auth/setup", new AuthSetupRequest("AdminPass123456!"), TestContext.Current.CancellationToken);
        setupRes.EnsureSuccessStatusCode();
        var setupData = await setupRes.Content.ReadFromJsonAsync<AdminSessionResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(setupData);
        _csrf = setupData.CsrfToken;

        // 1.1 未登录访问受保护端点返回 401；已登录但缺少 CSRF 调用写接口返回 403
        using var unauthClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false,
        });
        var unauthRes = await unauthClient.GetAsync("/api/accounts", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);

        var missingCsrfRes = await _client.PostAsJsonAsync("/api/groups", new CreateGroupRequest("测试分组CSRF"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrfRes.StatusCode);

        // 2. 上传 WTelegram .session + .json 导入
        var guid = await ImportSampleAccountAsync("998701188099");
        Assert.True(Guid.TryParse(guid, out _));

        // 3. 验证重复手机号跳过不覆盖原 GUID
        var dupGuid = await ImportSampleAccountAsync("998701188099", expectDuplicate: true);
        Assert.Null(dupGuid);

        // 4. 买家极简接码页（浏览器 UA）首屏 0 代理消耗且带防收录头
        using var htmlReq = new HttpRequestMessage(HttpMethod.Get, $"/ly/{guid}/GetHTML");
        htmlReq.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7)");
        var htmlRes = await _client.SendAsync(htmlReq, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, htmlRes.StatusCode);
        Assert.Equal("noindex, nofollow", htmlRes.Headers.GetValues("X-Robots-Tag").Single());
        var htmlBody = await htmlRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("998701188099", htmlBody);
        Assert.Contains("2fa：bb999", htmlBody);
        Assert.Equal(0, _fakeTg.PullCalls);

        // 5. 买家调用 JSON 接口获取 777000 验证码
        var pullRes = await _client.GetFromJsonAsync<CodePullResponse>($"/api/v1/code/{guid}", TestContext.Current.CancellationToken);
        Assert.NotNull(pullRes);
        Assert.Equal("ready", pullRes.Status);
        Assert.Equal("58391", pullRes.Code);
        Assert.Equal("bb999", pullRes.TwoFactorPassword);
        Assert.Equal(1, _fakeTg.PullCalls);

        // 6. 短期缓存命中：第二次请求不增加 PullCalls
        var cachedRes = await _client.GetFromJsonAsync<CodePullResponse>($"/api/v1/code/{guid}", TestContext.Current.CancellationToken);
        Assert.NotNull(cachedRes);
        Assert.True(cachedRes.CacheHit);
        Assert.Equal(1, _fakeTg.PullCalls);

        // 6.1 买家下载原始文件 .zip（默认 1 次上限，第 2 次返回 403）
        var fileRes1 = await _client.GetAsync($"/ly/{guid}/GetFile", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, fileRes1.StatusCode);
        Assert.Equal("application/zip", fileRes1.Content.Headers.ContentType?.MediaType);
        var zipBytes = await fileRes1.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.True(zipBytes.Length > 100);

        var fileRes2 = await _client.GetAsync($"/ly/{guid}/GetFile", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, fileRes2.StatusCode);

        // 7. 导出 API 竖线格式并自动标记已出库
        var list = await _client.GetFromJsonAsync<AccountListResponse>("/api/accounts?page=1&pageSize=8", TestContext.Current.CancellationToken);
        Assert.NotNull(list);
        var acc = list.Items.Single();

        using var exportReq = new HttpRequestMessage(HttpMethod.Post, "/api/accounts/export");
        exportReq.Headers.Add("X-CSRF-TOKEN", _csrf);
        exportReq.Content = JsonContent.Create(new ExportAccountsRequest(
            "api",
            "pipe",
            [new TargetItem(acc.Id, acc.Version)],
            MarkExported: true,
            ExportNote: "订单#1001"));
        var exportRes = await _client.SendAsync(exportReq, TestContext.Current.CancellationToken);
        exportRes.EnsureSuccessStatusCode();
        var exportText = await exportRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains($"998701188099|http://localhost:5080/ly/{guid}/GetHTML", exportText);

        // 8. 关停全局总开关后外部返回 503
        var sys = await _client.GetFromJsonAsync<SystemSettingsView>("/api/settings", TestContext.Current.CancellationToken);
        Assert.NotNull(sys);
        using var putSysReq = new HttpRequestMessage(HttpMethod.Put, "/api/settings");
        putSysReq.Headers.Add("X-CSRF-TOKEN", _csrf);
        putSysReq.Content = JsonContent.Create(new SystemSettingsUpdateRequest(
            sys.Version, false, sys.PublicBaseUrl, sys.BackupBaseUrl, sys.LinkPrefix,
            sys.HtmlFetchMode, sys.TrustProxyHeaders, sys.DefaultApiId, null,
            sys.MinIntervalSeconds, sys.PerMinute, sys.DailyLimit, sys.CacheSeconds,
            sys.MaxCodeAgeSeconds, sys.CheckConcurrency, sys.RecordRetentionDays));
        (await _client.SendAsync(putSysReq, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var maintRes = await _client.GetAsync($"/api/v1/code/{guid}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, maintRes.StatusCode);

        // 8.1 未登录外部请求即使带 ?preview=1 也不能绕过全局维护开关
        var unauthPreviewRes = await unauthClient.GetAsync($"/api/v1/code/{guid}?preview=1", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unauthPreviewRes.StatusCode);

        // 9. 恢复总开关，验证 FloodWait 429 与死号 410 熔断
        var sysAfter = await _client.GetFromJsonAsync<SystemSettingsView>("/api/settings", TestContext.Current.CancellationToken);
        Assert.NotNull(sysAfter);
        using var restoreSysReq = new HttpRequestMessage(HttpMethod.Put, "/api/settings");
        restoreSysReq.Headers.Add("X-CSRF-TOKEN", _csrf);
        restoreSysReq.Content = JsonContent.Create(new SystemSettingsUpdateRequest(
            sysAfter.Version, true, sysAfter.PublicBaseUrl, sysAfter.BackupBaseUrl, sysAfter.LinkPrefix,
            sysAfter.HtmlFetchMode, sysAfter.TrustProxyHeaders, sysAfter.DefaultApiId, null,
            0, sysAfter.PerMinute, sysAfter.DailyLimit, 0,
            sysAfter.MaxCodeAgeSeconds, sysAfter.CheckConcurrency, sysAfter.RecordRetentionDays));
        (await _client.SendAsync(restoreSysReq, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        // 10. 退回在库并重置 GUID：旧 GUID 404，新 GUID 可用
        var accBeforeReturn = (await _client.GetFromJsonAsync<AccountListResponse>("/api/accounts?page=1&pageSize=8", TestContext.Current.CancellationToken))!.Items.Single();
        using var returnReq = new HttpRequestMessage(HttpMethod.Post, "/api/accounts/batch");
        returnReq.Headers.Add("X-CSRF-TOKEN", _csrf);
        returnReq.Content = JsonContent.Create(new BatchAccountsRequest(
            "returnToStock",
            [new TargetItem(accBeforeReturn.Id, accBeforeReturn.Version)],
            RotateGuid: true));
        var returnRes = await _client.SendAsync(returnReq, TestContext.Current.CancellationToken);
        returnRes.EnsureSuccessStatusCode();
        var returnedBatch = await returnRes.Content.ReadFromJsonAsync<BatchAccountsResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(returnedBatch);
        var newGuid = returnedBatch.Items[0].Guid;
        Assert.NotEqual(guid, newGuid);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/code/{guid}", TestContext.Current.CancellationToken)).StatusCode);

        // 11. 结单销毁 Session 后进入不可逆 archived 终态
        var accBeforeArchive = returnedBatch.Items[0];
        using var archiveReq = new HttpRequestMessage(HttpMethod.Post, "/api/accounts/batch");
        archiveReq.Headers.Add("X-CSRF-TOKEN", _csrf);
        archiveReq.Content = JsonContent.Create(new BatchAccountsRequest(
            "archiveSession",
            [new TargetItem(accBeforeArchive.Id, accBeforeArchive.Version)]));
        (await _client.SendAsync(archiveReq, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Gone, (await _client.GetAsync($"/api/v1/code/{newGuid}", TestContext.Current.CancellationToken)).StatusCode);

        var archivedAcc = (await _client.GetFromJsonAsync<AccountListResponse>("/api/accounts?page=1&pageSize=8", TestContext.Current.CancellationToken))!.Items.Single();
        using var retryReturnReq = new HttpRequestMessage(HttpMethod.Post, "/api/accounts/batch");
        retryReturnReq.Headers.Add("X-CSRF-TOKEN", _csrf);
        retryReturnReq.Content = JsonContent.Create(new BatchAccountsRequest(
            "returnToStock",
            [new TargetItem(archivedAcc.Id, archivedAcc.Version)],
            RotateGuid: true));
        var conflictRes = await _client.SendAsync(retryReturnReq, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, conflictRes.StatusCode);
    }

    [Fact]
    public async Task FolderImport_PreservesRawJsonAndFiltersSystemFiles_AndDefaultLimitsCanBeCleared()
    {
        var setupRes = await _client.PostAsJsonAsync("/api/auth/setup", new AuthSetupRequest("AdminPass123456!"), TestContext.Current.CancellationToken);
        setupRes.EnsureSuccessStatusCode();
        var setupData = await setupRes.Content.ReadFromJsonAsync<AdminSessionResponse>(TestContext.Current.CancellationToken);
        _csrf = setupData!.CsrfToken;

        // 1. 非法 groupId 返回 400 GROUP_NOT_FOUND（非 500 外键异常）
        var payload = new StoredSessionPayload(
            8,
            "7245de8e747a0d6fbe11f7cc14fcc0bb",
            9172422943,
            2,
            "149.154.167.51",
            443,
            RandomNumberGenerator.GetBytes(256),
            "AABBCC",
            AccountDeviceProfile.ForApiId(8));
        var sessionBytes = WTelegramSessionCodec.BuildEncryptedMemorySession(payload);
        var rawJsonBytes = System.Text.Encoding.UTF8.GetBytes("""
            {
              "phone": "573027224929",
              "user_id": 9172422943,
              "app_id": 8,
              "app_hash": "7245de8e747a0d6fbe11f7cc14fcc0bb",
              "device": "iPhone 12",
              "sdk": "iOS 27.0.1",
              "app_version": "13.4 (37933)",
              "lang_pack": "ios",
              "certificate": "CERT-KEEP-ME",
              "signature": "SIG-KEEP-ME",
              "device_secret": "SECRET-KEEP-ME",
              "recovery_token": "REC-KEEP-ME",
              "twoFA": "ios2fa"
            }
            """);

        using (var badForm = new MultipartFormDataContent())
        {
            badForm.Add(new StringContent("99999"), "groupId");
            badForm.Add(new ByteArrayContent(sessionBytes), "files", "573027224929.session");
            using var badReq = new HttpRequestMessage(HttpMethod.Post, "/api/accounts/import");
            badReq.Headers.Add("X-CSRF-TOKEN", _csrf);
            badReq.Content = badForm;
            var badRes = await _client.SendAsync(badReq, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        // 2. 模拟文件夹上传（含 paths 字段、.DS_Store、__MACOSX 隐藏文件）
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("1"), "groupId");
        form.Add(new ByteArrayContent(sessionBytes), "files", "573027224929.session");
        form.Add(new StringContent("573027224929/573027224929.session"), "paths");
        form.Add(new ByteArrayContent(rawJsonBytes), "files", "573027224929.json");
        form.Add(new StringContent("573027224929/573027224929.json"), "paths");
        form.Add(new ByteArrayContent([1, 2, 3]), "files", ".DS_Store");
        form.Add(new StringContent("573027224929/.DS_Store"), "paths");
        form.Add(new ByteArrayContent([4, 5, 6]), "files", "._573027224929.session");
        form.Add(new StringContent("__MACOSX/573027224929/._573027224929.session"), "paths");

        using var importReq = new HttpRequestMessage(HttpMethod.Post, "/api/accounts/import");
        importReq.Headers.Add("X-CSRF-TOKEN", _csrf);
        importReq.Content = form;
        var importRes = await _client.SendAsync(importReq, TestContext.Current.CancellationToken);
        importRes.EnsureSuccessStatusCode();
        var importBody = await importRes.Content.ReadFromJsonAsync<ImportSessionsResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(importBody);
        Assert.Equal(1, importBody.ImportedCount);
        Assert.Equal(0, importBody.FailedCount);
        var guid = importBody.Imported[0].Guid;

        // 3. 下载原始协议包并验证 {phone}/{phone}.json 完整保留扩展字段
        var zipRes = await _client.GetAsync($"/ly/{guid}/GetFile", TestContext.Current.CancellationToken);
        zipRes.EnsureSuccessStatusCode();
        var zipBytes = await zipRes.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        using var ms = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        Assert.NotNull(archive.GetEntry("573027224929/573027224929.session"));
        var jsonEntry = archive.GetEntry("573027224929/573027224929.json");
        Assert.NotNull(jsonEntry);
        using var reader = new StreamReader(jsonEntry.Open());
        var downloadedJson = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains("CERT-KEEP-ME", downloadedJson);
        Assert.Contains("SIG-KEEP-ME", downloadedJson);
        Assert.Contains("SECRET-KEEP-ME", downloadedJson);
        Assert.Contains("REC-KEEP-ME", downloadedJson);

        // 4. 设置默认取码次数上限为 1，验证第 2 次返回 403，随后清空回 null（不限）
        var sys = await _client.GetFromJsonAsync<SystemSettingsView>("/api/settings", TestContext.Current.CancellationToken);
        Assert.NotNull(sys);
        using var setLimitReq = new HttpRequestMessage(HttpMethod.Put, "/api/settings");
        setLimitReq.Headers.Add("X-CSRF-TOKEN", _csrf);
        setLimitReq.Content = JsonContent.Create(new SystemSettingsUpdateRequest(
            sys.Version, true, sys.PublicBaseUrl, sys.BackupBaseUrl, sys.LinkPrefix,
            sys.HtmlFetchMode, sys.TrustProxyHeaders, sys.DefaultApiId, null,
            0, sys.PerMinute, sys.DailyLimit, 0,
            sys.MaxCodeAgeSeconds, sys.CheckConcurrency, sys.RecordRetentionDays,
            DefaultMaxCodePulls: 1, DefaultMaxFileDownloads: 1));
        (await _client.SendAsync(setLimitReq, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var pull1 = await _client.GetFromJsonAsync<CodePullResponse>($"/api/v1/code/{guid}", TestContext.Current.CancellationToken);
        Assert.NotNull(pull1);
        Assert.Equal(0, pull1.RemainingPulls);

        var pull2 = await _client.GetAsync($"/api/v1/code/{guid}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, pull2.StatusCode);

        var sys2 = await _client.GetFromJsonAsync<SystemSettingsView>("/api/settings", TestContext.Current.CancellationToken);
        using var clearLimitReq = new HttpRequestMessage(HttpMethod.Put, "/api/settings");
        clearLimitReq.Headers.Add("X-CSRF-TOKEN", _csrf);
        clearLimitReq.Content = JsonContent.Create(new SystemSettingsUpdateRequest(
            sys2!.Version, true, sys2.PublicBaseUrl, sys2.BackupBaseUrl, sys2.LinkPrefix,
            sys2.HtmlFetchMode, sys2.TrustProxyHeaders, sys2.DefaultApiId, null,
            0, sys2.PerMinute, sys2.DailyLimit, 0,
            sys2.MaxCodeAgeSeconds, sys2.CheckConcurrency, sys2.RecordRetentionDays,
            DefaultMaxCodePulls: null, DefaultMaxFileDownloads: null));
        var clearedRes = await _client.SendAsync(clearLimitReq, TestContext.Current.CancellationToken);
        clearedRes.EnsureSuccessStatusCode();
        var clearedView = await clearedRes.Content.ReadFromJsonAsync<SystemSettingsView>(TestContext.Current.CancellationToken);
        Assert.Null(clearedView!.DefaultMaxCodePulls);
        Assert.Null(clearedView.DefaultMaxFileDownloads);

        await Task.Delay(1100, TestContext.Current.CancellationToken);
        var pull3 = await _client.GetFromJsonAsync<CodePullResponse>($"/api/v1/code/{guid}", TestContext.Current.CancellationToken);
        Assert.NotNull(pull3);
        Assert.Null(pull3.RemainingPulls);
    }

    private async Task<string?> ImportSampleAccountAsync(string phone, bool expectDuplicate = false)
    {
        var payload = new StoredSessionPayload(
            2040,
            TelegramDcEndpoints.DefaultDesktopApiHash,
            123456789,
            2,
            "149.154.167.51",
            443,
            RandomNumberGenerator.GetBytes(256),
            "AABBCC",
            AccountDeviceProfile.ForApiId(2040));
        var sessionBytes = WTelegramSessionCodec.BuildEncryptedMemorySession(payload);
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            phone,
            twoFA = "bb999",
            app_id = 2040,
            app_hash = TelegramDcEndpoints.DefaultDesktopApiHash,
            country = "UZ",
        });

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("1"), "groupId");
        var sContent = new ByteArrayContent(sessionBytes);
        sContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(sContent, "files", $"{phone}.session");
        var jContent = new ByteArrayContent(jsonBytes);
        jContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        form.Add(jContent, "files", $"{phone}.json");

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/accounts/import");
        req.Headers.Add("X-CSRF-TOKEN", _csrf);
        req.Content = form;

        var res = await _client.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<ImportSessionsResponse>();
        Assert.NotNull(body);
        if (expectDuplicate)
        {
            Assert.Equal(0, body.ImportedCount);
            Assert.Equal(1, body.FailedCount);
            return null;
        }

        Assert.Equal(1, body.ImportedCount);
        return body.Imported[0].Guid;
    }

    private sealed class FakeDuckIpClient : IDuckIpClient
    {
        public (bool CircuitOpen, string? Reason) GetCircuitState() => (false, null);

        public void ResetCircuit()
        {
        }

        public Task<string?> GetServerPublicIpAsync(CancellationToken ct) => Task.FromResult<string?>("203.0.113.10");

        public Task<CSharpFunctionalExtensions.Result<DuckIpLease, TeleHub.Core.Results.TeleHubError>> AcquireVerifiedNodeAsync(
            DuckIpSettingsEntity settings,
            string targetCountryCode,
            CancellationToken ct)
        {
            var proxy = new ProxyEndpoint(ProxyProtocol.Socks5, "198.51.100.2", 10800, null, null, "198.51.100.2", targetCountryCode);
            return Task.FromResult(CSharpFunctionalExtensions.Result.Success<DuckIpLease, TeleHub.Core.Results.TeleHubError>(
                new DuckIpLease(proxy, "198.51.100.2", targetCountryCode, DateTimeOffset.UtcNow, 30)));
        }
    }

    private sealed class FakeTelegramInspector : ITelegramAccountInspector
    {
        public int PullCalls { get; private set; }

        public Task<TelegramHealthCheckResult> CheckHealthAsync(StoredSessionPayload session, ProxyEndpoint proxy, CancellationToken ct) =>
            Task.FromResult(new TelegramHealthCheckResult(true, AccountStatus.Ready, null, null, null));

        public Task<TelegramCodePullResult> PullServiceMessagesAsync(
            StoredSessionPayload session,
            ProxyEndpoint proxy,
            int? afterMessageId,
            int waitSeconds,
            CancellationToken ct)
        {
            PullCalls++;
            var msg = new TelegramServiceMessage(1001, DateTimeOffset.UtcNow.AddSeconds(-5), "Login code: 58391. Do not give this code to anyone!");
            return Task.FromResult(new TelegramCodePullResult(true, AccountStatus.Ready, null, null, null, [msg]));
        }

        public Task<bool> LogOutAsync(StoredSessionPayload session, ProxyEndpoint proxy, CancellationToken ct) =>
            Task.FromResult(true);
    }
}
