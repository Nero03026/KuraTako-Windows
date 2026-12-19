using KuraTako.Core.Engines;
using KuraTako.Core.Models;

namespace KuraTako.Core.Tests;

public class DatabaseClientsTests
{
    [Fact]
    public void OffersTheClientsThatSupportTheEngine()
    {
        Assert.Equal(["heidisql", "dbeaver"], DatabaseClients.For(DatabaseEngineType.MariaDb).Select(c => c.Id));
        Assert.Equal(["heidisql", "dbeaver"], DatabaseClients.For(DatabaseEngineType.PostgreSql).Select(c => c.Id));
        Assert.Empty(DatabaseClients.For(DatabaseEngineType.Redis));
        Assert.Empty(DatabaseClients.For(DatabaseEngineType.MongoDb));
        Assert.Same(DatabaseClients.DBeaver, DatabaseClients.ById("DBeaver"));
        Assert.Null(DatabaseClients.ById("tableplus"));
        Assert.Throws<ArgumentException>(() => DatabaseClients.Command(DatabaseClients.HeidiSql, "heidisql.exe", TestData.Instance(DatabaseEngineType.Redis)));
    }

    [Fact]
    public void HeidiSqlGetsQuotedLongSwitches()
    {
        var mysql = DatabaseClients.Command(DatabaseClients.HeidiSql, @"C:\HeidiSQL\heidisql.exe", TestData.Instance(DatabaseEngineType.MySql));
        Assert.Equal(@"C:\HeidiSQL\heidisql.exe", mysql.ExecutablePath);
        Assert.Empty(mysql.Arguments);
        // No password: an empty "" would be taken as the two quote characters.
        Assert.Equal("--nettype=0 --host=\"127.0.0.1\" --port=13306 --user=\"root\"", mysql.CommandLine);
        Assert.False(mysql.PasswordLeftOut);

        var postgres = DatabaseClients.Command(DatabaseClients.HeidiSql, "heidisql.exe",
            TestData.Instance(DatabaseEngineType.PostgreSql, options: new InstanceOptions { Username = "amy", Password = "s3cret!" }));
        Assert.Equal("--nettype=8 --host=\"127.0.0.1\" --port=13306 --user=\"amy\" --password=\"s3cret!\" --databases=\"postgres\"", postgres.CommandLine);
    }

    [Theory]
    [InlineData("two words")]
    [InlineData("say\"hi\"")]
    [InlineData("-dash")]
    [InlineData("x --host=\"evil\"")]
    public void HeidiSqlLeavesOutAPasswordItWouldMisread(string password)
    {
        var command = DatabaseClients.Command(DatabaseClients.HeidiSql, "heidisql.exe",
            TestData.Instance(DatabaseEngineType.MariaDb, options: new InstanceOptions { Password = password }));
        Assert.True(command.PasswordLeftOut);
        Assert.DoesNotContain("--password", command.CommandLine);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(command.CommandLine!, "--host="));
    }

    [Fact]
    public void DBeaverGetsOneConnectionArgument()
    {
        var instance = TestData.Instance(DatabaseEngineType.MariaDb, options: new InstanceOptions { Password = "p w" }) with { Name = "店|鋪=1" };
        var command = DatabaseClients.Command(DatabaseClients.DBeaver, @"C:\Program Files\DBeaver\dbeaver.exe", instance);
        Assert.Null(command.CommandLine);
        Assert.Equal(["-con", "driver=mariaDB|host=127.0.0.1|port=13306|user=root|password=p w|savePassword=true|name=KuraTako · 店 鋪 1|connect=true"], command.Arguments);

        // DBeaver's "postgresql" is its old driver; the current one is postgres-jdbc.
        var postgres = DatabaseClients.Command(DatabaseClients.DBeaver, "dbeaver.exe", TestData.Instance(DatabaseEngineType.PostgreSql));
        Assert.StartsWith("driver=postgres-jdbc|host=127.0.0.1|port=13306|database=postgres|user=postgres|savePassword=true|", postgres.Arguments[1]);
        Assert.StartsWith("driver=mysql8|", DatabaseClients.Command(DatabaseClients.DBeaver, "dbeaver.exe", TestData.Instance(DatabaseEngineType.MySql)).Arguments[1]);

        foreach (var password in new[] { "a|b", "a=b" })
        {
            var leftOut = DatabaseClients.Command(DatabaseClients.DBeaver, "dbeaver.exe",
                TestData.Instance(DatabaseEngineType.MySql, options: new InstanceOptions { Password = password }));
            Assert.True(leftOut.PasswordLeftOut);
            Assert.DoesNotContain("password", leftOut.Arguments[1], StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void FindsTheChosenPathFirstThenTheUsualFolders()
    {
        var programFiles = TestData.TempDirectory();
        var scoop = TestData.TempDirectory();
        var candidates = DatabaseClients.Candidates(DatabaseClients.HeidiSql, [programFiles], [scoop]).ToList();
        Assert.Equal([Path.Combine(programFiles, "HeidiSQL", "heidisql.exe"), Path.Combine(scoop, "apps", "heidisql", "current", "heidisql.exe")], candidates);

        Assert.Null(DatabaseClients.Find(null, candidates));
        var fromScoop = TestData.Touch(scoop, Path.Combine("apps", "heidisql", "current", "heidisql.exe"));
        Assert.Equal(fromScoop, DatabaseClients.Find(Path.Combine(programFiles, "gone.exe"), candidates));
        var chosen = TestData.Touch(programFiles, "portable.exe");
        Assert.Equal(chosen, DatabaseClients.Find(chosen, candidates));
        Assert.Equal(fromScoop, DatabaseClients.Find("heidisql.exe", candidates));
    }
}
