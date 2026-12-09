using System.Text.Json;
using System.Text.Json.Serialization;
using MimeKit;
using TempMail.Domain;

namespace TempMail.Infrastructure;

// ---- SendGrid v3 /mail/send payload (subset that matters for dev testing)
public sealed record SgAddress([property: JsonPropertyName("email")] string Email, [property: JsonPropertyName("name")] string? Name);
public sealed record SgContent([property: JsonPropertyName("type")] string Type, [property: JsonPropertyName("value")] string Value);
public sealed record SgPersonalization(
    [property: JsonPropertyName("to")] List<SgAddress>? To,
    [property: JsonPropertyName("cc")] List<SgAddress>? Cc,
    [property: JsonPropertyName("bcc")] List<SgAddress>? Bcc,
    [property: JsonPropertyName("subject")] string? Subject,
    [property: JsonPropertyName("dynamic_template_data")] JsonElement? DynamicTemplateData,
    [property: JsonPropertyName("substitutions")] Dictionary<string, string>? Substitutions);
public sealed record SgMailSend(
    [property: JsonPropertyName("personalizations")] List<SgPersonalization>? Personalizations,
    [property: JsonPropertyName("from")] SgAddress? From,
    [property: JsonPropertyName("reply_to")] SgAddress? ReplyTo,
    [property: JsonPropertyName("subject")] string? Subject,
    [property: JsonPropertyName("content")] List<SgContent>? Content,
    [property: JsonPropertyName("template_id")] string? TemplateId,
    [property: JsonPropertyName("headers")] Dictionary<string, string>? Headers);

/// <summary>
/// Anti-corruption layer: translates SendGrid shapes into raw MIME + envelope recipients for
/// <see cref="MessageIngestor"/>. The From is always the sender given in the payload.
/// </summary>
public sealed class SendGridTranslator(MessageIngestor ingestor, ITemplateRenderer renderer)
{
    /// <summary>v3 mail/send: one stored message per personalization (that is how SendGrid fans out).</summary>
    public async Task<IReadOnlyList<Message>> MailSendAsync(SgMailSend req, CancellationToken ct = default)
    {
        if (req.From is null) throw new DomainException("from is required.");
        if (req.Personalizations is not { Count: > 0 }) throw new DomainException("personalizations is required.");
        var from = EmailAddress.Parse(req.From.Email);
        var results = new List<Message>();

        foreach (var p in req.Personalizations)
        {
            var to = Addr(p.To); var cc = Addr(p.Cc); var bcc = Addr(p.Bcc);
            if (to.Count == 0) throw new DomainException("Each personalization needs at least one 'to'.");
            var model = p.DynamicTemplateData is { ValueKind: JsonValueKind.Object } d ? d.GetRawText() : null;
            string R(string s)
            {
                // Like SendGrid: only templated when dynamic_template_data is given. Liquid covers the
                // Handlebars basics ({{var}}); Handlebars-only syntax ({{#if}}) is kept literally.
                if (model is not null)
                {
                    try { s = renderer.Render(s, model); }
                    catch (DomainException) { /* not Liquid-compatible: keep the text as sent */ }
                }
                foreach (var (k, v) in p.Substitutions ?? []) s = s.Replace(k, v); // after rendering: values are data
                return s;
            }

            var mime = new MimeMessage { Subject = R(p.Subject ?? req.Subject ?? "(no subject)") };
            mime.From.Add(new MailboxAddress(req.From.Name, from.Value));
            if (req.ReplyTo is not null) mime.ReplyTo.Add(new MailboxAddress(req.ReplyTo.Name, req.ReplyTo.Email));
            mime.To.AddRange(to.Select(a => new MailboxAddress(a.Name, a.Email.Value)));
            mime.Cc.AddRange(cc.Select(a => new MailboxAddress(a.Name, a.Email.Value)));
            mime.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId("sendgrid-mock.local");
            foreach (var (k, v) in req.Headers ?? []) mime.Headers.Add(k, v);
            if (req.TemplateId is not null) mime.Headers.Add("X-SendGrid-Template-Id", req.TemplateId);

            var body = new BodyBuilder();
            foreach (var c in req.Content ?? [])
            {
                if (c.Type.Equals("text/html", StringComparison.OrdinalIgnoreCase)) body.HtmlBody = R(c.Value);
                else body.TextBody = R(c.Value);
            }
            if (body.HtmlBody is null && body.TextBody is null)
                body.TextBody = req.TemplateId is null ? "" :
                    $"[SendGrid dynamic template {req.TemplateId} is stored at SendGrid and can't be rendered locally.]\n\ndynamic_template_data:\n{model}";
            mime.Body = body.ToMessageBody();

            results.Add(await ingestor.IngestAsync(ToBytes(mime), to.Concat(cc).Concat(bcc).Select(a => a.Email), ct));
        }
        return results;
    }

    /// <summary>
    /// SendGrid Inbound Parse webhook (multipart form). With "POST the raw, full MIME message"
    /// enabled SendGrid sends <c>email</c>; otherwise it sends parsed fields (from, to, cc, subject, text, html).
    /// </summary>
    public async Task<Message> InboundParseAsync(IReadOnlyDictionary<string, string> form, CancellationToken ct = default)
    {
        var envelopeTo = new List<EmailAddress>();
        if (form.TryGetValue("envelope", out var env) && !string.IsNullOrWhiteSpace(env))
        {
            try
            {
                using var doc = JsonDocument.Parse(env);
                if (doc.RootElement.TryGetProperty("to", out var t) && t.ValueKind == JsonValueKind.Array)
                    envelopeTo.AddRange(t.EnumerateArray().Select(x => EmailAddress.TryParse(x.GetString(), out var a) ? a : null).OfType<EmailAddress>());
            }
            catch (JsonException) { throw new DomainException("envelope is not valid JSON."); }
        }

        if (form.TryGetValue("email", out var raw) && !string.IsNullOrWhiteSpace(raw))
            return await ingestor.IngestAsync(System.Text.Encoding.UTF8.GetBytes(raw), envelopeTo, ct);

        var mime = new MimeMessage { Subject = form.GetValueOrDefault("subject") ?? "(no subject)" };
        mime.From.AddRange(InternetAddressList.Parse(form.GetValueOrDefault("from") ?? throw new DomainException("from is required.")));
        if (form.GetValueOrDefault("to") is { Length: > 0 } toH) mime.To.AddRange(InternetAddressList.Parse(toH));
        if (form.GetValueOrDefault("cc") is { Length: > 0 } ccH) mime.Cc.AddRange(InternetAddressList.Parse(ccH));
        mime.Body = new BodyBuilder { TextBody = form.GetValueOrDefault("text"), HtmlBody = form.GetValueOrDefault("html") }.ToMessageBody();
        return await ingestor.IngestAsync(ToBytes(mime), envelopeTo, ct);
    }

    private static List<(EmailAddress Email, string? Name)> Addr(List<SgAddress>? list) =>
        (list ?? []).Select(a => (EmailAddress.Parse(a.Email), a.Name)).DistinctBy(a => a.Item1).ToList();

    private static byte[] ToBytes(MimeMessage m)
    {
        using var ms = new MemoryStream();
        m.WriteTo(ms);
        return ms.ToArray();
    }
}
