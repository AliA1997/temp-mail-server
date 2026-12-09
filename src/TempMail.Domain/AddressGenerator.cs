using System.Security.Cryptography;

namespace TempMail.Domain;

/// <summary>Domain service: produces readable random addresses and a deterministic pool of unique ones.</summary>
public static class AddressGenerator
{
    private static readonly string[] Adjectives =
    [
        "amber","brave","calm","dusty","eager","fancy","gentle","happy","icy","jolly",
        "keen","lucky","mellow","noble","odd","proud","quiet","rapid","sunny","tidy",
        "urban","vivid","witty","young","zesty"
    ];
    private static readonly string[] Nouns =
    [
        "otter","falcon","maple","comet","harbor","pixel","river","tiger","lantern","meadow",
        "rocket","cedar","ember","glacier","walrus","beacon","canyon","dahlia","quartz","willow"
    ];

    public static EmailAddress Random(string domain)
    {
        var a = Adjectives[RandomNumberGenerator.GetInt32(Adjectives.Length)];
        var n = Nouns[RandomNumberGenerator.GetInt32(Nouns.Length)];
        var num = RandomNumberGenerator.GetInt32(1000, 10000);
        return EmailAddress.Parse($"{a}.{n}.{num}@{domain}");
    }

    /// <summary>Exactly <paramref name="count"/> unique, stable addresses (user0001@domain ...).</summary>
    public static IReadOnlyList<EmailAddress> Pool(string domain, int count = 1000)
    {
        if (count is < 1 or > 100_000) throw new DomainException("Pool size must be 1..100000.");
        return Enumerable.Range(1, count).Select(i => EmailAddress.Parse($"user{i:D4}@{domain}")).ToList();
    }
}
