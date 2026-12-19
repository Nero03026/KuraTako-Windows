using KuraTako.Core.Models;
using KuraTako.Core.Processes;

namespace KuraTako.Core.Tests;

public class RunningProgramsTests
{
    [Fact]
    public void ReadsWhatTheUserRan()
    {
        var serve = new RunningProgram(11552, @"C:\Users\amy\scoop\apps\php83\8.3.38\php.exe",
            "\"C:\\Users\\amy\\AppData\\Local\\KuraTako\\runtimes\\php\\current\\php.exe\" artisan serve", [8000]);
        Assert.Equal("php.exe", serve.Name);
        Assert.Equal("artisan serve", serve.Arguments);
        Assert.Equal("php artisan serve", serve.Title);
        Assert.Equal("php.exe（PID 11552）Port 8000", serve.Describe());

        // Full paths among the arguments are cut to their file name; the command line keeps them.
        var npm = new RunningProgram(25896, @"C:\Users\amy\scoop\apps\nodejs22\22.24.0\node.exe",
            "\"C:\\Program Files\\nodejs\\node.exe\" \"C:\\Users\\amy\\scoop\\apps\\nodejs22\\current\\node_modules\\npm\\bin\\npm-cli.js\" run dev", [3000, 24678]);
        Assert.Equal("node npm-cli.js run dev", npm.Title);
        Assert.Equal("node.exe（PID 25896）Port 3000、24678", npm.Describe());

        Assert.Equal("php -S 127.0.0.1:8000 server.php", new RunningProgram(1, @"C:\php\php.exe", @"C:\php\php.exe -S 127.0.0.1:8000 D:\site\vendor\laravel\server.php", []).Title);
        Assert.Equal("node \"my app.js\" --watch", new RunningProgram(1, @"C:\node\node.exe", "node \"D:\\work\\my app.js\" --watch", []).Title);
        Assert.Equal("node.exe", new RunningProgram(1, @"C:\node\node.exe", "node.exe", []).Title);
        Assert.Equal("node.exe", new RunningProgram(1, @"C:\node\node.exe", null, []).Title);
        Assert.Null(new RunningProgram(1, @"C:\node\node.exe", null, []).Arguments);
        Assert.Equal("", RunningPrograms.ArgumentsOf("\"C:\\a b\\node.exe\""));
        Assert.Equal("-v", RunningPrograms.ArgumentsOf("  node\t-v "));
        Assert.Equal("", RunningPrograms.ArgumentsOf("\"unclosed node.exe -v"));
    }

    [Fact]
    public void FindsPhpAndNodeWhereverTheyAre()
    {
        Assert.Equal(RuntimeType.Php, RunningPrograms.RuntimeOf(@"C:\Users\amy\scoop\apps\php83\8.3.38\PHP.EXE"));
        Assert.Equal(RuntimeType.Node, RunningPrograms.RuntimeOf(@"C:\Program Files\nodejs\node.exe"));
        Assert.Null(RunningPrograms.RuntimeOf(@"C:\php\php-cgi.exe"));
        Assert.Null(RunningPrograms.RuntimeOf(@"C:\tools\nodejs.exe"));
    }

    [Fact]
    public void MatchesProgramsInsideAFolderOnly()
    {
        var root = TestData.TempDirectory();
        var package = Path.Combine(root, "apps", "php83");
        var inside = RunningPrograms.Inside([package, package, ""]);
        Assert.True(inside(Path.Combine(package, "8.3.38", "php.exe")));
        Assert.True(inside(Path.Combine(package.ToUpperInvariant(), "8.3.38", "ext", "php_curl.dll")) || !OperatingSystem.IsWindows());
        Assert.False(inside(Path.Combine(root, "apps", "php83-old", "php.exe")));
        Assert.False(inside(Path.Combine(root, "apps", "php.exe")));

        // A folder given as it is and as its real path: either one matches.
        var real = TestData.TempDirectory();
        var both = RunningPrograms.Inside([package, real]);
        Assert.True(both(Path.Combine(real, "node.exe")));
    }

    [Fact]
    public void ComparesListsByProgramAndPorts()
    {
        RunningProgram[] a = [new(1, @"C:\php\php.exe", "php artisan serve", [8000])];
        Assert.True(RunningPrograms.SameAs(a, [new(1, @"C:\php\php.exe", "php artisan serve", [8000])]));
        Assert.False(RunningPrograms.SameAs(a, [new(1, @"C:\php\php.exe", "php artisan serve", [])]));
        Assert.False(RunningPrograms.SameAs(a, [new(2, @"C:\php\php.exe", "php artisan serve", [8000])]));
        Assert.False(RunningPrograms.SameAs(a, []));
    }
}
