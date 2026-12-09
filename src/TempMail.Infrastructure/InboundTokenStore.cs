using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using TempMail.Domain;

namespace TempMail.Infrastructure;

/// <summary>
/// Owns the webhook token. A strong random token is generated on first run and persisted in SQLite,
/// so webhooks work out of the box. It can be changed or regenerated from the (local-only) UI.
/// If <c>Inbound:Token</c> / <c>Inbound__Token</c> is configured, it is applied at every startup.
/// </summary>
public sealed partial class InboundTokenStore
{
    private const string Key = "inbound.token";
    private readonly string _connectionString;
    private volatile string _token;

    public bool ConfiguredExternally { get; }
    public string Current => _token;

    public InboundTokenStore(string databasePath, string? configuredToken)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = true }.ToString();
        using (var c = Open())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL)";
            cmd.ExecuteNonQuery();
        }

        ConfiguredExternally = !string.IsNullOrWhiteSpace(configuredToken);
        if (ConfiguredExternally) { Validate(configuredToken!); _token = configuredToken!.Trim(); Save(_token); }
        else _token = Load() ?? SaveAndReturn(Generate());
    }

    public static string Generate() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public string Set(string token)
    {
        var t = (token ?? "").Trim();
        Validate(t);
        Save(t);
        return _token = t;
    }

    public string Regenerate() => Set(Generate());

    private static void Validate(string t)
    {
        if (!Allowed().IsMatch(t.Trim()))
            throw new DomainException("Token must be 16–200 characters: letters, digits, '-', '_', '.' or '~' (safe in a URL).");
    }

    [GeneratedRegex(@"^[A-Za-z0-9\-_.~]{16,200}$")]
    private static partial Regex Allowed();

    private SqliteConnection Open() { var c = new SqliteConnection(_connectionString); c.Open(); return c; }

    private string? Load()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key=$k";
        cmd.Parameters.AddWithValue("$k", Key);
        return cmd.ExecuteScalar() as string;
    }

    private string SaveAndReturn(string t) { Save(t); return t; }

    private void Save(string t)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
        cmd.Parameters.AddWithValue("$k", Key);
        cmd.Parameters.AddWithValue("$v", t);
        cmd.ExecuteNonQuery();
    }
}
