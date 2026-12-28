using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using TeleHub.Core.Models;
using TeleHub.Core.Results;

namespace TeleHub.Core.Proxies;

public sealed record DuckIpExitInfo(string Ip, string CountryCode);

public sealed record DuckIpLease(
    ProxyEndpoint Proxy,
    string ExitIp,
    string CountryCode,
    DateTimeOffset AcquiredAt,
    int LifeMinutes);

public interface IDuckIpClient
{
    (bool CircuitOpen, string? Reason) GetCircuitState();

    void ResetCircuit();

    Task<string?> GetServerPublicIpAsync(CancellationToken ct);

    Task<Result<DuckIpLease, TeleHubError>> AcquireVerifiedNodeAsync(
        DuckIpSettingsEntity settings,
        string targetCountryCode,
        CancellationToken ct);
}

public sealed class DuckIpClient(
    HttpClient apiHttpClient,
    TimeProvider? timeProvider = null,
    Func<ProxyEndpoint, CancellationToken, Task<DuckIpExitInfo>>? exitVerifier = null) : IDuckIpClient
{
    public const int MaxAcquireAttempts = 3;
    public const string PrimaryGeoEndpoint = "https://api.country.is/";
    public const string FallbackGeoEndpoint = "https://ipinfo.io/json";
    private const int MaxResponseBytes = 64 * 1024;

    public static readonly TimeSpan GlobalFetchInterval = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan GeoVerifyTimeout = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan TotalAcquireBudget = TimeSpan.FromSeconds(18);
    public static readonly TimeSpan CircuitBreakDuration = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _globalFetchGate = new(1, 1);
    private readonly Lock _circuitSync = new();
    private DateTimeOffset _nextAllowedFetchAt = DateTimeOffset.MinValue;
    private int _consecutiveDeterministicFailures;
    private DateTimeOffset _circuitOpenUntil = DateTimeOffset.MinValue;
    private string? _circuitReason;
    private string? _cachedPublicIp;
    private DateTimeOffset _publicIpCachedAt = DateTimeOffset.MinValue;

    public (bool CircuitOpen, string? Reason) GetCircuitState()
    {
        var clock = timeProvider ?? TimeProvider.System;
        lock (_circuitSync)
        {
            if (_circuitOpenUntil > clock.GetUtcNow())
            {
                return (true, _circuitReason);
            }

            return (false, null);
        }
    }

    public void ResetCircuit()
    {
        lock (_circuitSync)
        {
            _consecutiveDeterministicFailures = 0;
            _circuitOpenUntil = DateTimeOffset.MinValue;
            _circuitReason = null;
        }
    }

    public async Task<string?> GetServerPublicIpAsync(CancellationToken ct)
    {
        var clock = timeProvider ?? TimeProvider.System;
        if (_cachedPublicIp is not null && clock.GetUtcNow() - _publicIpCachedAt < TimeSpan.FromMinutes(10))
        {
            return _cachedPublicIp;
        }

        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(4), clock);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            using var resp = await apiHttpClient.GetAsync("https://api.ipify.org?format=json", linkedCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return _cachedPublicIp;
            }

            var body = await ReadBoundedStringAsync(resp.Content, linkedCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("ip", out var ipEl) && ipEl.ValueKind == JsonValueKind.String)
            {
                var ip = ipEl.GetString()?.Trim();
                if (!string.IsNullOrEmpty(ip))
                {
                    _cachedPublicIp = ip;
                    _publicIpCachedAt = clock.GetUtcNow();
                }
            }
        }
        catch
        {
            // 公网 IP 探测失败不影响主流程
        }

        return _cachedPublicIp;
    }

    public async Task<Result<DuckIpLease, TeleHubError>> AcquireVerifiedNodeAsync(
        DuckIpSettingsEntity settings,
        string targetCountryCode,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.AppKey))
        {
            return Result.Failure<DuckIpLease, TeleHubError>(TeleHubError.ServiceUnavailable(
                "PROXY_UNAVAILABLE",
                "达可云 AppKey 未配置",
                "达可云授权密钥（AppKey）为空，已阻断当前任务，严禁回退本机直连。"));
        }

        if (!CountryDialCatalog.IsTwoLetterAsciiUpper(targetCountryCode))
        {
            return Result.Failure<DuckIpLease, TeleHubError>(TeleHubError.BadRequest(
                "INVALID_COUNTRY",
                "目标国家代码无效",
                $"目标国家代码须为两位大写 ASCII 字母：{targetCountryCode}"));
        }

        var clock = timeProvider ?? TimeProvider.System;
        var (isOpen, reason) = GetCircuitState();
        if (isOpen)
        {
            return Result.Failure<DuckIpLease, TeleHubError>(TeleHubError.ServiceUnavailable(
                "PROXY_CIRCUIT_OPEN",
                "达可云通道全局熔断中",
                $"达可云代理处于熔断保护中：{reason ?? "连续命中确定性故障"}（严禁回退直连）。"));
        }

        using var budgetCts = new CancellationTokenSource(TotalAcquireBudget, clock);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, budgetCts.Token);
        var token = linkedCts.Token;
        var lastReason = "未收到有效响应";

        for (var attempt = 1; attempt <= MaxAcquireAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var proxy = await FetchSingleNodeThrottledAsync(settings, targetCountryCode, clock, token).ConfigureAwait(false);
                var verifier = exitVerifier ?? ((candidate, t) => VerifyExitThroughSocks5Async(candidate, clock, t));
                var exitInfo = await verifier(proxy, token).ConfigureAwait(false);
                var actualCountry = exitInfo.CountryCode?.Trim().ToUpperInvariant() ?? "";

                if (CountryDialCatalog.IsTwoLetterAsciiUpper(actualCountry)
                    && string.Equals(actualCountry, targetCountryCode, StringComparison.Ordinal))
                {
                    ResetCircuit();
                    var exitIp = string.IsNullOrWhiteSpace(exitInfo.Ip) ? proxy.Host : exitInfo.Ip.Trim();
                    return Result.Success<DuckIpLease, TeleHubError>(new DuckIpLease(
                        proxy with { ExitIp = exitIp, CountryCode = actualCountry },
                        exitIp,
                        actualCountry,
                        clock.GetUtcNow(),
                        settings.LifeMinutes));
                }

                lastReason = !CountryDialCatalog.IsTwoLetterAsciiUpper(actualCountry)
                    ? $"出口归属地接口未返回合法两位国家代码（返回：{actualCountry}）"
                    : $"出口国家不匹配（期望 {targetCountryCode}，实测 {actualCountry}）";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastReason = DescribeSafeFailure(ex, settings.AppKey);
                if (IsDeterministicAccountFailure(lastReason))
                {
                    RecordDeterministicFailure(lastReason, clock);
                }
            }

            if (attempt < MaxAcquireAttempts)
            {
                await Task.Delay(RetryInterval, clock, token).ConfigureAwait(false);
            }
        }

        return Result.Failure<DuckIpLease, TeleHubError>(TeleHubError.ServiceUnavailable(
            "PROXY_UNAVAILABLE",
            "达可云代理不可用",
            $"达可云代理连续 {MaxAcquireAttempts} 次提取或出口核验失败（目标国家 {targetCountryCode}）：{lastReason}。已阻断当前任务，未回退本机直连。"));
    }

    private void RecordDeterministicFailure(string reason, TimeProvider clock)
    {
        lock (_circuitSync)
        {
            _consecutiveDeterministicFailures++;
            if (_consecutiveDeterministicFailures >= 3)
            {
                _circuitOpenUntil = clock.GetUtcNow() + CircuitBreakDuration;
                _circuitReason = reason;
            }
        }
    }

    private static bool IsDeterministicAccountFailure(string message)
    {
        return message.Contains("白名单", StringComparison.OrdinalIgnoreCase)
            || message.Contains("whitelist", StringComparison.OrdinalIgnoreCase)
            || message.Contains("余额", StringComparison.OrdinalIgnoreCase)
            || message.Contains("balance", StringComparison.OrdinalIgnoreCase)
            || message.Contains("app_key", StringComparison.OrdinalIgnoreCase)
            || message.Contains("appkey", StringComparison.OrdinalIgnoreCase)
            || message.Contains("无效", StringComparison.OrdinalIgnoreCase)
            || message.Contains("invalid key", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<ProxyEndpoint> FetchSingleNodeThrottledAsync(
        DuckIpSettingsEntity settings,
        string targetCountryCode,
        TimeProvider clock,
        CancellationToken ct)
    {
        await _globalFetchGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = clock.GetUtcNow();
            var remaining = _nextAllowedFetchAt - now;
            if (remaining > TimeSpan.Zero && remaining <= GlobalFetchInterval)
            {
                await Task.Delay(remaining, clock, ct).ConfigureAwait(false);
            }

            try
            {
                return await FetchSingleNodeCoreAsync(settings, targetCountryCode, clock, ct).ConfigureAwait(false);
            }
            finally
            {
                _nextAllowedFetchAt = clock.GetUtcNow() + GlobalFetchInterval;
            }
        }
        finally
        {
            _globalFetchGate.Release();
        }
    }

    private async Task<ProxyEndpoint> FetchSingleNodeCoreAsync(
        DuckIpSettingsEntity settings,
        string targetCountryCode,
        TimeProvider clock,
        CancellationToken ct)
    {
        var requestUri = BuildExtractUri(settings, targetCountryCode);
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(6), clock);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

        using var response = await apiHttpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            linkedCts.Token).ConfigureAwait(false);

        var body = await ReadBoundedStringAsync(response.Content, linkedCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new IOException($"达可云提取接口返回 HTTP {(int)response.StatusCode}");
        }

        return ParseExtractedProxy(body, settings.AppKey);
    }

    internal static Uri BuildExtractUri(DuckIpSettingsEntity settings, string targetCountryCode)
    {
        var baseUri = new Uri(settings.ApiBase.Trim(), UriKind.Absolute);
        KeyValuePair<string, string>[] parameters =
        [
            new("protocol", "2"),
            new("num", "1"),
            new("format", "txt"),
            new("lb", "\\n"),
            new("cc", targetCountryCode),
            new("life", settings.LifeMinutes.ToString(CultureInfo.InvariantCulture)),
            new("pt", settings.ProductType.ToString(CultureInfo.InvariantCulture)),
            new("app_key", settings.AppKey),
            new("ep", ""),
            new("state", ""),
            new("city", ""),
        ];

        var encodedQuery = string.Join(
            "&",
            parameters.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));

        var existingQuery = baseUri.Query.TrimStart('?');
        var combinedQuery = string.IsNullOrEmpty(existingQuery)
            ? encodedQuery
            : $"{existingQuery}&{encodedQuery}";

        return new UriBuilder(baseUri)
        {
            Query = combinedQuery,
        }.Uri;
    }

    internal static ProxyEndpoint ParseExtractedProxy(string rawBody, string appKeyToRedact)
    {
        var trimmed = (rawBody ?? "").Trim().TrimStart('\uFEFF');
        if (trimmed.Length == 0)
        {
            throw new IOException("达可云提取接口返回空内容");
        }

        if (trimmed.StartsWith('{'))
        {
            throw new IOException(ExtractJsonErrorMessage(trimmed, appKeyToRedact));
        }

        var normalized = trimmed
            .Replace("\\r\\n", "\n", StringComparison.Ordinal)
            .Replace("\\n", "\n", StringComparison.Ordinal)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        foreach (var rawLine in normalized.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var colonIdx = line.LastIndexOf(':');
            if (colonIdx > 0 && int.TryParse(line[(colonIdx + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
            {
                var host = line[..colonIdx].Trim();
                if (!string.IsNullOrWhiteSpace(host) && port is >= 1 and <= 65535)
                {
                    return new ProxyEndpoint(ProxyProtocol.Socks5, host, port, null, null);
                }
            }

            throw new IOException($"达可云返回了非预期的响应内容：{RedactSecret(line, appKeyToRedact)}");
        }

        throw new IOException("达可云提取接口未返回有效节点");
    }

    private static string ExtractJsonErrorMessage(string json, string appKeyToRedact)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return "达可云接口返回了非预期的 JSON 响应";
            }

            var codeText = "";
            if (root.TryGetProperty("code", out var codeProp))
            {
                codeText = codeProp.ValueKind switch
                {
                    JsonValueKind.Number when codeProp.TryGetInt64(out var codeNum) => codeNum.ToString(CultureInfo.InvariantCulture),
                    JsonValueKind.String => codeProp.GetString() ?? "",
                    _ => "",
                };
            }

            var msg = "";
            foreach (var field in new[] { "msg", "message", "error" })
            {
                if (root.TryGetProperty(field, out var prop) && prop.ValueKind == JsonValueKind.String)
                {
                    msg = prop.GetString() ?? "";
                    if (msg.Length > 0)
                    {
                        break;
                    }
                }
            }

            var redactedMsg = RedactSecret(msg, appKeyToRedact);
            if (codeText.Length > 0 && redactedMsg.Length > 0)
            {
                return $"达可云接口错误 (code={codeText}): {redactedMsg}";
            }

            if (redactedMsg.Length > 0)
            {
                return $"达可云接口错误: {redactedMsg}";
            }

            if (codeText.Length > 0)
            {
                return $"达可云接口返回错误码 code={codeText}";
            }
        }
        catch (JsonException)
        {
            return "达可云接口返回了无法解析的响应";
        }

        return "达可云接口拒绝了提取请求";
    }

    private static async Task<DuckIpExitInfo> VerifyExitThroughSocks5Async(
        ProxyEndpoint proxy,
        TimeProvider clock,
        CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = GeoVerifyTimeout,
            ConnectCallback = async (context, token) =>
            {
                var tcp = await Socks5Connector.ConnectAsync(
                    proxy,
                    context.DnsEndPoint.Host,
                    context.DnsEndPoint.Port,
                    GeoVerifyTimeout,
                    token).ConfigureAwait(false);
                return new NetworkStream(tcp.Client, ownsSocket: true);
            },
        };

        using var httpClient = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        Exception? primaryError = null;
        try
        {
            var primary = await QueryGeoEndpointAsync(httpClient, PrimaryGeoEndpoint, clock, ct).ConfigureAwait(false);
            if (primary is not null)
            {
                return primary;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            primaryError = ex;
        }

        try
        {
            var fallback = await QueryGeoEndpointAsync(httpClient, FallbackGeoEndpoint, clock, ct).ConfigureAwait(false);
            if (fallback is not null)
            {
                return fallback;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception fallbackError)
        {
            var detail = primaryError is not null
                ? $"主备出口核验均失败（主：{primaryError.GetType().Name}，备：{fallbackError.GetType().Name}）"
                : $"出口核验失败（{fallbackError.GetType().Name}）";
            throw new IOException(detail);
        }

        throw new IOException("主备出口归属地接口均未返回合法的两位国家代码");
    }

    private static async Task<DuckIpExitInfo?> QueryGeoEndpointAsync(
        HttpClient socksHttpClient,
        string url,
        TimeProvider clock,
        CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSource(GeoVerifyTimeout, clock);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("TeleHub/1.0");

        using var response = await socksHttpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            linkedCts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await ReadBoundedStringAsync(response.Content, linkedCts.Token).ConfigureAwait(false);
        return TryParseGeoJson(json);
    }

    internal static DuckIpExitInfo? TryParseGeoJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("country", out var countryProp) || countryProp.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var country = (countryProp.GetString() ?? "").Trim().ToUpperInvariant();
            if (!CountryDialCatalog.IsTwoLetterAsciiUpper(country))
            {
                return null;
            }

            var ip = "";
            if (root.TryGetProperty("ip", out var ipProp) && ipProp.ValueKind == JsonValueKind.String)
            {
                ip = (ipProp.GetString() ?? "").Trim();
            }

            return new DuckIpExitInfo(ip, country);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<string> ReadBoundedStringAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaxResponseBytes)
        {
            throw new IOException("响应体超过大小限制");
        }

        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];

        while (true)
        {
            var maxToRead = Math.Min(chunk.Length, MaxResponseBytes + 1 - (int)buffer.Length);
            var read = await stream.ReadAsync(chunk.AsMemory(0, maxToRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxResponseBytes)
            {
                throw new IOException("响应体超过大小限制");
            }
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string DescribeSafeFailure(Exception ex, string appKeyToRedact)
    {
        if (ex is OperationCanceledException)
        {
            return "请求或出口核验超时";
        }

        if (ex is SocketException socketEx)
        {
            return $"代理连接失败 ({socketEx.SocketErrorCode})";
        }

        var message = RedactSecret(ex.Message, appKeyToRedact);
        return string.IsNullOrWhiteSpace(message) ? ex.GetType().Name : message;
    }

    private static string RedactSecret(string? text, string secret)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        if (string.IsNullOrEmpty(secret))
        {
            return text;
        }

        return text.Replace(secret, "***", StringComparison.Ordinal);
    }
}
