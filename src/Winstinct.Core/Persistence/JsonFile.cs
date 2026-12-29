using System.Text.Json;

namespace Winstinct.Core;

/// <summary>Strict reads for migration and tolerant reads for optional runtime state.</summary>
internal static class JsonFile
{
    public static T ReadRequired<T>(string path, JsonSerializerOptions options) where T : class
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return JsonSerializer.Deserialize<T>(reader.ReadToEnd(), options)
            ?? throw new JsonException($"Unexpected null in '{Path.GetFileName(path)}'.");
    }

    public static T? ReadOrDefault<T>(string? path, JsonSerializerOptions? options = null) where T : class
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), options);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool TryWrite<T>(string path, T value, JsonSerializerOptions? options = null) =>
        FileSystemSafety.TryWriteTextAtomically(path, JsonSerializer.Serialize(value, options));
}
