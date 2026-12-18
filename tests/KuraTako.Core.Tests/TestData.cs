using KuraTako.Core.Models;

namespace KuraTako.Core.Tests;

internal static class TestData
{
    /// <summary>A fresh, existing directory under the system temp folder.</summary>
    public static string TempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kuratako-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// Creates an empty file at <paramref name="relativePath"/>. Engine metadata uses Windows-style relative
    /// paths (<c>bin\mysqld.exe</c>); off Windows those become a literal file name, consistently with the lookup.
    /// </summary>
    public static string Touch(string root, string relativePath)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
        return path;
    }

    public static DatabaseInstance Instance(DatabaseEngineType engine, string version = "8.4.3",
        InstanceOptions? options = null, string root = @"C:\db\server", string? serverBinary = null, string? clientBinary = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "test",
        Engine = engine,
        Version = version,
        BinarySource = BinarySource.Custom,
        BinaryRootPath = root,
        ServerBinaryPath = serverBinary ?? Path.Combine(root, "bin", "server.exe"),
        ClientBinaryPath = clientBinary,
        Port = 13306,
        Options = options ?? new InstanceOptions(),
    };
}
