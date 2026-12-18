using System.Text;
using System.Text.Unicode;

namespace KuraTako.Core.Processes;

/// <summary>
/// Decodes child-process output line by line. Windows servers mix encodings in one stream: their own messages
/// are UTF-8 (or ASCII), but OS error text from FormatMessage is in the ANSI code page (CP950 on Traditional
/// Chinese Windows). Each line is decoded as UTF-8 if it is valid UTF-8, otherwise with the ANSI code page.
/// </summary>
public static class ConsoleText
{
    private static readonly Lazy<Encoding> AnsiEncoding = new(CreateAnsiEncoding);

    public static Encoding Ansi => AnsiEncoding.Value;

    public static string DecodeLine(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 0 && bytes[^1] == '\r') bytes = bytes[..^1];
        var text = Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : Ansi.GetString(bytes);
        return AnsiText.Strip(text);
    }

    /// <summary>
    /// Reads <paramref name="stream"/> to EOF and calls <paramref name="onLine"/> for every line
    /// (split on LF; a lone CR from progress output also ends a line).
    /// </summary>
    public static async Task PumpLinesAsync(Stream stream, Action<string> onLine, CancellationToken cancellationToken = default)
    {
        var buffer = new byte[8192];
        var pending = new MemoryStream();
        var afterCr = false; // the previous byte was a CR, so an LF now is the second half of CRLF
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                var start = 0;
                for (var i = 0; i < read; i++)
                {
                    var b = buffer[i];
                    if (b is not (byte)'\n' and not (byte)'\r')
                    {
                        afterCr = false;
                        continue;
                    }
                    pending.Write(buffer, start, i - start);
                    start = i + 1;
                    if (b == '\n' && afterCr)
                    {
                        afterCr = false;
                        continue;
                    }
                    Emit(pending, onLine);
                    afterCr = b == '\r';
                }
                pending.Write(buffer, start, read - start);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        Emit(pending, onLine);
    }

    private static void Emit(MemoryStream pending, Action<string> onLine)
    {
        if (pending.Length == 0) return;
        var line = DecodeLine(pending.GetBuffer().AsSpan(0, (int)pending.Length));
        pending.SetLength(0);
        if (line.Length > 0) onLine(line);
    }

    private static Encoding CreateAnsiEncoding()
    {
        try
        {
            // With the code pages provider registered, code page 0 means the OS's active ANSI code page on Windows.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var encoding = Encoding.GetEncoding(0);
            return encoding.CodePage == Encoding.UTF8.CodePage ? Encoding.Latin1 : encoding;
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException)
        {
            return Encoding.Latin1;
        }
    }
}
