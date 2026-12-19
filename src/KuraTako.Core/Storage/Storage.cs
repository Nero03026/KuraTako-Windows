using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using KuraTako.Core.Models;

namespace KuraTako.Core.Serialization
{
    public static class KuraTakoJson
    {
        public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
        public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
        public static RemoteManifest? DeserializeManifest(string json) => Deserialize<RemoteManifest>(json);
    }
}

namespace KuraTako.Core.Storage
{
    using KuraTako.Core.Serialization;

    public static class AtomicFile
    {
        public static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        public static void WriteAllText(string path, string content)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(dir);
            var temp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(temp, content, Utf8NoBom);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            }
        }
    }

    public sealed class StoragePaths(string? customPath = null)
    {
        public const string AppFolderName = "KuraTako";
        public string BaseDirectory { get; } = string.IsNullOrWhiteSpace(customPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName)
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(customPath));

        public string BinDirectory => Path.Combine(BaseDirectory, "bin");
        public string CacheDirectory => Path.Combine(BaseDirectory, "cache");
        public string InstancesDirectory => Path.Combine(BaseDirectory, "instances");
        public string SettingsFile => Path.Combine(BaseDirectory, "settings.json");
        public string CachedManifestFile => Path.Combine(CacheDirectory, "manifest.json");
        public string CrashLogFile => Path.Combine(BaseDirectory, "crash.log");
        public string RuntimesDirectory => Path.Combine(BaseDirectory, "runtimes");
        /// <summary>The junction to the default PHP or Node.js version, which stays on the user PATH (<see cref="Runtimes.RuntimeDefaults"/>).</summary>
        public string RuntimeLink(RuntimeType runtime) => Path.Combine(RuntimesDirectory, runtime.Metadata().Id, "current");

        public InstanceDirectoryLayout InstanceLayout(Guid id) => new(Path.Combine(InstancesDirectory, id.ToString("D")));

        public string ManagedBinaryDirectory(DatabaseEngineType engine, string version) => ManagedDirectory(engine.Metadata().Id, version);

        /// <summary>A PHP or Node.js version KuraTako downloaded: <c>bin\php\8.4.29</c>, <c>bin\php\8.4.29-nts</c>, <c>bin\node\22.24.0</c>.</summary>
        public string ManagedRuntimeDirectory(RuntimeType runtime, string folderName) => ManagedDirectory(runtime.Metadata().Id, folderName);

        /// <summary>Where a download is kept and extracted until it is complete (<see cref="Runtimes.RuntimeInstaller"/>).</summary>
        public string DownloadsDirectory => Path.Combine(CacheDirectory, "downloads");

        private string ManagedDirectory(string kind, string version)
        {
            if (!PathSafety.IsSafePathComponent(version))
                throw new ArgumentException($"無效或不安全的版本識別碼：{version}", nameof(version));
            var root = Path.GetFullPath(Path.Combine(BinDirectory, kind));
            var target = Path.GetFullPath(Path.Combine(root, version));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, PathSafety.PathComparison))
                throw new ArgumentException($"無效或不安全的版本識別碼：{version}", nameof(version));
            return target;
        }

        public void EnsureBaseDirectoriesExist()
        {
            foreach (var d in (ReadOnlySpan<string>)[BaseDirectory, BinDirectory, CacheDirectory, InstancesDirectory])
                Directory.CreateDirectory(d);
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
        public string ConfigFile(DatabaseEngineType engine) => Path.Combine(ConfigDirectory, engine.Metadata().ConfigFileName);

        public void EnsureDirectoriesExist()
        {
            foreach (var d in (ReadOnlySpan<string>)[RootDirectory, DataDirectory, ConfigDirectory, LogsDirectory])
                Directory.CreateDirectory(d);
        }
    }

    public static class PathSafety
    {
        public static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private static readonly SearchValues<char> UnsafeChars = SearchValues.Create(
            "<>:\"/\\|?*" + new string(Enumerable.Range(0, 0x20).Concat(Enumerable.Range(0x7F, 0x21)).Select(i => (char)i).ToArray()));

        private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> Reserved =
            new HashSet<string>(
                ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(0, 10).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" }),
                 "COM\u00B9", "COM\u00B2", "COM\u00B3", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3"],
                StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();

        public static bool IsSafePathComponent(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100) return false;
            var span = name.AsSpan();
            if (span is "." or ".." || span[^1] is '.' or ' ' || span.IndexOfAny(UnsafeChars) >= 0) return false;
            var dot = span.IndexOf('.');
            return !Reserved.Contains((dot >= 0 ? span[..dot] : span).TrimEnd());
        }

        /// <summary>Whether <paramref name="path"/> is <paramref name="directory"/> or lies inside it (compared as full paths).</summary>
        public static bool IsWithin(string? path, string? directory)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory)) return false;
            try
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
                if (full.Equals(dir, PathComparison)) return true;
                // A root such as C:\ keeps its separator after trimming; anything else needs one right after the prefix.
                return full.Length > dir.Length && full.StartsWith(dir, PathComparison) &&
                       (Path.EndsInDirectorySeparator(dir) || full[dir.Length] == Path.DirectorySeparatorChar);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        }
    }

    public sealed class InstanceRepository(StoragePaths paths)
    {
        public StoragePaths Paths { get; } = paths;

        public static AppSettings LoadSettings(string settingsFile)
        {
            try { return File.Exists(settingsFile) ? KuraTakoJson.Deserialize<AppSettings>(File.ReadAllText(settingsFile)) ?? new() : new(); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
        }

        public static void SaveSettings(string settingsFile, AppSettings settings) =>
            AtomicFile.WriteAllText(settingsFile, KuraTakoJson.Serialize(settings));

        public List<DatabaseInstance> LoadInstances()
        {
            var result = new List<DatabaseInstance>();
            if (!Directory.Exists(Paths.InstancesDirectory)) return result;
            var seen = new HashSet<Guid>();
            foreach (var dir in Directory.EnumerateDirectories(Paths.InstancesDirectory))
            {
                if (!Guid.TryParseExact(Path.GetFileName(dir), "D", out var id) || !seen.Add(id)) continue;
                var meta = Path.Combine(dir, "meta.json");
                try
                {
                    if (File.Exists(meta) && KuraTakoJson.Deserialize<DatabaseInstance>(File.ReadAllText(meta)) is { } inst && inst.Id == id)
                        result.Add(inst);
                }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            }
            result.Sort((a, b) => a.CreatedAt.CompareTo(b.CreatedAt));
            return result;
        }

        public void SaveInstance(DatabaseInstance instance)
        {
            var layout = Paths.InstanceLayout(instance.Id);
            layout.EnsureDirectoriesExist();
            AtomicFile.WriteAllText(layout.MetaFile, KuraTakoJson.Serialize(instance));
        }

        public void DeleteInstance(Guid id)
        {
            var root = Paths.InstanceLayout(id).RootDirectory;
            if (!Directory.Exists(root)) return;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var attrs = File.GetAttributes(file);
                if (attrs.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
            }
            Directory.Delete(root, recursive: true);
        }
    }
}
