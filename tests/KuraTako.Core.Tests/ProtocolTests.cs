using System.Net;
using System.Net.Sockets;
using System.Text;
using KuraTako.Core.Protocols;

namespace KuraTako.Core.Tests;

public class ProtocolTests
{
    [Fact]
    public void RespEncodesByteLengths()
    {
        var bytes = RespClient.Encode(["SET", "k", "中"]);
        Assert.Equal("*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$3\r\n中\r\n", Encoding.UTF8.GetString(bytes));
    }

    [Theory]
    [InlineData("+PONG\r\n", RespReplyKind.Simple, "PONG")]
    [InlineData("-NOAUTH Authentication required.\r\n", RespReplyKind.Error, "NOAUTH Authentication required.")]
    [InlineData(":42\r\n", RespReplyKind.Integer, "42")]
    [InlineData("$3\r\n中\r\n", RespReplyKind.Bulk, "中")]
    [InlineData("$-1\r\n", RespReplyKind.Null, "")]
    [InlineData("*-1\r\n", RespReplyKind.Null, "-1")]
    [InlineData("", RespReplyKind.Closed, "")]
    public async Task RespReadsReplies(string wire, RespReplyKind kind, string text)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(wire));
        var reply = await RespClient.ReadReplyAsync(stream, TestContext.Current.CancellationToken);
        Assert.Equal(kind, reply.Kind);
        Assert.Equal(text, reply.Text);
    }

    [Fact]
    public async Task RespAuthenticatesBeforeTheCommand()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var ct = TestContext.Current.CancellationToken;

        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptSocketAsync(ct);
            var received = new StringBuilder();
            var buffer = new byte[1024];
            var auth = await ReadCommand();
            await socket.SendAsync(Encoding.UTF8.GetBytes(auth.Contains("AUTH") ? "+OK\r\n" : "-ERR\r\n"), ct);
            var command = await ReadCommand();
            // A successful SHUTDOWN closes the connection without a reply.
            if (!command.Contains("SHUTDOWN")) await socket.SendAsync(Encoding.UTF8.GetBytes("+PONG\r\n"), ct);
            return received.ToString();

            async Task<string> ReadCommand()
            {
                var n = await socket.ReceiveAsync(buffer, ct);
                var text = Encoding.UTF8.GetString(buffer, 0, n);
                received.Append(text);
                return text;
            }
        }, ct);

        var reply = await RespClient.SendAsync(port, "p@ss", ["PING"], cancellationToken: ct);
        Assert.Equal(new RespReply(RespReplyKind.Simple, "PONG"), reply);
        Assert.Equal("*2\r\n$4\r\nAUTH\r\n$4\r\np@ss\r\n*1\r\n$4\r\nPING\r\n", await server);

        server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptSocketAsync(ct);
            var buffer = new byte[1024];
            await socket.ReceiveAsync(buffer, ct);
            return string.Empty;
        }, ct);
        Assert.Equal(RespReplyKind.Closed, (await RespClient.SendAsync(port, null, ["SHUTDOWN"], cancellationToken: ct)).Kind);
        await server;
    }

    [Fact]
    public void BsonMatchesTheSpecBytes()
    {
        // {"a": 1} from the BSON specification examples.
        Assert.Equal(new byte[] { 0x0C, 0, 0, 0, 0x10, (byte)'a', 0, 1, 0, 0, 0, 0 }, Bson.Serialize(new BsonDocument { { "a", 1 } }));
    }

    [Fact]
    public void BsonRoundTripsSupportedTypes()
    {
        var doc = new BsonDocument
        {
            { "ping", 1 },
            { "$db", "admin" },
            { "text", "中文" },
            { "flag", true },
            { "big", 5_000_000_000L },
            { "ratio", 1.5 },
            { "nothing", null },
            { "sub", new BsonDocument { { "x", 2 } } },
            { "list", new List<object?> { 1, "two" } },
        };
        var back = Bson.Deserialize(Bson.Serialize(doc));

        Assert.Equal(doc.Select(kv => kv.Key), back.Select(kv => kv.Key));
        Assert.Equal(1, back["ping"]);
        Assert.Equal("中文", back["text"]);
        Assert.True(Assert.IsType<bool>(back["flag"]));
        Assert.Equal(5_000_000_000L, back["big"]);
        Assert.Equal(1.5, back["ratio"]);
        Assert.Null(back["nothing"]);
        Assert.Equal(2, Assert.IsType<BsonDocument>(back["sub"])["x"]);
        Assert.Equal(new object?[] { 1, "two" }, Assert.IsType<List<object?>>(back["list"]));
    }

    [Fact]
    public void BsonRejectsTruncatedDocuments()
    {
        Assert.Throws<FormatException>(() => Bson.Deserialize(new byte[] { 0x0C, 0, 0, 0, 0x10 }));
    }

    [Fact]
    public void OpMsgRoundTrips()
    {
        var command = new BsonDocument { { "shutdown", 1 }, { "force", true }, { "$db", "admin" } };
        var message = MongoWireClient.EncodeOpMsg(command, requestId: 7);

        Assert.Equal(message.Length, BitConverter.ToInt32(message, 0));
        Assert.Equal(7, BitConverter.ToInt32(message, 4));
        Assert.Equal(2013, BitConverter.ToInt32(message, 12));
        Assert.Equal(0, message[20]);
        var decoded = MongoWireClient.DecodeOpMsg(message);
        Assert.Equal("admin", decoded["$db"]);

        message[12] = 0xD4; // OP_QUERY (2004)
        message[13] = 0x07;
        Assert.Throws<FormatException>(() => MongoWireClient.DecodeOpMsg(message));
    }

    [Fact]
    public void OkAcceptsEveryNumericForm()
    {
        Assert.True(MongoWireClient.IsOk(new BsonDocument { { "ok", 1.0 } }));
        Assert.True(MongoWireClient.IsOk(new BsonDocument { { "ok", 1 } }));
        Assert.False(MongoWireClient.IsOk(new BsonDocument { { "ok", 0.0 }, { "errmsg", "x" } }));
        Assert.False(MongoWireClient.IsOk(new BsonDocument()));
        Assert.False(MongoWireClient.IsOk(null));
    }
}
