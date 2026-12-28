using System.Net.Sockets;
using System.Text;
using TeleHub.Core.Models;

namespace TeleHub.Core.Proxies;

public static class HttpConnectConnector
{
    public static async Task<TcpClient> ConnectAsync(
        ProxyEndpoint proxy,
        string targetHost,
        int targetPort,
        TimeSpan handshakeTimeout,
        CancellationToken ct)
    {
        var tcp = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(handshakeTimeout);
        var linked = timeout.Token;

        try
        {
            await tcp.ConnectAsync(proxy.Host.Trim(), proxy.Port, linked).ConfigureAwait(false);
            var stream = tcp.GetStream();

            var sb = new StringBuilder();
            sb.Append($"CONNECT {targetHost}:{targetPort} HTTP/1.1\r\n");
            sb.Append($"Host: {targetHost}:{targetPort}\r\n");
            if (!string.IsNullOrEmpty(proxy.Username))
            {
                var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{proxy.Username}:{proxy.Password ?? ""}"));
                sb.Append($"Proxy-Authorization: Basic {token}\r\n");
            }

            sb.Append("Proxy-Connection: Keep-Alive\r\n\r\n");
            var reqBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(reqBytes, linked).ConfigureAwait(false);

            var responseHead = await ReadUntilDoubleCrlfAsync(stream, linked).ConfigureAwait(false);
            if (!responseHead.StartsWith("HTTP/1.", StringComparison.OrdinalIgnoreCase)
                || !responseHead.Contains(" 200 ", StringComparison.Ordinal))
            {
                var firstLine = responseHead.Split("\r\n", 2)[0];
                throw new ProxyConnectException($"HTTP CONNECT 代理拒绝连接：{firstLine}");
            }

            return tcp;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new SocketException((int)SocketError.TimedOut);
        }
        catch (IOException ex) when (ex is not ProxyConnectException)
        {
            tcp.Dispose();
            throw new SocketException((int)SocketError.ConnectionReset);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    private static async Task<string> ReadUntilDoubleCrlfAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[4096];
        var total = 0;
        while (total < buf.Length)
        {
            var read = await stream.ReadAsync(buf.AsMemory(total, buf.Length - total), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            var text = Encoding.ASCII.GetString(buf, 0, total);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                return text;
            }
        }

        throw new ProxyConnectException("HTTP CONNECT 代理响应头不完整");
    }
}
