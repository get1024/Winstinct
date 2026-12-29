using System.Text.Json;

namespace Winstinct.Core;

/// <summary>Reads either legacy bare arrays or a named collection from a versioned archive.</summary>
internal static class JsonArchive
{
    public static IReadOnlyList<T> ReadEntries<T>(string json, string property, JsonSerializerOptions options)
        where T : class
    {
        using var document = JsonDocument.Parse(json, CoreJsonOptions.LenientDocument);
        var root = document.RootElement;
        var entries = root;
        if (root.ValueKind != JsonValueKind.Array)
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(property);
            if (root.ValueKind != JsonValueKind.Object ||
                (!root.TryGetProperty(name, out entries) && !root.TryGetProperty(property, out entries)))
            {
                throw new JsonException($"Expected a JSON array or an object with a '{name}' property.");
            }
        }

        var result = entries.Deserialize<List<T>>(options)
            ?? throw new JsonException($"Unexpected null collection in '{property}'.");
        if (result.Exists(item => item is null)) throw new JsonException($"Unexpected null entry in '{property}'.");
        return result;
    }
}
