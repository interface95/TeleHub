using System.Net;
using System.Net.Sockets;
using System.Text;
using TeleHub.Core.Models;

namespace TeleHub.Core.Proxies;

public sealed class ProxyConnectException(string message) : IOException(message);

public static class Socks5Connector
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
            var useAuth = !string.IsNullOrEmpty(proxy.Username);

            await stream.WriteAsync(useAuth ? new byte[] { 5, 2, 0, 2 } : new byte[] { 5, 1, 0 }, linked).ConfigureAwait(false);
            var greeting = new byte[2];
            await stream.ReadExactlyAsync(greeting, linked).ConfigureAwait(false);
            if (greeting[0] != 5)
            {
                throw new ProxyConnectException("代理服务器返回的不是 SOCKS5 协议");
            }

            switch (greeting[1])
            {
                case 0:
                    break;
                case 2 when useAuth:
                    await AuthenticateAsync(stream, proxy.Username!, proxy.Password ?? "", linked).ConfigureAwait(false);
                    break;
                default:
                    throw new ProxyConnectException($"SOCKS5 代理不接受当前认证方式 (0x{greeting[1]:X2})");
            }

            await stream.WriteAsync(BuildConnectRequest(targetHost, targetPort), linked).ConfigureAwait(false);
            var head = new byte[4];
            await stream.ReadExactlyAsync(head, linked).ConfigureAwait(false);
            if (head[0] != 5 || head[2] != 0)
            {
                throw new ProxyConnectException("SOCKS5 CONNECT 响应格式无效");
            }

            if (head[1] != 0)
            {
                throw new SocketException((int)ToSocketError(head[1]));
            }

            var addressLength = head[3] switch
            {
                1 => 4,
                4 => 16,
                3 => await ReadByteAsync(stream, linked).ConfigureAwait(false),
                _ => throw new ProxyConnectException($"SOCKS5 返回未知地址类型 0x{head[3]:X2}"),
            };
            await stream.ReadExactlyAsync(new byte[addressLength + 2], linked).ConfigureAwait(false);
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
            var socketError = (ex.InnerException as SocketException)?.SocketErrorCode ?? SocketError.ConnectionReset;
            throw new SocketException((int)socketError);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    private static async Task AuthenticateAsync(NetworkStream stream, string username, string password, CancellationToken ct)
    {
        var user = Encoding.UTF8.GetBytes(username);
        var pass = Encoding.UTF8.GetBytes(password);
        if (user.Length > 255 || pass.Length > 255)
        {
            throw new ProxyConnectException("SOCKS5 用户名或密码过长");
        }

        await stream.WriteAsync((byte[])[1, (byte)user.Length, .. user, (byte)pass.Length, .. pass], ct).ConfigureAwait(false);
        var reply = new byte[2];
        await stream.ReadExactlyAsync(reply, ct).ConfigureAwait(false);
        if (reply[0] != 1)
        {
            throw new ProxyConnectException("SOCKS5 认证响应格式无效");
        }

        if (reply[1] != 0)
        {
            throw new ProxyConnectException("SOCKS5 用户名或密码错误");
        }
    }

    private static byte[] BuildConnectRequest(string host, int port)
    {
        byte[] address;
        byte addressType;
        if (IPAddress.TryParse(host, out var ip))
        {
            address = ip.GetAddressBytes();
            addressType = ip.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)4 : (byte)1;
            return [5, 1, 0, addressType, .. address, (byte)(port >> 8), (byte)port];
        }

        var name = Encoding.ASCII.GetBytes(host);
        address = [(byte)name.Length, .. name];
        addressType = 3;
        return [5, 1, 0, addressType, .. address, (byte)(port >> 8), (byte)port];
    }

    private static async Task<int> ReadByteAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[1];
        await stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
        return buffer[0];
    }

    private static SocketError ToSocketError(byte code) => code switch
    {
        2 => SocketError.AccessDenied,
        3 => SocketError.NetworkUnreachable,
        4 => SocketError.HostUnreachable,
        5 => SocketError.ConnectionRefused,
        6 => SocketError.TimedOut,
        7 => SocketError.OperationNotSupported,
        8 => SocketError.AddressFamilyNotSupported,
        _ => SocketError.SocketError,
    };
}
