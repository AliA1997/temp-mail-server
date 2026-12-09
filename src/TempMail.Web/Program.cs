using TempMail.Domain;
using TempMail.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

var mailDomain = cfg["TempMail:Domain"] ?? "tempmail.local";
var poolSize = cfg.GetValue("TempMail:PoolSize", 1000);
var smtp = cfg.GetSection("Smtp").Get<SmtpOptions>() ?? new SmtpOptions();

builder.Services.AddSingleton<IMessageRepository>(new SqliteMessageRepository(cfg["TempMail:Database"] ?? "data/tempmail.db"));
builder.Services.AddSingleton<ITemplateRenderer, FluidTemplateRenderer>();
builder.Services.AddSingleton<MessageIngestor>(sp => new MessageIngestor(sp.GetRequiredService<IMessageRepository>()));
builder.Services.AddSingleton<ComposeService>();
builder.Services.AddSingleton(smtp);
builder.Services.AddHostedService<SmtpListener>();

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

// Map domain errors to 400 instead of 500.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (DomainException ex)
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
    if (EmailAddress.TryParse(mailbox, out var mb)) await repo.MarkSeenAsync(mb!, id, ct);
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

api.MapGet("/threads/{threadId}", async (string threadId, IMessageRepository repo, CancellationToken ct) =>
    (await repo.GetThreadAsync(threadId, ct)).Select(m => new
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

app.Run();

public sealed record RenderRequest(string Template, string? Model);

public partial class Program;
