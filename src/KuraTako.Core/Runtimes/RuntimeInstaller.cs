using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using KuraTako.Core.Models;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Runtimes;

public enum RuntimeDownloadStage
{
    Checksum,
    Downloading,
    Verifying,
    Extracting,
    /// <summary>Extracted: checking the files, setting up php.ini, and moving the folder into place, which waits while
    /// antivirus software still holds the new files.</summary>
    Finishing,
}

/// <param name="Received">Bytes downloaded, or extracted (uncompressed).</param>
/// <param name="Total">The size the server announced, when it did; while extracting, the uncompressed size.</param>
public readonly record struct RuntimeDownloadProgress(RuntimeDownloadStage Stage, long Received = 0, long? Total = null);

/// <summary>
/// Downloads a <see cref="RuntimeRelease"/> into KuraTako's own folders (<c>bin\php\&lt;version&gt;</c>,
/// <c>bin\node\&lt;version&gt;</c>), which the scanner lists as KuraTako's downloads. The ZIP must match the official
/// SHA-256 before anything is extracted, and it is extracted next to the download first: the version's folder only
/// appears once it is complete, so a cancelled or failed download leaves nothing behind.
/// </summary>
public sealed class RuntimeInstaller(StoragePaths paths, HttpClient http)
{
    /// <summary>How long to wait for a folder that was just extracted to be movable (antivirus scanning it).</summary>
    public static IReadOnlyList<TimeSpan> MoveRetryDelays { get; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5)];

    /// <summary>A download that receives nothing for this long has stalled.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    private const int ReportEvery = 256 * 1024;

    public string TargetDirectory(RuntimeRelease release) => paths.ManagedRuntimeDirectory(release.Runtime, release.FolderName);

    /// <param name="phpExtensions">PHP: the extensions to turn on (<see cref="PhpExtensions.Catalog"/> names), written to
    /// KuraTako's ini file before the folder appears. The official ZIP enables none.</param>
    /// <returns>The version's folder.</returns>
    /// <exception cref="InvalidOperationException">It is installed already.</exception>
    /// <exception cref="InvalidDataException">The download doesn't match its hash, or isn't the build it should be.</exception>
    /// <exception cref="HttpRequestException">The download failed.</exception>
    /// <exception cref="TimeoutException">The download stalled (<see cref="StallTimeout"/>).</exception>
    public async Task<string> InstallAsync(RuntimeRelease release, IProgress<RuntimeDownloadProgress>? progress = null, Action<string>? log = null,
        IReadOnlySet<string>? phpExtensions = null, CancellationToken cancellationToken = default)
    {
        var target = TargetDirectory(release);
        if (Directory.Exists(target)) throw new InvalidOperationException($"{release.DisplayName} 已經下載過了（{target}）。");

        // One download runs at a time: anything still here was left by one that KuraTako couldn't finish.
        TryDelete(paths.DownloadsDirectory);
        var staging = Path.Combine(paths.DownloadsDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var expected = release.Sha256;
            if (expected is null)
            {
                progress?.Report(new(RuntimeDownloadStage.Checksum));
                expected = await FetchChecksumAsync(release, log, cancellationToken);
            }

            var zip = Path.Combine(staging, release.FileName);
            var actual = await DownloadAsync(release, zip, progress, log, cancellationToken);
            progress?.Report(new(RuntimeDownloadStage.Verifying));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"下載的檔案與官方公布的 SHA-256 不符，可能不完整或遭到竄改，已刪除。預期 {expected}，實際 {actual}。");
            log?.Invoke($"SHA-256 與官方公布的相符：{actual}");

            var extracted = Path.Combine(staging, "files");
            log?.Invoke("解壓縮…");
            await ExtractAsync(zip, extracted, progress, cancellationToken);
            progress?.Report(new(RuntimeDownloadStage.Finishing));
            var root = ContentRoot(extracted);
            var executable = release.Runtime.Metadata().Executable;
            if (!File.Exists(Path.Combine(root, executable))) throw new InvalidDataException($"壓縮檔中沒有 {executable}，不是預期的 {release.DisplayName}。");
            if (release.Runtime == RuntimeType.Php)
            {
                if (CreatePhpIni(root)) log?.Invoke("以 php.ini-development 建立 php.ini（開發用的預設值）");
                if (phpExtensions is { Count: > 0 })
                {
                    var settings = PhpExtensions.Read(root);
                    PhpExtensions.Save(settings, phpExtensions);
                    log?.Invoke($"啟用擴充：{string.Join("、", PhpExtensions.FilesToEnable(settings, phpExtensions))}");
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await MoveAsync(root, target, log, cancellationToken);
            log?.Invoke($"已安裝到 {target}");
            return target;
        }
        finally { TryDelete(staging); }
    }

    /// <summary>Node.js: the hash from the version's <c>SHASUMS256.txt</c>.</summary>
    private async Task<string> FetchChecksumAsync(RuntimeRelease release, Action<string>? log, CancellationToken cancellationToken)
    {
        var url = release.ChecksumUrl ?? throw new InvalidDataException($"沒有 {release.DisplayName} 的 SHA-256。");
        log?.Invoke($"讀取 {url}");
        var text = await http.GetStringAsync(url, cancellationToken);
        return RuntimeReleases.FindChecksum(text, release.FileName)
               ?? throw new InvalidDataException($"官方的 SHA256SUMS 中沒有 {release.FileName}，無法確認下載的檔案。");
    }

    /// <returns>The SHA-256 of what was written.</returns>
    private async Task<string> DownloadAsync(RuntimeRelease release, string file, IProgress<RuntimeDownloadProgress>? progress, Action<string>? log, CancellationToken cancellationToken)
    {
        HttpResponseMessage? response = null;
        for (var i = 0; i < release.Urls.Count; i++)
        {
            log?.Invoke($"下載 {release.Urls[i]}");
            response = await http.GetAsync(release.Urls[i], HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            // PHP moves a release to archives once the next one is out.
            if (response.StatusCode != HttpStatusCode.NotFound || i == release.Urls.Count - 1) break;
            response.Dispose();
        }

        using (response)
        {
            response!.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long received = 0, reported = 0;
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            progress?.Report(new(RuntimeDownloadStage.Downloading, 0, total));
            while (true)
            {
                stall.CancelAfter(StallTimeout);
                int read;
                try { read = await source.ReadAsync(buffer, stall.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"下載停止回應超過 {StallTimeout.TotalSeconds:0} 秒，請檢查網路後再試一次。");
                }
                if (read == 0) break;
                sha.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                received += read;
                if (received - reported >= ReportEvery) { progress?.Report(new(RuntimeDownloadStage.Downloading, received, total)); reported = received; }
            }
            if (total is { } expected && received != expected) throw new InvalidDataException($"下載的檔案不完整（{received} / {expected} 位元組）。");
            progress?.Report(new(RuntimeDownloadStage.Downloading, received, total));
            return Convert.ToHexStringLower(sha.GetHashAndReset());
        }
    }

    /// <summary>
    /// Extracts the ZIP entry by entry, reporting how much is done: with antivirus software scanning every new file,
    /// this can take minutes. Entries that would land outside the folder are refused, as ZipFile.ExtractToDirectory does.
    /// </summary>
    private static async Task ExtractAsync(string zip, string destination, IProgress<RuntimeDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        await using var archive = await ZipFile.OpenReadAsync(zip, cancellationToken);
        var total = archive.Entries.Sum(e => e.Length);
        long done = 0, reported = 0;
        progress?.Report(new(RuntimeDownloadStage.Extracting, 0, total));
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"壓縮檔中的「{entry.FullName}」會解壓縮到資料夾以外，已停止。");
            // A folder's entry has no name.
            if (entry.Name.Length == 0) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await entry.ExtractToFileAsync(path, overwrite: false, cancellationToken);
            done += entry.Length;
            if (done - reported >= ReportEvery) { progress?.Report(new(RuntimeDownloadStage.Extracting, done, total)); reported = done; }
        }
        progress?.Report(new(RuntimeDownloadStage.Extracting, done, total));
    }

    /// <summary>
    /// The official ZIP has no php.ini, only the two templates. Without one PHP runs on built-in defaults, among them
    /// <c>variables_order = "EGPCS"</c>, which fills <c>$_ENV</c>: Laravel's <c>artisan serve</c> then starts its server
    /// without every variable in <c>$_ENV</c> it doesn't pass through, <c>PHP_INI_SCAN_DIR</c> included, so the site
    /// runs without KuraTako's extensions. Both templates set <c>"GPCS"</c>; the development one also shows errors, as
    /// Laragon does. Returns whether a php.ini was made.
    /// </summary>
    public static bool CreatePhpIni(string phpDirectory)
    {
        var ini = Path.Combine(phpDirectory, "php.ini");
        var template = Path.Combine(phpDirectory, "php.ini-development");
        if (File.Exists(ini) || !File.Exists(template)) return false;
        File.Copy(template, ini);
        return true;
    }

    /// <summary>The folder holding the files: Node.js's ZIP has them in one top folder (<c>node-v22.24.0-win-x64</c>), PHP's at its root.</summary>
    private static string ContentRoot(string extracted)
    {
        var dir = new DirectoryInfo(extracted);
        var entries = dir.GetFileSystemInfos();
        return entries is [DirectoryInfo only] ? only.FullName : extracted;
    }

    private static async Task MoveAsync(string from, string to, Action<string>? log, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Move(from, to); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < MoveRetryDelays.Count && !Directory.Exists(to))
            {
                // Antivirus software usually holds files it is still scanning.
                log?.Invoke($"解壓縮的檔案暫時無法移動（{e.Message}），{MoveRetryDelays[attempt].TotalSeconds:0} 秒後重試…");
                await Task.Delay(MoveRetryDelays[attempt], cancellationToken);
            }
        }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
