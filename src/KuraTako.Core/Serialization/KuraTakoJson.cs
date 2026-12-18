using System.Text.Encodings.Web;
using System.Text.Json;
using KuraTako.Core.Models;

namespace KuraTako.Core.Serialization;

/// <summary>Single source of JSON settings for meta.json, settings.json and the manifest.</summary>
public static class KuraTakoJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // Keep Chinese instance names readable in meta.json instead of \uXXXX escapes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    public static RemoteManifest? DeserializeManifest(string json) => Deserialize<RemoteManifest>(json);
}
