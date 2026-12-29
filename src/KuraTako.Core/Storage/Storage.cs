using System.Buffers;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using KuraTako.Core.Models;

namespace KuraTako.Core.Serialization
{
    public static class KuraTakoJson
    {
        public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
        public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
        public static RemoteManifest? DeserializeManifest(string json) => Deserialize<RemoteManifest>(json);
    }
}

namespace KuraTako.Core.Networking
{
    public interface IPortOwnerLookup { string? DescribeListener(int port); }

    public static class PortScanner
    {
        public const int MinPort = 1025, MaxPort = 65535;
        public static bool IsValidPort(int port) => port is >= MinPort and <= MaxPort;
        public static bool IsPortAvailable(int port) => port is >= 1 and <= MaxPort && !ActiveListenerPorts().Contains(port) && CanBindLoopback(port);

        public static async Task<bool> IsTcpPortOpenAsync(int port, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            if (port is < 1 or > MaxPort) return false;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout ?? TimeSpan.FromMilliseconds(500));
            using var c = new TcpClient(AddressFamily.InterNetwork);
            try { await c.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false); return true; }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
            catch (SocketException) { return false; }
        }

        public static int NextAvailablePort(int preferred, IReadOnlySet<int> reserved, Func<int, bool>? isAvailable = null)
        {
            var start = Math.Clamp(preferred, MinPort, MaxPort);
            var active = isAvailable is null ? ActiveListenerPorts() : null;
            bool Free(int p) => !reserved.Contains(p) && (isAvailable?.Invoke(p) ?? (!active!.Contains(p) && CanBindLoopback(p)));
            for (var p = start; p <= MaxPort; p++) if (Free(p)) return p;
            for (var p = MinPort; p < start; p++) if (Free(p)) return p;
            return start;
        }

        private static HashSet<int> ActiveListenerPorts()
        {
            var set = new HashSet<int>();
            try { foreach (var ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()) set.Add(ep.Port); }
            catch (Exception e) when (e is PlatformNotSupportedException or NetworkInformationException) { }
            return set;
        }

        private static bool CanBindLoopback(int port)
        {
            try { using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp); if (OperatingSystem.IsWindows()) s.ExclusiveAddressUse = true; s.Bind(new IPEndPoint(IPAddress.Loopback, port)); return true; }
            catch (SocketException) { return false; }
        }
    }
}

namespace KuraTako.Core.Storage
{
    using KuraTako.Core.Serialization;

    public static class AtomicFile
    {
        public static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        public static void WriteAllText(string path, string content)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path))!; Directory.CreateDirectory(dir);
            var temp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            try { File.WriteAllText(temp, content, Utf8NoBom); File.Move(temp, path, overwrite: true); }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
        }
    }

    public sealed class StoragePaths(string? customPath = null)
    {
        public const string AppFolderName = "KuraTako";
        public string BaseDirectory { get; } = string.IsNullOrWhiteSpace(customPath) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName) : Path.GetFullPath(Environment.ExpandEnvironmentVariables(customPath));
        public string BinDirectory => Path.Combine(BaseDirectory, "bin");
        public string CacheDirectory => Path.Combine(BaseDirectory, "cache");
        public string InstancesDirectory => Path.Combine(BaseDirectory, "instances");
        public string SettingsFile => Path.Combine(BaseDirectory, "settings.json");
        public string CachedManifestFile => Path.Combine(CacheDirectory, "manifest.json");
        public string CrashLogFile => Path.Combine(BaseDirectory, "crash.log");
        public string RuntimesDirectory => Path.Combine(BaseDirectory, "runtimes");
        public string DownloadsDirectory => Path.Combine(CacheDirectory, "downloads");
        public string RuntimeLink(RuntimeType r) => Path.Combine(RuntimesDirectory, r.Metadata().Id, "current");
        public string NodeShimDirectory => Path.Combine(RuntimesDirectory, RuntimeType.Node.Metadata().Id, "shims");
        public string NodeShimIndexFile => Path.Combine(RuntimesDirectory, RuntimeType.Node.Metadata().Id, Runtimes.NodeShims.IndexFileName);
        public InstanceDirectoryLayout InstanceLayout(Guid id) => new(Path.Combine(InstancesDirectory, id.ToString("D")));
        public string ManagedBinaryDirectory(DatabaseEngineType e, string version) => ManagedDirectory(e.Metadata().Id, version);
        public string ManagedRuntimeDirectory(RuntimeType r, string folderName) => ManagedDirectory(r.Metadata().Id, folderName);
        public void EnsureBaseDirectoriesExist() { foreach (var d in (ReadOnlySpan<string>)[BaseDirectory, BinDirectory, CacheDirectory, InstancesDirectory]) Directory.CreateDirectory(d); }

        private string ManagedDirectory(string kind, string version)
        {
            if (!PathSafety.IsSafePathComponent(version)) throw new ArgumentException($"無效或不安全的版本識別碼：{version}", nameof(version));
            var (root, target) = (Path.GetFullPath(Path.Combine(BinDirectory, kind)), Path.GetFullPath(Path.Combine(BinDirectory, kind, version)));
            return PathSafety.IsWithin(target, root) && !PathSafety.IsWithin(root, target) ? target : throw new ArgumentException($"無效或不安全的版本識別碼：{version}", nameof(version));
        }
    }

    public sealed record InstanceDirectoryLayout(string RootDirectory)
    {
        public string DataDirectory => Path.Combine(RootDirectory, "data");
        public string ConfigDirectory => Path.Combine(RootDirectory, "config");
        public string LogsDirectory => Path.Combine(RootDirectory, "logs");
        public string PidFile => Path.Combine(RootDirectory, "run.pid");
        public string MetaFile => Path.Combine(RootDirectory, "meta.json");
        public string ServiceLogFile => Path.Combine(LogsDirectory, "service.log");
        public string ConfigFile(DatabaseEngineType e) => Path.Combine(ConfigDirectory, e.Metadata().ConfigFileName);
        public void EnsureDirectoriesExist() { foreach (var d in (ReadOnlySpan<string>)[RootDirectory, DataDirectory, ConfigDirectory, LogsDirectory]) Directory.CreateDirectory(d); }
    }

    public static class PathSafety
    {
        public static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        public static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        private static readonly SearchValues<char> UnsafeChars = SearchValues.Create("<>:\"/\\|?*" + new string(Enumerable.Range(0, 0x20).Concat(Enumerable.Range(0x7F, 0x21)).Select(i => (char)i).ToArray()));
        private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> Reserved = new HashSet<string>(
            ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(0, 10).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" }), "COM\u00B9", "COM\u00B2", "COM\u00B3", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3"], StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();

        public static bool IsSafePathComponent(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100) return false;
            var s = name.AsSpan();
            if (s is "." or ".." || s[^1] is '.' or ' ' || s.IndexOfAny(UnsafeChars) >= 0) return false;
            var dot = s.IndexOf('.');
            return !Reserved.Contains((dot >= 0 ? s[..dot] : s).TrimEnd());
        }

        internal static ReadOnlySpan<char> NormalizeSpan(string path) => IsCanonical(path.AsSpan()) ? TrimCanonical(path.AsSpan()) : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        internal static string NormalizeFull(string path) => IsCanonical(path.AsSpan()) ? (TrimCanonical(path.AsSpan()).Length < path.Length ? path[..^1] : path) : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        private static ReadOnlySpan<char> TrimCanonical(ReadOnlySpan<char> s) => OperatingSystem.IsWindows() ? (s.Length > 3 && s[^1] == '\\' ? s[..^1] : s) : (s.Length > 1 && s[^1] == '/' ? s[..^1] : s);

        internal static bool IsCanonical(ReadOnlySpan<char> s)
        {
            if (OperatingSystem.IsWindows())
            {
                if (s.Length < 3 || !char.IsAsciiLetter(s[0]) || s[1] != ':' || s[2] != '\\' || s[^1] is '.' or ' ') return false;
                var prev = '\\';
                for (var i = 3; i < s.Length; i++) { var c = s[i]; if (c is '/' or '\0' or ':' || (c == '\\' && prev is '\\' or '.' or ' ') || (c == '.' && prev == '\\')) return false; prev = c; }
                return true;
            }
            if (s.Length < 1 || s[0] != '/') return false;
            var p = '/';
            for (var i = 1; i < s.Length; i++) { var c = s[i]; if (c == '\0' || (p == '/' && c is '/' or '.')) return false; p = c; }
            return true;
        }

        public static bool IsWithin(string? path, string? directory)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory)) return false;
            try
            {
                var full = NormalizeSpan(path); var dir = NormalizeSpan(directory);
                if (full.Length < dir.Length) return false;
                if (full.Length == dir.Length) return full.Equals(dir, PathComparison);
                return full.StartsWith(dir, PathComparison) && (dir[^1] == Path.DirectorySeparatorChar || full[dir.Length] == Path.DirectorySeparatorChar);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        }
    }

    public sealed class InstanceRepository(StoragePaths paths)
    {
        public StoragePaths Paths { get; } = paths;
        public static AppSettings LoadSettings(string file) { try { return File.Exists(file) ? KuraTakoJson.Deserialize<AppSettings>(File.ReadAllText(file)) ?? new() : new(); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); } }
        public static void SaveSettings(string file, AppSettings s) => AtomicFile.WriteAllText(file, KuraTakoJson.Serialize(s));
        public void SaveInstance(DatabaseInstance i) { var l = Paths.InstanceLayout(i.Id); l.EnsureDirectoriesExist(); AtomicFile.WriteAllText(l.MetaFile, KuraTakoJson.Serialize(i)); }

        public List<DatabaseInstance> LoadInstances()
        {
            List<DatabaseInstance> res = [];
            if (!Directory.Exists(Paths.InstancesDirectory)) return res;
            HashSet<Guid> seen = [];
            foreach (var dir in Directory.EnumerateDirectories(Paths.InstancesDirectory))
            {
                if (!Guid.TryParseExact(Path.GetFileName(dir), "D", out var id) || !seen.Add(id)) continue;
                var meta = Path.Combine(dir, "meta.json");
                try { if (File.Exists(meta) && KuraTakoJson.Deserialize<DatabaseInstance>(File.ReadAllText(meta)) is { } inst && inst.Id == id) res.Add(inst); }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            }
            res.Sort((a, b) => a.CreatedAt.CompareTo(b.CreatedAt));
            return res;
        }

        public void DeleteInstance(Guid id)
        {
            var root = Paths.InstanceLayout(id).RootDirectory;
            if (!Directory.Exists(root)) return;
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) if (File.GetAttributes(f) is var a && a.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
            Directory.Delete(root, recursive: true);
        }
    }
}
