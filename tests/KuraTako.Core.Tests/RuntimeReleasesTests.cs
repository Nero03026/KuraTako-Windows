using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Tests;

public class RuntimeReleasesTests
{
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);

    private static readonly string PhpIndex = $$"""
    {
      "8.4": {
        "version": "8.4.29",
        "ts-vs17-x64": { "mtime": "2026-12-04T10:00:00+00:00", "zip": { "path": "php-8.4.29-Win32-vs17-x64.zip", "size": "33.9MB", "sha256": "{{HashA.ToUpperInvariant()}}" },
                         "debug_pack": { "path": "php-debug-pack-8.4.29-Win32-vs17-x64.zip", "sha256": "{{HashB}}" } },
        "nts-vs17-x64": { "zip": { "path": "php-8.4.29-nts-Win32-vs17-x64.zip", "size": "33.73MB", "sha256": "{{HashB}}" } },
        "ts-vs17-x86": { "zip": { "path": "php-8.4.29-Win32-vs17-x86.zip", "sha256": "{{HashA}}" } },
        "source": { "path": "php-8.4.29-src.zip", "sha256": "{{HashA}}" }
      },
      "7.4": { "version": "7.4.33", "ts-vc15-x64": { "zip": { "path": "php-7.4.33-Win32-vc15-x64.zip", "sha256": "{{HashA}}" } } },
      "9.0": { "version": "9.0.0RC1", "ts-vs18-x64": { "zip": { "path": "php-9.0.0RC1-Win32-vs18-x64.zip", "sha256": "{{HashA}}" } } },
      "8.3": { "version": "8.3.38", "ts-vs16-x64": { "zip": { "path": "../php.zip", "sha256": "{{HashA}}" } },
               "nts-vs16-x64": { "zip": { "path": "php-8.3.38-nts-Win32-vs16-x64.zip", "sha256": "not-a-hash" } } }
    }
    """;

    private const string NodeIndex = """
    [
      { "version": "v27.0.0-alpha.0.4.0", "date": "2026-12-17", "files": ["win-x64-zip", "win-arm64-zip"], "lts": false },
      { "version": "v26.15.1", "date": "2026-12-17", "files": ["win-arm64-zip", "win-x64-msi", "win-x64-zip"], "lts": "Lithium" },
      { "version": "v26.14.0", "date": "2026-11-20", "files": ["win-arm64-zip", "win-x64-zip"], "lts": "Lithium" },
      { "version": "v25.9.0", "date": "2026-03-31", "files": ["win-x64-zip", "win-arm64-zip"], "lts": false },
      { "version": "v18.20.8", "date": "2025-03-27", "files": ["win-x64-zip", "win-x86-zip"], "lts": "Hydrogen" },
      { "version": "v4.4.0", "date": "2016-03-08", "files": ["win-x64-exe", "win-x64-msi"], "lts": "Argon" }
    ]
    """;

    [Fact]
    public void ReadsPhpReleasesForThisWindows()
    {
        var releases = RuntimeReleases.ParsePhp(PhpIndex, Architecture.X64);

        Assert.Equal(["8.4.29 TS", "8.4.29 NTS", "7.4.33 TS"], releases.Select(r => $"{r.Version} {r.Build}"));
        var ts = releases[0];
        Assert.Equal("php-8.4.29-Win32-vs17-x64.zip", ts.FileName);
        Assert.Equal(HashA, ts.Sha256);
        Assert.Equal(["https://downloads.php.net/~windows/releases/php-8.4.29-Win32-vs17-x64.zip", "https://downloads.php.net/~windows/releases/archives/php-8.4.29-Win32-vs17-x64.zip"],
            ts.Urls.Select(u => u.AbsoluteUri));
        Assert.Equal((new DateOnly(2026, 12, 4), "33.9MB", "8.4.29", "PHP 8.4.29（TS）"), (ts.Date, ts.Size, ts.FolderName, ts.DisplayName));
        Assert.Equal("8.4.29-nts", releases[1].FolderName);

        // PHP has no ARM64 build: Windows on ARM runs the x64 one. 32-bit Windows gets x86.
        Assert.Equal(3, RuntimeReleases.ParsePhp(PhpIndex, Architecture.Arm64).Count);
        Assert.Equal(["php-8.4.29-Win32-vs17-x86.zip"], RuntimeReleases.ParsePhp(PhpIndex, Architecture.X86).Select(r => r.FileName));
    }

    [Fact]
    public void ReadsNodeReleasesForThisWindows()
    {
        var releases = RuntimeReleases.ParseNode(NodeIndex, Architecture.X64);

        Assert.Equal(["26.15.1", "26.14.0", "25.9.0", "18.20.8"], releases.Select(r => r.Version));
        var newest = releases[0];
        Assert.Equal(("node-v26.15.1-win-x64.zip", "https://nodejs.org/dist/v26.15.1/node-v26.15.1-win-x64.zip", "https://nodejs.org/dist/v26.15.1/SHASUMS256.txt"),
            (newest.FileName, newest.Urls.Single().AbsoluteUri, newest.ChecksumUrl?.AbsoluteUri));
        Assert.Equal(("Lithium", (string?)null, new DateOnly(2026, 12, 17)), (newest.Lts, newest.Sha256, newest.Date));
        Assert.Null(releases[2].Lts);

        // ARM64 gets its own build when there is one, x64 (emulated) otherwise.
        Assert.Equal(["node-v26.15.1-win-arm64.zip", "node-v26.14.0-win-arm64.zip", "node-v25.9.0-win-arm64.zip", "node-v18.20.8-win-x64.zip"],
            RuntimeReleases.ParseNode(NodeIndex, Architecture.Arm64).Select(r => r.FileName));
        Assert.Equal(["node-v18.20.8-win-x86.zip"], RuntimeReleases.ParseNode(NodeIndex, Architecture.X86).Select(r => r.FileName));

        Assert.Equal(["26.15.1", "25.9.0", "18.20.8"], RuntimeReleases.NewestOfEachLine(releases).Select(r => r.Version));
        Assert.Equal(["8.4.29 TS", "8.4.29 NTS", "7.4.33 TS"],
            RuntimeReleases.NewestOfEachLine(RuntimeReleases.ParsePhp(PhpIndex, Architecture.X64)).Select(r => $"{r.Version} {r.Build}"));
    }

    [Fact]
    public void SkipsWhatItCannotRead()
    {
        Assert.Empty(RuntimeReleases.ParsePhp("""{ "8.4": { "version": 8.4, "ts-vs17-x64": { "zip": { "path": "x.zip", "sha256": 1 } } }, "8.3": [], "8.2": { "version": "8.2.1", "ts-vs16-x64": "zip" } }""", Architecture.X64));
        Assert.Empty(RuntimeReleases.ParseNode("""[ { "version": 26, "files": ["win-x64-zip"] }, { "version": "v26.0.0", "files": [1, null] }, "v1", { "version": "v../26", "files": ["win-x64-zip"] } ]""", Architecture.X64));
        Assert.Empty(RuntimeReleases.ParseNode("{}", Architecture.X64));
    }

    [Fact]
    public void FindsAFileInShasums()
    {
        var shasums = $"{HashA}  node-v26.15.1-win-arm64.zip\n{HashB.ToUpperInvariant()}  node-v26.15.1-win-x64.zip\r\n{HashA} *node-v26.15.1.pkg\n";
        Assert.Equal(HashB, RuntimeReleases.FindChecksum(shasums, "node-v26.15.1-win-x64.zip"));
        Assert.Equal(HashA, RuntimeReleases.FindChecksum(shasums, "node-v26.15.1.pkg"));
        Assert.Null(RuntimeReleases.FindChecksum(shasums, "node-v26.15.1-win-x86.zip"));
    }

    [Fact]
    public async Task InstallsPhpFromArchivesOnceTheReleaseMoved()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var zip = Zip(("php.exe", 10), ("php8.dll", 10), ("ext/php_openssl.dll", 10));
        var release = Php(Sha256(zip));
        var http = new StubHandler { [release.Urls[1].AbsoluteUri] = zip };
        var log = new List<string>();

        var folder = await new RuntimeInstaller(paths, new HttpClient(http))
            .InstallAsync(release, log: log.Add, phpExtensions: PhpExtensions.Recommended, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(paths.BinDirectory, "php", "8.4.29-nts"), folder);
        Assert.True(File.Exists(Path.Combine(folder, "ext", "php_openssl.dll")));
        // The ZIP has no php.ini, so KuraTako's file names the extension folder too; it ships only openssl of the recommended ones.
        Assert.Equal(PhpExtensions.Render(true, ["php_openssl.dll"]), File.ReadAllText(PhpExtensions.ConfigFile(folder)));
        Assert.Equal(release.Urls.Select(u => u.AbsoluteUri), http.Requests);
        Assert.Contains(log, l => l.StartsWith("SHA-256 與官方公布的相符", StringComparison.Ordinal));
        Assert.Empty(Directory.EnumerateFileSystemEntries(paths.DownloadsDirectory));

        // The scanner lists it with the version from the executable, or the folder without "-nts".
        var found = Assert.Single(new BinaryScanner(paths).ScanManagedRuntimes());
        Assert.Equal((RuntimeType.Php, "8.4.29", "NTS", BinarySource.ManagedDownload), (found.Runtime, found.Version, found.Build, found.Source));
        Assert.Equal(BinaryRemovalKind.DeleteFolder, BinaryRemoval.For(found, TestData.TempDirectory(), paths)?.Kind);

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RuntimeInstaller(paths, new HttpClient(http)).InstallAsync(release, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("已經下載過了", again.Message);
    }

    [Fact]
    public async Task InstallsNodeFromItsTopFolderWithTheHashFromShasums()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var zip = Zip(("node-v26.15.1-win-x64/node.exe", 10), ("node-v26.15.1-win-x64/node_modules/npm/npmrc", 10));
        var release = RuntimeReleases.ParseNode(NodeIndex, Architecture.X64)[0];
        var http = new StubHandler
        {
            [release.ChecksumUrl!.AbsoluteUri] = System.Text.Encoding.ASCII.GetBytes($"{HashA}  node-v26.15.1-win-arm64.zip\n{Sha256(zip)}  node-v26.15.1-win-x64.zip\n"),
            [release.Urls[0].AbsoluteUri] = zip,
        };
        List<RuntimeDownloadStage> stages = [];

        var folder = await new RuntimeInstaller(paths, new HttpClient(http))
            .InstallAsync(release, new SyncProgress(p => { if (stages.Count == 0 || stages[^1] != p.Stage) stages.Add(p.Stage); }), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(paths.BinDirectory, "node", "26.15.1"), folder);
        Assert.True(File.Exists(Path.Combine(folder, "node.exe")));
        Assert.True(File.Exists(Path.Combine(folder, "node_modules", "npm", "npmrc")));
        Assert.Equal([RuntimeDownloadStage.Checksum, RuntimeDownloadStage.Downloading, RuntimeDownloadStage.Verifying, RuntimeDownloadStage.Extracting, RuntimeDownloadStage.Finishing], stages);
    }

    [Fact]
    public async Task GivesADownloadedPhpAPhpIniFromTheDevelopmentTemplate()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        const string template = "[PHP]\r\nvariables_order = \"GPCS\"\r\n;extension_dir = \"ext\"\r\n;extension=openssl\r\n";
        var zip = Zip(("php.exe", 10), ("ext/php_openssl.dll", 10), ("ext/php_mbstring.dll", 10), ("extras/", 0));
        zip = AddText(zip, "php.ini-development", template);
        var release = Php(Sha256(zip));
        var http = new StubHandler { [release.Urls[0].AbsoluteUri] = zip };
        List<RuntimeDownloadProgress> reports = [];

        var folder = await new RuntimeInstaller(paths, new HttpClient(http)).InstallAsync(release, new SyncProgress(reports.Add),
            phpExtensions: PhpExtensions.Recommended, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(template, File.ReadAllText(Path.Combine(folder, "php.ini")));
        Assert.True(Directory.Exists(Path.Combine(folder, "extras")));
        // The template only comments extension_dir out, so KuraTako's file still sets it.
        Assert.Equal(PhpExtensions.Render(true, ["php_openssl.dll", "php_mbstring.dll"]), File.ReadAllText(PhpExtensions.ConfigFile(folder)));
        // Extracting reports the uncompressed size done.
        var extracting = reports.Where(r => r.Stage == RuntimeDownloadStage.Extracting).ToList();
        Assert.Equal(30 + template.Length, extracting[^1].Total);
        Assert.Equal(extracting[^1].Total, extracting[^1].Received);
        Assert.Equal(RuntimeDownloadStage.Finishing, reports[^1].Stage);

        // A php.ini of its own is kept.
        var own = TestData.TempDirectory();
        File.WriteAllText(Path.Combine(own, "php.ini"), "; mine");
        File.WriteAllText(Path.Combine(own, "php.ini-development"), template);
        Assert.False(RuntimeInstaller.CreatePhpIni(own));
        Assert.Equal("; mine", File.ReadAllText(Path.Combine(own, "php.ini")));
    }

    [Fact]
    public async Task RefusesAnEntryOutsideTheFolder()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var zip = Zip(("php.exe", 10), ("../../escaped.txt", 10));
        var release = Php(Sha256(zip));
        var http = new StubHandler { [release.Urls[0].AbsoluteUri] = zip };
        var installer = new RuntimeInstaller(paths, new HttpClient(http));

        var e = await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(release, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("資料夾以外", e.Message);
        Assert.False(File.Exists(Path.Combine(paths.BaseDirectory, "cache", "escaped.txt")));
        Assert.False(File.Exists(Path.Combine(paths.DownloadsDirectory, "escaped.txt")));
        Assert.False(Directory.Exists(installer.TargetDirectory(release)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(paths.DownloadsDirectory));
    }

    [Fact]
    public async Task LeavesNothingWhenTheDownloadIsNotTheOfficialOne()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var zip = Zip(("php.exe", 10));
        var tampered = Php(HashA);
        var http = new StubHandler { [tampered.Urls[0].AbsoluteUri] = zip };
        var installer = new RuntimeInstaller(paths, new HttpClient(http));
        var ct = TestContext.Current.CancellationToken;

        var e = await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(tampered, cancellationToken: ct));
        Assert.Contains("SHA-256 不符", e.Message);
        Assert.False(Directory.Exists(installer.TargetDirectory(tampered)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(paths.DownloadsDirectory));

        // The right hash, but not a PHP build.
        var notPhp = Zip(("readme.txt", 10));
        http[tampered.Urls[0].AbsoluteUri] = notPhp;
        var wrong = await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(Php(Sha256(notPhp)), cancellationToken: ct));
        Assert.Contains("沒有 php.exe", wrong.Message);
        Assert.False(Directory.Exists(installer.TargetDirectory(tampered)));

        // Neither archives nor releases have it.
        http.Remove(tampered.Urls[0].AbsoluteUri);
        await Assert.ThrowsAsync<HttpRequestException>(() => installer.InstallAsync(tampered, cancellationToken: ct));
    }

    [Fact]
    public async Task CancellingLeavesNothing()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        // Stored rather than deflated, so the download takes several reads.
        var zip = Zip(("php.exe", 400_000));
        var release = Php(Sha256(zip));
        var http = new StubHandler { [release.Urls[0].AbsoluteUri] = zip };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var installer = new RuntimeInstaller(paths, new HttpClient(http));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            installer.InstallAsync(release, new SyncProgress(p => { if (p.Stage == RuntimeDownloadStage.Downloading) cts.Cancel(); }), cancellationToken: cts.Token));

        Assert.False(Directory.Exists(installer.TargetDirectory(release)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(paths.DownloadsDirectory));
    }

    [Fact]
    public async Task GivesUpOnADownloadThatStalls()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var release = Php(HashA);
        var http = new StubHandler { Stalls = release.Urls[0].AbsoluteUri };
        var installer = new RuntimeInstaller(paths, new HttpClient(http)) { StallTimeout = TimeSpan.FromMilliseconds(200) };

        var e = await Assert.ThrowsAsync<TimeoutException>(() => installer.InstallAsync(release, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("停止回應", e.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(paths.DownloadsDirectory));
    }

    [Fact]
    public async Task RejectsADownloadShorterThanAnnounced()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        var zip = Zip(("php.exe", 10));
        var release = Php(Sha256(zip));
        var http = new StubHandler { [release.Urls[0].AbsoluteUri] = zip, Announce = zip.Length + 100 };

        var e = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new RuntimeInstaller(paths, new HttpClient(http)).InstallAsync(release, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("不完整", e.Message);
    }

    [Fact]
    public void ManagedRuntimeFoldersStayInsideBin()
    {
        var paths = new StoragePaths(TestData.TempDirectory());
        Assert.Equal(Path.Combine(paths.BinDirectory, "node", "22.24.0"), paths.ManagedRuntimeDirectory(RuntimeType.Node, "22.24.0"));
        Assert.Throws<ArgumentException>(() => paths.ManagedRuntimeDirectory(RuntimeType.Php, ".."));
        Assert.Throws<ArgumentException>(() => paths.ManagedRuntimeDirectory(RuntimeType.Php, @"..\..\evil"));
    }

    private static RuntimeRelease Php(string sha256) => new(
        RuntimeType.Php, "8.4.29", "NTS", "php-8.4.29-nts-Win32-vs17-x64.zip",
        [new Uri("https://downloads.php.net/~windows/releases/php-8.4.29-nts-Win32-vs17-x64.zip"), new Uri("https://downloads.php.net/~windows/releases/archives/php-8.4.29-nts-Win32-vs17-x64.zip")],
        sha256, null);

    private static byte[] Zip(params (string Name, int Size)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, size) in entries)
            {
                using var stream = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
                stream.Write(RandomNumberGenerator.GetBytes(size));
            }
        }
        return buffer.ToArray();
    }

    /// <summary>The archive with one more entry holding <paramref name="text"/>.</summary>
    private static byte[] AddText(byte[] zip, string name, string text)
    {
        using var buffer = new MemoryStream();
        buffer.Write(zip);
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.NoCompression).Open(), new System.Text.UTF8Encoding(false));
            writer.Write(text);
        }
        return buffer.ToArray();
    }

    private static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private sealed class SyncProgress(Action<RuntimeDownloadProgress> report) : IProgress<RuntimeDownloadProgress>
    {
        public void Report(RuntimeDownloadProgress value) => report(value);
    }

    /// <summary>Serves fixed bytes per URL, 404 for anything else, and records what was asked for.</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _routes = [];
        public List<string> Requests { get; } = [];
        public byte[] this[string url] { set => _routes[url] = value; }
        public void Remove(string url) => _routes.Remove(url);
        /// <summary>A URL that answers, then never sends its body.</summary>
        public string? Stalls { get; init; }
        /// <summary>A Content-Length to announce instead of the real one.</summary>
        public long? Announce { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            HttpContent? content = url == Stalls ? new StreamContent(new StalledStream())
                : _routes.TryGetValue(url, out var body) ? new ByteArrayContent(body) : null;
            if (content is null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (Announce is { } length) content.Headers.ContentLength = length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
