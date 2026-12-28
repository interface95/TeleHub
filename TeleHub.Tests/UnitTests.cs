using TeleHub.Core.Models;
using TeleHub.Core.Proxies;
using TeleHub.Core.Telegram;

namespace TeleHub.Tests;

public sealed class UnitTests
{
    [Theory]
    [InlineData("Login code: 58391. Do not give this code to anyone!", "58391", TelegramCodeType.AppLoginCode)]
    [InlineData("登录验证码：904173。切勿将此验证码透露给任何人。", "904173", TelegramCodeType.AppLoginCode)]
    [InlineData("Код для входа: 41209. Никому не сообщайте код.", "41209", TelegramCodeType.AppLoginCode)]
    [InlineData("Web login code: X9kP2mQ7. Do not share it.", "X9kP2mQ7", TelegramCodeType.WebLoginCode)]
    public void TelegramCodeParser_ExtractsOfficialCodes(string text, string expectedCode, TelegramCodeType expectedType)
    {
        var parsed = TelegramCodeParser.TryExtract(text);
        Assert.NotNull(parsed);
        Assert.Equal(expectedCode, parsed.Code);
        Assert.Equal(expectedType, parsed.CodeType);
    }

    [Fact]
    public void TelegramCodeParser_IgnoresNewLoginNotificationNumbers()
    {
        const string msg = "New login. Dear Lucas, we detected a login into your account on 28/12/2026 at 12:30:04 UTC from IP 181.53.142.88.";
        Assert.Null(TelegramCodeParser.TryExtract(msg));
    }

    [Fact]
    public void CountryDialCatalog_ValidatesUzbekistanAndAmbiguousPrefixes()
    {
        Assert.True(CountryDialCatalog.TryInferCountryFromPhone("998701188099", out var uz));
        Assert.Equal("UZ", uz);
        Assert.True(CountryDialCatalog.TryValidatePhoneMatchesCountry("998701188099", "UZ", out _));
        Assert.False(CountryDialCatalog.TryValidatePhoneMatchesCountry("998701188099", "US", out _));

        Assert.True(CountryDialCatalog.TryValidatePhoneMatchesCountry("14156209026", "US", out _));
        Assert.True(CountryDialCatalog.TryValidatePhoneMatchesCountry("14156209026", "CA", out _));
        Assert.True(CountryDialCatalog.TryValidatePhoneMatchesCountry("77011234567", "KZ", out _));
        Assert.True(CountryDialCatalog.TryValidatePhoneMatchesCountry("79161234567", "RU", out _));
    }

    [Fact]
    public async Task DuckIpClient_BlocksWhenAppKeyMissingAndNeverFallsBackDirect()
    {
        using var http = new HttpClient();
        var client = new DuckIpClient(http);
        var settings = new DuckIpSettingsEntity(
            "http://api.duckip.com/web_v1/ip/get-ip-v3",
            "",
            "AUTO",
            DuckIpRotationMode.PerAccount,
            30,
            9,
            DateTimeOffset.UtcNow);

        var ex = await Assert.ThrowsAsync<TeleHubException>(() =>
            client.AcquireVerifiedNodeAsync(settings, "UZ", CancellationToken.None));
        Assert.Equal(503, ex.StatusCode);
        Assert.Equal("PROXY_UNAVAILABLE", ex.Code);
    }

    [Fact]
    public async Task DuckIpClient_OpensCircuitAfterThreeDeterministicFailures()
    {
        using var http = new HttpClient(new StubMessageHandler("""{"code":401,"msg":"whitelist required"}"""));
        var client = new DuckIpClient(http);
        var settings = new DuckIpSettingsEntity(
            "http://api.duckip.com/web_v1/ip/get-ip-v3",
            "test-key-1234",
            "AUTO",
            DuckIpRotationMode.PerAccount,
            30,
            9,
            DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<TeleHubException>(() =>
            client.AcquireVerifiedNodeAsync(settings, "US", CancellationToken.None));

        var (open, _) = client.GetCircuitState();
        Assert.True(open);

        client.ResetCircuit();
        var (openAfterReset, _) = client.GetCircuitState();
        Assert.False(openAfterReset);
    }

    private sealed class StubMessageHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(body),
            });
        }
    }
}
