using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TempMail.Domain;

namespace TempMail.Infrastructure;

public sealed class SmtpOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 2525;
    public int MaxMessageBytes { get; set; } = 25 * 1024 * 1024;
}

/// <summary>
/// Minimal receive-only SMTP server (RFC 5321 subset): EHLO/HELO, MAIL, RCPT, DATA, RSET, NOOP, QUIT.
/// No auth and no relay: every RCPT is accepted into a local mailbox.
/// </summary>
public sealed class SmtpListener(SmtpOptions options, MessageIngestor ingestor, ILogger<SmtpListener> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var listener = new TcpListener(IPAddress.Parse(options.Host), options.Port);
        listener.Start();
        log.LogInformation("SMTP listening on {Host}:{Port}", options.Host, options.Port);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stoppingToken);
                _ = Task.Run(() => HandleAsync(client, stoppingToken), stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
        finally { listener.Stop(); }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        client.ReceiveTimeout = 60_000;
        var stream = client.GetStream();
        var reader = new StreamReader(stream, Encoding.Latin1);
        var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        string? from = null;
        var rcpts = new List<EmailAddress>();
        try
        {
            await writer.WriteLineAsync("220 temp-mail-server ESMTP ready");
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                var verb = line.Length >= 4 ? line[..4].ToUpperInvariant() : line.ToUpperInvariant();
                switch (verb)
                {
                    case "EHLO":
                        await writer.WriteLineAsync("250-temp-mail-server");
                        await writer.WriteLineAsync($"250-SIZE {options.MaxMessageBytes}");
                        await writer.WriteLineAsync("250-8BITMIME");
                        await writer.WriteLineAsync("250 OK");
                        break;
                    case "HELO": await writer.WriteLineAsync("250 temp-mail-server"); break;
                    case "MAIL":
                        from = Arg(line); rcpts.Clear();
                        await writer.WriteLineAsync("250 OK"); break;
                    case "RCPT":
                        if (from is null) { await writer.WriteLineAsync("503 MAIL first"); break; }
                        if (EmailAddress.TryParse(Arg(line), out var a)) { rcpts.Add(a!); await writer.WriteLineAsync("250 OK"); }
                        else await writer.WriteLineAsync("501 Bad recipient address");
                        break;
                    case "DATA":
                        if (rcpts.Count == 0) { await writer.WriteLineAsync("503 RCPT first"); break; }
                        await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                        var data = await ReadDataAsync(reader, ct);
                        if (data is null) { await writer.WriteLineAsync("552 Message too large"); }
                        else
                        {
                            var msg = await ingestor.IngestAsync(data, rcpts, ct);
                            log.LogInformation("Received {Subject} for {Count} mailbox(es)", msg.Subject, rcpts.Count);
                            await writer.WriteLineAsync($"250 OK queued as {msg.Id}");
                        }
                        from = null; rcpts.Clear();
                        break;
                    case "RSET": from = null; rcpts.Clear(); await writer.WriteLineAsync("250 OK"); break;
                    case "NOOP": await writer.WriteLineAsync("250 OK"); break;
                    case "QUIT": await writer.WriteLineAsync("221 Bye"); return;
                    default: await writer.WriteLineAsync("502 Command not implemented"); break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
        catch (Exception ex)
        {
            log.LogWarning(ex, "SMTP session failed");
            try { await writer.WriteLineAsync("554 Transaction failed"); } catch { }
        }
    }

    private static string Arg(string line)
    {
        var i = line.IndexOf(':');
        var v = i < 0 ? "" : line[(i + 1)..].Trim();
        var sp = v.IndexOf(' ');           // drop ESMTP params like SIZE=123
        if (sp > 0) v = v[..sp];
        return v.Trim('<', '>');
    }

    private async Task<byte[]?> ReadDataAsync(StreamReader reader, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var tooBig = false;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line == ".") break;
            if (tooBig) continue;
            sb.Append(line.StartsWith("..") ? line[1..] : line).Append("\r\n");
            if (sb.Length > options.MaxMessageBytes) tooBig = true;
        }
        return tooBig ? null : Encoding.Latin1.GetBytes(sb.ToString());
    }
}
