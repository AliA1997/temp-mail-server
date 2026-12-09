using System.Security.Cryptography;
using System.Text;

namespace TempMail.Infrastructure;

public sealed class InboundOptions
{
    /// <summary>Shared secret for internet-facing webhooks. Empty = webhooks disabled.</summary>
    public string Token { get; set; } = "";
}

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
    public static bool IsLocalRequest(string host, Func<string, bool> hasHeader) =>
        host is "localhost" or "127.0.0.1" or "[::1]" && !ForwardingHeaders.Any(hasHeader);

    public static bool IsInboundPath(string path) =>
        path.StartsWith("/api/inbound/", StringComparison.OrdinalIgnoreCase);

    public static bool TokenMatches(string configured, string? presented) =>
        configured.Length > 0 && presented is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(configured), Encoding.UTF8.GetBytes(presented));
}
