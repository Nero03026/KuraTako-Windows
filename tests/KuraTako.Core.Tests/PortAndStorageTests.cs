using System.Net;
using System.Net.Sockets;
using KuraTako.Core.Models;
using KuraTako.Core.Networking;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

public class PortScannerTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1024, false)]
    [InlineData(1025, true)]
    [InlineData(65535, true)]
    [InlineData(65536, false)]
    public void ValidPortsAreUnprivileged(int port, bool valid)
    {
        Assert.Equal(valid, PortScanner.IsValidPort(port));
    }

    [Fact]
    public void NextPortSkipsReservedAndBusyPorts()
    {
        var reserved = new HashSet<int> { 3306, 3307 };
        Assert.Equal(3308, PortScanner.NextAvailablePort(3306, reserved, _ => true));
        Assert.Equal(3309, PortScanner.NextAvailablePort(3306, reserved, p => p != 3308));
        Assert.Equal(1025, PortScanner.NextAvailablePort(65535, new HashSet<int> { 65535 }, _ => true));
        Assert.Equal(1025, PortScanner.NextAvailablePort(80, new HashSet<int>(), _ => true));
        Assert.Equal(3306, PortScanner.NextAvailablePort(3306, new HashSet<int>(), _ => false));
    }

    [Fact]
    public async Task DetectsAListeningPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.False(PortScanner.IsPortAvailable(port));
        Assert.True(await PortScanner.IsTcpPortOpenAsync(port, cancellationToken: TestContext.Current.CancellationToken));
    }
}

public class InstanceRepositoryTests
{
    private static DatabaseInstance Instance(DateTimeOffset created, string name = "主要資料庫") =>
        TestData.Instance(DatabaseEngineType.PostgreSql, "17.2", new InstanceOptions { Username = "app", AutoStart = true }) with
        {
            Name = name,
            CreatedAt = created,
        };

    [Fact]
    public void SavesAndLoadsInstancesInCreationOrder()
    {
        var repository = new InstanceRepository(new StoragePaths(TestData.TempDirectory()));
        var newer = Instance(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero), "newer");
        var older = Instance(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), "older");
        repository.SaveInstance(newer);
        repository.SaveInstance(older);

        Assert.Equal([older, newer], repository.LoadInstances());
        // UTF-8 without a BOM, so other tools (and the macOS app's format) read it cleanly.
        Assert.NotEqual(0xEF, File.ReadAllBytes(repository.Paths.InstanceLayout(older.Id).MetaFile)[0]);
    }

    [Fact]
    public void SkipsForeignOrBrokenEntries()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var repository = new InstanceRepository(paths);
        var good = Instance(DateTimeOffset.UtcNow);
        repository.SaveInstance(good);

        // A meta.json copied into another instance's folder must not alias it.
        var copy = paths.InstanceLayout(Guid.NewGuid());
        copy.EnsureDirectoriesExist();
        File.Copy(paths.InstanceLayout(good.Id).MetaFile, copy.MetaFile);
        var broken = paths.InstanceLayout(Guid.NewGuid());
        broken.EnsureDirectoriesExist();
        File.WriteAllText(broken.MetaFile, "{ not json");
        Directory.CreateDirectory(Path.Combine(paths.InstancesDirectory, "not-a-guid"));

        Assert.Equal([good], repository.LoadInstances());
    }

    [Fact]
    public void DeleteRemovesReadOnlyFiles()
    {
        var repository = new InstanceRepository(new StoragePaths(TestData.TempDirectory()));
        var instance = Instance(DateTimeOffset.UtcNow);
        repository.SaveInstance(instance);
        var layout = repository.Paths.InstanceLayout(instance.Id);
        var locked = TestData.Touch(layout.DataDirectory, "ibdata1");
        File.SetAttributes(locked, FileAttributes.ReadOnly);

        repository.DeleteInstance(instance.Id);
        Assert.False(Directory.Exists(layout.RootDirectory));
        Assert.Empty(repository.LoadInstances());
    }

    [Fact]
    public void SettingsRoundTripAndTolerateCorruption()
    {
        var file = Path.Combine(TestData.TempDirectory(), "settings.json");
        Assert.Equal(new AppSettings().QuitBehavior, InstanceRepository.LoadSettings(file).QuitBehavior);

        var settings = new AppSettings { QuitBehavior = QuitBehavior.KeepRunning, CustomBinaryDirectories = [@"D:\db\mysql-8.4.3", @"E:\資料庫\redis"] };
        InstanceRepository.SaveSettings(file, settings);
        var loaded = InstanceRepository.LoadSettings(file);
        Assert.Equal(QuitBehavior.KeepRunning, loaded.QuitBehavior);
        Assert.Equal(settings.CustomBinaryDirectories, loaded.CustomBinaryDirectories);

        File.WriteAllText(file, "{ broken");
        Assert.Empty(InstanceRepository.LoadSettings(file).CustomBinaryDirectories);
    }
}
