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
