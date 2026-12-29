using System.Runtime.InteropServices;
using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

/// <summary>
/// The invariants behind switching Node.js by project. The PATH operations depend only on the kind and order of the entries, so they
/// are checked against every PATH up to a given length instead of a random sample.
/// </summary>
public class ProjectSwitchingPropertyTests
{
    [Theory]
    [InlineData(RuntimeType.Php)]
    [InlineData(RuntimeType.Node)]
    public void Exhaustive_UserPathKeepsTheShimsFirstAndEverythingElseInOrder(RuntimeType runtime)
    {
        var paths = new StoragePaths(TestData.TempDirectory()); var env = new PathEnvironment(); var defaults = new RuntimeDefaults(paths, env, new NoJunctions());
        var (shims, link) = (paths.ShimDirectory(runtime), paths.RuntimeLink(runtime)); var bin = Path.Combine(link, "bin");
        var (otherNode, tools) = (TestData.TempDirectory(), TestData.TempDirectory());
        foreach (var dir in new[] { link, otherNode }) TestData.Touch(dir, runtime.Metadata().Executable);
        string[] ours = runtime == RuntimeType.Node ? [shims, link, bin] : [shims, link];
        env.IniScan = defaults.IniScanDirectory;

        // Every PATH of up to four entries, repeats included, and every order of all of them.
        string[] kinds = [.. ours, otherNode, tools];
        foreach (var path in Sequences(kinds, 4).Concat(Orders(kinds)))
        {
            var text = string.Join(';', path); var rest = path.Except(ours).Any() ? path.Where(e => !ours.Contains(e)).ToArray() : [];
            int At(string e) => Array.IndexOf(path, e);
            var managed = At(link) >= 0; var first = path.ToList().FindIndex(e => e != shims && ours.Contains(e));
            (env.Path, env.IniScan) = (text, defaults.IniScanDirectory);
            var status = defaults.Status(runtime);
            Check(status.IsManaged == managed && status.ShimsMissing == (managed && At(shims) < 0), "status", text);
            Check(status.NeedsRepair == (managed && (At(shims) > first || (At(otherNode) >= 0 && At(otherNode) < At(link)))), "NeedsRepair", text);

            // Upgrading inserts one entry and touches nothing else; it happens once.
            Check(defaults.AddShims(runtime) == status.ShimsMissing, "AddShims result", text);
            Check(env.Path == (status.ShimsMissing ? string.Join(';', [.. path[..first], shims, .. path[first..]]) : text), "AddShims", text);
            Check(!defaults.AddShims(runtime) && !defaults.Status(runtime).ShimsMissing, "AddShims twice", text);

            env.Path = text;
            defaults.Repair(runtime);
            Check(env.Path == (managed ? string.Join(';', [.. ours, .. rest]) : text), "Repair", text);
            Check(!defaults.Status(runtime).NeedsRepair && !defaults.Repair(runtime), "Repair twice", text);

            env.Path = text;
            defaults.Clear(runtime);
            Check((env.Path ?? string.Empty) == string.Join(';', rest), "Clear", text);
        }
    }

    [Fact]
    public void Exhaustive_PhpAndNodeDoNotPushEachOtherAside()
    {
        var paths = new StoragePaths(TestData.TempDirectory()); var env = new PathEnvironment(); var defaults = new RuntimeDefaults(paths, env, new NoJunctions());
        var other = TestData.TempDirectory(); RuntimeType[] both = [RuntimeType.Php, RuntimeType.Node];
        foreach (var r in both) foreach (var dir in new[] { paths.RuntimeLink(r), other }) TestData.Touch(dir, r.Metadata().Executable);
        string[] ours = [.. both.SelectMany(defaults.PathEntries)]; string[] kinds = [.. ours, other];
        foreach (var path in Sequences(kinds, 3).Concat(Orders(kinds)))
        {
            var text = string.Join(';', path); (env.Path, env.IniScan) = (text, defaults.IniScanDirectory);
            foreach (var r in both) defaults.AddShims(r);
            foreach (var r in both) defaults.Repair(r);
            Check(both.All(r => defaults.Status(r) is { NeedsRepair: false, ShimsMissing: false }), "Status after repairing both", text);
            Check(both.All(r => !defaults.Repair(r)), "Repair again", text);
            Check((env.Path ?? "").Split(';').Count(e => e == other) == path.Count(e => e == other), "Other entries", text);
            // Giving up one default leaves the other exactly as it was.
            var node = (env.Path ?? "").Split(';').Where(e => !defaults.PathEntries(RuntimeType.Php).Contains(e));
            defaults.Clear(RuntimeType.Php);
            Check((env.Path ?? "") == string.Join(';', node), "Clear PHP", text);
        }
    }

    [Fact]
    public void Exhaustive_ProgramsGetTheVersionBeforeAnyOtherNodeAndAfterTheProjectsOwnFolders()
    {
        var (shims, other, tools) = (TestData.TempDirectory(), TestData.TempDirectory(), TestData.TempDirectory());
        foreach (var dir in new[] { shims, other }) TestData.Touch(dir, "node.exe");
        string[] version = [Path.Combine(tools, "v22"), Path.Combine(tools, "global")];
        foreach (var path in Sequences([shims, $"\"{shims}\"", other, tools, "relative", ""], 5))
        {
            var text = string.Join(';', path); if (text.Length == 0) continue;
            var first = path.ToList().FindIndex(e => e.Trim('"') == shims || e == other);
            var at = first >= 0 && path[first] != other ? first : 0;
            Check(RuntimeShims.PathWith(version, text, shims, "node.exe") == string.Join(';', [.. path[..at], .. version, .. path[at..]]), "PathWith", text);
        }
    }

    [Fact]
    public void Prop_RunsTheNewestInstalledVersionInRangeOrSaysThereIsNone()
    {
        Prop.ForAll(rng => (Versions: Enumerable.Range(0, rng.Next(0, 5)).Select(_ => (Major: rng.Next(20, 24), Minor: rng.Next(0, 3), Exists: rng.Next(5) > 0)).DistinctBy(v => (v.Major, v.Minor)).ToArray(), Wanted: rng.Next(19, 25), Engines: rng.Next(2) == 0, Default: rng.Next(0, 5)), c =>
        {
            var paths = new StoragePaths(TestData.TempDirectory()); var link = paths.RuntimeLink(RuntimeType.Node); TestData.Touch(link, "node.exe");
            string Root(int major, int minor) => paths.ManagedRuntimeDirectory(RuntimeType.Node, $"{major}.{minor}.0");
            foreach (var v in c.Versions.Where(v => v.Exists)) TestData.Touch(Root(v.Major, v.Minor), "node.exe");
            RuntimeShims.WriteIndex(paths, RuntimeType.Node, c.Versions.Select(v => Installed($"{v.Major}.{v.Minor}.0", Root(v.Major, v.Minor))));
            var project = TestData.TempDirectory();
            if (c.Engines) File.WriteAllText(Path.Combine(project, "package.json"), $$"""{ "engines": { "node": ">={{c.Wanted}}" } }"""); else File.WriteAllText(Path.Combine(project, ".nvmrc"), $"v{c.Wanted}");
            var target = c.Default < c.Versions.Length ? c.Versions[c.Default] : default;

            var fits = c.Versions.Where(v => v.Exists && (c.Engines ? v.Major >= c.Wanted : v.Major == c.Wanted)).OrderByDescending(v => (v.Major, v.Minor)).ToList();
            var expected = fits.Count == 0 ? null : c.Engines && fits.Contains(target) ? link : Root(fits[0].Major, fits[0].Minor);
            string? actual; try { actual = RuntimeShims.Resolve(Path.GetDirectoryName(link)!, "node", project, l => l == link && target.Major > 0 ? Root(target.Major, target.Minor) : null).Executable; } catch (ShimException) { actual = null; }
            Assert.Equal(expected is null ? null : Path.Combine(expected, "node.exe"), actual);
        }, trials: 150);
    }

    [Fact]
    public void Prop_TheNearestRequirementOutsideNodeModulesWins()
    {
        string[] names = [".nvmrc", ".node-version", "package.json"];
        Prop.ForAll(rng => Enumerable.Range(0, 5).Select(_ => (Modules: rng.Next(5) == 0, Files: rng.Next(8) & rng.Next(8))).ToArray(), levels =>
        {
            var dir = TestData.TempDirectory(); (string File, string Text)? expected = null;
            for (var i = 0; i < levels.Length; i++)
            {
                dir = Path.Combine(dir, levels[i].Modules ? "node_modules" : $"d{i}"); Directory.CreateDirectory(dir);
                for (var f = names.Length - 1; f >= 0; f--)
                {
                    if ((levels[i].Files & (1 << f)) == 0) continue;
                    var (file, text) = (Path.Combine(dir, names[f]), $"{10 + i}.{f}"); File.WriteAllText(file, f == 2 ? $$"""{ "engines": { "node": "{{text}}" } }""" : text);
                    if (!levels[..(i + 1)].Any(l => l.Modules)) expected = (file, text);
                }
            }
            var found = RuntimeProjects.Find(RuntimeType.Node, dir);
            Assert.Equal(expected, found is null ? null : (found.File, found.Text));
        }, trials: 150);
    }

    /// <summary>Counterexamples found: half a surrogate pair in engines.node, and an empty path in versions.json, ended the shim with an unhandled exception.</summary>
    [Fact]
    public void Prop_NoFileContentCrashesTheShim()
    {
        string[] fixedCases = ["\"\\ud800\"", "\">=18\\udfff\"", "null", "\"\"", "\"C:\\u0000x\"", "1", "[]", "{}", "\"relative\""];
        var node = TestData.TempDirectory(); TestData.Touch(Path.Combine(node, "current"), "node.exe"); TestData.Touch(Path.Combine(node, "current"), "php.exe");
        var project = TestData.TempDirectory(); var n = 0;
        Prop.ForAll(rng => n < fixedCases.Length ? fixedCases[n++] : rng.Next(2) == 0 ? Gen.NastyString(rng) : $"\"{Gen.NastyString(rng)}\"", value =>
        {
            foreach (var (package, index, nvmrc) in new[] { ($$"""{ "engines": { "node": {{value}} } }""", """{ "versions": [] }""", null), ("{}", $$"""{ "versions": [{ "version": {{value}}, "root": {{value}}, "link": {{value}} }] }""", "22"), (value, value, value) })
            {
                File.WriteAllText(Path.Combine(project, "package.json"), package); File.WriteAllText(Path.Combine(node, RuntimeShims.IndexFileName), index);
                if (nvmrc is null) File.Delete(Path.Combine(project, ".nvmrc")); else File.WriteAllText(Path.Combine(project, ".nvmrc"), nvmrc);
                try { RuntimeShims.Resolve(node, "node", project); } catch (ShimException) { }

                File.WriteAllText(Path.Combine(project, "composer.json"), package.Replace("engines", "require").Replace("\"node\"", "\"php\"")); if (nvmrc is null) File.Delete(Path.Combine(project, ".php-version")); else File.WriteAllText(Path.Combine(project, ".php-version"), nvmrc);
                try { RuntimeShims.Resolve(node, "php", project); } catch (ShimException) { }
            }
        }, Prop.ShrinkString, trials: 300);
    }

    [Fact]
    public void Exhaustive_EveryLtsNameMeansItsOwnReleaseLine()
    {
        string[] names = ["argon", "boron", "carbon", "dubnium", "erbium", "fermium", "gallium", "hydrogen", "iron", "jod", "krypton", "lithium"];
        for (var i = 0; i < names.Length; i++)
            for (var major = 0; major < 40; major++) Assert.Equal(major == 4 + 2 * i, RuntimeProjects.ParseVersion(RuntimeType.Node, $"lts/{names[i]}")!.Contains(new SemanticVersion($"{major}.9.1")));
    }

    [Fact]
    public void Prop_ArgumentsReachTheProgramUnchanged()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string alphabet = "ab \t\"\\'^%&中";
        Prop.ForAll(rng => (rng.Next(2) == 0 ? "\"C:\\Program Files\\n\\node.exe\"" : @"C:\n\node.exe") + (rng.Next(6) == 0 ? "" : " " + string.Concat(Enumerable.Range(0, rng.Next(0, 24)).Select(_ => alphabet[rng.Next(alphabet.Length)]))), line =>
            Assert.Equal(Split(line)[1..], Split("\"C:\\real path\\node.exe\"" + RuntimeShims.ArgumentTail(line))[1..]), trials: 2000);
    }

    [Fact]
    public void AShimThatCannotBeRenamedKeepsWorking()
    {
        // Not covered: the new file failing to take its place after the old one was renamed, which Install undoes.
        if (!OperatingSystem.IsWindows()) return; // only there does an open file refuse to be renamed
        var paths = new StoragePaths(TestData.TempDirectory()); var source = Path.Combine(TestData.TempDirectory(), "shim.exe"); var target = Path.Combine(paths.ShimDirectory(RuntimeType.Node), "node.exe");
        File.WriteAllText(source, "one"); RuntimeShims.Install(paths, RuntimeType.Node, source); File.WriteAllText(source, "two");
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.ThrowsAny<IOException>(() => RuntimeShims.Install(paths, RuntimeType.Node, source));
        Assert.Equal("one", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(paths.ShimDirectory(RuntimeType.Node), "*.new"));
        RuntimeShims.Install(paths, RuntimeType.Node, source); Assert.Equal("two", File.ReadAllText(target));
    }

    private static InstalledRuntime Installed(string version, string root) => new() { Runtime = RuntimeType.Node, Version = version, Source = BinarySource.ManagedDownload, RootDirectory = root, ExecutablePath = Path.Combine(root, "node.exe") };
    private static void Check(bool holds, string what, string path) { if (!holds) Assert.Fail($"{what} is wrong for the PATH: {path}"); }

    private static IEnumerable<string[]> Sequences(string[] items, int maxLength)
    {
        IEnumerable<string[]> current = [[]];
        for (var length = 0; ; length++) { foreach (var s in current) yield return s; if (length == maxLength) yield break; current = current.SelectMany(s => items, (s, i) => (string[])[.. s, i]); }
    }

    private static IEnumerable<string[]> Orders(string[] items) => items.Length == 0 ? [[]] : items.SelectMany(i => Orders([.. items.Where(x => x != i)]), (i, rest) => (string[])[i, .. rest]);

    private static string[] Split(string line)
    {
        var argv = CommandLineToArgvW(line, out var count); Assert.NotEqual(0, argv);
        var result = new string[count]; for (var i = 0; i < count; i++) result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * nint.Size))!;
        Marshal.FreeHGlobal(argv); return result;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint CommandLineToArgvW(string line, out int count);

    private sealed class PathEnvironment : IUserEnvironment
    {
        public string? Path { get; set; }
        public string? IniScan { get; set; }
        public string? GetUser(string name) => name == RuntimeDefaults.PathVariable ? Path : name == RuntimeDefaults.IniScanVariable ? IniScan : null;
        public void SetUser(string name, string? value) { if (name == RuntimeDefaults.PathVariable) Path = value; else if (name == RuntimeDefaults.IniScanVariable) IniScan = value; }
        public string? GetMachine(string name) => null;
        public string Expand(string value) => value;
        public void Broadcast() { }
    }
    private sealed class NoJunctions : IJunctions { public void Create(string link, string target) { } public string? Target(string link) => null; public void Delete(string link) { } }
}
