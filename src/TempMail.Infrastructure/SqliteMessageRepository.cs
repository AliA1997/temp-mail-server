using System.Text.Json;
using Microsoft.Data.Sqlite;
using TempMail.Domain;

namespace TempMail.Infrastructure;

/// <summary>Local-only persistence. One row per message, one delivery row per (mailbox, message).</summary>
public sealed class SqliteMessageRepository : IMessageRepository
{
    private readonly string _connectionString;

    public SqliteMessageRepository(string databasePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = true }.ToString();
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS messages(
              id TEXT PRIMARY KEY, message_id TEXT NOT NULL, in_reply_to TEXT, refs TEXT NOT NULL,
              thread_id TEXT NOT NULL, from_addr TEXT NOT NULL, to_json TEXT NOT NULL, cc_json TEXT NOT NULL,
              subject TEXT NOT NULL, text_body TEXT, html_body TEXT, raw BLOB NOT NULL,
              received_ticks INTEGER NOT NULL, size INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_messages_mid ON messages(message_id);
            CREATE INDEX IF NOT EXISTS ix_messages_thread ON messages(thread_id, received_ticks);
            CREATE TABLE IF NOT EXISTS deliveries(
              mailbox TEXT NOT NULL, message_id TEXT NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
              seen INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(mailbox, message_id));
            CREATE INDEX IF NOT EXISTS ix_deliveries_msg ON deliveries(message_id);
            """);
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        Exec(c, "PRAGMA foreign_keys=ON;");
        return c;
    }

    private static void Exec(SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        using var cmd = Cmd(c, sql, ps);
        cmd.ExecuteNonQuery();
    }

    private static SqliteCommand Cmd(SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    public Task SaveAsync(Message m, CancellationToken ct = default)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, """
            INSERT INTO messages VALUES($id,$mid,$irt,$refs,$tid,$from,$to,$cc,$subj,$text,$html,$raw,$ticks,$size)
            """,
            ("$id", m.Id.ToString()), ("$mid", ThreadingPolicy.Normalize(m.MessageId)), ("$irt", m.InReplyTo),
            ("$refs", JsonSerializer.Serialize(m.References)), ("$tid", m.ThreadId), ("$from", m.From),
            ("$to", JsonSerializer.Serialize(m.To)), ("$cc", JsonSerializer.Serialize(m.Cc)), ("$subj", m.Subject),
            ("$text", m.TextBody), ("$html", m.HtmlBody), ("$raw", m.Raw),
            ("$ticks", m.ReceivedAt.UtcTicks), ("$size", m.Size));
        foreach (var r in m.Recipients.Distinct())
            Exec(c, "INSERT OR IGNORE INTO deliveries(mailbox, message_id) VALUES($mb,$id)",
                ("$mb", r.Value), ("$id", m.Id.ToString()));
        tx.Commit();
        return Task.CompletedTask;
    }

    public string? FindThreadIdByMessageId(string normalizedMessageId)
    {
        using var c = Open();
        using var cmd = Cmd(c, "SELECT thread_id FROM messages WHERE message_id=$m ORDER BY received_ticks LIMIT 1",
            ("$m", normalizedMessageId));
        return cmd.ExecuteScalar() as string;
    }

    public Task<IReadOnlyList<MailboxSummary>> ListMailboxesAsync(CancellationToken ct = default)
    {
        using var c = Open();
        using var cmd = Cmd(c, """
            SELECT d.mailbox, COUNT(*), SUM(CASE WHEN d.seen=0 THEN 1 ELSE 0 END), MAX(m.received_ticks)
            FROM deliveries d JOIN messages m ON m.id=d.message_id
            GROUP BY d.mailbox ORDER BY MAX(m.received_ticks) DESC
            """);
        using var r = cmd.ExecuteReader();
        var list = new List<MailboxSummary>();
        while (r.Read())
            list.Add(new MailboxSummary(r.GetString(0), r.GetInt32(1), r.GetInt32(2),
                new DateTimeOffset(r.GetInt64(3), TimeSpan.Zero)));
        return Task.FromResult<IReadOnlyList<MailboxSummary>>(list);
    }

    public Task<IReadOnlyList<MessageSummary>> ListMessagesAsync(EmailAddress mailbox, CancellationToken ct = default)
    {
        using var c = Open();
        using var cmd = Cmd(c, """
            SELECT m.id, m.thread_id, m.from_addr, m.to_json, m.cc_json, m.subject, m.received_ticks, m.size, d.seen
            FROM deliveries d JOIN messages m ON m.id=d.message_id
            WHERE d.mailbox=$mb ORDER BY m.received_ticks DESC
            """, ("$mb", mailbox.Value));
        using var r = cmd.ExecuteReader();
        var list = new List<MessageSummary>();
        while (r.Read())
            list.Add(new MessageSummary(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetString(2),
                Json(r.GetString(3)), Json(r.GetString(4)), r.GetString(5),
                new DateTimeOffset(r.GetInt64(6), TimeSpan.Zero), r.GetInt64(7), r.GetInt32(8) == 1));
        return Task.FromResult<IReadOnlyList<MessageSummary>>(list);
    }

    public Task<Message?> GetAsync(Guid id, CancellationToken ct = default)
    {
        using var c = Open();
        return Task.FromResult(Query(c, "WHERE id=$id", ("$id", id.ToString())).FirstOrDefault());
    }

    public Task<IReadOnlyList<Message>> GetThreadAsync(string threadId, CancellationToken ct = default)
    {
        using var c = Open();
        return Task.FromResult<IReadOnlyList<Message>>(
            Query(c, "WHERE thread_id=$t ORDER BY received_ticks ASC", ("$t", threadId)));
    }

    private static List<Message> Query(SqliteConnection c, string where, params (string, object?)[] ps)
    {
        using var cmd = Cmd(c, $"""
            SELECT id,message_id,in_reply_to,refs,thread_id,from_addr,to_json,cc_json,subject,text_body,html_body,raw,received_ticks,
              (SELECT group_concat(mailbox, char(10)) FROM deliveries d WHERE d.message_id=messages.id)
            FROM messages {where}
            """, ps);
        using var r = cmd.ExecuteReader();
        var list = new List<Message>();
        while (r.Read())
        {
            list.Add(new Message
            {
                Id = Guid.Parse(r.GetString(0)), MessageId = r.GetString(1),
                InReplyTo = r.IsDBNull(2) ? null : r.GetString(2), References = Json(r.GetString(3)),
                ThreadId = r.GetString(4), From = r.GetString(5), To = Json(r.GetString(6)), Cc = Json(r.GetString(7)),
                Subject = r.GetString(8), TextBody = r.IsDBNull(9) ? null : r.GetString(9),
                HtmlBody = r.IsDBNull(10) ? null : r.GetString(10), Raw = (byte[])r[11],
                ReceivedAt = new DateTimeOffset(r.GetInt64(12), TimeSpan.Zero),
                Recipients = r.IsDBNull(13) ? [] : r.GetString(13).Split('\n').Select(EmailAddress.Parse).ToList(),
            });
        }
        return list;
    }

    public Task MarkSeenAsync(EmailAddress mailbox, Guid id, CancellationToken ct = default)
    {
        using var c = Open();
        Exec(c, "UPDATE deliveries SET seen=1 WHERE mailbox=$mb AND message_id=$id", ("$mb", mailbox.Value), ("$id", id.ToString()));
        return Task.CompletedTask;
    }

    public Task DeleteFromMailboxAsync(EmailAddress mailbox, Guid id, CancellationToken ct = default)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, "DELETE FROM deliveries WHERE mailbox=$mb AND message_id=$id", ("$mb", mailbox.Value), ("$id", id.ToString()));
        DeleteOrphans(c);
        tx.Commit();
        return Task.CompletedTask;
    }

    public Task PurgeMailboxAsync(EmailAddress mailbox, CancellationToken ct = default)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, "DELETE FROM deliveries WHERE mailbox=$mb", ("$mb", mailbox.Value));
        DeleteOrphans(c);
        tx.Commit();
        return Task.CompletedTask;
    }

    public Task PurgeAllAsync(CancellationToken ct = default)
    {
        using var c = Open();
        Exec(c, "DELETE FROM deliveries; DELETE FROM messages;");
        try { Exec(c, "VACUUM;"); } catch (SqliteException) { /* busy: space is reclaimed on a later purge */ }
        return Task.CompletedTask;
    }

    private static void DeleteOrphans(SqliteConnection c) =>
        Exec(c, "DELETE FROM messages WHERE NOT EXISTS (SELECT 1 FROM deliveries d WHERE d.message_id=messages.id)");

    private static IReadOnlyList<string> Json(string s) => JsonSerializer.Deserialize<List<string>>(s) ?? [];
}
