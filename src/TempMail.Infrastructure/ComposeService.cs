using MimeKit;
using TempMail.Domain;

namespace TempMail.Infrastructure;

public sealed record SendRequest(
    string From, IReadOnlyList<string> To, IReadOnlyList<string>? Cc, IReadOnlyList<string>? Bcc,
    string Subject, string Body, bool IsHtml, string? Model, Guid? ReplyToMessageId);

/// <summary>
/// Application service: compose a message from the UI/API. The From address is always the
/// sender the user typed (never generated). Subject and body are rendered as Liquid templates.
/// </summary>
public sealed class ComposeService(MessageIngestor ingestor, IMessageRepository repository, ITemplateRenderer renderer)
{
    public async Task<Message> SendAsync(SendRequest req, CancellationToken ct = default)
    {
        var from = EmailAddress.Parse(req.From);
        var to = Parse(req.To);
        var cc = Parse(req.Cc);
        var bcc = Parse(req.Bcc);
        if (to.Count + cc.Count + bcc.Count == 0) throw new DomainException("At least one recipient is required.");

        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(from.Value));
        mime.To.AddRange(to.Select(a => MailboxAddress.Parse(a.Value)));
        mime.Cc.AddRange(cc.Select(a => MailboxAddress.Parse(a.Value)));
        mime.Subject = renderer.Render(req.Subject ?? "", req.Model);
        mime.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId("tempmail.local");

        if (req.ReplyToMessageId is { } parentId)
        {
            var parent = await repository.GetAsync(parentId, ct) ?? throw new DomainException("Parent message not found.");
            mime.InReplyTo = parent.MessageId;
            foreach (var r in parent.References) mime.References.Add(r);
            mime.References.Add(parent.MessageId);
        }

        var body = renderer.Render(req.Body ?? "", req.Model);
        var builder = new BodyBuilder();
        if (req.IsHtml) { builder.HtmlBody = body; builder.TextBody = HtmlText.ToPlainText(body); }
        else builder.TextBody = body;
        mime.Body = builder.ToMessageBody();

        using var ms = new MemoryStream();
        await mime.WriteToAsync(ms, ct);
        return await ingestor.IngestAsync(ms.ToArray(), to.Concat(cc).Concat(bcc), ct);
    }

    private static List<EmailAddress> Parse(IReadOnlyList<string>? list) =>
        (list ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(EmailAddress.Parse).Distinct().ToList();
}
