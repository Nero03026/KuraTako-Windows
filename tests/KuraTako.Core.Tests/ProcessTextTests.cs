using System.Text;
using KuraTako.Core.Processes;

namespace KuraTako.Core.Tests;

public class ProcessTextTests
{
    [Fact]
    public void DecodesUtf8AndStripsCarriageReturn()
    {
        Assert.Equal("找不到指定的模組。", ConsoleText.DecodeLine(Encoding.UTF8.GetBytes("找不到指定的模組。\r")));
    }

    [Fact]
    public void FallsBackToAnsiForInvalidUtf8()
    {
        // Big5 "中文": not valid UTF-8, as Windows system messages are under a CP950 locale.
        byte[] big5 = [0xA4, 0xA4, 0xA4, 0xE5];
        Assert.Equal(ConsoleText.Ansi.GetString(big5), ConsoleText.DecodeLine(big5));
    }

    [Fact]
    public void StripsAnsiEscapes()
    {
        Assert.Equal("[OK] ready", ConsoleText.DecodeLine(Encoding.UTF8.GetBytes("\u001b[32m[OK]\u001b[0m ready")));
    }

    [Theory]
    [InlineData(8192)]
    [InlineData(6)]
    [InlineData(1)]
    public async Task PumpSplitsLinesAcrossReads(int chunk)
    {
        var bytes = Encoding.UTF8.GetBytes("first\r\nsecond\n\n中文\r\nlast");
        var lines = new List<string>();
        await ConsoleText.PumpLinesAsync(new ChunkedStream(bytes, chunk), lines.Add, TestContext.Current.CancellationToken);
        Assert.Equal(["first", "second", "中文", "last"], lines);
    }

    [Theory]
    [InlineData(8192)]
    [InlineData(4)]
    [InlineData(1)]
    public async Task PumpTreatsLoneCarriageReturnAsLineEnd(int chunk)
    {
        var lines = new List<string>();
        await ConsoleText.PumpLinesAsync(new ChunkedStream(Encoding.UTF8.GetBytes("10%\r20%\r100%\n"), chunk), lines.Add, TestContext.Current.CancellationToken);
        Assert.Equal(["10%", "20%", "100%"], lines);
    }

    [Fact]
    public void RingBufferKeepsTheNewestItems()
    {
        var buffer = new RingBuffer<int>(3);
        buffer.AddRange([1, 2, 3, 4, 5]);
        Assert.Equal(3, buffer.Count);
        Assert.Equal([3, 4, 5], buffer.ToList());
        buffer.Clear();
        Assert.Empty(buffer.ToList());
        buffer.Add(9);
        Assert.Equal([9], buffer.ToList());
    }

    [Fact]
    public void DisplayTextQuotesOnlyWhenNeeded()
    {
        var spec = new CommandSpec(@"C:\Program Files\db\mysqld.exe", ["--console", "--datadir=C:\\a b", "say \"hi\"", ""]);
        Assert.Equal("\"C:\\Program Files\\db\\mysqld.exe\" --console \"--datadir=C:\\a b\" \"say \\\"hi\\\"\" \"\"", spec.DisplayText);
    }

    [Fact]
    public void ErrorSummaryFindsTheMarkerBehindLogPrefixes()
    {
        const string initdb = """
            The files belonging to this database system will be owned by user "Nero".
            creating configuration files ... ok
            2026-12-18 10:43:23.485 GMT [50976] FATAL:  could not open directory "C:/pgsql/share/timezonesets": No such file or directory
            2026-12-18 10:43:23.485 GMT [50976] HINT:  This may indicate an incomplete PostgreSQL installation.
            child process exited with exit code 1
            """;
        Assert.Equal("FATAL:  could not open directory \"C:/pgsql/share/timezonesets\": No such file or directory HINT:  This may indicate an incomplete PostgreSQL installation.",
            ProcessRunner.SummarizeErrorOutput(initdb));

        Assert.Equal("[ERROR] [MY-010457] [Server] --initialize specified but the data directory has files in it. Aborting.",
            ProcessRunner.SummarizeErrorOutput("2026-12-18T10:00:00Z 0 [System] starting\n2026-12-18T10:00:00Z 0 [ERROR] [MY-010457] [Server] --initialize specified but the data directory has files in it. Aborting."));
        Assert.Equal("error: directory \"D:/data\" exists but is not empty", ProcessRunner.SummarizeErrorOutput("initdb: error: directory \"D:/data\" exists but is not empty"));
        Assert.Equal("b | c | d", ProcessRunner.SummarizeErrorOutput("a\nb\r\n\nc\nd\n"));
    }

    /// <summary>Returns at most <c>chunk</c> bytes per read, to exercise line splitting across buffer boundaries.</summary>
    private sealed class ChunkedStream(byte[] data, int chunk) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(Math.Min(count, chunk), data.Length - _position);
            Array.Copy(data, _position, buffer, offset, n);
            _position += n;
            return n;
        }
    }
}
