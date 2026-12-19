using KuraTako.Core.Models;
using KuraTako.Core.Serialization;

namespace KuraTako.Core.Tests;

public class ModelSerializationTests
{
    [Fact]
    public void EveryEngineHasUsableMetadata()
    {
        foreach (var engine in Enum.GetValues<DatabaseEngineType>())
        {
            var meta = engine.Metadata();
            Assert.InRange(meta.DefaultPort, 1025, 65535);
            Assert.False(string.IsNullOrWhiteSpace(meta.ConfigFileName));
            Assert.NotEmpty(meta.ServerExecutables);
            Assert.All(meta.ServerExecutables, p => Assert.EndsWith(".exe", p));
            Assert.Equal(meta.Id, KuraTakoJson.Serialize(engine).Trim('"'));
        }
    }

    [Fact]
    public void InstanceRoundTripsWithStableFieldNames()
    {
        var instance = new DatabaseInstance
        {
            Id = Guid.NewGuid(),
            Name = "本機 PostgreSQL",
            Engine = DatabaseEngineType.PostgreSql,
            Version = "17.2",
            BinarySource = BinarySource.Scoop,
            BinaryRootPath = @"C:\Users\me\scoop\apps\postgresql\current",
            ServerBinaryPath = @"C:\Users\me\scoop\apps\postgresql\current\bin\postgres.exe",
            Port = 5432,
            Options = new InstanceOptions { AutoStart = true },
        };

        var json = KuraTakoJson.Serialize(instance);
        Assert.Contains("\"engine\": \"postgresql\"", json);
        Assert.Contains("\"binarySource\": \"scoop\"", json);
        Assert.Contains("本機 PostgreSQL", json);
        Assert.DoesNotContain("shortId", json, StringComparison.OrdinalIgnoreCase);

        var back = KuraTakoJson.Deserialize<DatabaseInstance>(json);
        Assert.NotNull(back);
        Assert.Equal(instance.Options, back.Options);
        Assert.Equal(instance, back with { Options = instance.Options });
    }

    [Fact]
    public void SettingsDefaultsApplyToEmptyFile()
    {
        var settings = KuraTakoJson.Deserialize<AppSettings>("{}")!;
        Assert.Equal(QuitBehavior.StopAll, settings.QuitBehavior);
        Assert.True(settings.AutoScanScoop);
        Assert.True(settings.CloseToTray);
        Assert.False(settings.TrayHintShown);
        Assert.Empty(settings.DatabaseClientPaths);
        Assert.Null(settings.PreferredDbClient);
    }

    [Fact]
    public void SettingsFromEarlierVersionsStillLoad()
    {
        // Settings later versions dropped (the terminal choice, the project terminal's folders) are ignored.
        var settings = KuraTakoJson.Deserialize<AppSettings>("""
            { "preferredTerminal": "wt.exe", "recentProjectFolders": ["D:\\work"], "closeToTray": false }
            """)!;
        Assert.False(settings.CloseToTray);

        var back = KuraTakoJson.Deserialize<AppSettings>(KuraTakoJson.Serialize(settings with
        {
            PreferredDbClient = "heidisql",
            DatabaseClientPaths = new Dictionary<string, string> { ["heidisql"] = @"D:\工具\HeidiSQL\heidisql.exe" },
        }))!;
        Assert.Equal("heidisql", back.PreferredDbClient);
        Assert.Equal(@"D:\工具\HeidiSQL\heidisql.exe", back.DatabaseClientPaths["heidisql"]);
    }

    [Fact]
    public void ParsesSharedManifestSchema()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "updatedAt": "2026-12-18T00:00:00Z",
          "engines": {
            "mysql": [
              { "version": "8.4.3", "major": "8.4", "lts": true, "arch": "x64", "requiresRosetta": false,
                "url": "https://example.invalid/mysql-8.4.3-win-x64.zip", "sha256": "00", "sizeBytes": 1,
                "binaries": { "server": "bin/mysqld.exe", "client": "bin/mysql.exe" } },
              { "version": "8.4.3", "major": "8.4", "lts": true, "arch": "arm64",
                "url": "https://example.invalid/mysql-8.4.3-win-arm64.zip", "sha256": "00" }
            ]
          }
        }
        """;

        var manifest = KuraTakoJson.DeserializeManifest(json)!;
        Assert.Equal(2, manifest.EntriesFor(DatabaseEngineType.MySql).Count);
        var x64 = Assert.Single(manifest.EntriesFor(DatabaseEngineType.MySql, "X64"));
        Assert.Equal("bin/mysqld.exe", x64.Binaries["server"]);
        Assert.Empty(manifest.EntriesFor(DatabaseEngineType.Redis));
    }
}
