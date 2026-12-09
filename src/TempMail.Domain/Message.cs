namespace TempMail.Domain;

/// <summary>
/// Aggregate root: one received email. Stored once, delivered to one or more mailboxes
/// (To, Cc, Bcc / envelope recipients), so every participant shares the same message and thread.
/// </summary>
public sealed class Message
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string MessageId { get; init; }
    public string? InReplyTo { get; init; }
    public IReadOnlyList<string> References { get; init; } = [];
    public required string ThreadId { get; init; }
    public required string From { get; init; }
    public IReadOnlyList<string> To { get; init; } = [];
    public IReadOnlyList<string> Cc { get; init; } = [];
    public required string Subject { get; init; }
    public string? TextBody { get; init; }
    public string? HtmlBody { get; init; }
    public required byte[] Raw { get; init; }
    public DateTimeOffset ReceivedAt { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>Mailboxes that receive this message (envelope recipients).</summary>
    public required IReadOnlyList<EmailAddress> Recipients { get; init; }
    public long Size => Raw.LongLength;
}

/// <summary>Read model of a message as seen from one mailbox.</summary>
public sealed record MessageSummary(
    Guid Id, string ThreadId, string From, IReadOnlyList<string> To, IReadOnlyList<string> Cc,
    string Subject, DateTimeOffset ReceivedAt, long Size, bool Seen);

public sealed record MailboxSummary(string Address, int MessageCount, int UnreadCount, DateTimeOffset? LastReceivedAt);
