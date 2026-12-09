using TempMail.Domain;

namespace TempMail.Tests;

public class DomainTests
{
    [Theory]
    [InlineData(" Foo@Example.COM ", "foo@example.com")]
    [InlineData("<a.b+tag@x.local>", "a.b+tag@x.local")]
    public void EmailAddress_normalizes(string raw, string expected) => Assert.Equal(expected, EmailAddress.Parse(raw).Value);

    [Theory]
    [InlineData("")] [InlineData("nope")] [InlineData("a@")] [InlineData("a b@c.d")]
    public void EmailAddress_rejects_invalid(string raw) => Assert.Throws<DomainException>(() => EmailAddress.Parse(raw));

    [Fact]
    public void Pool_has_1000_unique_addresses()
    {
        var pool = AddressGenerator.Pool("tempmail.local");
        Assert.Equal(1000, pool.Count);
        Assert.Equal(1000, pool.Distinct().Count());
        Assert.Equal("user0001@tempmail.local", pool[0].Value);
    }

    [Fact]
    public void Random_address_uses_domain() => Assert.EndsWith("@dev.test", AddressGenerator.Random("dev.test").Value);

    [Fact]
    public void Reply_joins_parent_thread()
    {
        var known = new Dictionary<string, string> { ["root@x"] = "root@x" };
        var t = ThreadingPolicy.ResolveThreadId("<child@x>", "root@x", ["root@x"], id => known.GetValueOrDefault(id));
        Assert.Equal("root@x", t);
    }

    [Fact]
    public void New_message_starts_own_thread() =>
        Assert.Equal("new@x", ThreadingPolicy.ResolveThreadId("<New@X>", null, [], _ => null));
}

public class InboundAccessPolicyTests
{
    [Theory]
    [InlineData("127.0.0.1", null, true)]
    [InlineData("localhost", null, true)]
    [InlineData("abc.trycloudflare.com", null, false)]
    [InlineData("127.0.0.1", "X-Forwarded-For", false)]
    [InlineData("127.0.0.1", "Cf-Connecting-Ip", false)]
    public void Local_only_when_loopback_and_not_forwarded(string host, string? header, bool expected) =>
        Assert.Equal(expected, TempMail.Infrastructure.InboundAccessPolicy.IsLocalRequest(
            System.Net.IPAddress.Loopback, host, h => string.Equals(h, header, StringComparison.OrdinalIgnoreCase)));

    [Fact]
    public void Lan_client_spoofing_localhost_host_is_not_local() =>
        Assert.False(TempMail.Infrastructure.InboundAccessPolicy.IsLocalRequest(
            System.Net.IPAddress.Parse("192.168.1.50"), "localhost", _ => false));

    [Theory]
    [InlineData(null, null, false)]                       // curl / SDK
    [InlineData("same-origin", null, false)]
    [InlineData("cross-site", null, true)]
    [InlineData(null, "https://evil.example", true)]
    [InlineData(null, "http://127.0.0.1:9000", false)]
    public void Cross_site_detection(string? fetchSite, string? origin, bool expected) =>
        Assert.Equal(expected, TempMail.Infrastructure.InboundAccessPolicy.IsCrossSite(fetchSite, origin));

    [Fact]
    public void Empty_token_disables_webhooks() =>
        Assert.False(TempMail.Infrastructure.InboundAccessPolicy.TokenMatches("", ""));
}
