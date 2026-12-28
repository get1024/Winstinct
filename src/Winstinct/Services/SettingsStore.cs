using System.Text.Json;
using Winstinct.Core.Launcher;
using Winstinct.Core.Settings;

namespace Winstinct.Services;

/// <summary>Where Winstinct keeps its data. Debug builds use their own folder.</summary>
public static class AppPaths
{
#if DEBUG
    private const string FolderName = "Winstinct Dev";
    private const string LegacyFolderName = "Spotright Dev";
#else
    private const string FolderName = "Winstinct";
    private const string LegacyFolderName = "Spotright";
#endif

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FolderName);

    /// <summary>Legacy Spotright data folder checked for automatic one-time migration on startup.</summary>
    public static string LegacyRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LegacyFolderName);

    public static string Settings => Path.Combine(Root, "settings.json");
    public static string Ranking => Path.Combine(Root, "launcher-ranking.json");
    public static string Favorites => Path.Combine(Root, "favorites.json");
    public static string Customization => Path.Combine(Root, "launcher-customization.json");
    public static string ClipboardDb => Path.Combine(Root, "clipboard.db");
    public static string ClipboardImagesDir => Path.Combine(Root, "clipboard-images");
    public static string SnippetsDir => Path.Combine(Root, "snippets");
    public static string Quicklinks => Path.Combine(Root, "quicklinks.json");
    public static string CalculatorHistory => Path.Combine(Root, "calculator-history.json");
    public static string EmojiUsage => Path.Combine(Root, "emoji-usage.json");
    public static string CurrencyRates => Path.Combine(Root, "currency-rates.json");
    public static string WindowLayouts => Path.Combine(Root, "window-layouts.json");
    public static string RoomParking => Path.Combine(Root, "room-parking.json");
    public static string NotesDir => Path.Combine(Root, "notes");
    public static string DictionaryDir => Path.Combine(Root, "dictionary");
    public static string CustomCommands => Path.Combine(Root, "custom-commands.json");
    public static string AutomationsDir => Path.Combine(Root, "automations");
    public static string DeepLinkConsents => Path.Combine(Root, "deeplink-consents.json");
    public static string Onboarding => Path.Combine(Root, "onboarding.json");
    public static string AIChatsDb => Path.Combine(Root, "ai-chats.db");
    public static string MCPTrust => Path.Combine(Root, "mcp-trust.json");
    public static string QuickActions => Path.Combine(Root, "quick-actions.json");
    public static string Calendar => Path.Combine(Root, "calendar.json");
    public static string Widgets => Path.Combine(Root, "widgets.json");
    public static string DictationLedger => Path.Combine(Root, "dictation-volume.json");
    public static string ExtensionsDir => Path.Combine(Root, "extensions");
    public static string ExtensionsState => Path.Combine(Root, "extensions-state.json");
    public static string CloudSyncState => Path.Combine(Root, "cloud-sync-state.json");
    public static string UpdatesDir => Path.Combine(Root, "updates");
}

public static class SettingsStore
{
    /// <summary>A missing or unreadable file yields the defaults; a missing file is seeded on disk.</summary>
    public static WinstinctSettings Load()
    {
        if (File.Exists(AppPaths.Settings))
        {
            var result = SettingsSerializer.LoadFromFile(AppPaths.Settings);
            return result.Settings;
        }
        var defaults = new WinstinctSettings().Normalize();
        Save(defaults);
        return defaults;
    }

    public static SettingsLoadResult LoadWithDiagnostics() =>
        SettingsSerializer.LoadFromFile(AppPaths.Settings);

    public static void Save(WinstinctSettings settings) =>
        SettingsSerializer.SaveToFile(AppPaths.Settings, settings, preserveUnknownFields: true);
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
