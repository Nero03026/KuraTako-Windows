using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

/// <summary>What is different for PHP; the rest is shared with Node.js (<see cref="RuntimeProjectsTests"/>).</summary>
public class PhpProjectTests
{
    [Theory]
    [InlineData("8.2", "8.2.30", true)]
    [InlineData("8.2", "8.3.1", false)]
    [InlineData("php-8.1.4", "8.1.4", true)]
    [InlineData("8", "8.4.1", true)]
    [InlineData("latest", "8.5.0", true)]
    public void ReadsPhpVersionFiles(string text, string version, bool matches) => Assert.Equal(matches, RuntimeProjects.ParseVersion(RuntimeType.Php, text)!.Contains(new SemanticVersion(version)));

    [Theory]
    [InlineData("lts/*")]
    [InlineData("node")]
    [InlineData("eight")]
    public void DoesNotGuessUnknownVersions(string text) => Assert.Null(RuntimeProjects.ParseVersion(RuntimeType.Php, text));

    [Fact]
    public void EachRuntimeReadsItsOwnFiles()
    {
        var root = TestData.TempDirectory(); var app = Path.Combine(root, "app");
        Write(root, ".php-version", "8.1\n"); Write(root, ".nvmrc", "22");
        Write(app, "composer.json", """{ "require": { "php": "^8.2 || ^8.3", "ext-json": "*" } }""");
        Assert.Equal((Path.Combine(app, "composer.json"), "^8.2 || ^8.3", true), Describe(RuntimeProjects.Find(RuntimeType.Php, app)));
        Assert.Equal((Path.Combine(root, ".nvmrc"), "22", false), Describe(RuntimeProjects.Find(RuntimeType.Node, app)));
        Write(app, ".php-version", "8.4");
        Assert.Equal("8.4", RuntimeProjects.Find(RuntimeType.Php, app)!.Text);
        // Without a "php" requirement composer.json says nothing about the version.
        File.Delete(Path.Combine(app, ".php-version")); Write(app, "composer.json", """{ "require": { "monolog/monolog": "^3" } }""");
        Assert.Equal("8.1", RuntimeProjects.Find(RuntimeType.Php, app)!.Text);
    }

    [Fact]
    public void VendorIsOnlySkippedInsideAComposerProject()
    {
        var root = TestData.TempDirectory(); var package = Path.Combine(root, "vendor", "acme", "lib");
        Write(package, "composer.json", """{ "require": { "php": "^7.4" } }""");
        Assert.Equal("^7.4", RuntimeProjects.Find(RuntimeType.Php, package)!.Text);
        Write(root, "composer.json", """{ "require": { "php": "^8.3" } }""");
        Assert.Equal("^8.3", RuntimeProjects.Find(RuntimeType.Php, package)!.Text);
    }

    [Fact]
    public void RunsTheVersionWithItsOwnExtensions()
    {
        var paths = new StoragePaths(TestData.TempDirectory()); var link = paths.RuntimeLink(RuntimeType.Php); var directory = Path.GetDirectoryName(link)!;
        string Root(string version) => paths.ManagedRuntimeDirectory(RuntimeType.Php, version);
        foreach (var root in new[] { link, Root("8.1.30"), Root("8.3.10"), Root("8.3.12") }) TestData.Touch(root, "php.exe");
        Directory.CreateDirectory(Path.Combine(Root("8.1.30"), "cli"));
        RuntimeShims.WriteIndex(paths, RuntimeType.Php, new[] { "8.1.30", "8.3.10", "8.3.12" }.Select(v => new InstalledRuntime { Runtime = RuntimeType.Php, Version = v, Source = BinarySource.ManagedDownload, RootDirectory = Root(v), ExecutablePath = Path.Combine(Root(v), "php.exe") }));
        var project = TestData.TempDirectory();
        ShimLaunch Run() => RuntimeShims.Resolve(directory, "php", project, l => l == link ? Root("8.3.10") : null);

        var launch = Run();
        Assert.Equal((Path.Combine(link, "php.exe"), null, null), (launch.Executable, launch.Script, launch.IniScan));
        Write(project, "composer.json", """{ "require": { "php": ">=8.1" } }"""); // the default fits
        Assert.Equal(Path.Combine(link, "php.exe"), Run().Executable);
        Write(project, "composer.json", """{ "require": { "php": "~8.1.0" } }""");
        launch = Run();
        Assert.Equal(Path.Combine(Root("8.1.30"), "php.exe"), launch.Executable);
        Assert.Equal([Root("8.1.30")], launch.PathEntries);

        // The default's folders and Scoop's are replaced; what somebody set on purpose, even nothing at all, stays.
        string Scan(string root) => $"{Path.Combine(root, "cli")};{Path.Combine(root, "cli", "conf.d")}";
        foreach (var managed in new[] { null, Scan(link), Scan(Root("8.3.10")) }) Assert.Equal(Scan(Root("8.1.30")), launch.IniScan!.Replace(managed));
        foreach (var chosen in new[] { "", @"C:\my\ini" }) Assert.Equal(chosen, launch.IniScan!.Replace(chosen));
        Write(project, ".php-version", "8.3");
        launch = Run();
        Assert.Equal(Path.Combine(Root("8.3.12"), "php.exe"), launch.Executable);
        Assert.Null(launch.IniScan!.Replace(Scan(link))); // reads the php.ini next to php.exe

        Write(project, ".php-version", "7.4");
        var message = Assert.Throws<ShimException>(() => Run()).Message;
        Assert.Contains("PHP 7.4", message); Assert.Contains("8.3.12、8.3.10、8.1.30", message);
    }

    [Fact]
    public void InstallsOnlyPhp()
    {
        var paths = new StoragePaths(TestData.TempDirectory()); var source = Path.Combine(TestData.TempDirectory(), "shim.exe"); File.WriteAllText(source, "x");
        RuntimeShims.Install(paths, RuntimeType.Php, source);
        Assert.Equal(["php.exe"], Directory.GetFiles(paths.ShimDirectory(RuntimeType.Php)).Select(Path.GetFileName));
        Assert.False(Directory.Exists(paths.ShimDirectory(RuntimeType.Node)));
        RuntimeShims.Remove(paths, RuntimeType.Php);
        Assert.False(Directory.Exists(paths.ShimDirectory(RuntimeType.Php)));
    }

    private static (string, string, bool) Describe(RuntimeRequirement? r) => (r!.File, r.Text, r.PreferDefault);
    private static void Write(string directory, string name, string text) { Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory, name), text); }
}
