using KuraTako.Core.Runtimes;

namespace KuraTako.Core.Tests;

public class PhpExtensionsTests
{
    [Fact]
    public void ReadsExtensionLinesAsPhpDoes()
    {
        var facts = PhpExtensions.Parse(
            "\uFEFF[PHP]\r\n" +
            "extension_dir = \"ext\"\r\n" +
            ";extension=pgsql\r\n" +
            "# extension=ldap\r\n" +
            "extension=mbstring ; Must be before exif\r\n" +
            "extension = \"php_pdo_mysql.dll\" ; quoted\r\n" +
            "Extension='gd2'\r\n" +
            "extension=C:\\php\\ext\\php_redis.dll\n" +
            "extension=\r\n" +
            "[PATH=C:/sites/legacy]\r\n" +
            "extension=sockets\r\n" +
            "extension_dir = C:/legacy/ext\r\n" +
            "[Date]\r\n" +
            "date.timezone = Asia/Taipei\r\n");

        Assert.Equal(["mbstring", "php_pdo_mysql.dll", "gd2", @"C:\php\ext\php_redis.dll"], facts.Extensions);
        Assert.Equal("ext", facts.ExtensionDirectory);
        Assert.Equal(["mbstring", "pdo_mysql", "gd2", "redis"], facts.Extensions.Select(PhpExtensions.NormalizeName));
    }

    [Fact]
    public void LeavesWhatPhpIniEnablesToIt()
    {
        // Laragon: php.ini next to php.exe enables some extensions and sets an absolute extension_dir.
        var php = Php("pdo_mysql", "mysqli", "pgsql", "pdo_pgsql", "openssl", "mbstring");
        File.WriteAllText(Path.Combine(php, "php.ini"), $"extension_dir = \"{Path.Combine(php, "ext")}\"\nextension=mbstring\nextension=pdo_mysql\n");

        var settings = PhpExtensions.Read(php);

        Assert.False(settings.SetsExtensionDirectory);
        Assert.True(settings.ExtensionDirectoryExists);
        Assert.Equal(Path.Combine(php, "cli", "conf.d", "kuratako.ini"), settings.ConfigFile);
        var pdoMysql = State(settings, "pdo_mysql");
        Assert.Equal("php.ini", pdoMysql.EnabledIn);
        Assert.True(pdoMysql is { Enabled: true, Selected: false, FileName: "php_pdo_mysql.dll" });
        Assert.True(State(settings, "pgsql") is { Available: true, Enabled: false });
        Assert.False(State(settings, "intl").Available);

        PhpExtensions.Save(settings, Chosen("pdo_mysql", "pgsql", "pdo_pgsql", "intl"));

        // pdo_mysql stays with php.ini (a second line would warn on every run); intl doesn't ship with this build.
        Assert.Equal(PhpExtensions.Render(false, ["php_pdo_pgsql.dll", "php_pgsql.dll"]), File.ReadAllText(settings.ConfigFile));
        var saved = PhpExtensions.Read(php);
        Assert.True(State(saved, "pgsql").Selected);
        Assert.Null(State(saved, "pgsql").EnabledIn);
        Assert.Empty(saved.Duplicates);

        // php.ini later enables pgsql too: PHP now warns on every run until KuraTako's file drops its line.
        File.AppendAllText(Path.Combine(php, "php.ini"), "extension=pgsql\n");
        var edited = PhpExtensions.Read(php);
        Assert.Equal(["pgsql"], edited.Duplicates.Select(d => d.Extension.Name));
        PhpExtensions.Save(edited, Chosen("pgsql", "pdo_pgsql"));
        Assert.Equal(PhpExtensions.Render(false, ["php_pdo_pgsql.dll"]), File.ReadAllText(settings.ConfigFile));
    }

    [Fact]
    public void ScoopPhpReadsItsIniFromCli()
    {
        // Scoop: no php.ini next to php.exe; cli\php.ini comes from php.ini-production, with extension_dir uncommented.
        var php = Php("pdo_mysql", "openssl");
        Directory.CreateDirectory(Path.Combine(php, "cli", "conf.d"));
        File.WriteAllText(Path.Combine(php, "cli", "php.ini"), "extension_dir = \"ext\"\n;extension=pdo_mysql\nextension=openssl\n");
        File.WriteAllText(Path.Combine(php, "cli", "conf.d", "xdebug.ini"), "zend_extension=xdebug\n");
        File.WriteAllText(Path.Combine(php, "cli", "conf.d", "notes.txt"), "extension=pdo_mysql\n");

        var settings = PhpExtensions.Read(php);

        Assert.Equal([Path.Combine(php, "cli", "php.ini"), Path.Combine(php, "cli", "conf.d", "xdebug.ini")], PhpExtensions.IniFiles(php));
        Assert.False(settings.SetsExtensionDirectory);
        Assert.Equal(Path.Combine(php, "ext"), settings.ExtensionDirectory);
        Assert.Equal(Path.Combine("cli", "php.ini"), State(settings, "openssl").EnabledIn);
        Assert.False(State(settings, "pdo_mysql").Enabled);

        PhpExtensions.Save(settings, Chosen("pdo_mysql"));
        Assert.Equal(PhpExtensions.Render(false, ["php_pdo_mysql.dll"]), File.ReadAllText(settings.ConfigFile));

        // Turning everything off removes only KuraTako's file: the folders are Scoop's.
        PhpExtensions.Save(PhpExtensions.Read(php), Chosen());
        Assert.False(File.Exists(settings.ConfigFile));
        Assert.True(Directory.Exists(Path.Combine(php, "cli", "conf.d")));
    }

    [Fact]
    public void ZipBuildGetsAnExtensionDirectoryAndItsFoldersBack()
    {
        // The official ZIP ships no php.ini: PHP would look in C:\php\ext.
        var php = Php("pdo_mysql", "gd2");

        var settings = PhpExtensions.Read(php);
        Assert.True(settings.SetsExtensionDirectory);
        Assert.Equal("php_gd2.dll", State(settings, "gd").FileName);

        PhpExtensions.Save(settings, Chosen("gd", "pdo_mysql"));
        var text = File.ReadAllText(settings.ConfigFile);
        Assert.Equal(PhpExtensions.Render(true, ["php_pdo_mysql.dll", "php_gd2.dll"]), text);
        Assert.Contains("extension_dir = \"ext\"\r\n", text);
        Assert.False(File.Exists(settings.ConfigFile + ".tmp"));
        Assert.True(State(PhpExtensions.Read(php), "gd").Selected);

        PhpExtensions.Save(PhpExtensions.Read(php), Chosen());
        Assert.False(Directory.Exists(Path.Combine(php, "cli")));
    }

    [Fact]
    public void KeepsOtherExtensionsUnlessEnabledElsewhere()
    {
        var php = Php("pdo_mysql", "redis", "imagick");
        File.WriteAllText(Path.Combine(php, "php.ini"), "extension_dir=ext\nextension=imagick\n");
        Directory.CreateDirectory(Path.GetDirectoryName(PhpExtensions.ConfigFile(php))!);
        File.WriteAllText(PhpExtensions.ConfigFile(php), "extension=php_pdo_mysql.dll\nextension=php_redis.dll\nextension=imagick\nextension=\"D:\\my ext\\php_x.dll\"\n");

        var settings = PhpExtensions.Read(php);
        Assert.Equal(["php_redis.dll", @"D:\my ext\php_x.dll"], settings.OtherExtensions);
        Assert.True(State(settings, "pdo_mysql").Selected);

        PhpExtensions.Save(settings, Chosen());
        Assert.Equal(PhpExtensions.Render(false, ["php_redis.dll", @"D:\my ext\php_x.dll"]), File.ReadAllText(settings.ConfigFile));
        Assert.EndsWith("extension=php_redis.dll\r\nextension=\"D:\\my ext\\php_x.dll\"\r\n", File.ReadAllText(settings.ConfigFile));
    }

    [Fact]
    public void PrefersPhpCliIni()
    {
        var php = Php("pdo_mysql");
        File.WriteAllText(Path.Combine(php, "php.ini"), "extension=pdo_mysql\n");
        File.WriteAllText(Path.Combine(php, "php-cli.ini"), "extension_dir=ext\n");

        Assert.Equal([Path.Combine(php, "php-cli.ini")], PhpExtensions.IniFiles(php));
        Assert.False(PhpExtensions.Read(php).Extensions.Single(s => s.Extension.Name == "pdo_mysql").Enabled);
    }

    [Fact]
    public void NamesWhatComposerAndLaravelMissInAFreshScoopPhp()
    {
        // Scoop's php.ini is php.ini-production: every extension line commented out.
        var php = Php("openssl", "mbstring", "curl", "fileinfo", "pdo_mysql", "pdo_sqlite", "zip", "intl");
        Directory.CreateDirectory(Path.Combine(php, "cli"));
        File.WriteAllText(Path.Combine(php, "cli", "php.ini"), "extension_dir = \"ext\"\n;extension=openssl\n;extension=mbstring\n;extension=pdo_mysql\n");

        var fresh = PhpExtensions.Read(php);
        Assert.Equal(["openssl", "mbstring", "curl", "fileinfo", "pdo_mysql／pdo_sqlite"], PhpExtensions.MissingEssentials(fresh));

        // One already chosen stays; the recommended ones this build ships are added.
        PhpExtensions.Save(fresh, Chosen("intl"));
        Assert.Equal(["pdo_mysql", "pdo_sqlite", "openssl", "mbstring", "curl", "zip", "fileinfo"], PhpExtensions.EnableRecommended(PhpExtensions.Read(php)));
        var enabled = PhpExtensions.Read(php);
        Assert.Empty(PhpExtensions.MissingEssentials(enabled));
        Assert.True(State(enabled, "intl").Selected);

        // Any one PDO driver is enough.
        PhpExtensions.Save(enabled, Chosen(PhpExtensions.Essential.Append("pdo_sqlite").ToArray()));
        Assert.Empty(PhpExtensions.MissingEssentials(PhpExtensions.Read(php)));
    }

    [Fact]
    public void ANewInstallKeepsAnEarlierChoice()
    {
        var php = Php("openssl", "mbstring");
        Assert.Equal(["openssl", "mbstring"], PhpExtensions.EnableRecommendedForNewInstall(php));
        Assert.True(State(PhpExtensions.Read(php), "openssl").Selected);

        // Reinstalled with the persisted cli folder (and KuraTako's file in it): what the user unticked stays off.
        PhpExtensions.Save(PhpExtensions.Read(php), Chosen("openssl"));
        Assert.Empty(PhpExtensions.EnableRecommendedForNewInstall(php));
        Assert.False(State(PhpExtensions.Read(php), "mbstring").Selected);
    }

    /// <summary>A PHP folder whose ext folder ships the given extensions.</summary>
    private static string Php(params string[] extensions)
    {
        var php = TestData.TempDirectory();
        Directory.CreateDirectory(Path.Combine(php, "ext"));
        File.WriteAllText(Path.Combine(php, "php.exe"), "");
        foreach (var e in extensions) File.WriteAllText(Path.Combine(php, "ext", $"php_{e}.dll"), "");
        return php;
    }

    private static PhpExtensionState State(PhpExtensionSettings settings, string name) => settings.Extensions.Single(s => s.Extension.Name == name);

    private static HashSet<string> Chosen(params string[] names) => [.. names];
}
