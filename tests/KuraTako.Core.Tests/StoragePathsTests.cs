using KuraTako.Core.Models;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

public class StoragePathsTests
{
    private static StoragePaths TempPaths() =>
        new(Path.Combine(Path.GetTempPath(), "kuratako-tests", Guid.NewGuid().ToString("N")));

    [Theory]
    [InlineData("8.4.3")]
    [InlineData("17.2")]
    [InlineData("11.4-lts")]
    public void AcceptsNormalVersions(string version)
    {
        var paths = TempPaths();
        var dir = paths.ManagedBinaryDirectory(DatabaseEngineType.MySql, version);
        Assert.Equal(Path.Combine(paths.BinDirectory, "mysql", version), dir);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../../evil")]
    [InlineData(@"..\..\evil")]
    [InlineData("8.4/../../x")]
    [InlineData(@"C:\Windows")]
    [InlineData("C:evil")]
    [InlineData("8.4:stream")]
    [InlineData("8.4.")]
    [InlineData("8.4 ")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    [InlineData("a*b")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    public void RejectsUnsafeVersions(string version)
    {
        Assert.False(PathSafety.IsSafePathComponent(version));
        Assert.Throws<ArgumentException>(() => TempPaths().ManagedBinaryDirectory(DatabaseEngineType.PostgreSql, version));
    }

    [Fact]
    public void InstanceLayoutStaysUnderInstancesDirectory()
    {
        var paths = TempPaths();
        var id = Guid.NewGuid();
        var layout = paths.InstanceLayout(id);
        Assert.Equal(Path.Combine(paths.InstancesDirectory, id.ToString("D")), layout.RootDirectory);
        Assert.StartsWith(layout.RootDirectory, layout.ServiceLogFile);
        Assert.EndsWith("my.ini", layout.ConfigFile(DatabaseEngineType.MariaDb));
    }

    [Fact]
    public void EnsureDirectoriesCreatesLayout()
    {
        var paths = TempPaths();
        try
        {
            paths.EnsureBaseDirectoriesExist();
            var layout = paths.InstanceLayout(Guid.NewGuid());
            layout.EnsureDirectoriesExist();
            Assert.True(Directory.Exists(layout.DataDirectory));
            Assert.True(Directory.Exists(layout.LogsDirectory));
            Assert.True(Directory.Exists(paths.CacheDirectory));
        }
        finally
        {
            Directory.Delete(paths.BaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void IsWithinComparesWholePathSegments()
    {
        var root = Path.Combine(Path.GetTempPath(), "kuratako-within");
        var apps = Path.Combine(root, "apps", "mariadb");
        Assert.True(PathSafety.IsWithin(apps, apps));
        Assert.True(PathSafety.IsWithin(apps + Path.DirectorySeparatorChar, apps));
        Assert.True(PathSafety.IsWithin(Path.Combine(apps, "13.1.2", "bin", "mariadbd.exe"), apps));
        Assert.True(PathSafety.IsWithin(Path.Combine(apps, "..", "mariadb", "current"), apps));
        Assert.False(PathSafety.IsWithin(Path.Combine(root, "apps", "mariadb103", "bin"), apps)); // same prefix, other folder
        Assert.False(PathSafety.IsWithin(Path.Combine(root, "apps"), apps));
        Assert.False(PathSafety.IsWithin(null, apps));
        Assert.False(PathSafety.IsWithin(apps, " "));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(PathSafety.IsWithin(apps.ToUpperInvariant(), apps));
            Assert.True(PathSafety.IsWithin(@"C:\Users\x", @"C:\"));
        }
    }
}
