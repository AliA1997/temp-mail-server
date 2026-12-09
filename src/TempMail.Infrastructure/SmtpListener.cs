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
    public int MaxSessions { get; set; } = 100;
}

/// <summary>
/// Minimal receive-only SMTP server (RFC 5321 subset): EHLO/HELO, MAIL, RCPT, DATA, RSET, NOOP, QUIT.
/// No auth and no relay: every RCPT is accepted into a local mailbox.
/// </summary>
public sealed class SmtpListener(SmtpOptions options, MessageIngestor ingestor, ILogger<SmtpListener> log) : BackgroundService
{
    private const int MaxCommandLine = 1000;      // RFC 5321 §4.5.3.1.4 (512) with headroom
    private const int MaxDataLine = 1024 * 1024;  // generous: base64 bodies are short lines anyway
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);
    private readonly SemaphoreSlim _sessions = new(options.MaxSessions, options.MaxSessions);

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
                if (!_sessions.Wait(0))
                {
                    _ = RejectBusyAsync(client);
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try { await HandleAsync(client, stoppingToken); }
                    finally { _sessions.Release(); }
                }, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
        finally { listener.Stop(); }
    }

    private static async Task RejectBusyAsync(TcpClient client)
    {
        using var _ = client;
        try { await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("421 Too many connections, try again later\r\n")); }
        catch (Exception ex) when (ex is IOException or SocketException) { }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken stoppingToken)
    {
        using var _ = client;
        var stream = client.GetStream();
        var reader = new SmtpLineReader(stream);
        var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        string? from = null;
        var rcpts = new List<EmailAddress>();

        // Every read gets a fresh idle timeout, linked to host shutdown.
        async Task<(SmtpLineReader.Status, byte[])> Read(int max)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            idle.CancelAfter(IdleTimeout);
            return await reader.ReadLineAsync(max, idle.Token);
        }

        try
        {
            await writer.WriteLineAsync("220 temp-mail-server ESMTP ready");
            while (true)
            {
                var (status, bytes) = await Read(MaxCommandLine);
                if (status == SmtpLineReader.Status.Eof) return;
                if (status == SmtpLineReader.Status.TooLong) { await writer.WriteLineAsync("500 Line too long"); continue; }
                var line = Encoding.Latin1.GetString(bytes);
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
                        if (rcpts.Count >= 1000) { await writer.WriteLineAsync("452 Too many recipients"); break; }
                        if (EmailAddress.TryParse(Arg(line), out var a)) { rcpts.Add(a!); await writer.WriteLineAsync("250 OK"); }
                        else await writer.WriteLineAsync("501 Bad recipient address");
                        break;
                    case "DATA":
                        if (rcpts.Count == 0) { await writer.WriteLineAsync("503 RCPT first"); break; }
                        await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                        var (ok, data) = await ReadDataAsync(Read);
                        if (!ok) await writer.WriteLineAsync("552 Message too large");
                        else
                        {
                            // A failed message must not kill the session: later pipelined messages still go through.
                            try
                            {
                                var msg = await ingestor.IngestAsync(data!, rcpts, stoppingToken);
                                log.LogInformation("Received {Subject} for {Count} mailbox(es)", msg.Subject, rcpts.Count);
                                await writer.WriteLineAsync($"250 OK queued as {msg.Id}");
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException and not IOException)
                            {
                                log.LogWarning(ex, "Could not store SMTP message");
                                await writer.WriteLineAsync("554 Transaction failed: message could not be stored");
                            }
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
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            try { await writer.WriteLineAsync("421 Idle timeout, closing connection"); } catch { }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
    }

    private static string Arg(string line)
    {
        var i = line.IndexOf(':');
        var v = i < 0 ? "" : line[(i + 1)..].Trim();
        var sp = v.IndexOf(' ');           // drop ESMTP params like SIZE=123
        if (sp > 0) v = v[..sp];
        return v.Trim('<', '>');
    }

    /// <summary>Reads DATA up to the CRLF.CRLF terminator, undoing dot-stuffing. Bytes are kept as sent.</summary>
    private async Task<(bool Ok, byte[]? Data)> ReadDataAsync(Func<int, Task<(SmtpLineReader.Status, byte[])>> read)
    {
        using var ms = new MemoryStream();
        var tooBig = false;
        while (true)
        {
            var (status, line) = await read(MaxDataLine);
            if (status == SmtpLineReader.Status.Eof) throw new IOException("Connection closed during DATA.");
            if (status == SmtpLineReader.Status.TooLong) { tooBig = true; continue; }
            if (line is [(byte)'.']) break;
            if (tooBig) continue;
            var start = line.Length > 0 && line[0] == (byte)'.' ? 1 : 0;
            ms.Write(line, start, line.Length - start);
            ms.Write("\r\n"u8);
            if (ms.Length > options.MaxMessageBytes) { tooBig = true; ms.SetLength(0); }
        }
        return tooBig ? (false, null) : (true, ms.ToArray());
    }
}
