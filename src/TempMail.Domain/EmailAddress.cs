using System.Text.RegularExpressions;

namespace TempMail.Domain;

/// <summary>Value object: a normalized (lower-case, trimmed) email address.</summary>
public sealed partial record EmailAddress
{
    public string Value { get; }
    public string LocalPart => Value[..Value.IndexOf('@')];
    public string Domain => Value[(Value.IndexOf('@') + 1)..];

    private EmailAddress(string value) => Value = value;

    public static EmailAddress Parse(string raw)
    {
        if (!TryParse(raw, out var address))
            throw new DomainException($"'{raw}' is not a valid email address.");
        return address!;
    }

    public static bool TryParse(string? raw, out EmailAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var v = raw.Trim().Trim('<', '>').ToLowerInvariant();
        if (v.Length > 254 || !Pattern().IsMatch(v)) return false;
        address = new EmailAddress(v);
        return true;
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^[a-z0-9!#$%&'*+/=?^_`{|}~.-]+@[a-z0-9.-]+$")]
    private static partial Regex Pattern();
}
