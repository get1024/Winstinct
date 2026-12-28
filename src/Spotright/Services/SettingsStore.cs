using System.Text.Json;
using System.Text.Json.Serialization;
using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Services;

public enum WindowMode { Compact, Expanded }

/// <summary>The user's preferences, mirrored to settings.json beside the app's other data.</summary>
public sealed class AppSettings
{
    public string Hotkey { get; set; } = "Alt+Space";
    public WindowMode WindowMode { get; set; } = WindowMode.Compact;
    public SearchSensitivity SearchSensitivity { get; set; } = SearchSensitivity.Medium;
    /// <summary>Adds the top Everything hits to root search once a query has three characters.</summary>
    public bool FileResultsInLauncher { get; set; } = true;
    public bool ShowSuggestions { get; set; } = true;
    /// <summary>Opens on the display under the pointer rather than the primary one.</summary>
    public bool FollowCursor { get; set; } = true;
    /// <summary>Seconds a hidden palette keeps its query before returning to root search; 0 resets at once.</summary>
    public int PopToRootSeconds { get; set; } = 90;
    /// <summary>Starts Spotright in the background when you sign in to Windows.</summary>
    public bool LaunchAtLogin { get; set; }
}

/// <summary>Where Spotright keeps its data. Debug builds use their own folder.</summary>
public static class AppPaths
{
#if DEBUG
    private const string FolderName = "Spotright Dev";
#else
    private const string FolderName = "Spotright";
#endif

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FolderName);

    public static string Settings => Path.Combine(Root, "settings.json");
    public static string Ranking => Path.Combine(Root, "launcher-ranking.json");
    public static string Favorites => Path.Combine(Root, "favorites.json");
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // settings.json is edited by hand: keep `Alt+Space` readable rather than `Alt\u002BSpace`.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>A missing or unreadable file yields the defaults, and the defaults are written back.</summary>
    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.Settings))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.Settings), Options) ?? new AppSettings();
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
        var defaults = new AppSettings();
        Save(defaults);
        return defaults;
    }

    public static void Save(AppSettings settings) =>
        AtomicFile.WriteAllText(AppPaths.Settings, JsonSerializer.Serialize(settings, Options));
}

/// <summary>The launcher's shared Favorites order: entry ids and file paths alike.</summary>
public sealed class FavoritesStore
{
    private readonly List<string> _keys;

    public FavoritesStore()
    {
        try
        {
            _keys = File.Exists(AppPaths.Favorites)
                ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(AppPaths.Favorites)) ?? []
                : [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            _keys = [];
        }
    }

    public IReadOnlyList<string> Keys => _keys;

    public bool Contains(string key) => _keys.Contains(key, StringComparer.OrdinalIgnoreCase);

    public void Toggle(string key)
    {
        if (_keys.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) == 0) _keys.Add(key);
        Save();
    }

    public void Move(string key, int offset)
    {
        var index = _keys.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        var target = index + offset;
        if (index < 0 || target < 0 || target >= _keys.Count) return;
        (_keys[index], _keys[target]) = (_keys[target], _keys[index]);
        Save();
    }

    private void Save() => AtomicFile.WriteAllText(AppPaths.Favorites, JsonSerializer.Serialize(_keys));
}
