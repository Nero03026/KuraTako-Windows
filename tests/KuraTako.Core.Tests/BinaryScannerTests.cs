using System.Diagnostics;
using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

public class BinaryScannerTests
{
    [Theory]
    [InlineData(@"D:\laragon\bin\mysql\mysql-8.4.3-winx64\bin\mysqld.exe  Ver 8.4.3 for Win64 on x86_64 (MySQL Community Server - GPL)", "8.4.3")]
    [InlineData(@"C:\tools\mysql-9.1.0\bin\mysqld.exe  Ver 8.4.3 for Win64", "8.4.3")]
    [InlineData("mysqld  Ver 11.4.10-MariaDB for Win64 on AMD64 (mariadb.org binary distribution)", "11.4.10")]
    [InlineData("postgres (PostgreSQL) 17.2", "17.2")]
    [InlineData("Redis server v=5.0.14.1 sha=ec77f72d:0 malloc=jemalloc-5.2.1-redis bits=64 build=5627b8177c9289c", "5.0.14.1")]
    [InlineData("db version v8.0.4\nBuild Info: {\n  \"version\": \"8.0.4\"\n}", "8.0.4")]
    [InlineData("memcached 1.6.8", "1.6.8")]
    [InlineData("no version here", null)]
    public void ExtractsVersionFromBanner(string output, string? expected)
    {
        Assert.Equal(expected, BinaryScanner.ExtractVersion(output));
    }

    [Theory]
    [InlineData("redis-x64-5.0.14.1", "5.0.14.1")]
    [InlineData("memcached-1.6.8-win64-mingw", "1.6.8")]
    [InlineData("pgsql17", "17")]
    [InlineData("mysql", "0.0.0")]
    public void FallsBackToFolderName(string folder, string expected)
    {
        Assert.Equal(expected, BinaryScanner.FallbackVersion(Path.Combine(TestData.TempDirectory(), folder)));
    }

    [Theory]
    [InlineData("mysql", DatabaseEngineType.MySql)]
    [InlineData("mysql-lts", DatabaseEngineType.MySql)]
    [InlineData("mysql57", DatabaseEngineType.MySql)]
    [InlineData("MariaDB103", DatabaseEngineType.MariaDb)]
    [InlineData("postgresql16", DatabaseEngineType.PostgreSql)]
    [InlineData("mongodb-rc", DatabaseEngineType.MongoDb)]
    [InlineData("redis", DatabaseEngineType.Redis)]
    [InlineData("valkey", DatabaseEngineType.Valkey)]
    [InlineData("memcached", DatabaseEngineType.Memcached)]
    [InlineData("mysql-workbench", null)]
    [InlineData("mysqlsh", null)]
    [InlineData("mariadb-connector-odbc", null)]
    [InlineData("mongosh", null)]
    [InlineData("mongodb-compass", null)]
    [InlineData("mongodb-database-tools", null)]
    [InlineData("redis-desktop-manager", null)]
    [InlineData("postgresql-odbc", null)]
    public void MatchesScoopAppNames(string app, DatabaseEngineType? expected)
    {
        Assert.Equal(expected, DatabaseEngineTypeExtensions.MatchScoopApp(app));
    }

    [Fact]
    public void ScoopCatalogServerPackagesAreRecognized()
    {
        // Every catalog package except client tools must be picked up by the scanner after installing it.
        foreach (var package in ScoopCatalog.All.Where(p => p.Name != "mongosh"))
            Assert.Equal(package.Engine, DatabaseEngineTypeExtensions.MatchScoopApp(package.Name));
        Assert.All(ScoopCatalog.All, p => Assert.Contains($"scoop install ", p.InstallCommand));
        Assert.Equal("scoop bucket add versions; scoop install versions/mysql57", ScoopCatalog.All.Single(p => p.Name == "mysql57").InstallCommand);
    }

    [Fact]
    public void ScansScoopAppsWithManifestVersion()
    {
        var scoop = TestData.TempDirectory();
        var pg = Path.Combine(scoop, "apps", "postgresql16", "current");
        TestData.Touch(pg, @"bin\postgres.exe");
        TestData.Touch(pg, @"bin\psql.exe");
        File.WriteAllText(Path.Combine(pg, "manifest.json"), """{ "version": "16.6", "description": "PostgreSQL" }""");
        TestData.Touch(Path.Combine(scoop, "apps", "mysql-workbench", "current"), @"bin\mysqld.exe"); // not a server package
        Directory.CreateDirectory(Path.Combine(scoop, "apps", "redis", "current")); // no executable
        Directory.CreateDirectory(Path.Combine(scoop, "apps", "memcached")); // no current
        var failed = Path.Combine(scoop, "apps", "mariadb", "current"); // install failed before Scoop saved the manifest
        TestData.Touch(failed, @"bin\mariadbd.exe");

        var binary = Assert.Single(new BinaryScanner(new StoragePaths(TestData.TempDirectory())).ScanScoop(scoop));
        Assert.Equal(DatabaseEngineType.PostgreSql, binary.Engine);
        Assert.Equal("16.6", binary.Version);
        Assert.Equal(BinarySource.Scoop, binary.Source);
        Assert.Equal("postgresql16", binary.PackageName);
        Assert.Equal(Path.Combine(pg, @"bin\psql.exe"), binary.ClientBinaryPath);
    }

    [Fact]
    public async Task PicksUpAScoopInstallOnceScoopHasFinishedIt()
    {
        var scoop = TestData.TempDirectory();
        var scanner = new BinaryScanner(new StoragePaths(TestData.TempDirectory()));
        var current = Path.Combine(scoop, "apps", "mariadb", "current");
        TestData.Touch(current, @"bin\mariadbd.exe");
        Assert.Empty(await scanner.ScanAsync([scoop], [], TestContext.Current.CancellationToken));

        // Finishing (or repairing) an install writes inside apps\mariadb only, so the apps folder's own time stays the same.
        var appsTime = Directory.GetLastWriteTimeUtc(Path.Combine(scoop, "apps"));
        File.WriteAllText(Path.Combine(current, "scoop-manifest.json"), """{ "version": "13.1.2" }""");
        Directory.SetLastWriteTimeUtc(Path.Combine(scoop, "apps"), appsTime);
        var binary = Assert.Single(await scanner.ScanAsync([scoop], [], TestContext.Current.CancellationToken));
        Assert.Equal("13.1.2", binary.Version);
        Assert.Equal("mariadb", binary.PackageName);
    }

    [Fact]
    public void ResolvesScoopCurrentLinkToTheVersionedDirectory()
    {
        var scoop = TestData.TempDirectory();
        var app = Path.Combine(scoop, "apps", "mariadb");
        var versioned = Path.Combine(app, "11.4.10");
        TestData.Touch(versioned, @"bin\mariadbd.exe");
        File.WriteAllText(Path.Combine(versioned, "manifest.json"), """{ "version": "11.4.10" }""");
        if (!TryCreateDirectoryLink(Path.Combine(app, "current"), versioned))
            Assert.Skip("Cannot create a directory junction or symbolic link here.");

        var binary = Assert.Single(new BinaryScanner(new StoragePaths(TestData.TempDirectory())).ScanScoop(scoop));
        Assert.Equal(Path.GetFullPath(versioned), Path.GetFullPath(binary.RootDirectory));
        Assert.StartsWith(Path.GetFullPath(versioned), binary.ServerBinaryPath);
    }

    [Fact]
    public void ScansManagedDownloads()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        TestData.Touch(Path.Combine(paths.BinDirectory, "mysql", "8.4.3"), @"bin\mysqld.exe");
        Directory.CreateDirectory(Path.Combine(paths.BinDirectory, "mysql", "9.0.0")); // incomplete download

        var binary = Assert.Single(new BinaryScanner(paths).ScanManaged());
        Assert.Equal(DatabaseEngineType.MySql, binary.Engine);
        Assert.Equal("8.4.3", binary.Version);
        Assert.Equal(BinarySource.ManagedDownload, binary.Source);
    }

    [Fact]
    public async Task DetectsCustomFoldersWithoutRunnableBinaries()
    {
        var scanner = new BinaryScanner(new StoragePaths(TestData.TempDirectory()));

        // Picking the bin folder detects from its parent; the version comes from the folder name here.
        var pg = Path.Combine(TestData.TempDirectory(), "pgsql-17.2");
        TestData.Touch(pg, @"bin\postgres.exe");
        var postgres = Assert.Single(await scanner.DetectAsync(Path.Combine(pg, "bin"), TestContext.Current.CancellationToken));
        Assert.Equal(DatabaseEngineType.PostgreSql, postgres.Engine);
        Assert.Equal("17.2", postgres.Version);
        Assert.Equal(pg, postgres.RootDirectory);

        var maria = Path.Combine(TestData.TempDirectory(), "mariadb-11.4.10-winx64");
        TestData.Touch(maria, @"bin\mariadbd.exe");
        TestData.Touch(maria, @"bin\mysqld.exe");
        var mariaDb = Assert.Single(await scanner.DetectAsync(maria, TestContext.Current.CancellationToken));
        Assert.Equal(DatabaseEngineType.MariaDb, mariaDb.Engine);
        Assert.Equal("11.4.10", mariaDb.Version);

        var mysql = Path.Combine(TestData.TempDirectory(), "mysql-8.4.3-winx64");
        TestData.Touch(mysql, @"bin\mysqld.exe");
        Assert.Equal(DatabaseEngineType.MySql, Assert.Single(await scanner.DetectAsync(mysql, TestContext.Current.CancellationToken)).Engine);

        // A folder with both servers is Valkey (which ships redis-* compatibility names).
        var valkey = Path.Combine(TestData.TempDirectory(), "valkey-8.0.1");
        TestData.Touch(valkey, "valkey-server.exe");
        TestData.Touch(valkey, "redis-server.exe");
        Assert.Equal(DatabaseEngineType.Valkey, Assert.Single(await scanner.DetectAsync(valkey, TestContext.Current.CancellationToken)).Engine);

        Assert.Empty(await scanner.DetectAsync(TestData.TempDirectory(), TestContext.Current.CancellationToken));
        Assert.Empty(await scanner.DetectAsync(Path.Combine(TestData.TempDirectory(), "missing"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void FindsStandaloneMongoshInScoopThenPath()
    {
        var scoop = TestData.TempDirectory();
        var onPath = TestData.TempDirectory();
        var pathClient = TestData.Touch(onPath, "mongosh.exe");
        var path = string.Join(Path.PathSeparator, ["relative\\dir", $"\"{onPath}\"", ""]);

        Assert.Equal(pathClient, StandaloneClients.Find(DatabaseEngineType.MongoDb, [scoop], path));
        var mongosh = Path.Combine(scoop, "apps", "mongosh", "current");
        var scoopClient = TestData.Touch(Path.Combine(mongosh, "bin"), "mongosh.exe");
        Assert.Equal(pathClient, StandaloneClients.Find(DatabaseEngineType.MongoDb, [scoop], path)); // install not finished
        File.WriteAllText(Path.Combine(mongosh, "scoop-manifest.json"), """{ "version": "2.5.0" }""");
        Assert.Equal(scoopClient, StandaloneClients.Find(DatabaseEngineType.MongoDb, [scoop], path));

        Assert.Null(StandaloneClients.Find(DatabaseEngineType.MongoDb, [TestData.TempDirectory()], string.Empty));
        Assert.Null(StandaloneClients.Find(DatabaseEngineType.Redis, [scoop], path));
    }

    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(link, target);
                return true;
            }
            // Scoop's "current" is a junction, which, unlike a symbolic link, needs no special privilege.
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var arg in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
