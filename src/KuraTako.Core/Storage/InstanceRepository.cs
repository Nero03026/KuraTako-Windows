using System.Text.Json;
using KuraTako.Core.Models;
using KuraTako.Core.Serialization;

namespace KuraTako.Core.Storage;

/// <summary>Reads and writes <c>settings.json</c> and each instance's <c>meta.json</c>.</summary>
public sealed class InstanceRepository(StoragePaths paths)
{
    public StoragePaths Paths { get; } = paths;

    /// <summary>Settings always live in the default data directory, because they say where a custom one is.</summary>
    public static AppSettings LoadSettings(string settingsFile)
    {
        try
        {
            return File.Exists(settingsFile)
                ? KuraTakoJson.Deserialize<AppSettings>(File.ReadAllText(settingsFile)) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public static void SaveSettings(string settingsFile, AppSettings settings) =>
        AtomicFile.WriteAllText(settingsFile, KuraTakoJson.Serialize(settings));

    /// <summary>Every instance with a readable <c>meta.json</c>, oldest first. Unreadable entries are skipped, not deleted.</summary>
    public List<DatabaseInstance> LoadInstances()
    {
        var result = new List<DatabaseInstance>();
        if (!Directory.Exists(Paths.InstancesDirectory)) return result;
        foreach (var dir in Directory.EnumerateDirectories(Paths.InstancesDirectory))
        {
            if (!Guid.TryParse(Path.GetFileName(dir), out var id)) continue;
            var meta = Paths.InstanceLayout(id).MetaFile;
            try
            {
                if (!File.Exists(meta)) continue;
                var instance = KuraTakoJson.Deserialize<DatabaseInstance>(File.ReadAllText(meta));
                // The directory name is authoritative: a meta.json copied between folders must not alias another instance.
                if (instance is not null && instance.Id == id) result.Add(instance);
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

    /// <summary>Deletes the instance directory with its data. The caller must stop the server first.</summary>
    public void DeleteInstance(Guid id)
    {
        var root = Paths.InstanceLayout(id).RootDirectory;
        if (!Directory.Exists(root)) return;
        // Database files can be read-only (e.g. MongoDB journal); clear the flag so the delete doesn't fail halfway.
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(root, recursive: true);
    }
}
