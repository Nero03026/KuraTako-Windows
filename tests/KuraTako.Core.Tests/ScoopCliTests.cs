using System.Text;
using KuraTako.Core.Binaries;
using KuraTako.Core.Processes;

namespace KuraTako.Core.Tests;

public class ScoopCliTests
{
    private static ScoopPackage Package(string name) => ScoopCatalog.All.First(p => p.Name == name);

    [Fact]
    public void UserRootPrefersTheScoopVariable()
    {
        Assert.Equal(Path.Combine("C:\\Users\\amy", "scoop"), ScoopCli.UserRoot(null, "C:\\Users\\amy"));
        Assert.Equal(Path.Combine("C:\\Users\\amy", "scoop"), ScoopCli.UserRoot("  ", "C:\\Users\\amy"));
        Assert.Equal("D:\\tools\\scoop", ScoopCli.UserRoot(" D:\\tools\\scoop ", "C:\\Users\\amy"));
    }

    [Fact]
    public void DetectsScoopAndInstalledPackages()
    {
        var root = TestData.TempDirectory();
        Assert.False(ScoopCli.IsInstalled(root));
        Assert.False(ScoopCli.IsInstalled(root, Package("mariadb")));

        TestData.Touch(Path.Combine(root, "apps", "scoop", "current", "bin"), "scoop.ps1");
        Assert.True(ScoopCli.IsInstalled(root));

        // A failed install (here: while creating shims) leaves the files and "current" but no manifest yet.
        var maria = Path.Combine(root, "apps", "mariadb", "current");
        TestData.Touch(maria, @"bin\mariadbd.exe");
        Assert.False(ScoopCli.IsInstalled(root, Package("mariadb")));
        File.WriteAllText(Path.Combine(maria, "scoop-manifest.json"), """{ "version": "13.1.2" }""");
        Assert.True(ScoopCli.IsInstalled(root, Package("mariadb")));

        // Older Scoop names the file manifest.json.
        var redis = Path.Combine(root, "apps", "redis", "current");
        Directory.CreateDirectory(redis);
        Assert.False(ScoopCli.IsInstalled(root, Package("redis")));
        File.WriteAllText(Path.Combine(redis, "manifest.json"), """{ "version": "7.4.2" }""");
        Assert.True(ScoopCli.IsInstalled(root, Package("redis")));
    }

    [Fact]
    public void InstallScoopRunsTheOfficialInstallerIntoTheQuotedRoot()
    {
        var root = "C:\\Users\\O'Brien\\scoop";
        var command = ScoopCli.InstallScoop(root, "powershell.exe");
        var script = ScoopCli.DecodeScript(command);

        Assert.Equal(["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand"], command.Arguments.Take(6));
        Assert.Contains($"-Uri '{ScoopCli.InstallerUrl}'", script);
        Assert.Contains("& $installer -ScoopDir 'C:\\Users\\O''Brien\\scoop'", script);
        Assert.Contains("& $scoop install git", script);
        Assert.Contains("Set-ExecutionPolicy -ExecutionPolicy RemoteSigned -Scope CurrentUser", script);
        Assert.StartsWith(Path.Combine(root, "shims") + Path.PathSeparator, command.Environment["PATH"]);
    }

    [Fact]
    public void UninstallScoopUnlinksFirstAndAnswersForTheUser()
    {
        var root = "C:\\Users\\O'Brien\\scoop";
        var keep = ScoopCli.DecodeScript(ScoopCli.UninstallScoop(root, purge: false, "powershell.exe"));
        Assert.Contains("$root = 'C:\\Users\\O''Brien\\scoop'", keep);
        Assert.Contains("$scoop = 'C:\\Users\\O''Brien\\scoop\\apps\\scoop\\current\\bin\\scoop.ps1'", keep);
        // The read-only links go before Scoop's own uninstaller runs, and only the links themselves.
        Assert.True(keep.IndexOf("Remove-ScoopLink $app", StringComparison.Ordinal) < keep.IndexOf("& $scoop uninstall scoop", StringComparison.Ordinal));
        Assert.Contains("[IO.Directory]::Delete($item.FullName)", keep);
        Assert.DoesNotContain("-Recurse", keep);
        Assert.Contains("function global:Read-Host { 'y' }", keep);
        Assert.Contains("& $scoop uninstall scoop *>&1 | Write-PlainLine", keep);
        Assert.Contains("exit 1", keep);

        var purge = ScoopCli.DecodeScript(ScoopCli.UninstallScoop(root, purge: true, "powershell.exe"));
        Assert.Contains("& $scoop uninstall scoop -p *>&1 | Write-PlainLine", purge);
    }

    [Fact]
    public void ListsTheAppsRemovingScoopTakes()
    {
        var root = TestData.TempDirectory();
        Assert.Empty(ScoopCli.Apps(root));
        foreach (var app in new[] { "scoop", "php83", "7zip", "Git" }) Directory.CreateDirectory(Path.Combine(root, "apps", app));
        Assert.Equal(["7zip", "Git", "php83"], ScoopCli.Apps(root));
    }

    [Fact]
    public void MainBucketPackagesInstallDirectly()
    {
        var script = ScoopCli.DecodeScript(ScoopCli.InstallPackage("C:\\scoop", Package("mariadb"), "powershell.exe"));

        Assert.Contains("& $scoop install 'mariadb'", script);
        Assert.DoesNotContain("bucket add", script);
        Assert.DoesNotContain("install git", script);
    }

    [Fact]
    public void OtherBucketsAreAddedAfterEnsuringGit()
    {
        var script = ScoopCli.DecodeScript(ScoopCli.InstallPackage("C:\\scoop", Package("mysql57"), "powershell.exe"));

        var git = script.IndexOf("& $scoop install git", StringComparison.Ordinal);
        var bucket = script.IndexOf("& $scoop bucket add 'versions'", StringComparison.Ordinal);
        var install = script.IndexOf("& $scoop install 'versions/mysql57'", StringComparison.Ordinal);
        Assert.True(git >= 0 && git < bucket && bucket < install, script);
        Assert.Contains($"Test-Path -LiteralPath '{Path.Combine("C:\\scoop", "buckets", "versions")}'", script);
    }

    [Fact]
    public void FailureSummaryPrefersTheErrorLine()
    {
        Assert.Equal("Couldn't find manifest for 'nope'.",
            ScoopCli.SummarizeFailure("[KuraTako] 以 Scoop 安裝 nope…\nERROR Couldn't find manifest for 'nope'.\nSee 'scoop help'.\n"));
        Assert.Equal("'C:\\Users\\amy\\scoop' exists and is not empty, please specify another path.",
            ScoopCli.SummarizeFailure("Initializing...\n'C:\\Users\\amy\\scoop' exists and is not empty, please specify another path.\nAbort.\n"));
        Assert.Equal("沒有任何輸出。", ScoopCli.SummarizeFailure(""));
    }

    [Fact]
    public void ShimFailuresAreSummarizedWithWhatToDo()
    {
        // The output of a real failed `scoop install mariadb`, as plain lines.
        const string output = """
            [KuraTako] 以 Scoop 安裝 mariadb…
            Linking ~\scoop\apps\mariadb\current => ~\scoop\apps\mariadb\13.1.2
            Creating shim for 'aria_chk'.
            無法辨識 'bin\aria_chk.exe' 詞彙是否為 Cmdlet、函數、指令檔或可執行程式的名稱。
            Can't shim 'bin\aria_chk.exe': File doesn't exist.
            """;
        Assert.Equal("Can't shim 'bin\\aria_chk.exe': File doesn't exist.", ScoopCli.SummarizeFailure(output));
        Assert.Equal($"Can't shim 'bin\\aria_chk.exe': File doesn't exist. {ScoopCli.ShimFailureHint}", ScoopCli.DescribeFailure(output));
        Assert.Equal("Couldn't find manifest for 'nope'.", ScoopCli.DescribeFailure("ERROR Couldn't find manifest for 'nope'.\n"));
    }

    [Fact]
    public async Task PackageScriptRunsAgainstAScoopRoot()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows PowerShell only exists on Windows.");
        var root = FakeScoopRoot();

        var lines = new List<string>();
        var result = await ProcessRunner.RunAsync(ScoopCli.InstallPackage(root, Package("mysql57"), ScoopCli.PowerShellPath()),
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken, lines.Add);

        Assert.True(result.Succeeded, result.Output);
        Assert.Contains("fake scoop: bucket add versions 中文", lines);
        Assert.Contains("fake scoop: install versions/mysql57 中文", lines);
        Assert.Contains("[KuraTako] 以 Scoop 安裝 versions/mysql57…", lines);
        Assert.True(ScoopCli.IsInstalled(root, Package("mysql57")));
    }

    [Fact]
    public async Task PackageScriptReportsScoopFailures()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows PowerShell only exists on Windows.");
        var root = FakeScoopRoot();
        var broken = new ScoopPackage(Models.DatabaseEngineType.Redis, "broken", "main", "x", "x");

        var result = await ProcessRunner.RunAsync(ScoopCli.InstallPackage(root, broken, ScoopCli.PowerShellPath()), TimeSpan.FromMinutes(1),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("Couldn't find manifest for 'broken'.", ScoopCli.SummarizeFailure(result.Output));
    }

    [Fact]
    public async Task PackageScriptReportsEveryStreamAsPlainLines()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows PowerShell only exists on Windows.");
        var root = FakeScoopRoot();
        var shimFail = new ScoopPackage(Models.DatabaseEngineType.MariaDb, "shimfail", "main", "x", "x");

        var lines = new List<string>();
        var result = await ProcessRunner.RunAsync(ScoopCli.InstallPackage(root, shimFail, ScoopCli.PowerShellPath()), TimeSpan.FromMinutes(1),
            TestContext.Current.CancellationToken, lines.Add);

        // Without the merge, Write-Host and error records also came as one CLIXML line on stderr at the very end.
        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain(lines, l => l.Contains("CLIXML", StringComparison.Ordinal) || l.Contains("<Objs", StringComparison.Ordinal));
        Assert.Contains("Checking hash of mariadb.zip... OK.", lines);
        Assert.Contains("this error is plain text", lines);
        Assert.Equal("Can't shim 'bin\\aria_chk.exe': File doesn't exist.", lines[^1]);
        Assert.StartsWith("Can't shim 'bin\\aria_chk.exe': File doesn't exist. ", ScoopCli.DescribeFailure(result.Output));
        Assert.False(ScoopCli.IsInstalled(root, shimFail));
    }

    [Fact]
    public async Task PackageScriptReportsTerminatingErrorsAsPlainLines()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows PowerShell only exists on Windows.");
        var root = FakeScoopRoot();
        var throws = new ScoopPackage(Models.DatabaseEngineType.Redis, "throws", "main", "x", "x");

        var result = await ProcessRunner.RunAsync(ScoopCli.InstallPackage(root, throws, ScoopCli.PowerShellPath()), TimeSpan.FromMinutes(1),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain("CLIXML", result.Output);
        Assert.Equal("下載中斷 中文", ScoopCli.SummarizeFailure(result.Output));
    }

    [Fact]
    public void UninstallRemovesOnlyTheQuotedPackage()
    {
        var script = ScoopCli.DecodeScript(ScoopCli.UninstallPackage("C:\\scoop", "postgresql16", "powershell.exe"));
        Assert.Contains("& $scoop uninstall 'postgresql16' *>&1 | Write-PlainLine", script);
        Assert.DoesNotContain("--purge", script);
        Assert.DoesNotContain("uninstall scoop", script);

        foreach (var bad in (string[])["-g", "..", "a\\b", "", "mariadb'; rm -r ~"])
            Assert.Throws<ArgumentException>(() => ScoopCli.UninstallPackage("C:\\scoop", bad, "powershell.exe"));
    }

    [Fact]
    public async Task UninstallScriptRunsAgainstAScoopRoot()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows PowerShell only exists on Windows.");
        var root = FakeScoopRoot();
        var current = Path.Combine(root, "apps", "mariadb", "current");
        TestData.Touch(current, @"bin\mariadbd.exe");
        File.WriteAllText(Path.Combine(current, "scoop-manifest.json"), "{}");
        Assert.True(ScoopCli.IsInstalled(root, "mariadb"));

        var ok = await ProcessRunner.RunAsync(ScoopCli.UninstallPackage(root, "mariadb", ScoopCli.PowerShellPath()), TimeSpan.FromMinutes(1),
            TestContext.Current.CancellationToken);
        Assert.Equal(0, ok.ExitCode);
        Assert.Contains("'mariadb' was uninstalled.", ok.Output);
        Assert.False(ScoopCli.IsInstalled(root, "mariadb"));
        Assert.False(Directory.Exists(Path.Combine(root, "apps", "mariadb")));

        var busy = await ProcessRunner.RunAsync(ScoopCli.UninstallPackage(root, "busy", ScoopCli.PowerShellPath()), TimeSpan.FromMinutes(1),
            TestContext.Current.CancellationToken);
        Assert.Equal(1, busy.ExitCode);
        Assert.Equal("The following instances of \"busy\" are still running. Close them and try again.", ScoopCli.SummarizeFailure(busy.Output));
    }

    [Fact]
    public void OnlyShimFailuresAreRetried()
    {
        const string shim = """
            Linking ~\scoop\apps\mariadb\current => ~\scoop\apps\mariadb\13.1.2
            Creating shim for 'aria_chk'.
            Can't shim 'bin\aria_chk.exe': File doesn't exist.
            """;
        Assert.True(ScoopCli.IsShimFailure(shim));
        Assert.Equal(ScoopCli.ShimRetryDelays, new[] { ScoopCli.RetryDelay(shim, 0)!.Value, ScoopCli.RetryDelay(shim, 1)!.Value });
        Assert.Null(ScoopCli.RetryDelay(shim, ScoopCli.ShimRetryDelays.Count));
        Assert.Null(ScoopCli.RetryDelay(shim, -1));
        Assert.StartsWith("Can't shim 'bin\\aria_chk.exe': File doesn't exist. ", ScoopCli.DescribeFailure(shim));

        // A download, hash or manifest problem fails the same way every time.
        foreach (var other in (string[])["ERROR Couldn't find manifest for 'broken'.", "ERROR Hash check failed!", "下載中斷 中文", ""])
        {
            Assert.False(ScoopCli.IsShimFailure(other));
            Assert.Null(ScoopCli.RetryDelay(other, 0));
        }
    }

    [Fact]
    public void UnfinishedMeansTheAppFolderWithoutItsManifest()
    {
        var root = TestData.TempDirectory();
        Assert.False(ScoopCli.IsUnfinished(root, "mariadb"));

        // Scoop failed before linking "current" (a download or extraction error).
        var app = Path.Combine(root, "apps", "mariadb");
        TestData.Touch(Path.Combine(app, "13.1.2", "bin"), "mariadbd.exe");
        Assert.True(ScoopCli.IsUnfinished(root, "mariadb"));

        // Scoop linked "current" but failed while making shims: the files are there, the manifest is not.
        var current = Path.Combine(app, "current");
        TestData.Touch(Path.Combine(current, "bin"), "mariadbd.exe");
        Assert.True(ScoopCli.IsUnfinished(root, "mariadb"));
        Assert.False(ScoopCli.IsInstalled(root, "mariadb"));

        File.WriteAllText(Path.Combine(current, "scoop-manifest.json"), "{}");
        Assert.False(ScoopCli.IsUnfinished(root, "mariadb"));
        Assert.True(ScoopCli.IsInstalled(root, "mariadb"));
    }

    [Fact]
    public async Task UninstallScriptRemovesAnUnfinishedInstall()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows PowerShell only exists on Windows.");
        var root = FakeScoopRoot();
        TestData.Touch(Path.Combine(root, "apps", "mariadb", "current", "bin"), "aria_chk.exe");
        Assert.True(ScoopCli.IsUnfinished(root, "mariadb"));
        var removal = BinaryRemoval.ForScoopPackage("mariadb", root)!;

        var result = await ProcessRunner.RunAsync(ScoopCli.UninstallPackage(removal.ScoopRoot!, removal.Package!, ScoopCli.PowerShellPath()),
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.False(Directory.Exists(removal.Directory));
        Assert.False(ScoopCli.IsUnfinished(root, "mariadb"));
    }

    /// <summary>A Scoop root whose scoop.ps1 records the call and creates what a real install (or a failing one) would.</summary>
    private static string FakeScoopRoot()
    {
        var root = TestData.TempDirectory();
        var script = TestData.Touch(Path.Combine(root, "apps", "scoop", "current", "bin"), "scoop.ps1");
        const string fake = """
            $root = Split-Path (Split-Path (Split-Path (Split-Path (Split-Path $PSCommandPath))))
            Write-Output ('fake scoop: ' + ($args -join ' ') + ' 中文')
            switch ($args[0]) {
                'install' {
                    $name = ($args[1] -split '/')[-1]
                    if ($name -eq 'broken') { Write-Output "ERROR Couldn't find manifest for 'broken'."; exit 1 }
                    if ($name -eq 'throws') { throw '下載中斷 中文' }
                    $current = New-Item -ItemType Directory -Force (Join-Path $root "apps\$name\current")
                    if ($name -eq 'shimfail') {
                        # What Scoop does when a file to shim is not there: Write-Host progress, an error record, abort.
                        Write-Host 'Checking hash of mariadb.zip... ' -NoNewline
                        Write-Host 'OK.' -ForegroundColor Green
                        Write-Error 'this error is plain text'
                        Write-Host "Can't shim 'bin\aria_chk.exe': File doesn't exist." -ForegroundColor Red
                        exit 1
                    }
                    Set-Content -LiteralPath (Join-Path $current 'scoop-manifest.json') -Value '{ "version": "1.0" }'
                }
                'bucket' { New-Item -ItemType Directory -Force (Join-Path $root "buckets\$($args[2])") | Out-Null }
                'uninstall' {
                    if ($args[1] -eq 'busy') { Write-Host "ERROR The following instances of `"busy`" are still running. Close them and try again." -ForegroundColor DarkRed; exit 1 }
                    Remove-Item -Recurse -Force (Join-Path $root "apps\$($args[1])")
                    Write-Host "'$($args[1])' was uninstalled." -ForegroundColor DarkGreen
                }
            }
            exit 0
            """;
        // Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
        File.WriteAllText(script, fake, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return root;
    }
}
