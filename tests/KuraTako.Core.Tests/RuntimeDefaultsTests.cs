using System.Text.RegularExpressions;
using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

public class RuntimeDefaultsTests
{
    [Fact]
    public void PutsEntriesFirstAndKeepsTheRestAsWritten()
    {
        var env = new FakeEnvironment { Variables = { ["LOCALAPPDATA"] = @"C:\Users\amy\AppData\Local" } };
        string[] ours = [@"C:\Users\amy\AppData\Local\KuraTako\runtimes\node\current", @"C:\Users\amy\AppData\Local\KuraTako\runtimes\node\current\bin"];

        Assert.Equal(string.Join(';', ours), RuntimeDefaults.WithEntriesFirst(null, ours, env.Expand));
        Assert.Equal($"{ours[0]};{ours[1]};%USERPROFILE%\\scoop\\shims;C:\\tools",
            RuntimeDefaults.WithEntriesFirst(@"%USERPROFILE%\scoop\shims;;%LOCALAPPDATA%\KuraTako\runtimes\NODE\current\;C:\tools;" + ours[1], ours, env.Expand));

        // Already first, as written: the very same value comes back, so nothing is written.
        var already = $"{ours[0]};{ours[1]};;C:\\tools;";
        Assert.Same(already, RuntimeDefaults.WithEntriesFirst(already, ours, env.Expand));

        Assert.Equal(@"%USERPROFILE%\scoop\shims;C:\tools", RuntimeDefaults.WithoutEntries($"{ours[0]};%USERPROFILE%\\scoop\\shims;{ours[1]};C:\\tools", ours, env.Expand));
        var untouched = @"C:\tools;;C:\other;";
        Assert.Same(untouched, RuntimeDefaults.WithoutEntries(untouched, ours, env.Expand));
        Assert.Null(RuntimeDefaults.WithoutEntries(ours[1], ours, env.Expand));

        // The other runtime's folder may stay ahead: both defaults keep their place.
        string[] php = [@"C:\Users\amy\AppData\Local\KuraTako\runtimes\php\current"];
        var both = $"{php[0]};{ours[0]};{ours[1]};C:\\tools";
        Assert.Same(both, RuntimeDefaults.WithEntriesFirst(both, ours, env.Expand, php));
        Assert.Same(both, RuntimeDefaults.WithEntriesFirst(both, php, env.Expand, ours));
        Assert.Equal($"{php[0]};{ours[0]};{ours[1]};C:\\scoop;C:\\tools",
            RuntimeDefaults.WithEntriesFirst($"{php[0]};C:\\scoop;{ours[0]};{ours[1]};C:\\tools", ours, env.Expand, php));
    }

    [Fact]
    public void SettingTheFirstDefaultPutsTheJunctionOnPathOnce()
    {
        var (defaults, env, junctions, paths) = Setup();
        env.User["Path"] = @"%USERPROFILE%\scoop\shims";
        var php83 = Php(TestData.TempDirectory(), "8.3.30");
        var php82 = Php(TestData.TempDirectory(), "8.2.28");
        var link = paths.RuntimeLink(RuntimeType.Php);

        Assert.False(defaults.Status(RuntimeType.Php).IsManaged);
        defaults.SetDefault(php83);

        Assert.Equal($"{paths.ShimDirectory(RuntimeType.Php)};{link};%USERPROFILE%\\scoop\\shims", env.User["Path"]);
        Assert.Equal($"{link}\\cli;{link}\\cli\\conf.d", env.User["PHP_INI_SCAN_DIR"]);
        Assert.Equal(1, env.Broadcasts);
        var status = defaults.Status(RuntimeType.Php);
        Assert.True(status is { IsManaged: true, UsesDefault: true, NeedsRepair: false, TargetMissing: false });
        Assert.Equal(Path.Combine(link, "php.exe"), status.Effective?.Path);
        Assert.Same(php83, RuntimeDefaults.Find([php82, php83], status.Effective?.Program));

        // Switching only re-points the junction: no variable changes, so terminals already open follow it.
        defaults.SetDefault(php82);
        Assert.Equal(1, env.Broadcasts);
        Assert.Equal(php82.RootDirectory, junctions.Target(link));
        Assert.Same(php82, RuntimeDefaults.Find([php82, php83], defaults.Status(RuntimeType.Php).Effective?.Program));
    }

    [Fact]
    public void NodeAlsoGetsItsGlobalPackagesFolder()
    {
        var (defaults, env, _, paths) = Setup();
        var node = Node(TestData.TempDirectory(), "22.22.0");
        defaults.SetDefault(node);

        var link = paths.RuntimeLink(RuntimeType.Node);
        Assert.Equal($"{paths.ShimDirectory(RuntimeType.Node)};{link};{Path.Combine(link, "bin")}", env.User["Path"]);
        Assert.False(env.User.ContainsKey("PHP_INI_SCAN_DIR"));
        Assert.True(defaults.Status(RuntimeType.Node).UsesDefault);
    }

    [Fact]
    public void TheShimsStayAheadOfTheDefault()
    {
        var (defaults, env, _, paths) = Setup();
        var (shims, link) = (paths.ShimDirectory(RuntimeType.Node), paths.RuntimeLink(RuntimeType.Node));
        env.User["Path"] = @"C:\tools";
        Assert.False(defaults.AddShims(RuntimeType.Node));
        TestData.Touch(shims, "node.exe");
        TestData.Touch(Path.GetDirectoryName(paths.ShimIndexFile(RuntimeType.Node))!, RuntimeShims.IndexFileName);
        defaults.SetDefault(Node(TestData.TempDirectory(), "22.22.0"));
        var expected = $"{shims};{link};{Path.Combine(link, "bin")};C:\\tools";
        Assert.Equal(expected, env.User["Path"]);
        // The shims are not reported as another Node.js in front of the default.
        Assert.True(defaults.Status(RuntimeType.Node) is { ShimsMissing: false, UsesDefault: true, NeedsRepair: false });

        // Switching the default and repairing keep the shims first.
        defaults.SetDefault(Node(TestData.TempDirectory(), "24.1.0"));
        Assert.Equal(expected, env.User["Path"]);
        var scoop = TestData.TempDirectory(); TestData.Touch(scoop, "node.exe");
        env.User["Path"] = $"{scoop};{expected}";
        Assert.True(defaults.Status(RuntimeType.Node).NeedsRepair);
        defaults.Repair(RuntimeType.Node);
        Assert.StartsWith($"{shims};{link};", env.User["Path"]);

        // Behind the default the shims would never run.
        env.User["Path"] = $"{link};{shims};{scoop}";
        Assert.True(defaults.Status(RuntimeType.Node) is { ShimsBehindDefault: true, NeedsRepair: true });
        defaults.Repair(RuntimeType.Node);
        Assert.True(defaults.Status(RuntimeType.Node) is { ShimsBehindDefault: false, NeedsRepair: false });

        defaults.Clear(RuntimeType.Node);
        Assert.Equal(scoop, env.User["Path"]);
        Assert.False(Directory.Exists(shims));
    }

    [Fact]
    public void AddsTheShimsToADefaultSetByAnEarlierVersion()
    {
        var (defaults, env, _, paths) = Setup();
        defaults.SetDefault(Node(TestData.TempDirectory(), "22.22.0"));
        var link = paths.RuntimeLink(RuntimeType.Node);
        env.User["Path"] = $"%USERPROFILE%\\bin;{link};{Path.Combine(link, "bin")};C:\\tools";
        var broadcasts = env.Broadcasts;

        Assert.True(defaults.Status(RuntimeType.Node) is { ShimsMissing: true, NeedsRepair: false });
        Assert.False(defaults.Status(RuntimeType.Php).ShimsMissing);
        Assert.True(defaults.AddShims(RuntimeType.Node));
        Assert.Equal($"%USERPROFILE%\\bin;{paths.ShimDirectory(RuntimeType.Node)};{link};{Path.Combine(link, "bin")};C:\\tools", env.User["Path"]);
        Assert.False(defaults.AddShims(RuntimeType.Node));
        Assert.Equal(broadcasts + 1, env.Broadcasts);
    }

    [Fact]
    public void ReportsWhatTheMachinePathPutsFirst()
    {
        var (defaults, env, _, _) = Setup();
        var laragon = TestData.TempDirectory();
        TestData.Touch(laragon, "php.exe");
        var tools = TestData.TempDirectory();
        TestData.Touch(tools, "php.cmd");
        env.Machine["Path"] = $@"C:\Windows\system32;{tools};{laragon}";

        var before = defaults.Status(RuntimeType.Php);
        Assert.False(before.IsManaged);
        Assert.Equal((Path.Combine(tools, "php.cmd"), PathScope.Machine), (before.Effective?.Path, before.Effective?.Scope));
        Assert.Empty(before.Ahead);

        defaults.SetDefault(Php(TestData.TempDirectory(), "8.4.29"));
        var after = defaults.Status(RuntimeType.Php);
        Assert.Equal([Path.Combine(tools, "php.cmd"), Path.Combine(laragon, "php.exe")], after.MachineAhead.Select(c => c.Path));
        Assert.False(after.UsesDefault);
        Assert.False(after.NeedsRepair); // only an administrator can change the machine PATH
    }

    [Fact]
    public void RepairsWhatScoopChangesAfterwards()
    {
        var (defaults, env, _, paths) = Setup();
        defaults.SetDefault(Php(TestData.TempDirectory(), "8.3.30"));
        defaults.SetDefault(Node(TestData.TempDirectory(), "22.22.0"));
        Assert.False(defaults.Repair(RuntimeType.Php));

        // What `scoop install nodejs-lts php` does: its folders first on the user PATH, its own ini folders.
        var scoopNode = TestData.TempDirectory();
        TestData.Touch(scoopNode, "node.exe");
        env.User["Path"] = $"{scoopNode};{Path.Combine(scoopNode, "bin")};" + env.User["Path"];
        env.User["PHP_INI_SCAN_DIR"] = @"C:\scoop\apps\php\current\cli;C:\scoop\apps\php\current\cli\conf.d";

        var node = defaults.Status(RuntimeType.Node);
        Assert.True(node.NeedsRepair);
        Assert.Equal(PathScope.User, Assert.Single(node.Ahead).Scope);
        Assert.Equal(@"C:\scoop\apps\php\current\cli;C:\scoop\apps\php\current\cli\conf.d", defaults.Status(RuntimeType.Php).ChangedIniScanDirectory);

        var broadcasts = env.Broadcasts;
        Assert.True(defaults.Repair(RuntimeType.Node));
        Assert.True(defaults.Repair(RuntimeType.Php));
        Assert.Equal(broadcasts + 2, env.Broadcasts);
        Assert.StartsWith(paths.ShimDirectory(RuntimeType.Node) + ";" + paths.RuntimeLink(RuntimeType.Node) + ";", env.User["Path"]);
        Assert.Contains($";{scoopNode};", env.User["Path"]);
        Assert.True(defaults.Status(RuntimeType.Node).UsesDefault);
        Assert.False(defaults.Status(RuntimeType.Php).NeedsRepair);

        // Scoop's `uninstall php` deletes PHP_INI_SCAN_DIR whoever set it.
        env.User.Remove("PHP_INI_SCAN_DIR");
        Assert.Equal(string.Empty, defaults.Status(RuntimeType.Php).ChangedIniScanDirectory);
        Assert.True(defaults.Repair(RuntimeType.Php));
    }

    [Fact]
    public void RepairDoesNothingWithoutADefault()
    {
        var (defaults, env, _, _) = Setup();
        env.User["PHP_INI_SCAN_DIR"] = @"C:\scoop\apps\php\current\cli";
        Assert.False(defaults.Repair(RuntimeType.Php));
        Assert.Equal(0, env.Broadcasts);
        Assert.False(env.User.ContainsKey("Path"));
    }

    [Fact]
    public void ClearingGivesPhpIniScanningBackToScoop()
    {
        var (defaults, env, junctions, paths) = Setup();
        var scoop = TestData.TempDirectory();
        var current = Path.Combine(scoop, "apps", "php", "current");
        Directory.CreateDirectory(Path.Combine(current, "cli", "conf.d"));
        var shims = Path.Combine(scoop, "shims");
        TestData.Touch(shims, "php.exe");
        File.WriteAllText(Path.Combine(shims, "php.shim"), $"path = \"{Path.Combine(current, "php.exe")}\"\n");
        env.User["Path"] = shims;

        defaults.SetDefault(Php(TestData.TempDirectory(), "8.3.30"));
        defaults.Clear(RuntimeType.Php);

        Assert.Equal(shims, env.User["Path"]);
        Assert.Equal($"{current}\\cli;{current}\\cli\\conf.d", env.User["PHP_INI_SCAN_DIR"]);
        Assert.Null(junctions.Target(paths.RuntimeLink(RuntimeType.Php)));
        var status = defaults.Status(RuntimeType.Php);
        Assert.False(status.IsManaged);
        Assert.Equal(Path.Combine(current, "php.exe"), status.Effective?.Program);

        // No Scoop PHP left to read its own ini folders: the variable goes away.
        env.User.Remove("Path");
        defaults.SetDefault(Php(TestData.TempDirectory(), "8.2.28"));
        defaults.Clear(RuntimeType.Php);
        Assert.False(env.User.ContainsKey("Path"));
        Assert.False(env.User.ContainsKey("PHP_INI_SCAN_DIR"));
    }

    [Fact]
    public void CleansUpWhatARemovedScoopLeftBehind()
    {
        var (defaults, env, junctions, paths) = Setup();
        var scoop = TestData.TempDirectory();
        var phpCurrent = Path.Combine(scoop, "apps", "php83", "current");
        TestData.Touch(phpCurrent, "php.exe");
        var node = TestData.TempDirectory();
        defaults.SetDefault(Php(phpCurrent, "8.3.38"));
        defaults.SetDefault(Node(node, "22.24.0"));
        Assert.Equal([RuntimeType.Php], defaults.LinkedInto(scoop));
        Assert.Empty(defaults.LinkedInto(Path.Combine(scoop, "apps", "nodejs22")));

        // Scoop's entries go, as written or through a variable; the rest keep their order and form.
        env.Variables["SCOOP_HOME"] = scoop;
        var ours = env.User["Path"];
        env.User["Path"] = $"{Path.Combine(scoop, "shims")};{ours};%SCOOP_HOME%\\apps\\nodejs22\\current\\bin;%USERPROFILE%\\bin;\"{Path.Combine(scoop, "apps", "git", "current", "cmd")}\"";
        env.User["PHP_INI_SCAN_DIR"] = $"{Path.Combine(scoop, "apps", "php83", "current", "cli")};{Path.Combine(scoop, "apps", "php83", "current", "cli", "conf.d")}";
        var broadcasts = env.Broadcasts;
        Assert.True(defaults.RemoveVariablesInside(scoop));
        Assert.Equal($"{ours};%USERPROFILE%\\bin", env.User["Path"]);
        Assert.False(env.User.ContainsKey("PHP_INI_SCAN_DIR"));
        Assert.Equal(broadcasts + 1, env.Broadcasts);
        Assert.False(defaults.RemoveVariablesInside(scoop));

        // KuraTako's own PHP_INI_SCAN_DIR (outside Scoop) stays.
        env.User["PHP_INI_SCAN_DIR"] = defaults.IniScanDirectory;
        Assert.False(defaults.RemoveVariablesInside(scoop));
        Assert.Equal(defaults.IniScanDirectory, env.User["PHP_INI_SCAN_DIR"]);

        Assert.Null(RuntimeDefaults.WithoutEntriesInside(Path.Combine(scoop, "shims"), scoop, env.Expand));
        var untouched = @"C:\tools;;C:\other;";
        Assert.Same(untouched, RuntimeDefaults.WithoutEntriesInside(untouched, scoop, env.Expand));
        _ = junctions;
        _ = paths;
    }

    [Fact]
    public void NoticesADefaultWhoseFolderIsGone()
    {
        var (defaults, _, junctions, paths) = Setup();
        var php = Php(TestData.TempDirectory(), "8.3.30");
        defaults.SetDefault(php);
        File.Delete(Path.Combine(paths.RuntimeLink(RuntimeType.Php), "php.exe"));
        junctions.Retarget(paths.RuntimeLink(RuntimeType.Php), Path.Combine(php.RootDirectory, "gone"));

        var status = defaults.Status(RuntimeType.Php);
        Assert.True(status is { IsManaged: true, TargetMissing: true, UsesDefault: false });
    }

    [Fact]
    public void PointsScoopDefaultsAtTheCurrentLink()
    {
        var app = Path.Combine(TestData.TempDirectory(), "apps", "php84");
        var scoop = Php(Path.Combine(app, "8.4.29"), "8.4.29") with { Source = BinarySource.Scoop, PackageName = "php84" };
        Assert.Equal(Path.Combine(app, "current"), RuntimeDefaults.LinkTarget(scoop));
        Assert.Same(scoop, RuntimeDefaults.Find([scoop], Path.Combine(app, "current", "php.exe")));

        var custom = Php(TestData.TempDirectory(), "8.3.30");
        Assert.Equal(custom.RootDirectory, RuntimeDefaults.LinkTarget(custom));
        Assert.Null(RuntimeDefaults.Find([custom], null));

        var status = new RuntimeDefaultStatus { Runtime = RuntimeType.Php, IsManaged = true, Target = Path.Combine(app, "current") };
        Assert.True(RuntimeDefaults.IsWithin(status, app));
        Assert.False(RuntimeDefaults.IsWithin(status, app + "-old"));
        Assert.False(RuntimeDefaults.IsWithin(status with { IsManaged = false }, app));
    }

    [Theory]
    [InlineData("path = \"C:\\scoop\\apps\\php\\current\\php.exe\"", @"C:\scoop\apps\php\current\php.exe")]
    [InlineData("path = C:\\scoop\\apps\\php\\current\\php.exe\nargs = -n", @"C:\scoop\apps\php\current\php.exe")]
    [InlineData("args = x", null)]
    [InlineData("path = relative\\php.exe", null)]
    public void ReadsScoopShims(string shim, string? expected)
    {
        var dir = TestData.TempDirectory();
        File.WriteAllText(Path.Combine(dir, "php.shim"), shim);
        Assert.Equal(expected, RuntimeDefaults.ScoopShimTarget(Path.Combine(dir, "php.exe")));
        Assert.Null(RuntimeDefaults.ScoopShimTarget(Path.Combine(dir, "node.exe")));
    }

    private static (RuntimeDefaults, FakeEnvironment, FakeJunctions, StoragePaths) Setup()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var env = new FakeEnvironment();
        var junctions = new FakeJunctions();
        return (new RuntimeDefaults(paths, env, junctions), env, junctions, paths);
    }

    private static InstalledRuntime Php(string root, string version) => Runtime(RuntimeType.Php, root, version);
    private static InstalledRuntime Node(string root, string version) => Runtime(RuntimeType.Node, root, version);

    private static InstalledRuntime Runtime(RuntimeType runtime, string root, string version)
    {
        var exe = TestData.Touch(root, runtime.Metadata().Executable);
        return new InstalledRuntime { Runtime = runtime, Version = version, Source = BinarySource.Custom, RootDirectory = root, ExecutablePath = exe };
    }

    private sealed class FakeEnvironment : IUserEnvironment
    {
        public Dictionary<string, string> User { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Machine { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase) { ["USERPROFILE"] = @"C:\Users\amy" };
        public int Broadcasts { get; private set; }

        public string? GetUser(string name) => User.GetValueOrDefault(name);
        public string? GetMachine(string name) => Machine.GetValueOrDefault(name);
        public void Broadcast() => Broadcasts++;
        public string Expand(string value) => Regex.Replace(value, "%([^%]+)%", m => Variables.GetValueOrDefault(m.Groups[1].Value) ?? m.Value);

        public void SetUser(string name, string? value)
        {
            if (value is null) User.Remove(name);
            else User[name] = value;
        }
    }

    /// <summary>A folder holding a copy of the target's files stands in for the junction (creating one needs Win32).</summary>
    private sealed class FakeJunctions : IJunctions
    {
        private readonly Dictionary<string, string> _targets = new(StringComparer.OrdinalIgnoreCase);

        public string? Target(string link) => _targets.GetValueOrDefault(link);
        public void Retarget(string link, string target) => _targets[link] = target;

        public void Create(string link, string target)
        {
            Assert.False(Directory.Exists(link), "a junction is only created where there is nothing");
            Directory.CreateDirectory(link);
            foreach (var file in Directory.GetFiles(target)) File.Copy(file, Path.Combine(link, Path.GetFileName(file)));
            _targets[link] = target;
        }

        public void Delete(string link)
        {
            if (Directory.Exists(link)) Directory.Delete(link, recursive: true);
            _targets.Remove(link);
        }
    }
}
