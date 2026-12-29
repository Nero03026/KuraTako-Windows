using System.Diagnostics;
using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

/// <summary>Runs the real shim, which building the App produces, with cmd.exe standing in for php.exe.</summary>
public class RuntimeShimProgramTests
{
    [Fact]
    public async Task PassesEverythingOnToTheChosenVersion()
    {
        var shim = Shim();
        Assert.SkipUnless(OperatingSystem.IsWindows() && shim is not null, "Build KuraTako.App on Windows first.");
        var paths = new StoragePaths(TestData.TempDirectory()); var link = paths.RuntimeLink(RuntimeType.Php);
        var root = paths.ManagedRuntimeDirectory(RuntimeType.Php, "8.1.30"); Directory.CreateDirectory(Path.Combine(root, "cli")); Directory.CreateDirectory(link);
        foreach (var dir in new[] { root, link }) File.Copy(Environment.GetEnvironmentVariable("ComSpec")!, Path.Combine(dir, "php.exe"));
        RuntimeShims.Install(paths, RuntimeType.Php, shim!);
        RuntimeShims.WriteIndex(paths, RuntimeType.Php, [new() { Runtime = RuntimeType.Php, Version = "8.1.30", Source = BinarySource.ManagedDownload, RootDirectory = root, ExecutablePath = Path.Combine(root, "php.exe") }]);
        var project = TestData.TempDirectory(); var shims = paths.ShimDirectory(RuntimeType.Php); var defaultScan = $@"{link}\cli;{link}\cli\conf.d";

        async Task<(int Exit, string[] Lines)> Run(string? scan, string arguments = "/d /c \"%SystemRoot%\\System32\\sort.exe& echo [%PHP_INI_SCAN_DIR%]& echo %PATH%& echo \"a b\" c^&d& exit 7\"")
        {
            var start = new ProcessStartInfo(Path.Combine(shims, "php.exe"), arguments) { WorkingDirectory = project, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.Environment["PATH"] = $@"C:\first;{shims};{link}"; if (scan is null) start.Environment.Remove("PHP_INI_SCAN_DIR"); else start.Environment["PHP_INI_SCAN_DIR"] = scan;
            using var process = Process.Start(start)!; await process.StandardInput.WriteLineAsync("typed"); process.StandardInput.Close();
            var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken); await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            return (process.ExitCode, output.Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
        }

        var (exit, lines) = await Run(defaultScan);
        Assert.Equal(7, exit);
        Assert.Equal(["typed", $"[{defaultScan}]", $@"C:\first;{shims};{link}", "\"a b\" c&d"], lines);

        File.WriteAllText(Path.Combine(project, ".php-version"), "8.1");
        (exit, lines) = await Run(defaultScan);
        Assert.Equal(7, exit);
        Assert.Equal(["typed", $@"[{root}\cli;{root}\cli\conf.d]", $@"C:\first;{root};{shims};{link}", "\"a b\" c&d"], lines);
        Assert.Equal(@"[C:\mine]", (await Run(@"C:\mine")).Lines[1]);

        File.WriteAllText(Path.Combine(project, ".php-version"), "7.4");
        (exit, lines) = await Run(defaultScan);
        Assert.Equal(1, exit); Assert.Empty(lines);
    }

    private static string? Shim()
    {
        for (var dir = AppContext.BaseDirectory; dir is not null; dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, "KuraTako.slnx"))) return Path.Combine(dir, "src", "KuraTako.RuntimeShim", "bin", "shim", "KuraTako.RuntimeShim.exe") is var file && File.Exists(file) ? file : null;
        return null;
    }
}
