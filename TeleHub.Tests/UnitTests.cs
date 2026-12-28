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
        var parsed = TelegramCodeParser.Extract(text);
        Assert.True(parsed.HasValue);
        Assert.Equal(expectedCode, parsed.Value.Code);
        Assert.Equal(expectedType, parsed.Value.CodeType);
    }

    [Fact]
    public void TelegramCodeParser_IgnoresNewLoginNotificationNumbers()
    {
        const string msg = "New login. Dear Lucas, we detected a login into your account on 28/12/2026 at 12:30:04 UTC from IP 181.53.142.88.";
        Assert.True(TelegramCodeParser.Extract(msg).HasNoValue);
    }

    [Fact]
    public void CountryDialCatalog_ValidatesUzbekistanAndAmbiguousPrefixes()
    {
        var uz = CountryDialCatalog.InferCountryFromPhone("998701188099");
        Assert.True(uz.HasValue);
        Assert.Equal("UZ", uz.Value);
        Assert.True(CountryDialCatalog.ValidatePhoneMatchesCountry("998701188099", "UZ").IsSuccess);
        Assert.True(CountryDialCatalog.ValidatePhoneMatchesCountry("998701188099", "US").IsFailure);

        Assert.True(CountryDialCatalog.ValidatePhoneMatchesCountry("14156209026", "US").IsSuccess);
        Assert.True(CountryDialCatalog.ValidatePhoneMatchesCountry("14156209026", "CA").IsSuccess);
        Assert.True(CountryDialCatalog.ValidatePhoneMatchesCountry("77011234567", "KZ").IsSuccess);
        Assert.True(CountryDialCatalog.ValidatePhoneMatchesCountry("79161234567", "RU").IsSuccess);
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

        var result = await client.AcquireVerifiedNodeAsync(settings, "UZ", CancellationToken.None);
        Assert.True(result.IsFailure);
        Assert.Equal(503, result.Error.StatusCode);
        Assert.Equal("PROXY_UNAVAILABLE", result.Error.Code);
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

        var result = await client.AcquireVerifiedNodeAsync(settings, "US", CancellationToken.None);
        Assert.True(result.IsFailure);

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
