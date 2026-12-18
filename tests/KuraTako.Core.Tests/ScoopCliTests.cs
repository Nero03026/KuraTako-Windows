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
        Directory.CreateDirectory(Path.Combine(root, "apps", "mariadb", "current"));
        Assert.True(ScoopCli.IsInstalled(root));
        Assert.True(ScoopCli.IsInstalled(root, Package("mariadb")));
        Assert.False(ScoopCli.IsInstalled(root, Package("redis")));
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

    /// <summary>A Scoop root whose scoop.ps1 records the call and creates what a real install would.</summary>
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
                    New-Item -ItemType Directory -Force (Join-Path $root "apps\$name\current") | Out-Null
                }
                'bucket' { New-Item -ItemType Directory -Force (Join-Path $root "buckets\$($args[2])") | Out-Null }
            }
            exit 0
            """;
        // Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
        File.WriteAllText(script, fake, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return root;
    }
}
