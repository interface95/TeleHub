using TeleHub.Core.Models;

namespace TeleHub.Core.Services;

public static class ClientIpResolver
{
    public static string Resolve(
        string? remoteIp,
        string? cfConnectingIp,
        string? xRealIp,
        string? xForwardedFor,
        TrustProxyMode mode)
    {
        if (mode == TrustProxyMode.Cloudflare && !string.IsNullOrWhiteSpace(cfConnectingIp))
        {
            return cfConnectingIp.Trim();
        }

        if (mode is not (TrustProxyMode.Nginx or TrustProxyMode.Cloudflare))
        {
            return string.IsNullOrWhiteSpace(remoteIp) ? "127.0.0.1" : remoteIp.Trim();
        }

        if (!string.IsNullOrWhiteSpace(xRealIp))
        {
            return xRealIp.Trim();
        }

        if (!string.IsNullOrWhiteSpace(xForwardedFor))
        {
            var first = xForwardedFor.Split(',', 2, StringSplitOptions.TrimEntries)[0];
            if (!string.IsNullOrWhiteSpace(first))
            {
                return first;
            }
        }

        return string.IsNullOrWhiteSpace(remoteIp) ? "127.0.0.1" : remoteIp.Trim();
    }
}
