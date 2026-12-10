// Live link between ThIDE and Mapiah ("IDE bridge") — message framing.
//
// Messages are JSON-RPC 2.0 framed like the Language Server Protocol: an ASCII header block
// ("Content-Length: <bytes>", other headers ignored) ended by an empty line, then exactly that many
// bytes of UTF-8 JSON.

using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Therion.Build.Mapiah.Bridge;

/// <summary>Reads and writes <c>Content-Length</c>-framed messages.</summary>
public static class BridgeFraming
{
    /// <summary>The largest body accepted (a selection or an overlay is a few kilobytes).</summary>
    public const int MaxBodyBytes = 16 * 1024 * 1024;

    /// <summary>The longest header block accepted before the empty line.</summary>
    public const int MaxHeaderBytes = 8 * 1024;

    /// <summary>The bytes of one framed message carrying <paramref name="body"/>.</summary>
    public static byte[] Frame(ReadOnlySpan<byte> body)
    {
        var header = Encoding.ASCII.GetBytes(
            "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
        var bytes = new byte[header.Length + body.Length];
        header.CopyTo(bytes, 0);
        body.CopyTo(bytes.AsSpan(header.Length));
        return bytes;
    }

    /// <summary>Writes one framed message and flushes the stream.</summary>
    public static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> body, CancellationToken ct = default)
    {
        var bytes = Frame(body.Span);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the next message body. Returns null at the end of the stream (the peer closed it between
    /// messages). Throws <see cref="InvalidDataException"/> for a malformed header, a missing or
    /// too large <c>Content-Length</c>, or a stream that ends inside a message.
    /// </summary>
    public static async Task<byte[]?> ReadAsync(Stream stream, CancellationToken ct = default)
    {
        int? length = null;
        int headerBytes = 0;
        var line = new StringBuilder();
        var one = new byte[1];
        bool any = false;

        while (true)
        {
            int n = await stream.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (n == 0)
            {
                if (!any) return null;
                throw new InvalidDataException("The stream ended inside a message header.");
            }
            any = true;
            if (++headerBytes > MaxHeaderBytes) throw new InvalidDataException("The message header is too long.");

            char c = (char)one[0];
            if (c == '\r') continue;
            if (c != '\n') { line.Append(c); continue; }

            if (line.Length == 0)
            {
                if (length is null) throw new InvalidDataException("The message has no Content-Length header.");
                break;
            }
            var text = line.ToString();
            line.Clear();
            int colon = text.IndexOf(':');
            if (colon <= 0) throw new InvalidDataException("Malformed message header: " + text);
            var name = text[..colon].Trim();
            if (!name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;   // other headers are ignored
            if (!int.TryParse(text[(colon + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var len) || len < 0)
                throw new InvalidDataException("Malformed Content-Length: " + text);
            if (len > MaxBodyBytes) throw new InvalidDataException("The message is too large.");
            length = len;
        }

        var body = new byte[length.Value];
        int read = 0;
        while (read < body.Length)
        {
            int n = await stream.ReadAsync(body.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) throw new InvalidDataException("The stream ended inside a message body.");
            read += n;
        }
        return body;
    }
}
