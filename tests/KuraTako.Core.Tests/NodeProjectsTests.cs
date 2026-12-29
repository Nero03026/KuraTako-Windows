using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

public class NodeProjectsTests
{
    [Theory]
    [InlineData("22", "22.9.0", true)]
    [InlineData("v20.11.0", "20.11.0", true)]
    [InlineData("v20.11.0", "20.11.1", false)]
    [InlineData("lts/jod", "22.1.0", true)]
    [InlineData("lts/lithium", "26.15.1", true)]
    [InlineData("lts/Iron", "22.1.0", false)]
    [InlineData("lts/*", "24.1.0", true)]
    [InlineData("lts/*", "25.1.0", false)]
    [InlineData("node", "25.1.0", true)]
    public void ReadsWhatVersionFilesSay(string text, string version, bool matches) =>
        Assert.Equal(matches, NodeProjects.ParseVersion(text)!.Contains(new SemanticVersion(version)));

    [Theory]
    [InlineData("lts/unknown")]
    [InlineData("twenty")]
    public void DoesNotGuessUnknownVersions(string text) => Assert.Null(NodeProjects.ParseVersion(text));

    [Fact]
    public void TheNearestFolderThatAsksForAVersionWins()
    {
        var root = TestData.TempDirectory();
        Write(root, ".nvmrc", "# team version\r\n\r\n20 # iron\r\n");
        var package = Path.Combine(root, "packages", "web");
        Write(package, "package.json", """{ "name": "web" }""");
        Assert.Equal((Path.Combine(root, ".nvmrc"), "20", false), Describe(NodeProjects.Find(package)));

        Write(package, "package.json", """{ "engines": { "node": ">=18" } }""");
        Assert.Equal((Path.Combine(package, "package.json"), ">=18", true), Describe(NodeProjects.Find(Path.Combine(package, "src"))));

        Write(package, ".node-version", "22.1.0");
        Assert.Equal("22.1.0", NodeProjects.Find(package)!.Text);
        Write(package, ".nvmrc", "system");
        Assert.Null(NodeProjects.Find(package));
    }

    [Fact]
    public void IgnoresWhatDependenciesAndBrokenPackagesAskFor()
    {
        var root = TestData.TempDirectory();
        Write(root, ".nvmrc", "22");
        var dependency = Path.Combine(root, "node_modules", "a", "node_modules", "b");
        Write(dependency, "package.json", """{ "engines": { "node": "^14" } }""");
        Assert.Equal("22", NodeProjects.Find(dependency)!.Text);

        foreach (var json in new[] { "{", "[]", """{ "engines": [] }""", """{ "engines": { "node": 18 } }""", """{ "engines": { "node": "whatever" } }""" })
        {
            Write(Path.Combine(root, "app"), "package.json", json);
            Assert.Equal("22", NodeProjects.Find(Path.Combine(root, "app"))!.Text);
        }
    }

    [Fact]
    public void RunsTheNewestInstalledVersionThatFits()
    {
        var (paths, node) = Setup("20.11.0", "22.1.0", "22.9.0", "24.1.0");
        var project = TestData.TempDirectory();
        Write(project, ".nvmrc", "22");

        var launch = NodeShims.Resolve(node, "node", project);
        Assert.Equal((Path.Combine(Root(paths, "22.9.0"), "node.exe"), null), (launch.Executable, launch.Script));
        Assert.Equal([Root(paths, "22.9.0")], launch.PathEntries);
        Assert.Equal(Path.Combine(Root(paths, "22.9.0"), "node_modules", "npm", "bin", "npx-cli.js"), NodeShims.Resolve(node, "NPX", project).Script);

        // Deleted outside KuraTako since the list was written.
        Directory.Delete(Root(paths, "22.9.0"), recursive: true);
        Assert.Equal(Path.Combine(Root(paths, "22.1.0"), "node.exe"), NodeShims.Resolve(node, "node", project).Executable);
    }

    [Fact]
    public void UsesTheDefaultWithoutAProjectOrOnceTurnedOff()
    {
        var (paths, node) = Setup("22.1.0");
        var project = TestData.TempDirectory();
        var launch = NodeShims.Resolve(node, "npm", project);
        Assert.Equal((Path.Combine(node, "current", "node.exe"), Path.Combine(node, "current", "node_modules", "npm", "bin", "npm-cli.js")), (launch.Executable, launch.Script));
        Assert.Empty(launch.PathEntries);

        Write(project, ".nvmrc", "18");
        Assert.Throws<NodeShimException>(() => NodeShims.Resolve(node, "node", project));
        NodeShims.Remove(paths);
        Assert.Equal(Path.Combine(node, "current", "node.exe"), NodeShims.Resolve(node, "node", project).Executable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FollowsScoopUpdatesTheListDoesNotKnow(bool oldVersionRemoved)
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var app = Path.Combine(TestData.TempDirectory(), "nodejs-lts");
        var (old, updated, current) = (Path.Combine(app, "24.1.0"), Path.Combine(app, "26.1.0"), Path.Combine(app, "current"));
        foreach (var root in new[] { updated, paths.RuntimeLink(RuntimeType.Node) }) TestData.Touch(root, "node.exe");
        if (!oldVersionRemoved) TestData.Touch(old, "node.exe");
        NodeShims.WriteIndex(paths, [new() { Runtime = RuntimeType.Node, Version = "24.1.0", Source = BinarySource.Scoop, PackageName = "nodejs-lts", RootDirectory = old, ExecutablePath = Path.Combine(old, "node.exe") }]);
        var node = Path.GetDirectoryName(paths.NodeShimIndexFile)!;
        string? Target(string link) => link == current ? updated : link == paths.RuntimeLink(RuntimeType.Node) ? current : null;
        string Run(string project) => NodeShims.Resolve(node, "node", project, Target).Executable;

        var project = TestData.TempDirectory();
        Write(project, "package.json", """{ "engines": { "node": ">=26" } }""");
        Assert.Equal(Path.Combine(node, "current", "node.exe"), Run(project));
        Write(project, ".nvmrc", "26");
        Assert.Equal(Path.Combine(updated, "node.exe"), Run(project));

        // The default is 26 now, even though the list still says 24.
        Write(project, ".nvmrc", "24");
        if (oldVersionRemoved) Assert.Throws<NodeShimException>(() => Run(project)); else Assert.Equal(Path.Combine(old, "node.exe"), Run(project));
        File.Delete(Path.Combine(project, ".nvmrc"));
        Write(project, "package.json", """{ "engines": { "node": "24" } }""");
        if (!oldVersionRemoved) Assert.Equal(Path.Combine(old, "node.exe"), Run(project));
    }

    [Fact]
    public void TheVersionTakesTheShimsPlaceInPath()
    {
        var root = TestData.TempDirectory();
        string[] dirs = ["bin", "shims", "other", "v22"]; var (bin, shims, other, v22) = (Path.Combine(root, dirs[0]), Path.Combine(root, dirs[1]), Path.Combine(root, dirs[2]), Path.Combine(root, dirs[3]));
        TestData.Touch(shims, "node.exe"); TestData.Touch(other, "node.exe");
        Assert.Equal($"{bin};{v22};{shims};{other}", NodeShims.PathWith([v22], $"{bin};{shims};{other}", shims));
        Assert.Equal($"{v22};{bin};{other};{shims}", NodeShims.PathWith([v22], $"{bin};{other};{shims}", shims));
        Assert.Equal($"{v22};{bin}", NodeShims.PathWith([v22], bin, shims));
        Assert.Equal(v22, NodeShims.PathWith([v22], null, shims));
    }

    [Fact]
    public void SaysWhatIsMissing()
    {
        var (_, node) = Setup("22.1.0", "20.11.0");
        var project = TestData.TempDirectory();
        Write(project, ".nvmrc", "18");
        var message = Assert.Throws<NodeShimException>(() => NodeShims.Resolve(node, "node", project)).Message;
        Assert.Contains(Path.Combine(project, ".nvmrc"), message);
        Assert.Contains("22.1.0、20.11.0", message);

        Write(project, ".nvmrc", "twenty");
        Assert.Contains("twenty", Assert.Throws<NodeShimException>(() => NodeShims.Resolve(node, "node", project)).Message);
    }

    [Fact]
    public void ReplacesOutdatedShims()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var source = Path.Combine(TestData.TempDirectory(), "shim.exe");
        File.WriteAllText(source, "one"); NodeShims.Install(paths, source);
        File.WriteAllText(source, "two"); NodeShims.Install(paths, source);
        Assert.Equal(["node.exe", "npm.cmd", "npm.exe", "npx.cmd", "npx.exe"], Directory.GetFiles(paths.NodeShimDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("two", File.ReadAllText(Path.Combine(paths.NodeShimDirectory, "npm.exe")));
    }

    private static (string, string, bool) Describe(NodeRequirement? r) => (r!.File, r.Text, r.PreferDefault);
    private static void Write(string directory, string name, string text) { Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory, name), text); }
    private static string Root(StoragePaths paths, string version) => paths.ManagedRuntimeDirectory(RuntimeType.Node, version);

    private static (StoragePaths Paths, string NodeDirectory) Setup(params string[] versions)
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        foreach (var root in versions.Select(v => Root(paths, v)).Append(paths.RuntimeLink(RuntimeType.Node)))
        {
            TestData.Touch(root, "node.exe");
            foreach (var name in new[] { "npm", "npx" }) TestData.Touch(Path.Combine(root, "node_modules", "npm", "bin"), $"{name}-cli.js");
        }
        NodeShims.WriteIndex(paths, versions.Select(v => new InstalledRuntime { Runtime = RuntimeType.Node, Version = v, Source = BinarySource.ManagedDownload, RootDirectory = Root(paths, v), ExecutablePath = Path.Combine(Root(paths, v), "node.exe") }));
        return (paths, Path.GetDirectoryName(paths.NodeShimIndexFile)!);
    }
}
