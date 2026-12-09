namespace TempMail.Infrastructure;

/// <summary>
/// Byte-level SMTP line reader. A line ends only at CRLF (RFC 5321 §2.3.8): a bare LF or CR is data,
/// which prevents "\n.\n" SMTP smuggling and keeps the message bytes exactly as sent.
/// </summary>
public sealed class SmtpLineReader(Stream stream)
{
    private readonly byte[] _buf = new byte[8192];
    private int _pos, _len;

    public enum Status { Ok, TooLong, Eof }

    /// <summary>Reads one line (without CRLF). If longer than <paramref name="max"/>, the rest of the line is discarded and TooLong returned.</summary>
    public async Task<(Status Status, byte[] Line)> ReadLineAsync(int max, CancellationToken ct)
    {
        var line = new MemoryStream();
        var tooLong = false;
        var prevCr = false;
        while (true)
        {
            if (_pos == _len)
            {
                _len = await stream.ReadAsync(_buf, ct);
                _pos = 0;
                if (_len == 0) return (Status.Eof, []);
            }
            var b = _buf[_pos++];
            if (prevCr && b == (byte)'\n')
            {
                if (tooLong) return (Status.TooLong, []);
                var bytes = line.ToArray();
                return (Status.Ok, bytes[..^1]); // drop the CR
            }
            prevCr = b == (byte)'\r';
            if (tooLong) continue;
            line.WriteByte(b);
            if (line.Length > max + 1) { tooLong = true; line.SetLength(0); }
        }
    }
}
