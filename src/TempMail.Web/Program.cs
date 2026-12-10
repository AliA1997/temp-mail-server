using TempMail.Domain;
using TempMail.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

var mailDomain = cfg["TempMail:Domain"] ?? "tempmail.local";
var poolSize = cfg.GetValue("TempMail:PoolSize", 1000);
var smtp = cfg.GetSection("Smtp").Get<SmtpOptions>() ?? new SmtpOptions();

var dbPath = cfg["TempMail:Database"] ?? "data/tempmail.db";
builder.Services.AddSingleton<IMessageRepository>(new SqliteMessageRepository(dbPath));
builder.Services.AddSingleton<ITemplateRenderer, FluidTemplateRenderer>();
builder.Services.AddSingleton<MessageIngestor>(sp => new MessageIngestor(sp.GetRequiredService<IMessageRepository>()));
builder.Services.AddSingleton<ComposeService>();
builder.Services.AddSingleton(smtp);
// Webhooks are internet-facing: cap bodies at the message limit (+ form overhead) instead of Kestrel's 30 MB default.
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = smtp.MaxMessageBytes + 1024 * 1024);
builder.Services.AddHostedService<SmtpListener>();
builder.Services.AddSingleton<SendGridTranslator>();
var inboundTokens = new InboundTokenStore(dbPath, cfg["Inbound:Token"]);
builder.Services.AddSingleton(inboundTokens);

var app = builder.Build();

// Tunnel guard: only loopback connections with a local Host and no proxy headers count as local.
// Everything else (tunnels, LAN when bound to 0.0.0.0) may only reach /api/inbound/* (token checked there).
app.Use(async (ctx, next) =>
{
    var req = ctx.Request;
    var local = InboundAccessPolicy.IsLocalRequest(ctx.Connection.RemoteIpAddress, req.Host.Host, h => req.Headers.ContainsKey(h));
    if (!local && !InboundAccessPolicy.IsInboundPath(req.Path))
    {
        ctx.Response.StatusCode = 404;
        return;
    }
    // CSRF: a page on another site must not change local state (e.g. regenerate the token, purge mail).
    if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method) && !InboundAccessPolicy.IsInboundPath(req.Path)
        && InboundAccessPolicy.IsCrossSite(req.Headers["Sec-Fetch-Site"], req.Headers.Origin))
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

// Map domain errors to 400 instead of 500 (MIME parse failures too).
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (BadHttpRequestException ex) when (!ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = ex.StatusCode; // e.g. 413 when a webhook body exceeds the limit
    }
    catch (Exception ex) when (ex is DomainException or MimeKit.ParseException or FormatException)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});

var api = app.MapGroup("/api");

api.MapGet("/config", () => new { domain = mailDomain, smtpHost = smtp.Host, smtpPort = smtp.Port, poolSize });

api.MapPost("/addresses/random", () => new { address = AddressGenerator.Random(mailDomain).Value });
api.MapGet("/addresses/pool", (int? skip, int? take) =>
{
    var pool = AddressGenerator.Pool(mailDomain, poolSize);
    var page = pool.Skip(skip ?? 0).Take(Math.Clamp(take ?? 100, 1, 1000)).Select(a => a.Value);
    return new { total = pool.Count, addresses = page };
});

api.MapGet("/mailboxes", (IMessageRepository repo, CancellationToken ct) => repo.ListMailboxesAsync(ct));
api.MapGet("/mailboxes/{address}/messages", (string address, IMessageRepository repo, CancellationToken ct) =>
    repo.ListMessagesAsync(EmailAddress.Parse(address), ct));
api.MapDelete("/mailboxes/{address}", async (string address, IMessageRepository repo, CancellationToken ct) =>
{
    await repo.PurgeMailboxAsync(EmailAddress.Parse(address), ct);
    return Results.NoContent();
});
api.MapDelete("/mailboxes", async (IMessageRepository repo, CancellationToken ct) =>
{
    await repo.PurgeAllAsync(ct);
    return Results.NoContent();
});

api.MapGet("/messages/{id:guid}", async (Guid id, string? mailbox, IMessageRepository repo, CancellationToken ct) =>
{
    var m = await repo.GetAsync(id, ct);
    if (m is null) return Results.NotFound();
    if (EmailAddress.TryParse(mailbox, out var mb))
    {
        if (!m.Recipients.Contains(mb!)) return Results.NotFound(); // deleted from this mailbox
        await repo.MarkSeenAsync(mb!, id, ct);
    }
    return Results.Ok(new
    {
        m.Id, m.MessageId, m.InReplyTo, m.ThreadId, m.From, m.To, m.Cc, m.Subject, m.TextBody, m.HtmlBody,
        m.ReceivedAt, m.Size, Recipients = m.Recipients.Select(r => r.Value),
    });
});
api.MapGet("/messages/{id:guid}/raw", async (Guid id, IMessageRepository repo, CancellationToken ct) =>
    await repo.GetAsync(id, ct) is { } m ? Results.File(m.Raw, "text/plain; charset=utf-8") : Results.NotFound());
api.MapDelete("/mailboxes/{address}/messages/{id:guid}", async (string address, Guid id, IMessageRepository repo, CancellationToken ct) =>
{
    await repo.DeleteFromMailboxAsync(EmailAddress.Parse(address), id, ct);
    return Results.NoContent();
});

api.MapGet("/threads/{threadId}", async (string threadId, string? mailbox, IMessageRepository repo, CancellationToken ct) =>
    (await repo.GetThreadAsync(threadId, ct))
    // A mailbox's thread shows what it received (and still holds) plus what it sent.
    .Where(m => !EmailAddress.TryParse(mailbox, out var mb) || m.Recipients.Contains(mb!)
        || (MimeKit.MailboxAddress.TryParse(m.From, out var f) && string.Equals(f.Address, mb!.Value, StringComparison.OrdinalIgnoreCase)))
    .Select(m => new
    {
        m.Id, m.From, m.To, m.Cc, m.Subject, m.TextBody, m.HtmlBody, m.ReceivedAt,
        Recipients = m.Recipients.Select(r => r.Value),
    }));

api.MapPost("/send", async (SendRequest req, ComposeService compose, CancellationToken ct) =>
{
    var m = await compose.SendAsync(req, ct);
    return Results.Created($"/api/messages/{m.Id}", new { m.Id, m.ThreadId, m.Subject });
});

api.MapPost("/templates/render", (RenderRequest req, ITemplateRenderer r) =>
    new { output = r.Render(req.Template, req.Model) });

// ---- Inbound from the internet (Cloudflare Email Worker, SendGrid Inbound Parse) via an HTTPS tunnel
bool Authorized(HttpRequest r)
{
    var presented = r.Query["token"].FirstOrDefault();
    var auth = r.Headers.Authorization.ToString();
    if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) presented = auth[7..].Trim();
    return InboundAccessPolicy.TokenMatches(inboundTokens.Current, presented);
}

api.MapPost("/inbound/raw", async (HttpRequest req, MessageIngestor ingestor, CancellationToken ct) =>
{
    if (!Authorized(req)) return Results.Unauthorized();
    if (req.ContentLength > smtp.MaxMessageBytes) return Results.StatusCode(413);
    req.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = smtp.MaxMessageBytes;
    using var ms = new MemoryStream();
    await req.Body.CopyToAsync(ms, ct);
    var rcpts = req.Headers["X-Envelope-To"].SelectMany(v => (v ?? "").Split(','))
        .Select(v => EmailAddress.TryParse(v, out var a) ? a : null).OfType<EmailAddress>().ToList();
    var m = await ingestor.IngestAsync(ms.ToArray(), rcpts, ct);
    return Results.Ok(new { m.Id });
}).DisableAntiforgery();

api.MapPost("/inbound/sendgrid", async (HttpRequest req, SendGridTranslator sg, CancellationToken ct) =>
{
    if (!Authorized(req)) return Results.Unauthorized();
    var limit = smtp.MaxMessageBytes + 1024 * 1024;
    if (req.ContentLength > limit) return Results.StatusCode(413);
    req.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = limit;
    if (!req.HasFormContentType) return Results.BadRequest(new { error = "Expected multipart/form-data." });
    var form = await req.ReadFormAsync(ct);
    var m = await sg.InboundParseAsync(form.ToDictionary(f => f.Key, f => f.Value.ToString()), ct);
    return Results.Ok(new { m.Id });
}).DisableAntiforgery();

// ---- Webhook token settings (local UI only; the tunnel guard blocks these paths from outside)
object TokenView(HttpRequest r) => new
{
    token = inboundTokens.Current,
    configuredExternally = inboundTokens.ConfiguredExternally,
    rawPath = "/api/inbound/raw",
    sendGridPath = $"/api/inbound/sendgrid?token={Uri.EscapeDataString(inboundTokens.Current)}",
};
api.MapGet("/settings/inbound", (HttpRequest r) => TokenView(r));
api.MapPut("/settings/inbound", (TokenUpdate body, HttpRequest r) => { inboundTokens.Set(body.Token); return TokenView(r); });
api.MapPost("/settings/inbound/regenerate", (HttpRequest r) => { inboundTokens.Regenerate(); return TokenView(r); });

// ---- SendGrid v3 mock (localhost only): point the SendGrid SDK's base URL here; any API key works.
app.MapPost("/v3/mail/send", async (SgMailSend body, SendGridTranslator sg, CancellationToken ct) =>
{
    await sg.MailSendAsync(body, ct);
    return Results.Accepted();
});

app.Run();

public sealed record TokenUpdate(string Token);
public sealed record RenderRequest(string Template, string? Model);

public partial class Program;
