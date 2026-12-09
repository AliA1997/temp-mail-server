using MimeKit;
using TempMail.Domain;

namespace TempMail.Infrastructure;

/// <summary>Application service: turns raw RFC 5322 bytes into a stored, threaded Message.</summary>
public sealed class MessageIngestor(IMessageRepository repository, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1); // serialize threading lookups + insert

    /// <param name="envelopeRecipients">SMTP RCPT TO addresses. If empty, To + Cc headers are used.</param>
    public async Task<Message> IngestAsync(byte[] raw, IEnumerable<EmailAddress> envelopeRecipients, CancellationToken ct = default)
    {
        MimeMessage mime;
        using (var ms = new MemoryStream(raw)) mime = await MimeMessage.LoadAsync(ms, ct);

        var messageId = string.IsNullOrWhiteSpace(mime.MessageId) ? MimeKit.Utils.MimeUtils.GenerateMessageId() : mime.MessageId;
        var refs = mime.References.Select(ThreadingPolicy.Normalize).ToList();
        var inReplyTo = string.IsNullOrWhiteSpace(mime.InReplyTo) ? null : ThreadingPolicy.Normalize(mime.InReplyTo);

        var recipients = envelopeRecipients.Distinct().ToList();
        if (recipients.Count == 0)
            recipients = mime.To.Mailboxes.Concat(mime.Cc.Mailboxes).Concat(mime.Bcc.Mailboxes)
                .Select(m => EmailAddress.TryParse(m.Address, out var a) ? a : null)
                .OfType<EmailAddress>().Distinct().ToList();
        if (recipients.Count == 0) throw new DomainException("Message has no recipients.");

        await _gate.WaitAsync(ct);
        try
        {
            var message = new Message
            {
                MessageId = ThreadingPolicy.Normalize(messageId),
                InReplyTo = inReplyTo,
                References = refs,
                ThreadId = ThreadingPolicy.ResolveThreadId(messageId, inReplyTo, refs, repository.FindThreadIdByMessageId),
                From = mime.From.ToString(),
                To = mime.To.Select(a => a.ToString()).ToList(),
                Cc = mime.Cc.Select(a => a.ToString()).ToList(),
                Subject = mime.Subject ?? "(no subject)",
                TextBody = mime.TextBody,
                HtmlBody = mime.HtmlBody,
                Raw = raw,
                ReceivedAt = _clock.GetUtcNow(),
                Recipients = recipients,
            };
            await repository.SaveAsync(message, ct);
            return message;
        }
        finally { _gate.Release(); }
    }
}
