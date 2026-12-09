namespace TempMail.Domain;

public interface IMessageRepository
{
    Task SaveAsync(Message message, CancellationToken ct = default);
    string? FindThreadIdByMessageId(string normalizedMessageId);
    Task<IReadOnlyList<MailboxSummary>> ListMailboxesAsync(CancellationToken ct = default);
    /// <summary>Messages in a mailbox, newest received first.</summary>
    Task<IReadOnlyList<MessageSummary>> ListMessagesAsync(EmailAddress mailbox, CancellationToken ct = default);
    Task<Message?> GetAsync(Guid id, CancellationToken ct = default);
    /// <summary>All messages in a thread, oldest first (conversation order).</summary>
    Task<IReadOnlyList<Message>> GetThreadAsync(string threadId, CancellationToken ct = default);
    Task MarkSeenAsync(EmailAddress mailbox, Guid id, CancellationToken ct = default);
    Task DeleteFromMailboxAsync(EmailAddress mailbox, Guid id, CancellationToken ct = default);
    Task PurgeMailboxAsync(EmailAddress mailbox, CancellationToken ct = default);
    Task PurgeAllAsync(CancellationToken ct = default);
}
