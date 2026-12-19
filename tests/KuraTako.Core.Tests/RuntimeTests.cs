using System.Runtime.InteropServices;
using System.Text;
using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

public class RuntimeTests
{
    [Theory]
    [InlineData("php", RuntimeType.Php)]
    [InlineData("php84", RuntimeType.Php)]
    [InlineData("PHP74", RuntimeType.Php)]
    [InlineData("php-nts", RuntimeType.Php)]
    [InlineData("php86-nts", RuntimeType.Php)]
    [InlineData("nodejs", RuntimeType.Node)]
    [InlineData("nodejs-lts", RuntimeType.Node)]
    [InlineData("nodejs22", RuntimeType.Node)]
    [InlineData("php84-xdebug", null)]
    [InlineData("php-xdebug", null)]
    [InlineData("php-nts-xdebug", null)]
    [InlineData("phpstorm", null)]
    [InlineData("phpmyadmin", null)]
    [InlineData("php-lts", null)]
    [InlineData("nodejs-nightly", null)]
    [InlineData("nodejs-nts", null)]
    [InlineData("nvm", null)]
    [InlineData("composer", null)]
    [InlineData("mysql", null)]
    public void MatchesScoopAppNames(string app, RuntimeType? expected)
    {
        Assert.Equal(expected, RuntimeTypeExtensions.MatchScoopApp(app));
    }

    [Theory]
    [InlineData("php")]
    [InlineData("php-nts")]
    [InlineData("nodejs-lts")]
    public void DatabaseEnginesDoNotClaimRuntimePackages(string app)
    {
        Assert.Null(DatabaseEngineTypeExtensions.MatchScoopApp(app));
    }

    [Fact]
    public void CatalogPackagesInstallExactlyOneProduct()
    {
        foreach (var package in ScoopCatalog.All)
            Assert.True(package.Engine is null != package.Runtime is null, package.Name);
        Assert.Equal("PHP 8.4", ScoopCatalog.All.Single(p => p.Name == "php84").DisplayName);
        Assert.Equal("scoop bucket add versions; scoop install versions/nodejs22", ScoopCatalog.All.Single(p => p.Name == "nodejs22").InstallCommand);
        Assert.Single(ScoopCatalog.For(RuntimeType.Php), p => p.Recommended);
        Assert.Single(ScoopCatalog.For(RuntimeType.Node), p => p.Recommended);
    }

    [Fact]
    public void ScansScoopRuntimesWithManifestVersion()
    {
        var scoop = TestData.TempDirectory();
        var php = ScoopApp(scoop, "php84", "8.4.29", "php.exe");
        TestData.Touch(php, "php8ts.dll");
        var nts = ScoopApp(scoop, "php-nts", "8.6.1", "php.exe");
        TestData.Touch(nts, "php8.dll");
        var node = ScoopApp(scoop, "nodejs-lts", "26.15.1", "node.exe");
        ScoopApp(scoop, "php84-xdebug", "3.4.0", "php_xdebug.dll");               // an extension, not a PHP
        TestData.Touch(Path.Combine(scoop, "apps", "nodejs", "current"), "node.exe"); // install never finished
        ScoopApp(scoop, "mariadb", "11.4.10", @"bin\mariadbd.exe");                 // a database, listed elsewhere

        var runtimes = new BinaryScanner(new StoragePaths(TestData.TempDirectory())).ScanRuntimes([scoop], []);

        Assert.Equal(["php-nts", "php84", "nodejs-lts"], runtimes.Select(r => r.PackageName));
        var ts = runtimes.Single(r => r.PackageName == "php84");
        Assert.Equal((RuntimeType.Php, "8.4.29", BinarySource.Scoop, "TS"), (ts.Runtime, ts.Version, ts.Source, ts.Build));
        Assert.Equal(Path.Combine(php, "php.exe"), ts.ExecutablePath);
        Assert.Equal("NTS", runtimes.Single(r => r.PackageName == "php-nts").Build);
        var lts = runtimes.Single(r => r.Runtime == RuntimeType.Node);
        Assert.Equal(("26.15.1", node, (string?)null), (lts.Version, lts.RootDirectory, lts.Build));
    }

    [Fact]
    public void DetectsRuntimesInCustomAndManagedFolders()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var managed = Path.Combine(paths.BinDirectory, "php", "8.3.30");
        TestData.Touch(managed, "php.exe");
        Directory.CreateDirectory(Path.Combine(paths.BinDirectory, "node", "24.1.0")); // incomplete download

        // Laragon keeps each version in a folder named after it; nothing is run to find the version.
        var laragon = TestData.TempDirectory();
        var php82 = Path.Combine(laragon, "php-8.2.28-nts-Win32-vs16-x64");
        TestData.Touch(php82, "php.exe");
        TestData.Touch(php82, "php8.dll");
        TestData.Touch(php82, "php8phpdbg.dll");
        var node = Path.Combine(laragon, "node-v22.11.0-win-x64");
        TestData.Touch(node, "node.exe");

        var detected = Assert.Single(BinaryScanner.DetectRuntimes(php82));
        Assert.Equal((RuntimeType.Php, "8.2.28", BinarySource.Custom, "NTS"), (detected.Runtime, detected.Version, detected.Source, detected.Build));
        Assert.Empty(BinaryScanner.DetectRuntimes(laragon));
        Assert.Empty(BinaryScanner.DetectRuntimes(Path.Combine(laragon, "missing")));

        var runtimes = new BinaryScanner(paths).ScanRuntimes([], [php82, node, php82]);
        Assert.Equal(["PHP 8.3.30", "PHP 8.2.28", "Node.js 22.11.0"], runtimes.Select(r => r.DisplayName));
        Assert.Equal(BinarySource.ManagedDownload, runtimes[0].Source);
    }

    [Fact]
    public void TellsThreadSafeFromNtsBuilds()
    {
        var ts = TestData.TempDirectory();
        TestData.Touch(ts, "php8apache2_4.dll");
        TestData.Touch(ts, "php8phpdbg.dll");
        Assert.Null(BinaryScanner.PhpBuild(ts));
        TestData.Touch(ts, "php8ts.dll");
        Assert.Equal("TS", BinaryScanner.PhpBuild(ts));

        var old = TestData.TempDirectory();
        TestData.Touch(old, "php7.dll");
        Assert.Equal("NTS", BinaryScanner.PhpBuild(old));
        Assert.Null(BinaryScanner.PhpBuild(Path.Combine(old, "missing")));
    }

    [Theory]
    [InlineData((ushort)0x8664, Architecture.X64)]
    [InlineData((ushort)0x014C, Architecture.X86)]
    [InlineData((ushort)0xAA64, Architecture.Arm64)]
    [InlineData((ushort)0x01C4, null)]
    public void ReadsTheMachineFromThePeHeader(ushort machine, Architecture? expected)
    {
        var exe = Path.Combine(TestData.TempDirectory(), "app.exe");
        var bytes = new byte[0x80];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.TryWriteBytes(bytes.AsSpan(0x3C), 0x40);
        "PE\0\0"u8.CopyTo(bytes.AsSpan(0x40));
        BitConverter.TryWriteBytes(bytes.AsSpan(0x44), machine);
        File.WriteAllBytes(exe, bytes);

        Assert.Equal(expected, BinaryScanner.ReadPeArchitecture(exe));
    }

    [Fact]
    public void IgnoresFilesThatAreNotPeExecutables()
    {
        var dir = TestData.TempDirectory();
        Assert.Null(BinaryScanner.ReadPeArchitecture(TestData.Touch(dir, "empty.exe")));
        var text = Path.Combine(dir, "script.exe");
        File.WriteAllText(text, new string('x', 200));
        Assert.Null(BinaryScanner.ReadPeArchitecture(text));
        var truncated = Path.Combine(dir, "truncated.exe");
        var header = new byte[64];
        header[0] = (byte)'M';
        header[1] = (byte)'Z';
        BitConverter.TryWriteBytes(header.AsSpan(0x3C), 0x4000); // points past the end
        File.WriteAllBytes(truncated, header);
        Assert.Null(BinaryScanner.ReadPeArchitecture(truncated));
        Assert.Null(BinaryScanner.ReadPeArchitecture(Path.Combine(dir, "missing.exe")));

        if (OperatingSystem.IsWindows() && Environment.ProcessPath is { } self)
            Assert.Equal(RuntimeInformation.ProcessArchitecture, BinaryScanner.ReadPeArchitecture(self));
    }

    [Fact]
    public void RemovesRuntimesLikeDatabaseVersions()
    {
        var scoop = TestData.TempDirectory();
        var paths = new StoragePaths(TestData.TempDirectory());
        var pkg = Path.Combine(scoop, "apps", "nodejs22");
        var removal = BinaryRemoval.For(Runtime(BinarySource.Scoop, Path.Combine(pkg, "22.24.0"), "nodejs22"), scoop, paths);
        Assert.Equal(new BinaryRemoval(BinaryRemovalKind.ScoopUninstall, pkg, scoop, "nodejs22"), removal);

        var managed = Path.Combine(paths.BinDirectory, "node", "22.24.0");
        Assert.Equal(BinaryRemovalKind.DeleteFolder, BinaryRemoval.For(Runtime(BinarySource.ManagedDownload, managed), scoop, paths)?.Kind);
        var custom = TestData.TempDirectory();
        Assert.Equal(new BinaryRemoval(BinaryRemovalKind.ForgetFolder, custom), BinaryRemoval.For(Runtime(BinarySource.Custom, custom), scoop, paths));
        Assert.Null(BinaryRemoval.For(Runtime(BinarySource.Scoop, Path.Combine(TestData.TempDirectory(), "22.24.0"), "nodejs22"), scoop, paths));
    }

    [Fact]
    public void NodeTerminalPutsTheVersionAndItsGlobalPackagesFirst()
    {
        var root = Path.Combine(TestData.TempDirectory(), "O'Brien", "nodejs22", "22.24.0");
        var prefix = Path.Combine(TestData.TempDirectory(), "persist", "nodejs22", "bin");
        Directory.CreateDirectory(prefix);
        var variable = $"KURATAKO_TEST_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(variable, Path.GetDirectoryName(prefix));
        try
        {
            TestData.Touch(root, "node.exe");
            File.WriteAllText(TestData.Touch(root, Path.Combine("node_modules", "npm", "npmrc")), $"; comment\nprefixes=nope\nprefix=${{{variable}}}{Path.DirectorySeparatorChar}bin\ncache=x\n");
            var node = Runtime(BinarySource.Scoop, root, "nodejs22", RuntimeType.Node);

            Assert.Equal([root, prefix], RuntimeTerminal.PathEntries(node));
            var script = RuntimeTerminal.Script(node, @"C:\Users\amy\My 'App'");
            Assert.StartsWith($"$env:PATH = '{root.Replace("'", "''")};{prefix};' + $env:PATH; ", script);
            Assert.Contains("Set-Location -LiteralPath 'C:\\Users\\amy\\My ''App'''; ", script);
            Assert.DoesNotContain("PHP_INI_SCAN_DIR", script);
            Assert.Equal("KuraTako · Node.js 22.24.0", RuntimeTerminal.WindowTitle(node));
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public void NpmPrefixMustBeAnExistingAbsoluteFolder()
    {
        string Prefix(string line)
        {
            var root = TestData.TempDirectory();
            File.WriteAllText(TestData.Touch(root, Path.Combine("node_modules", "npm", "npmrc")), line);
            return RuntimeTerminal.NpmGlobalPrefix(root) ?? "<none>";
        }

        var existing = TestData.TempDirectory();
        Assert.Equal(existing, Prefix($"prefix = \"{existing}\""));
        Assert.Equal("<none>", Prefix("prefix=relative\\bin"));
        Assert.Equal("<none>", Prefix($"prefix={Path.Combine(existing, "missing")}"));
        Assert.Equal("<none>", Prefix("cache=C:\\x"));
        Assert.Null(RuntimeTerminal.NpmGlobalPrefix(TestData.TempDirectory()));
    }

    [Fact]
    public void PhpTerminalPointsIniScanningAtThatVersion()
    {
        var scoopPhp = TestData.TempDirectory();
        TestData.Touch(scoopPhp, "php.exe");
        Directory.CreateDirectory(Path.Combine(scoopPhp, "cli", "conf.d"));
        var script = RuntimeTerminal.Script(Runtime(BinarySource.Scoop, scoopPhp, "php84", RuntimeType.Php), "C:\\work");
        var cli = Path.Combine(scoopPhp, "cli");
        Assert.Contains($"$env:PHP_INI_SCAN_DIR = '{cli};{Path.Combine(cli, "conf.d")}'; ", script);
        Assert.Contains("Remove-Item Env:PHPRC -ErrorAction Ignore; ", script);

        // The official ZIP and Laragon read php.ini next to php.exe: a scan folder set by Scoop must not apply.
        var zip = Runtime(BinarySource.Custom, TestData.TempDirectory(), runtime: RuntimeType.Php);
        Assert.Null(RuntimeTerminal.PhpIniScanDirectory(zip));
        Assert.Contains("Remove-Item Env:PHP_INI_SCAN_DIR -ErrorAction Ignore; ", RuntimeTerminal.Script(zip, "C:\\work"));
    }

    [Fact]
    public void RefusesFoldersPathCannotHold()
    {
        // Quoting the entry doesn't help: PowerShell then finds no command in it.
        var php = Runtime(BinarySource.Custom, Path.Combine(TestData.TempDirectory(), "a;b", "php"), runtime: RuntimeType.Php);
        var e = Assert.Throws<InvalidOperationException>(() => RuntimeTerminal.Script(php, "C:\\work"));
        Assert.Contains("分號", e.Message);
    }

    [Fact]
    public async Task TerminalScriptRunsInWindowsPowerShell()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows PowerShell only exists on Windows.");
        var root = Path.Combine(TestData.TempDirectory(), "it's 中文", "php-8.4.29");
        TestData.Touch(root, "php.exe");
        File.WriteAllText(Path.Combine(root, "kuratako-probe.cmd"), "@echo PROBE-OK");
        Directory.CreateDirectory(Path.Combine(root, "cli", "conf.d"));
        var work = Path.Combine(TestData.TempDirectory(), "專案 'one'");
        Directory.CreateDirectory(work);
        var php = Runtime(BinarySource.Scoop, root, "php84", RuntimeType.Php);

        var script = RuntimeTerminal.Script(php, work) +
                     "; Write-Output ('PATH0=' + $env:PATH.Split(';')[0]); Write-Output ('SCAN=' + $env:PHP_INI_SCAN_DIR); " +
                     "Write-Output ('RC=' + [string]::IsNullOrEmpty($env:PHPRC)); Write-Output ('PWD=' + (Get-Location).Path); kuratako-probe";
        var spec = new CommandSpec(ScoopCli.PowerShellPath(), ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(
            "[Console]::OutputEncoding = [Text.Encoding]::UTF8; " + script))])
        {
            Environment = new Dictionary<string, string> { ["PHPRC"] = "C:\\elsewhere", ["PHP_INI_SCAN_DIR"] = "C:\\other\\cli" },
        };
        var result = await ProcessRunner.RunAsync(spec, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.Output);
        Assert.Contains($"這個終端機使用 PHP 8.4.29：{Path.Combine(root, "php.exe")}", result.Output);
        Assert.Contains($"PATH0={root}{Environment.NewLine}", result.Output);
        Assert.Contains("PROBE-OK", result.Output); // commands in the version's folder come first
        Assert.Contains($"SCAN={Path.Combine(root, "cli")};{Path.Combine(root, "cli", "conf.d")}", result.Output);
        Assert.Contains("RC=True", result.Output);
        Assert.Contains($"PWD={work}", result.Output);
    }

    private static string ScoopApp(string scoop, string package, string version, string executable)
    {
        var current = Path.Combine(scoop, "apps", package, "current");
        TestData.Touch(current, executable);
        File.WriteAllText(Path.Combine(current, "scoop-manifest.json"), $$"""{ "version": "{{version}}" }""");
        return current;
    }

    private static InstalledRuntime Runtime(BinarySource source, string root, string? package = null, RuntimeType runtime = RuntimeType.Node) => new()
    {
        Runtime = runtime, Version = runtime == RuntimeType.Php ? "8.4.29" : "22.24.0", Source = source, RootDirectory = root,
        ExecutablePath = Path.Combine(root, runtime.Metadata().Executable), PackageName = package,
    };
}
