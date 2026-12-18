using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

public class EngineDriverTests
{
    // A Windows-looking root with an apostrophe, built from strings so the tests behave the same on every OS.
    private static readonly InstanceDirectoryLayout Layout = new(@"C:\Users\O'Brien\AppData\Local\KuraTako\instances\abc");

    private static string Config(DatabaseEngineType engine, DatabaseInstance? instance = null) =>
        string.Concat(EngineDriver.For(engine).GenerateConfig(instance ?? TestData.Instance(engine), Layout).Select(f => f.Content));

    private static string[] Lines(string content) => content.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    public static TheoryData<DatabaseEngineType> AllEngines() => new(Enum.GetValues<DatabaseEngineType>());

    [Theory]
    [MemberData(nameof(AllEngines))]
    public void EveryConfigBindsLoopbackOnly(DatabaseEngineType engine)
    {
        var config = Config(engine);
        Assert.Contains("127.0.0.1", config);
        Assert.DoesNotContain("0.0.0.0", config);
        Assert.DoesNotContain("0.0.0.0/0", config);
    }

    [Theory]
    [MemberData(nameof(AllEngines))]
    public void ConfigPathsUseForwardSlashes(DatabaseEngineType engine)
    {
        // Every config parser involved treats a backslash inside a quoted value as an escape.
        Assert.DoesNotContain('\\', Config(engine));
    }

    [Fact]
    public void MySqlConfigHasServerAndClientSections()
    {
        var lines = Lines(Config(DatabaseEngineType.MySql));
        Assert.Contains("[mysqld]", lines);
        Assert.Contains("bind-address = 127.0.0.1", lines);
        Assert.Contains("port = 13306", lines);
        Assert.Contains("datadir = \"C:/Users/O'Brien/AppData/Local/KuraTako/instances/abc/data\"", lines);
        Assert.Contains("[client]", lines);
    }

    [Theory]
    [InlineData("5.7.44", new[] { "default-authentication-plugin = mysql_native_password" })]
    [InlineData("8.0.40", new[] { "mysqlx = 0", "default-authentication-plugin = mysql_native_password" })]
    [InlineData("8.4.3", new[] { "mysqlx = 0", "mysql_native_password = ON" })]
    [InlineData("9.1.0", new[] { "mysqlx = 0" })]
    public void MySqlOptionsFollowTheServerSeries(string version, string[] expected)
    {
        Assert.Equal(expected, EngineDriver.MySqlVersionSpecificOptions(new SemanticVersion(version)));
        var lines = Lines(Config(DatabaseEngineType.MySql, TestData.Instance(DatabaseEngineType.MySql, version)));
        foreach (var option in expected) Assert.Contains(option, lines);
    }

    [Fact]
    public void MariaDbGetsNoMySqlOnlyOptions()
    {
        var config = Config(DatabaseEngineType.MariaDb, TestData.Instance(DatabaseEngineType.MariaDb, "11.4.10"));
        Assert.DoesNotContain("mysqlx", config);
        Assert.DoesNotContain("authentication", config);
    }

    [Fact]
    public void PostgresIncludesInitdbConfigThenOverrides()
    {
        var files = EngineDriver.For(DatabaseEngineType.PostgreSql).GenerateConfig(TestData.Instance(DatabaseEngineType.PostgreSql, "17.2"), Layout);
        Assert.Equal(2, files.Count);
        var conf = Lines(files[0].Content);
        // The apostrophe in the path is doubled inside the single-quoted value.
        Assert.Equal("include_if_exists = 'C:/Users/O''Brien/AppData/Local/KuraTako/instances/abc/data/postgresql.conf'", conf[1]);
        var include = Array.FindIndex(conf, l => l.StartsWith("include_if_exists", StringComparison.Ordinal));
        var listen = Array.IndexOf(conf, "listen_addresses = '127.0.0.1'");
        Assert.True(include >= 0 && listen > include, "overrides must follow the include");
        Assert.Contains("unix_socket_directories = ''", conf);

        var hba = Lines(files[1].Content).Where(l => !l.StartsWith('#')).ToList();
        Assert.All(hba, rule => Assert.True(rule.Contains("127.0.0.1/32", StringComparison.Ordinal) || rule.Contains("::1/128", StringComparison.Ordinal), rule));
        Assert.Equal(EngineDriver.PostgresHbaFile(Layout), files[1].Path);
    }

    [Fact]
    public void RedisPasswordCannotInjectConfigLines()
    {
        var options = new InstanceOptions { Password = "p\"a\\ss\nbind 0.0.0.0", EnableAof = false };
        var lines = Lines(Config(DatabaseEngineType.Redis, TestData.Instance(DatabaseEngineType.Redis, "7.4.1", options)));
        Assert.Contains("requirepass \"p\\\"a\\\\ssbind 0.0.0.0\"", lines);
        Assert.DoesNotContain("bind 0.0.0.0", lines);
        Assert.Contains("bind 127.0.0.1", lines);
        Assert.Contains("appendonly no", lines);
    }

    [Fact]
    public void RedisWithoutPasswordHasNoRequirepass()
    {
        Assert.DoesNotContain("requirepass", Config(DatabaseEngineType.Redis));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MongoReplicaSetIsOptional(bool replicaSet)
    {
        var instance = TestData.Instance(DatabaseEngineType.MongoDb, "8.0.4", new InstanceOptions { EnableReplicaSet = replicaSet });
        var lines = Lines(Config(DatabaseEngineType.MongoDb, instance));
        Assert.Contains("  bindIp: 127.0.0.1", lines);
        Assert.Equal(replicaSet, lines.Contains("  replSetName: \"rs0\""));
    }

    [Fact]
    public void LaunchCommandsPassConfigAsSeparateArguments()
    {
        var root = TestData.TempDirectory();
        var server = TestData.Touch(root, "server.exe");
        var layout = new InstanceDirectoryLayout(Path.Combine(root, "instance dir"));

        var mysql = EngineDriver.For(DatabaseEngineType.MySql).LaunchCommand(TestData.Instance(DatabaseEngineType.MySql, serverBinary: server), layout);
        Assert.Equal($"--defaults-file={layout.ConfigFile(DatabaseEngineType.MySql)}", mysql.Arguments[0]);
        Assert.Contains("--console", mysql.Arguments);

        var pg = EngineDriver.For(DatabaseEngineType.PostgreSql).LaunchCommand(TestData.Instance(DatabaseEngineType.PostgreSql, "17.2", serverBinary: server), layout);
        Assert.Equal(new[] { "-D", layout.DataDirectory }, pg.Arguments.Take(2));
        Assert.Contains("13306", pg.Arguments);

        var redis = EngineDriver.For(DatabaseEngineType.Redis).LaunchCommand(TestData.Instance(DatabaseEngineType.Redis, "7.4.1", serverBinary: server), layout);
        Assert.Equal(new[] { layout.ConfigFile(DatabaseEngineType.Redis) }, redis.Arguments);
        Assert.Equal(layout.DataDirectory, redis.WorkingDirectory);

        var memcached = EngineDriver.For(DatabaseEngineType.Memcached).LaunchCommand(
            TestData.Instance(DatabaseEngineType.Memcached, "1.6.8", new InstanceOptions { MemoryLimitMb = 1 }, serverBinary: server), layout);
        Assert.Equal(new[] { "-l", "127.0.0.1", "-p", "13306", "-m", "16", "-v" }, memcached.Arguments);
    }

    [Fact]
    public void LaunchWithoutServerBinaryFails()
    {
        var instance = TestData.Instance(DatabaseEngineType.MySql, serverBinary: Path.Combine(TestData.TempDirectory(), "missing.exe"));
        var e = Assert.Throws<EngineException>(() => EngineDriver.For(DatabaseEngineType.MySql).LaunchCommand(instance, Layout));
        Assert.Equal(EngineErrorKind.BinaryNotFound, e.Kind);
    }

    [Fact]
    public void InitializationCommandsPerEngine()
    {
        var root = TestData.TempDirectory();
        var bin = Path.Combine(root, "bin");
        var layout = new InstanceDirectoryLayout(Path.Combine(root, "instance"));

        var mysqld = TestData.Touch(bin, "mysqld.exe");
        var mysql = EngineDriver.For(DatabaseEngineType.MySql).InitializeCommand(TestData.Instance(DatabaseEngineType.MySql, root: root, serverBinary: mysqld), layout)!;
        Assert.Equal("--no-defaults", mysql.Arguments[0]);
        Assert.Contains("--initialize-insecure", mysql.Arguments);

        // MariaDB on Windows initializes with mariadb-install-db.exe, which must be next to the server.
        var mariadbd = TestData.Touch(bin, "mariadbd.exe");
        var mariaInstance = TestData.Instance(DatabaseEngineType.MariaDb, "11.4.10", root: root, serverBinary: mariadbd);
        var missing = Assert.Throws<EngineException>(() => EngineDriver.For(DatabaseEngineType.MariaDb).InitializeCommand(mariaInstance, layout));
        Assert.Equal(EngineErrorKind.BinaryNotFound, missing.Kind);
        var installer = TestData.Touch(bin, "mariadb-install-db.exe");
        var maria = EngineDriver.For(DatabaseEngineType.MariaDb).InitializeCommand(mariaInstance, layout)!;
        Assert.Equal(installer, maria.ExecutablePath);
        Assert.Equal(new[] { $"--datadir={layout.DataDirectory}", "--port=13306" }, maria.Arguments);

        var postgres = TestData.Touch(bin, "postgres.exe");
        var initdb = TestData.Touch(bin, "initdb.exe");
        var pg = EngineDriver.For(DatabaseEngineType.PostgreSql).InitializeCommand(
            TestData.Instance(DatabaseEngineType.PostgreSql, "17.2", root: root, serverBinary: postgres), layout)!;
        Assert.Equal(initdb, pg.ExecutablePath);
        Assert.Contains("--auth=trust", pg.Arguments);
        Assert.Contains("--no-locale", pg.Arguments);
        Assert.Equal("postgres", pg.Arguments[pg.Arguments.ToList().IndexOf("-U") + 1]);

        Assert.Null(EngineDriver.For(DatabaseEngineType.Redis).InitializeCommand(TestData.Instance(DatabaseEngineType.Redis), layout));
    }

    [Fact]
    public void IsInitializedChecksEngineMarkers()
    {
        var layout = new InstanceDirectoryLayout(TestData.TempDirectory());
        Assert.False(EngineDriver.For(DatabaseEngineType.MySql).IsInitialized(layout));
        Assert.False(EngineDriver.For(DatabaseEngineType.PostgreSql).IsInitialized(layout));
        Directory.CreateDirectory(Path.Combine(layout.DataDirectory, "mysql"));
        TestData.Touch(layout.DataDirectory, "PG_VERSION");
        Assert.True(EngineDriver.For(DatabaseEngineType.MySql).IsInitialized(layout));
        Assert.True(EngineDriver.For(DatabaseEngineType.PostgreSql).IsInitialized(layout));
        Assert.True(EngineDriver.For(DatabaseEngineType.Redis).IsInitialized(layout));
    }

    [Fact]
    public void SiblingBinariesAreFoundInBinOrScripts()
    {
        var root = TestData.TempDirectory();
        var server = Path.Combine(root, "bin", "mariadbd.exe");
        Assert.Null(EngineDriver.ResolveSiblingBinary(["mariadb-install-db.exe"], server));
        var script = TestData.Touch(Path.Combine(root, "scripts"), "mysql_install_db.exe");
        Assert.Equal(script, EngineDriver.ResolveSiblingBinary(["mariadb-install-db.exe", "mysql_install_db.exe"], server));
        var preferred = TestData.Touch(Path.Combine(root, "bin"), "mariadb-install-db.exe");
        Assert.Equal(preferred, EngineDriver.ResolveSiblingBinary(["mariadb-install-db.exe", "mysql_install_db.exe"], server));
    }

    [Theory]
    [InlineData(DatabaseEngineType.MySql, null, null, "mysql://root@127.0.0.1:13306")]
    [InlineData(DatabaseEngineType.MariaDb, "app user", "p@ss:w/rd", "mysql://app%20user:p%40ss%3Aw%2Frd@127.0.0.1:13306")]
    [InlineData(DatabaseEngineType.PostgreSql, null, null, "postgresql://postgres@127.0.0.1:13306/postgres")]
    [InlineData(DatabaseEngineType.Redis, null, "s3cret#1", "redis://:s3cret%231@127.0.0.1:13306")]
    [InlineData(DatabaseEngineType.Valkey, null, null, "redis://127.0.0.1:13306")]
    [InlineData(DatabaseEngineType.Memcached, null, null, "memcached://127.0.0.1:13306")]
    public void ConnectionUrlsEncodeCredentials(DatabaseEngineType engine, string? user, string? password, string expected)
    {
        var instance = TestData.Instance(engine, options: new InstanceOptions { Username = user, Password = password });
        Assert.Equal(expected, EngineDriver.For(engine).ConnectionUrl(instance));
    }

    [Fact]
    public void MongoUrlNamesTheReplicaSet()
    {
        var instance = TestData.Instance(DatabaseEngineType.MongoDb, "8.0.4", new InstanceOptions { EnableReplicaSet = true });
        Assert.Equal("mongodb://127.0.0.1:13306/?replicaSet=rs0&directConnection=true", EngineDriver.For(DatabaseEngineType.MongoDb).ConnectionUrl(instance));
    }

    [Fact]
    public void CliCommandsQuoteForPowerShell()
    {
        var root = TestData.TempDirectory();
        var client = TestData.Touch(Path.Combine(root, "it's here"), "mysql.exe");
        var mysql = TestData.Instance(DatabaseEngineType.MySql, clientBinary: client, options: new InstanceOptions { Username = "a'b; rm" });
        Assert.Equal($"& '{client.Replace("'", "''")}' -h 127.0.0.1 -P 13306 -u 'a''b; rm'", EngineDriver.For(DatabaseEngineType.MySql).CliCommand(mysql));

        // The Redis password goes through REDISCLI_AUTH, never -a, so it does not show up in the process list.
        var redisCli = TestData.Touch(root, "redis-cli.exe");
        var redis = TestData.Instance(DatabaseEngineType.Redis, "7.4.1", new InstanceOptions { Password = "$(calc)'x" }, clientBinary: redisCli);
        var command = EngineDriver.For(DatabaseEngineType.Redis).CliCommand(redis)!;
        Assert.StartsWith("$env:REDISCLI_AUTH = '$(calc)''x'; & '", command);
        Assert.DoesNotContain(" -a ", command);

        Assert.Null(EngineDriver.For(DatabaseEngineType.Memcached).CliCommand(TestData.Instance(DatabaseEngineType.Memcached)));
    }

    [Fact]
    public void QuotingHelpers()
    {
        Assert.Equal("C:/a b/c", EngineDriver.ConfigPath("C:\\a b\\c\r\n"));
        Assert.Equal("it''s \\\\x", EngineDriver.PostgresQuote("it's \\x"));
    }
}
