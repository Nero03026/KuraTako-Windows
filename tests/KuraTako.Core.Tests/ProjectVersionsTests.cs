using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Serialization;

namespace KuraTako.Core.Tests;

public class ProjectVersionsTests
{
    [Theory]
    // A partial version is every release under it; a full one is exact.
    [InlineData("22", "22.0.0 22.11.0", "21.9.9 23.0.0")]
    [InlineData("v22.11.0", "22.11.0", "22.11.1 22.10.0")]
    [InlineData("=22.11", "22.11.0 22.11.9", "22.12.0")]
    [InlineData("22.x", "22.0.0 22.99.1", "23.0.0")]
    [InlineData("22.*", "22.3.0", "21.0.0")]
    [InlineData("*", "0.10.48 26.0.0", "")]
    [InlineData("", "18.0.0", "")]
    [InlineData(">=18", "18.0.0 26.1.0", "17.9.0")]
    [InlineData(">= 18.17.0 <21", "18.17.0 20.18.1", "18.16.0 21.0.0")]
    [InlineData(">20", "21.0.0", "20.5.0")]
    [InlineData("<=20", "20.9.0", "21.0.0")]
    [InlineData(">20.1.2", "20.1.3", "20.1.2")]
    [InlineData("^20.9.0", "20.9.0 20.20.0", "20.8.0 21.0.0")]
    [InlineData("^0.10", "0.10.48", "0.11.0 0.9.0")]
    [InlineData("^0.0.3", "0.0.3", "0.0.4")]
    [InlineData("~20.1", "20.1.0 20.1.5", "20.2.0")]
    [InlineData("~20", "20.9.0", "21.0.0")]
    [InlineData("18.x || 20.x", "18.1.0 20.5.0", "19.0.0 22.0.0")]
    [InlineData("20 - 22", "20.0.0 22.11.0", "19.9.0 23.0.0")]
    [InlineData("18.0.0 - 20.1.0", "20.1.0", "20.1.1")]
    [InlineData(">=20.0.0-rc.1", "20.0.0", "19.9.0")]
    public void ReadsNpmRanges(string range, string inside, string outside) => AssertRange(range, VersionSyntax.Npm, inside, outside);

    [Theory]
    [InlineData("^8.1", "8.1.0 8.4.10", "8.0.30 9.0.0")]
    [InlineData("~8.1", "8.1.0 8.4.0", "8.0.0 9.0.0")]
    [InlineData("~8.1.0", "8.1.5", "8.2.0")]
    [InlineData(">=8.1,<8.4", "8.1.0 8.3.9", "8.0.9 8.4.0")]
    [InlineData(">=8.1 <8.4", "8.3.9", "8.4.0")]
    [InlineData("^7.4|^8.0", "7.4.33 8.3.0", "7.3.0 9.0.0")]
    [InlineData("^7.4 || ^8.0", "8.0.0", "7.3.33")]
    [InlineData("8.2.*", "8.2.0 8.2.20", "8.3.0")]
    // Composer reads a version without an operator as exact, missing parts as zeros.
    [InlineData("8.2", "8.2.0", "8.2.5")]
    [InlineData(">8.1", "8.1.1", "8.1.0")]
    [InlineData("<=8.1", "8.1.0", "8.1.1")]
    [InlineData("!=8.1.0", "8.1.1", "8.1.0")]
    [InlineData("8.1 - 8.3", "8.1.0 8.3.30", "8.4.0")]
    [InlineData(">=8.2@dev", "8.2.0", "8.1.0")]
    [InlineData("^8.2-dev", "8.2.0", "8.1.0")]
    public void ReadsComposerConstraints(string range, string inside, string outside) => AssertRange(range, VersionSyntax.Composer, inside, outside);

    [Theory]
    [InlineData("dev-main", VersionSyntax.Composer)]
    [InlineData("", VersionSyntax.Composer)]
    [InlineData("8.x.1", VersionSyntax.Npm)]
    [InlineData("latest-lts", VersionSyntax.Npm)]
    [InlineData("^", VersionSyntax.Npm)]
    public void RejectsWhatIsNotAConstraint(string text, VersionSyntax syntax) => Assert.Null(VersionRange.Parse(text, syntax));

    [Theory]
    [InlineData("lts/*", "20.18.0 22.11.0 24.0.0", "21.0.0 23.1.0")]
    [InlineData("lts/iron", "20.18.0", "22.11.0")]
    [InlineData("lts/Lithium", "26.15.1", "24.24.0 27.0.0")]
    [InlineData("LTS/Jod", "22.11.0", "20.18.0")]
    [InlineData("node", "18.0.0 23.0.0", "")]
    [InlineData("v18.20.4", "18.20.4", "18.20.5")]
    [InlineData("22", "22.11.0", "20.18.0")]
    public void ReadsNvmVersions(string text, string inside, string outside)
    {
        var range = ProjectVersions.NodeVersion(text);
        Assert.NotNull(range);
        foreach (var v in Versions(inside)) Assert.True(range.Contains(v), $"{text} should contain {v}");
        foreach (var v in Versions(outside)) Assert.False(range.Contains(v), $"{text} should not contain {v}");
    }

    [Theory]
    [InlineData("system")]
    [InlineData("lts/-1")]
    [InlineData("lts/unknown")]
    [InlineData("iojs")]
    public void LeavesNvmAliasesItCannotResolve(string text) => Assert.Null(ProjectVersions.NodeVersion(text));

    [Fact]
    public void FindsTheNearestFileThatNamesAVersion()
    {
        var root = TestData.TempDirectory();
        File.WriteAllText(Path.Combine(root, ".nvmrc"), "\uFEFF# the team's version\n\nlts/iron # comment\n");
        File.WriteAllText(Path.Combine(root, "composer.json"), """{ "require": { "php": "^8.2", "ext-pdo": "*" } }""");
        var api = Path.Combine(root, "packages", "api");
        Directory.CreateDirectory(api);
        File.WriteAllText(Path.Combine(api, "package.json"), """{ "name": "api", "engines": { "node": ">=22" }, }""");
        var web = Path.Combine(root, "packages", "web");
        Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "package.json"), """{ "name": "web" }""");
        File.WriteAllText(Path.Combine(web, "composer.json"), "{ not json");

        var node = ProjectVersions.Find(RuntimeType.Node, api);
        Assert.Equal((Path.Combine(api, "package.json"), "engines.node", ">=22"), (node?.File, node?.Field, node?.Text));
        Assert.Equal("package.json 的 engines.node", node?.Source);

        // package.json without engines, and a composer.json that can't be parsed, leave it to the folders above.
        var inherited = ProjectVersions.Find(RuntimeType.Node, web);
        Assert.Equal((Path.Combine(root, ".nvmrc"), null, "lts/iron"), (inherited?.File, inherited?.Field, inherited?.Text));
        Assert.Equal(".nvmrc", inherited?.Source);
        var php = ProjectVersions.Find(RuntimeType.Php, web);
        Assert.Equal((Path.Combine(root, "composer.json"), "require.php", "^8.2"), (php?.File, php?.Field, php?.Text));

        // .php-version (Symfony CLI) comes before composer.json; a version in it means that minor's releases.
        File.WriteAllText(Path.Combine(web, ".php-version"), "8.3\n");
        var pinned = ProjectVersions.Find(RuntimeType.Php, web);
        Assert.Equal(".php-version", pinned?.Source);
        Assert.True(pinned?.Range?.Contains(new SemanticVersion("8.3.30")));
        Assert.False(pinned?.Range?.Contains(new SemanticVersion("8.4.0")));

        var empty = TestData.TempDirectory();
        Assert.False(ProjectVersions.Find(RuntimeType.Node, empty)?.File.StartsWith(empty, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    [Fact]
    public void PrefersTheDefaultVersionWhenItFits()
    {
        var node18 = Runtime(RuntimeType.Node, "18.20.4");
        var node20 = Runtime(RuntimeType.Node, "20.18.0");
        var node22 = Runtime(RuntimeType.Node, "22.11.0");
        InstalledRuntime[] installed = [node22, node18, node20, Runtime(RuntimeType.Php, "22.0.0")];
        VersionRequest Request(string text) => new(RuntimeType.Node, ".nvmrc", null, text, ProjectVersions.NodeVersion(text));

        Assert.Same(node20, ProjectVersions.Choose(Request(">=18"), installed, node20));
        Assert.Same(node22, ProjectVersions.Choose(Request(">=18"), installed, null));
        Assert.Same(node22, ProjectVersions.Choose(Request("22"), installed, node20));
        Assert.Same(node18, ProjectVersions.Choose(Request("lts/hydrogen"), installed, node20));
        Assert.Null(ProjectVersions.Choose(Request("16"), installed, node20));
        Assert.Null(ProjectVersions.Choose(Request("system"), installed, node20));
    }

    [Fact]
    public void PlansAndDescribesEachRuntime()
    {
        var project = TestData.TempDirectory();
        File.WriteAllText(Path.Combine(project, "composer.json"), """{ "require": { "php": "^8.1" } }""");
        File.WriteAllText(Path.Combine(project, ".nvmrc"), "16");
        var php82 = Runtime(RuntimeType.Php, "8.2.28");
        var php74 = Runtime(RuntimeType.Php, "7.4.33");
        var node22 = Runtime(RuntimeType.Node, "22.11.0");

        var plan = ProjectVersions.Plan(project, [php74, php82, node22], r => r == RuntimeType.Php ? php74 : node22);

        var php = plan.Single(p => p.Runtime == RuntimeType.Php);
        Assert.Same(php82, php.Chosen);
        Assert.False(php.Unmet);
        Assert.Equal("PHP 8.2.28（composer.json 的 require.php：^8.1）", php.Describe());
        var node = plan.Single(p => p.Runtime == RuntimeType.Node);
        Assert.True(node.Unmet);
        Assert.Equal("Node.js：沒有安裝符合 .nvmrc「16」的版本，使用預設的 22.11.0", node.Describe());

        Assert.Equal("Node.js：專案沒有指定版本，使用 PATH 中的版本（如果有）",
            new ProjectRuntime(RuntimeType.Node, null, null, null).Describe());
        Assert.Equal("Node.js：無法判斷 .nvmrc 的「system」是哪個版本，使用預設的 22.11.0",
            new ProjectRuntime(RuntimeType.Node, new VersionRequest(RuntimeType.Node, ".nvmrc", null, "system", null), null, node22).Describe());
    }

    [Fact]
    public void ProjectTerminalChangesOnlyWhatTheProjectAsksFor()
    {
        var phpRoot = TestData.TempDirectory();
        TestData.Touch(phpRoot, "php.exe");
        var php = Runtime(RuntimeType.Php, "8.2.28", phpRoot);
        var node = Runtime(RuntimeType.Node, "22.11.0", TestData.TempDirectory());
        var request = new VersionRequest(RuntimeType.Php, "composer.json", "require.php", "^8.1", VersionRange.Parse("^8.1", VersionSyntax.Composer));

        var script = RuntimeTerminal.ProjectScript(
            [new ProjectRuntime(RuntimeType.Php, request, php, null), new ProjectRuntime(RuntimeType.Node, null, null, node)], @"C:\work\shop");

        Assert.StartsWith($"$env:PATH = '{phpRoot};' + $env:PATH; Remove-Item Env:PHP_INI_SCAN_DIR -ErrorAction Ignore; ", script);
        Assert.Contains($"Write-Host 'PHP 8.2.28（composer.json 的 require.php：^8.1）：{php.ExecutablePath}'", script);
        Assert.EndsWith("; Write-Host 'Node.js：專案沒有指定版本，使用預設的 22.11.0'", script);
        Assert.DoesNotContain(node.RootDirectory, script);

        var unmet = new VersionRequest(RuntimeType.Node, ".nvmrc", null, "16", ProjectVersions.NodeVersion("16"));
        Assert.EndsWith("; Write-Host 'Node.js：沒有安裝符合 .nvmrc「16」的版本，使用預設的 22.11.0' -ForegroundColor Yellow",
            RuntimeTerminal.ProjectScript([new ProjectRuntime(RuntimeType.Node, unmet, null, node)], @"C:\work"));

        // Nothing asked for: the terminal keeps the user's environment.
        var untouched = RuntimeTerminal.ProjectScript([new ProjectRuntime(RuntimeType.Php, null, null, php)], @"C:\work");
        Assert.StartsWith("Set-Location -LiteralPath 'C:\\work'; Write-Host ", untouched);
        Assert.DoesNotContain("PHP_INI_SCAN_DIR", untouched);

        Assert.Equal("KuraTako · shop", RuntimeTerminal.ProjectWindowTitle(@"C:\work\shop\"));
    }

    [Fact]
    public void KeepsRecentProjectsShortAndUnique()
    {
        IReadOnlyList<string> recent = [];
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f" }) recent = RecentProjects.Add(recent, $@"C:\work\{name}");
        Assert.Equal([@"C:\work\f", @"C:\work\e", @"C:\work\d", @"C:\work\c", @"C:\work\b"], recent);

        recent = RecentProjects.Add(recent, @"c:\WORK\d\");
        Assert.Equal([@"c:\WORK\d\", @"C:\work\f", @"C:\work\e", @"C:\work\c", @"C:\work\b"], recent);
        Assert.Equal([@"C:\work\f", @"C:\work\e", @"C:\work\c", @"C:\work\b"], RecentProjects.Remove(recent, @"C:\work\d"));

        var settings = KuraTakoJson.Deserialize<AppSettings>(KuraTakoJson.Serialize(new AppSettings { RecentProjectFolders = [@"D:\專案\shop"] }));
        Assert.Equal([@"D:\專案\shop"], settings?.RecentProjectFolders);
        Assert.Empty(KuraTakoJson.Deserialize<AppSettings>("{}")!.RecentProjectFolders);
    }

    private static void AssertRange(string text, VersionSyntax syntax, string inside, string outside)
    {
        var range = VersionRange.Parse(text, syntax);
        Assert.NotNull(range);
        foreach (var v in Versions(inside)) Assert.True(range.Contains(v), $"{text} should contain {v}");
        foreach (var v in Versions(outside)) Assert.False(range.Contains(v), $"{text} should not contain {v}");
    }

    private static IEnumerable<SemanticVersion> Versions(string list) =>
        list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => new SemanticVersion(v));

    private static InstalledRuntime Runtime(RuntimeType runtime, string version, string? root = null)
    {
        root ??= Path.Combine(TestData.TempDirectory(), $"{runtime}-{version}");
        return new InstalledRuntime
        {
            Runtime = runtime, Version = version, Source = BinarySource.Custom, RootDirectory = root,
            ExecutablePath = Path.Combine(root, runtime.Metadata().Executable),
        };
    }
}
