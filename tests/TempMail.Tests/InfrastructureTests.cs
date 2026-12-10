using System.Text;
using TempMail.Domain;
using TempMail.Infrastructure;

namespace TempMail.Tests;

public sealed class InfrastructureTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"tm-{Guid.NewGuid():N}.db");
    private readonly SqliteMessageRepository _repo;
    private readonly ComposeService _compose;

    public InfrastructureTests()
    {
        _repo = new SqliteMessageRepository(_db);
        _compose = new ComposeService(new MessageIngestor(_repo), _repo, new FluidTemplateRenderer());
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" }) File.Delete(f);
    }

    private static EmailAddress A(string s) => EmailAddress.Parse(s);

    [Fact]
    public void Liquid_renders_model_loops_and_filters()
    {
        var r = new FluidTemplateRenderer();
        var output = r.Render("Hi {{ user.name | upcase }}!{% for i in items %} [{{ i }}]{% endfor %}",
            """{"user":{"name":"ada"},"items":[1,2]}""");
        Assert.Equal("Hi ADA! [1] [2]", output);
    }

    [Fact]
    public void Liquid_keeps_html_markup_and_does_not_encode_values()
    {
        var output = new FluidTemplateRenderer().Render(
            "<h1 style=\"margin:0\">Hi {{ name }}</h1><p><b>bold</b> <img src=\"{{ img }}\"></p>",
            """{"name":"Tom & Jerry","img":"https://example.com/a.png?x=1&y=2"}""");
        Assert.Equal("<h1 style=\"margin:0\">Hi Tom & Jerry</h1><p><b>bold</b> <img src=\"https://example.com/a.png?x=1&y=2\"></p>", output);
    }

    [Fact]
    public void Html_body_gets_readable_text_alternative()
    {
        var text = HtmlText.ToPlainText("<html><head><style>h1{color:red}</style></head><body><h1>Welcome</h1><p>Hi <b>Ada</b> &amp; co</p><ul><li>One</li><li>Two</li></ul></body></html>");
        Assert.Equal("Welcome\n\nHi Ada & co\n\n• One\n• Two", text);
    }

    [Fact]
    public async Task Html_send_stores_html_and_text_parts()
    {
        var m = await _compose.SendAsync(new SendRequest("s@app.dev", ["a@t.local"], null, null,
            "S", "<h2>{{ t }}</h2>", true, """{"t":"Title"}""", null));
        Assert.Equal("<h2>Title</h2>", m.HtmlBody?.Trim());
        Assert.Equal("Title", m.TextBody?.Trim());
    }

    [Fact]
    public void Liquid_bad_json_is_domain_error() =>
        Assert.Throws<DomainException>(() => new FluidTemplateRenderer().Render("x", "{not json"));

    [Fact]
    public async Task Send_uses_user_from_delivers_to_cc_and_renders_liquid()
    {
        var m = await _compose.SendAsync(new SendRequest("Sender@App.dev", ["a@t.local"], ["b@t.local"], ["c@t.local"],
            "Hello {{ name }}", "<p>{{ name }}</p>", true, """{"name":"Bob"}""", null));

        Assert.Contains("sender@app.dev", m.From);
        Assert.Equal("Hello Bob", m.Subject);
        Assert.Contains("<p>Bob</p>", m.HtmlBody);
        foreach (var box in new[] { "a@t.local", "b@t.local", "c@t.local" })
            Assert.Single(await _repo.ListMessagesAsync(A(box)));
        Assert.DoesNotContain("c@t.local", Encoding.UTF8.GetString(m.Raw)); // bcc hidden from headers
    }

    [Fact]
    public async Task Reply_is_shared_thread_across_mailboxes()
    {
        var root = await _compose.SendAsync(new SendRequest("x@app.dev", ["a@t.local", "b@t.local"], null, null, "Topic", "1", false, null, null));
        var reply = await _compose.SendAsync(new SendRequest("a@t.local", ["x@app.dev"], ["b@t.local"], null, "Re: Topic", "2", false, null, root.Id));

        Assert.Equal(root.ThreadId, reply.ThreadId);
        var thread = await _repo.GetThreadAsync(root.ThreadId);
        Assert.Equal(new[] { root.Id, reply.Id }, thread.Select(t => t.Id));
    }

    [Fact]
    public async Task Messages_sorted_newest_first_and_delete_only_affects_one_mailbox()
    {
        var clock = new FakeClock(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var ingest = new MessageIngestor(_repo, clock);
        var raw = (string subj) => Encoding.ASCII.GetBytes($"From: s@x.dev\r\nTo: a@t.local\r\nSubject: {subj}\r\n\r\nbody\r\n");
        var first = await ingest.IngestAsync(raw("old"), [A("a@t.local"), A("b@t.local")]);
        clock.Now = clock.Now.AddMinutes(5);
        await ingest.IngestAsync(raw("new"), [A("a@t.local")]);

        Assert.Equal(new[] { "new", "old" }, (await _repo.ListMessagesAsync(A("a@t.local"))).Select(m => m.Subject));

        await _repo.DeleteFromMailboxAsync(A("a@t.local"), first.Id);
        Assert.Single(await _repo.ListMessagesAsync(A("a@t.local")));
        Assert.Single(await _repo.ListMessagesAsync(A("b@t.local")));
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

public sealed class InboundTokenStoreTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"tok-{Guid.NewGuid():N}.db");
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" }) File.Delete(f);
    }

    [Fact]
    public void Generates_default_token_and_persists_it()
    {
        var first = new InboundTokenStore(_db, null);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", first.Current);
        Assert.False(first.ConfiguredExternally);
        Assert.Equal(first.Current, new InboundTokenStore(_db, null).Current);
    }

    [Fact]
    public void User_set_token_survives_restart_and_config_overrides_it()
    {
        new InboundTokenStore(_db, null).Set("user-chosen-token-1234");
        Assert.Equal("user-chosen-token-1234", new InboundTokenStore(_db, "").Current);
        var cfg = new InboundTokenStore(_db, "configured-token-5678x");
        Assert.True(cfg.ConfiguredExternally);
        Assert.Equal("configured-token-5678x", cfg.Current);
    }

    [Theory]
    [InlineData("short")] [InlineData("has spaces in the token")] [InlineData("bad&chars=in?token!!")]
    public void Rejects_unsafe_tokens(string t) =>
        Assert.Throws<DomainException>(() => new InboundTokenStore(_db, null).Set(t));

    [Fact]
    public void Regenerate_changes_token()
    {
        var s = new InboundTokenStore(_db, null);
        var before = s.Current;
        Assert.NotEqual(before, s.Regenerate());
    }
}

public class SmtpLineReaderTests
{
    private static SmtpLineReader R(string s) => new(new MemoryStream(System.Text.Encoding.Latin1.GetBytes(s)));

    [Fact]
    public async Task Only_crlf_ends_a_line_so_bare_lf_dot_cannot_end_data()
    {
        var r = R("a\n.\nb\r\n.\r\n");
        var (s1, l1) = await r.ReadLineAsync(100, default);
        Assert.Equal(SmtpLineReader.Status.Ok, s1);
        Assert.Equal("a\n.\nb", System.Text.Encoding.Latin1.GetString(l1)); // bytes kept as sent
        var (_, l2) = await r.ReadLineAsync(100, default);
        Assert.Equal(".", System.Text.Encoding.Latin1.GetString(l2));
    }

    [Fact]
    public async Task Overlong_line_is_reported_and_reader_recovers()
    {
        var r = R(new string('x', 5000) + "\r\nNOOP\r\n");
        Assert.Equal(SmtpLineReader.Status.TooLong, (await r.ReadLineAsync(1000, default)).Status);
        Assert.Equal("NOOP", System.Text.Encoding.Latin1.GetString((await r.ReadLineAsync(1000, default)).Line));
    }

    [Fact]
    public async Task Eof_is_reported() => Assert.Equal(SmtpLineReader.Status.Eof, (await R("").ReadLineAsync(10, default)).Status);
}

public class TemplateLimitTests
{
    [Fact]
    public void Runaway_loop_is_stopped_with_domain_error() =>
        Assert.Throws<DomainException>(() => new FluidTemplateRenderer().Render("{% for i in (1..100000000) %}x{% endfor %}", null));
}
