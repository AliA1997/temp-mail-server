using System.Security.Cryptography;
using System.Text;

namespace TempMail.Infrastructure;

/// <summary>
/// Access rule: the UI and local APIs are reachable only via localhost. A request that arrives with
/// any other Host (i.e. through a cloudflared/ngrok tunnel) may only hit /api/inbound/* with the token.
/// </summary>
public static class InboundAccessPolicy
{
    private static readonly string[] ForwardingHeaders =
        ["X-Forwarded-For", "X-Forwarded-Host", "Forwarded", "Cf-Connecting-Ip", "X-Real-Ip", "Ngrok-Trace-Id"];

    /// <summary>
    /// Local = loopback Host header AND no proxy/tunnel forwarding headers (cloudflared and ngrok
    /// add them even when told to rewrite Host to 127.0.0.1).
    /// </summary>
    public static bool IsLocalRequest(System.Net.IPAddress? remoteIp, string host, Func<string, bool> hasHeader) =>
        remoteIp is not null && System.Net.IPAddress.IsLoopback(remoteIp)   // Host is caller-controlled; the socket isn't
        && host is "localhost" or "127.0.0.1" or "[::1]"
        && !ForwardingHeaders.Any(hasHeader);

    /// <summary>
    /// CSRF guard for state-changing requests: a browser page on another site can't drive the local API.
    /// Non-browser clients (curl, SDKs, tests) send neither header and are allowed.
    /// </summary>
    public static bool IsCrossSite(string? secFetchSite, string? origin)
    {
        if (!string.IsNullOrEmpty(secFetchSite)) return secFetchSite is not ("same-origin" or "none");
        if (string.IsNullOrEmpty(origin)) return false;
        return !Uri.TryCreate(origin, UriKind.Absolute, out var o) || o.Host is not ("localhost" or "127.0.0.1" or "[::1]");
    }

    public static bool IsInboundPath(string path) =>
        path.StartsWith("/api/inbound/", StringComparison.OrdinalIgnoreCase);

    public static bool TokenMatches(string configured, string? presented) =>
        configured.Length > 0 && presented is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(configured), Encoding.UTF8.GetBytes(presented));
}
