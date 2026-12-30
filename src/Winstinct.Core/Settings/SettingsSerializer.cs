using System.Text.Json;
using System.Text.Json.Nodes;
using Winstinct.Core.AI;
using Winstinct.Core.Calendar;
using Winstinct.Core.CloudSync;
using Winstinct.Core.Dictation;
using Winstinct.Core.Dictionary;
using Winstinct.Core.Emoji;
using Winstinct.Core.Files;
using Winstinct.Core.MCP;
using Winstinct.Core.Search;
using Winstinct.Core.WindowManagement;

namespace Winstinct.Core.Settings;

/// <summary>One non-fatal diagnostic found while reading a <c>settings.json</c> document.</summary>
public sealed record SettingsIssue(string Path, string Message);

/// <summary>Result of loading settings from JSON, including any non-fatal diagnostics and preserved unknown fields.</summary>
public sealed record SettingsLoadResult(
    WinstinctSettings Settings,
    IReadOnlyList<SettingsIssue> Issues,
    JsonObject? PreservedDocument);

/// <summary>One setting field that changed between two <see cref="WinstinctSettings"/> snapshots.</summary>
public sealed record SettingsChange(string Path, SettingsSection Section, string? OldValue, string? NewValue);

/// <summary>Structured diff between two settings snapshots for live hot-reload.</summary>
public sealed record SettingsDiff(IReadOnlyList<SettingsChange> Changes, SettingsSection ChangedSections)
{
    public bool HasChanges => Changes.Count > 0;

    public bool Affects(SettingsSection section) => (ChangedSections & section) != 0;

    /// <summary>Computes every changed setting path and affected section between two snapshots.</summary>
    public static SettingsDiff Compute(WinstinctSettings previous, WinstinctSettings current)
    {
        var changes = new List<SettingsChange>();
        var sections = SettingsSection.None;

        void Compare<T>(string path, SettingsSection section, T a, T b)
        {
            if (EqualityComparer<T>.Default.Equals(a, b)) return;
            sections |= section;
            changes.Add(new SettingsChange(path, section, a?.ToString(), b?.ToString()));
        }

        void CompareList(string path, SettingsSection section, IReadOnlyList<string> a, IReadOnlyList<string> b)
        {
            if (a.Count == b.Count && a.SequenceEqual(b, StringComparer.Ordinal)) return;
            sections |= section;
            changes.Add(new SettingsChange(path, section, string.Join(", ", a), string.Join(", ", b)));
        }

        // General
        Compare("hotkey", SettingsSection.General | SettingsSection.HotKeys, previous.Hotkey, current.Hotkey);
        Compare("language", SettingsSection.General, previous.Language, current.Language);
        Compare("launchAtLogin", SettingsSection.General, previous.LaunchAtLogin, current.LaunchAtLogin);
        Compare("showTrayIcon", SettingsSection.General, previous.ShowTrayIcon, current.ShowTrayIcon);
        Compare("checkForUpdates", SettingsSection.General, previous.CheckForUpdates, current.CheckForUpdates);
        Compare("popToRootSeconds", SettingsSection.General, previous.PopToRootSeconds, current.PopToRootSeconds);
        Compare("escapeBehavior", SettingsSection.General, previous.EscapeBehavior, current.EscapeBehavior);
        Compare("followCursor", SettingsSection.General, previous.FollowCursor, current.FollowCursor);
        Compare("draggable", SettingsSection.General, previous.Draggable, current.Draggable);

        // Appearance
        Compare("themeMode", SettingsSection.Appearance, previous.ThemeMode, current.ThemeMode);
        Compare("interfaceSize", SettingsSection.Appearance, previous.InterfaceSize, current.InterfaceSize);
        Compare("windowMode", SettingsSection.Appearance, previous.WindowMode, current.WindowMode);
        Compare("liquidGlassIntensity", SettingsSection.Appearance, previous.LiquidGlassIntensity, current.LiquidGlassIntensity);
        Compare("animationsEnabled", SettingsSection.Appearance, previous.AnimationsEnabled, current.AnimationsEnabled);

        // Launcher
        Compare("searchSensitivity", SettingsSection.Launcher, previous.SearchSensitivity, current.SearchSensitivity);
        Compare("showSuggestions", SettingsSection.Launcher, previous.ShowSuggestions, current.ShowSuggestions);
        Compare("fileResultsInLauncher", SettingsSection.Launcher, previous.FileResultsInLauncher, current.FileResultsInLauncher);
        CompareList("compactBarCommands", SettingsSection.Launcher | SettingsSection.Appearance, previous.CompactBarCommands, current.CompactBarCommands);
        CompareList("fallbackCommandIds", SettingsSection.Launcher, previous.FallbackCommandIds, current.FallbackCommandIds);
        CompareList("appSearchScopes", SettingsSection.Launcher, previous.AppSearchScopes, current.AppSearchScopes);
        Compare("showWindowsSettings", SettingsSection.Launcher, previous.ShowWindowsSettings, current.ShowWindowsSettings);
        Compare("showSystemActions", SettingsSection.Launcher, previous.ShowSystemActions, current.ShowSystemActions);
        Compare("showQuicklinksInLauncher", SettingsSection.Launcher, previous.ShowQuicklinksInLauncher, current.ShowQuicklinksInLauncher);
        Compare("showSnippetsInLauncher", SettingsSection.Launcher, previous.ShowSnippetsInLauncher, current.ShowSnippetsInLauncher);
        Compare("showCalculatorInLauncher", SettingsSection.Launcher, previous.ShowCalculatorInLauncher, current.ShowCalculatorInLauncher);

        // HotKeys & Hyper Key
        Compare("hyperKeyEnabled", SettingsSection.HotKeys, previous.HyperKeyEnabled, current.HyperKeyEnabled);
        Compare("hyperKeySource", SettingsSection.HotKeys, previous.HyperKeySource, current.HyperKeySource);
        Compare("hyperKeyIncludeShift", SettingsSection.HotKeys, previous.HyperKeyIncludeShift, current.HyperKeyIncludeShift);

        var allHotkeyIds = new SortedSet<string>(previous.CommandHotkeys.Keys, StringComparer.OrdinalIgnoreCase);
        allHotkeyIds.UnionWith(current.CommandHotkeys.Keys);
        foreach (var id in allHotkeyIds)
        {
            previous.CommandHotkeys.TryGetValue(id, out var oldChord);
            current.CommandHotkeys.TryGetValue(id, out var newChord);
            if (!string.Equals(oldChord, newChord, StringComparison.OrdinalIgnoreCase))
            {
                sections |= SettingsSection.HotKeys;
                changes.Add(new SettingsChange($"commandHotkeys.{id}", SettingsSection.HotKeys, oldChord, newChord));
            }
        }

        // Clipboard
        Compare("clipboard.enabled", SettingsSection.Clipboard, previous.Clipboard.Enabled, current.Clipboard.Enabled);
        Compare("clipboard.retention", SettingsSection.Clipboard, previous.Clipboard.Retention, current.Clipboard.Retention);
        Compare("clipboard.ocrEnabled", SettingsSection.Clipboard, previous.Clipboard.OcrEnabled, current.Clipboard.OcrEnabled);
        Compare("clipboard.defaultAction", SettingsSection.Clipboard, previous.Clipboard.DefaultAction, current.Clipboard.DefaultAction);
        CompareList("clipboard.excludedApps", SettingsSection.Clipboard, previous.Clipboard.ExcludedApps, current.Clipboard.ExcludedApps);

        // Snippets
        Compare("snippets.enabled", SettingsSection.Snippets, previous.Snippets.Enabled, current.Snippets.Enabled);
        Compare("snippets.autoExpandEnabled", SettingsSection.Snippets, previous.Snippets.AutoExpandEnabled, current.Snippets.AutoExpandEnabled);
        Compare("snippets.folderPath", SettingsSection.Snippets, previous.Snippets.FolderPath, current.Snippets.FolderPath);
        Compare("snippets.defaultAction", SettingsSection.Snippets, previous.Snippets.DefaultAction, current.Snippets.DefaultAction);

        // Quicklinks
        Compare("quicklinks.enabled", SettingsSection.Quicklinks, previous.Quicklinks.Enabled, current.Quicklinks.Enabled);
        Compare("quicklinks.confirmDelete", SettingsSection.Quicklinks, previous.Quicklinks.ConfirmDelete, current.Quicklinks.ConfirmDelete);
        Compare("quicklinks.openInNewWindow", SettingsSection.Quicklinks, previous.Quicklinks.OpenInNewWindow, current.Quicklinks.OpenInNewWindow);
        Compare("quicklinks.passSelectedTextAsArgument", SettingsSection.Quicklinks, previous.Quicklinks.PassSelectedTextAsArgument, current.Quicklinks.PassSelectedTextAsArgument);

        // Calculator
        Compare("calculator.enabled", SettingsSection.Calculator, previous.Calculator.Enabled, current.Calculator.Enabled);
        Compare("calculator.numberFormat", SettingsSection.Calculator, previous.Calculator.NumberFormat, current.Calculator.NumberFormat);
        Compare("calculator.currencyEnabled", SettingsSection.Calculator, previous.Calculator.CurrencyEnabled, current.Calculator.CurrencyEnabled);

        // Emoji
        Compare("emoji.enabled", SettingsSection.Emoji, previous.Emoji.Enabled, current.Emoji.Enabled);
        Compare("emoji.skinTone", SettingsSection.Emoji, previous.Emoji.SkinTone, current.Emoji.SkinTone);
        Compare("emoji.gridColumns", SettingsSection.Emoji, previous.Emoji.GridColumns, current.Emoji.GridColumns);

        // FileSearch
        Compare("fileSearch.enabled", SettingsSection.FileSearch, previous.FileSearch.Enabled, current.FileSearch.Enabled);
        Compare("fileSearch.backend", SettingsSection.FileSearch, previous.FileSearch.Backend, current.FileSearch.Backend);
        Compare("fileSearch.includeHidden", SettingsSection.FileSearch, previous.FileSearch.IncludeHidden, current.FileSearch.IncludeHidden);
        CompareList("fileSearch.ignorePatterns", SettingsSection.FileSearch, previous.FileSearch.IgnorePatterns, current.FileSearch.IgnorePatterns);
        CompareList("fileSearch.indexedFolders", SettingsSection.FileSearch, previous.FileSearch.IndexedFolders, current.FileSearch.IndexedFolders);
        Compare("fileSearch.enableNtfsService", SettingsSection.FileSearch, previous.FileSearch.EnableNtfsService, current.FileSearch.EnableNtfsService);

        // WindowManagement
        Compare("windowManagement.enabled", SettingsSection.WindowManagement, previous.WindowManagement.Enabled, current.WindowManagement.Enabled);
        Compare("windowManagement.showInLauncher", SettingsSection.WindowManagement, previous.WindowManagement.ShowInLauncher, current.WindowManagement.ShowInLauncher);
        Compare("windowManagement.gapPx", SettingsSection.WindowManagement, previous.WindowManagement.GapPx, current.WindowManagement.GapPx);
        Compare("windowManagement.cycling", SettingsSection.WindowManagement, previous.WindowManagement.Cycling, current.WindowManagement.Cycling);
        Compare("windowManagement.wrapDisplays", SettingsSection.WindowManagement, previous.WindowManagement.WrapDisplays, current.WindowManagement.WrapDisplays);
        Compare("windowManagement.keepAspectRatio", SettingsSection.WindowManagement, previous.WindowManagement.KeepAspectRatio, current.WindowManagement.KeepAspectRatio);
        Compare("windowManagement.activePreset", SettingsSection.WindowManagement, previous.WindowManagement.ActivePreset, current.WindowManagement.ActivePreset);

        // SystemActions
        Compare("systemActions.enabled", SettingsSection.SystemActions, previous.SystemActions.Enabled, current.SystemActions.Enabled);
        Compare("systemActions.showInLauncher", SettingsSection.SystemActions, previous.SystemActions.ShowInLauncher, current.SystemActions.ShowInLauncher);
        Compare("systemActions.showHud", SettingsSection.SystemActions, previous.SystemActions.ShowHud, current.SystemActions.ShowHud);
        Compare("systemActions.confirmDestructive", SettingsSection.SystemActions, previous.SystemActions.ConfirmDestructive, current.SystemActions.ConfirmDestructive);

        // Notes
        Compare("notes.enabled", SettingsSection.Notes, previous.Notes.Enabled, current.Notes.Enabled);
        Compare("notes.renderMarkdown", SettingsSection.Notes, previous.Notes.RenderMarkdown, current.Notes.RenderMarkdown);
        Compare("notes.showFormattingBar", SettingsSection.Notes, previous.Notes.ShowFormattingBar, current.Notes.ShowFormattingBar);
        Compare("notes.alwaysOnTop", SettingsSection.Notes, previous.Notes.AlwaysOnTop, current.Notes.AlwaysOnTop);
        Compare("notes.folderPath", SettingsSection.Notes, previous.Notes.FolderPath, current.Notes.FolderPath);

        // Dictionary
        Compare("dictionary.enabled", SettingsSection.Dictionary, previous.Dictionary.Enabled, current.Dictionary.Enabled);
        Compare("dictionary.showFallback", SettingsSection.Dictionary, previous.Dictionary.ShowFallback, current.Dictionary.ShowFallback);
        Compare("dictionary.defaultScope", SettingsSection.Dictionary, previous.Dictionary.DefaultScope, current.Dictionary.DefaultScope);

        // CustomCommands
        Compare("customCommands.enabled", SettingsSection.CustomCommands, previous.CustomCommands.Enabled, current.CustomCommands.Enabled);
        Compare("customCommands.showInLauncher", SettingsSection.CustomCommands, previous.CustomCommands.ShowInLauncher, current.CustomCommands.ShowInLauncher);
        Compare("customCommands.showShellFallback", SettingsSection.CustomCommands, previous.CustomCommands.ShowShellFallback, current.CustomCommands.ShowShellFallback);
        Compare("customCommands.automationsFolderPath", SettingsSection.CustomCommands, previous.CustomCommands.AutomationsFolderPath, current.CustomCommands.AutomationsFolderPath);

        // MenuSearch
        Compare("menuSearch.enabled", SettingsSection.MenuSearch, previous.MenuSearch.Enabled, current.MenuSearch.Enabled);
        CompareList("menuSearch.excludedApps", SettingsSection.MenuSearch, previous.MenuSearch.ExcludedApps, current.MenuSearch.ExcludedApps);

        // AI
        Compare("ai.enabled", SettingsSection.AI, previous.AI.Enabled, current.AI.Enabled);
        Compare("ai.defaultProviderId", SettingsSection.AI, previous.AI.DefaultProviderId, current.AI.DefaultProviderId);
        Compare("ai.defaultModel", SettingsSection.AI, previous.AI.DefaultModel, current.AI.DefaultModel);
        Compare("ai.systemPrompt", SettingsSection.AI, previous.AI.SystemPrompt, current.AI.SystemPrompt);
        Compare("ai.expandThinking", SettingsSection.AI, previous.AI.ExpandThinking, current.AI.ExpandThinking);
        Compare("ai.webSearchEnabled", SettingsSection.AI, previous.AI.WebSearchEnabled, current.AI.WebSearchEnabled);
        Compare("ai.quickActionsEnabled", SettingsSection.AI, previous.AI.QuickActionsEnabled, current.AI.QuickActionsEnabled);
        Compare("ai.translateTargetLanguage", SettingsSection.AI, previous.AI.TranslateTargetLanguage, current.AI.TranslateTargetLanguage);
        Compare("ai.monthlyTokenAlertThreshold", SettingsSection.AI, previous.AI.MonthlyTokenAlertThreshold, current.AI.MonthlyTokenAlertThreshold);
        Compare("ai.providers.count", SettingsSection.AI, previous.AI.Providers.Count, current.AI.Providers.Count);
        Compare("ai.mcpServers.count", SettingsSection.AI, previous.AI.McpServers.Count, current.AI.McpServers.Count);

        // Calendar
        Compare("calendar.enabled", SettingsSection.Calendar, previous.Calendar.Enabled, current.Calendar.Enabled);
        Compare("calendar.showInLauncher", SettingsSection.Calendar, previous.Calendar.ShowInLauncher, current.Calendar.ShowInLauncher);
        Compare("calendar.span", SettingsSection.Calendar, previous.Calendar.Span, current.Calendar.Span);
        Compare("calendar.joinWindowMinutes", SettingsSection.Calendar, previous.Calendar.JoinWindowMinutes, current.Calendar.JoinWindowMinutes);
        Compare("calendar.autoJoinEnabled", SettingsSection.Calendar, previous.Calendar.AutoJoinEnabled, current.Calendar.AutoJoinEnabled);
        Compare("calendar.autoJoinConfirm", SettingsSection.Calendar, previous.Calendar.AutoJoinConfirm, current.Calendar.AutoJoinConfirm);
        Compare("calendar.knownServicesOnly", SettingsSection.Calendar, previous.Calendar.KnownServicesOnly, current.Calendar.KnownServicesOnly);
        Compare("calendar.preMeetingCameraPreview", SettingsSection.Calendar, previous.Calendar.PreMeetingCameraPreview, current.Calendar.PreMeetingCameraPreview);

        // Widgets
        Compare("widgets.enabled", SettingsSection.Widgets, previous.Widgets.Enabled, current.Widgets.Enabled);
        Compare("widgets.showInRoot", SettingsSection.Widgets, previous.Widgets.ShowInRoot, current.Widgets.ShowInRoot);
        Compare("widgets.showInCompact", SettingsSection.Widgets, previous.Widgets.ShowInCompact, current.Widgets.ShowInCompact);
        Compare("widgets.weatherCity", SettingsSection.Widgets, previous.Widgets.WeatherCity, current.Widgets.WeatherCity);
        Compare("widgets.flightNumber", SettingsSection.Widgets, previous.Widgets.FlightNumber, current.Widgets.FlightNumber);
        CompareList("widgets.worldClockZones", SettingsSection.Widgets, previous.Widgets.WorldClockZones, current.Widgets.WorldClockZones);

        // Dictation
        Compare("dictation.enabled", SettingsSection.Dictation, previous.Dictation.Enabled, current.Dictation.Enabled);
        Compare("dictation.triggerMode", SettingsSection.Dictation, previous.Dictation.TriggerMode, current.Dictation.TriggerMode);
        Compare("dictation.modelId", SettingsSection.Dictation, previous.Dictation.ModelId, current.Dictation.ModelId);
        Compare("dictation.language", SettingsSection.Dictation, previous.Dictation.Language, current.Dictation.Language);
        Compare("dictation.destination", SettingsSection.Dictation, previous.Dictation.Destination, current.Dictation.Destination);
        Compare("dictation.duckAudio", SettingsSection.Dictation, previous.Dictation.DuckAudio, current.Dictation.DuckAudio);
        Compare("dictation.adaptCapitalization", SettingsSection.Dictation, previous.Dictation.AdaptCapitalization, current.Dictation.AdaptCapitalization);
        Compare("dictation.playSounds", SettingsSection.Dictation, previous.Dictation.PlaySounds, current.Dictation.PlaySounds);

        // Extensions
        Compare("extensions.enabled", SettingsSection.Extensions, previous.Extensions.Enabled, current.Extensions.Enabled);
        Compare("extensions.devModeFolder", SettingsSection.Extensions, previous.Extensions.DevModeFolder, current.Extensions.DevModeFolder);

        // CloudSync
        Compare("cloudSync.enabled", SettingsSection.CloudSync, previous.CloudSync.Enabled, current.CloudSync.Enabled);
        Compare("cloudSync.transport", SettingsSection.CloudSync, previous.CloudSync.Transport, current.CloudSync.Transport);
        Compare("cloudSync.syncFolderPath", SettingsSection.CloudSync, previous.CloudSync.SyncFolderPath, current.CloudSync.SyncFolderPath);
        Compare("cloudSync.webDavUrl", SettingsSection.CloudSync, previous.CloudSync.WebDavUrl, current.CloudSync.WebDavUrl);
        Compare("cloudSync.webDavUsername", SettingsSection.CloudSync, previous.CloudSync.WebDavUsername, current.CloudSync.WebDavUsername);
        Compare("cloudSync.categories", SettingsSection.CloudSync, previous.CloudSync.Categories, current.CloudSync.Categories);
        Compare("cloudSync.autoSyncIntervalMinutes", SettingsSection.CloudSync, previous.CloudSync.AutoSyncIntervalMinutes, current.CloudSync.AutoSyncIntervalMinutes);

        return new SettingsDiff(changes, sections);
    }
}

/// <summary>
/// Safe bidirectional JSON serializer for <see cref="WinstinctSettings"/>.
/// Preserves unknown fields on round-trip, skips JSON comments and trailing commas,
/// remains 100% backward-compatible with Winstinct's original 8-key <c>settings.json</c>,
/// and isolates bad field values without discarding valid settings.
/// </summary>
public static class SettingsSerializer
{
    /// <summary>Deserializes settings safely, returning both the parsed settings, any issues, and the raw object tree for preserving unknown fields.</summary>
    public static SettingsLoadResult Deserialize(string json)
    {
        var settings = new WinstinctSettings();
        var issues = new List<SettingsIssue>();

        if (string.IsNullOrWhiteSpace(json))
        {
            return new SettingsLoadResult(settings, issues, null);
        }

        JsonObject? rootObj;
        try
        {
            var node = JsonNode.Parse(json, documentOptions: CoreJsonOptions.LenientDocument);
            rootObj = node as JsonObject;
            if (rootObj is null)
            {
                issues.Add(new SettingsIssue("$", "Root JSON value must be an object."));
                return new SettingsLoadResult(settings, issues, null);
            }
        }
        catch (JsonException ex)
        {
            issues.Add(new SettingsIssue("$", $"Invalid JSON: {ex.Message}"));
            return new SettingsLoadResult(settings, issues, null);
        }

        // Optional nested section objects (if hand-authored in grouped style) are applied first,
        // and top-level camelCase keys override them for full backward compatibility.
        if (TryGetObject(rootObj, "general", out var generalObj)) ApplyGeneral(generalObj, settings, issues, "general.");
        if (TryGetObject(rootObj, "appearance", out var appearanceObj)) ApplyAppearance(appearanceObj, settings, issues, "appearance.");
        if (TryGetObject(rootObj, "launcher", out var launcherObj)) ApplyLauncher(launcherObj, settings, issues, "launcher.");
        if (TryGetObject(rootObj, "hotkeys", out var hotkeysObj)) ApplyHotkeys(hotkeysObj, settings, issues, "hotkeys.");

        ApplyGeneral(rootObj, settings, issues, string.Empty);
        ApplyAppearance(rootObj, settings, issues, string.Empty);
        ApplyLauncher(rootObj, settings, issues, string.Empty);
        ApplyHotkeys(rootObj, settings, issues, string.Empty);

        if (TryGetObject(rootObj, "clipboard", out var clipboardObj)) ApplyClipboard(clipboardObj, settings.Clipboard, issues);
        if (TryGetObject(rootObj, "snippets", out var snippetsObj)) ApplySnippets(snippetsObj, settings.Snippets, issues);
        if (TryGetObject(rootObj, "quicklinks", out var quicklinksObj)) ApplyQuicklinks(quicklinksObj, settings.Quicklinks, issues);
        if (TryGetObject(rootObj, "calculator", out var calculatorObj)) ApplyCalculator(calculatorObj, settings.Calculator, issues);
        if (TryGetObject(rootObj, "emoji", out var emojiObj)) ApplyEmoji(emojiObj, settings.Emoji, issues);
        if (TryGetObject(rootObj, "fileSearch", out var fileSearchObj)) ApplyFileSearch(fileSearchObj, settings.FileSearch, issues);
        if (TryGetObject(rootObj, "windowManagement", out var wmObj)) ApplyWindowManagement(wmObj, settings.WindowManagement, issues);
        if (TryGetObject(rootObj, "systemActions", out var saObj)) ApplySystemActions(saObj, settings.SystemActions, issues);
        if (TryGetObject(rootObj, "notes", out var notesObj)) ApplyNotes(notesObj, settings.Notes, issues);
        if (TryGetObject(rootObj, "dictionary", out var dictObj)) ApplyDictionary(dictObj, settings.Dictionary, issues);
        if (TryGetObject(rootObj, "customCommands", out var ccObj)) ApplyCustomCommands(ccObj, settings.CustomCommands, issues);
        if (TryGetObject(rootObj, "menuSearch", out var msObj)) ApplyMenuSearch(msObj, settings.MenuSearch, issues);
        if (TryGetObject(rootObj, "ai", out var aiObj)) ApplyAI(aiObj, settings.AI, issues);
        if (TryGetObject(rootObj, "calendar", out var calObj)) ApplyCalendar(calObj, settings.Calendar, issues);
        if (TryGetObject(rootObj, "widgets", out var widObj)) ApplyWidgets(widObj, settings.Widgets, issues);
        if (TryGetObject(rootObj, "dictation", out var dicObj)) ApplyDictation(dicObj, settings.Dictation, issues);
        if (TryGetObject(rootObj, "extensions", out var extObj)) ApplyExtensions(extObj, settings.Extensions, issues);
        if (TryGetObject(rootObj, "cloudSync", out var syncObj)) ApplyCloudSync(syncObj, settings.CloudSync, issues);

        settings.Normalize();
        return new SettingsLoadResult(settings, issues, rootObj);
    }

    /// <summary>Serializes <paramref name="settings"/> to formatted camelCase JSON, merging into <paramref name="preservedDocument"/> to keep any unknown fields.</summary>
    public static string Serialize(WinstinctSettings settings, JsonObject? preservedDocument = null)
    {
        var normalized = settings.Clone().Normalize();
        var rendered = (JsonObject)JsonSerializer.SerializeToNode(normalized, CoreJsonOptions.IndentedWithCamelEnums)!;

        var output = preservedDocument is not null
            ? MergePreservingUnknown(rendered, preservedDocument)
            : rendered;

        return output.ToJsonString(CoreJsonOptions.IndentedWithCamelEnums) + Environment.NewLine;
    }

    /// <summary>Loads settings from <paramref name="path"/> safely without modifying a missing or corrupted file.</summary>
    public static SettingsLoadResult LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new SettingsLoadResult(new WinstinctSettings(), [], null);
        }

        try
        {
            var raw = File.ReadAllText(path);
            return Deserialize(raw);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SettingsLoadResult(
                new WinstinctSettings(),
                [new SettingsIssue("$", $"Could not read settings file: {ex.Message}")],
                null);
        }
    }

    /// <summary>Saves settings atomically to <paramref name="path"/>, preserving any unknown keys already present in the file.</summary>
    public static void SaveToFile(string path, WinstinctSettings settings, bool preserveUnknownFields = true)
    {
        JsonObject? existing = null;
        if (preserveUnknownFields && File.Exists(path))
        {
            try
            {
                existing = JsonNode.Parse(File.ReadAllText(path), documentOptions: CoreJsonOptions.LenientDocument) as JsonObject;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                existing = null;
            }
        }

        var json = Serialize(settings, existing);
        FileSystemSafety.TryWriteTextAtomically(path, json);
    }

    private static JsonObject MergePreservingUnknown(JsonObject rendered, JsonObject existing)
    {
        var result = new JsonObject();

        // Write all known keys in canonical order first, recursively preserving unknown child keys inside sub-objects.
        foreach (var (key, node) in rendered)
        {
            if (node is JsonObject renderedChild && TryGetObject(existing, key, out var existingChild))
            {
                result[key] = MergePreservingUnknown(renderedChild, existingChild);
            }
            else
            {
                result[key] = node?.DeepClone();
            }
        }

        // Preserve any unknown keys from the existing document.
        var knownKeys = new HashSet<string>(rendered.Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, node) in existing)
        {
            if (!knownKeys.Contains(key))
            {
                result[key] = node?.DeepClone();
            }
        }

        return result;
    }

    private static void ApplyGeneral(JsonObject obj, WinstinctSettings s, List<SettingsIssue> issues, string prefix)
    {
        if (TryReadString(obj, "hotkey", prefix, issues, out var hotkey) && !string.IsNullOrWhiteSpace(hotkey)) s.Hotkey = hotkey;
        if (TryReadString(obj, "language", prefix, issues, out var lang) && !string.IsNullOrWhiteSpace(lang))
        {
            if (!WinstinctSettings.SupportedLanguages.Contains(lang.Trim())
                && !lang.Trim().Equals("zh-cn", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new SettingsIssue($"{prefix}language", $"Unsupported language '{lang}'; falling back to 'system'."));
            }
            s.Language = lang;
        }
        if (TryReadBool(obj, "launchAtLogin", prefix, issues, out var launch)) s.LaunchAtLogin = launch;
        if (TryReadBool(obj, "showTrayIcon", prefix, issues, out var tray)) s.ShowTrayIcon = tray;
        if (TryReadBool(obj, "checkForUpdates", prefix, issues, out var updates)) s.CheckForUpdates = updates;
        if (TryReadInt(obj, "popToRootSeconds", prefix, issues, out var popSeconds))
        {
            if (popSeconds < 0)
            {
                issues.Add(new SettingsIssue($"{prefix}popToRootSeconds", "Value cannot be negative; clamping to 0."));
            }
            s.PopToRootSeconds = popSeconds;
        }
        if (TryReadEnum<EscapeBehavior>(obj, "escapeBehavior", prefix, issues, out var esc)) s.EscapeBehavior = esc;
        if (TryReadBool(obj, "followCursor", prefix, issues, out var follow)) s.FollowCursor = follow;
        if (TryReadBool(obj, "draggable", prefix, issues, out var drag)) s.Draggable = drag;
    }

    private static void ApplyAppearance(JsonObject obj, WinstinctSettings s, List<SettingsIssue> issues, string prefix)
    {
        if (TryReadEnum<ThemeMode>(obj, "themeMode", prefix, issues, out var theme)) s.ThemeMode = theme;
        if (TryReadEnum<InterfaceSize>(obj, "interfaceSize", prefix, issues, out var size)) s.InterfaceSize = size;
        if (TryReadEnum<WindowMode>(obj, "windowMode", prefix, issues, out var mode)) s.WindowMode = mode;
        if (TryReadEnum<LiquidGlassIntensity>(obj, "liquidGlassIntensity", prefix, issues, out var glass)) s.LiquidGlassIntensity = glass;
        if (TryReadBool(obj, "animationsEnabled", prefix, issues, out var anim)) s.AnimationsEnabled = anim;
    }

    private static void ApplyLauncher(JsonObject obj, WinstinctSettings s, List<SettingsIssue> issues, string prefix)
    {
        if (TryReadEnum<SearchSensitivity>(obj, "searchSensitivity", prefix, issues, out var sens)) s.SearchSensitivity = sens;
        if (TryReadBool(obj, "showSuggestions", prefix, issues, out var sugg)) s.ShowSuggestions = sugg;
        if (TryReadBool(obj, "fileResultsInLauncher", prefix, issues, out var files)) s.FileResultsInLauncher = files;
        if (TryReadStringList(obj, "compactBarCommands", prefix, issues, out var compact))
        {
            if (compact.Count > WinstinctSettings.MaxCompactBarCommands)
            {
                issues.Add(new SettingsIssue($"{prefix}compactBarCommands",
                    $"At most {WinstinctSettings.MaxCompactBarCommands} compact bar commands are allowed; extra entries truncated."));
            }
            s.CompactBarCommands = compact;
        }
        if (TryReadStringList(obj, "fallbackCommandIds", prefix, issues, out var fallbacks)) s.FallbackCommandIds = fallbacks;
        if (TryReadStringList(obj, "appSearchScopes", prefix, issues, out var scopes)) s.AppSearchScopes = scopes;
        if (TryReadBool(obj, "showWindowsSettings", prefix, issues, out var winSettings)) s.ShowWindowsSettings = winSettings;
        if (TryReadBool(obj, "showSystemActions", prefix, issues, out var sysActions)) s.ShowSystemActions = sysActions;
        if (TryReadBool(obj, "showQuicklinksInLauncher", prefix, issues, out var ql)) s.ShowQuicklinksInLauncher = ql;
        if (TryReadBool(obj, "showSnippetsInLauncher", prefix, issues, out var sn)) s.ShowSnippetsInLauncher = sn;
        if (TryReadBool(obj, "showCalculatorInLauncher", prefix, issues, out var calc)) s.ShowCalculatorInLauncher = calc;
    }

    private static void ApplyHotkeys(JsonObject obj, WinstinctSettings s, List<SettingsIssue> issues, string prefix)
    {
        if (TryReadBool(obj, "hyperKeyEnabled", prefix, issues, out var hyper)) s.HyperKeyEnabled = hyper;
        if (TryReadEnum<HyperKeySource>(obj, "hyperKeySource", prefix, issues, out var src)) s.HyperKeySource = src;
        if (TryReadBool(obj, "hyperKeyIncludeShift", prefix, issues, out var shift)) s.HyperKeyIncludeShift = shift;
        if (TryReadStringMap(obj, "commandHotkeys", prefix, issues, out var hotkeys)) s.CommandHotkeys = hotkeys;
    }

    private static void ApplyClipboard(JsonObject obj, ClipboardSettings c, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "clipboard.", issues, out var enabled)) c.Enabled = enabled;
        if (TryReadEnum<ClipboardRetention>(obj, "retention", "clipboard.", issues, out var ret)) c.Retention = ret;
        if (TryReadBool(obj, "ocrEnabled", "clipboard.", issues, out var ocr)) c.OcrEnabled = ocr;
        if (TryReadEnum<ClipboardDefaultAction>(obj, "defaultAction", "clipboard.", issues, out var act)) c.DefaultAction = act;
        if (TryReadStringList(obj, "excludedApps", "clipboard.", issues, out var excluded)) c.ExcludedApps = excluded;
    }

    private static void ApplySnippets(JsonObject obj, SnippetsSettings sn, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "snippets.", issues, out var enabled)) sn.Enabled = enabled;
        if (TryReadBool(obj, "autoExpandEnabled", "snippets.", issues, out var auto)) sn.AutoExpandEnabled = auto;
        if (TryReadNullableString(obj, "folderPath", "snippets.", issues, out var folder)) sn.FolderPath = folder;
        if (TryReadEnum<SnippetDefaultAction>(obj, "defaultAction", "snippets.", issues, out var act)) sn.DefaultAction = act;
    }

    private static void ApplyQuicklinks(JsonObject obj, QuicklinksSettings ql, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "quicklinks.", issues, out var enabled)) ql.Enabled = enabled;
        if (TryReadBool(obj, "confirmDelete", "quicklinks.", issues, out var confirm)) ql.ConfirmDelete = confirm;
        if (TryReadBool(obj, "openInNewWindow", "quicklinks.", issues, out var newWin)) ql.OpenInNewWindow = newWin;
        if (TryReadBool(obj, "passSelectedTextAsArgument", "quicklinks.", issues, out var passSel)) ql.PassSelectedTextAsArgument = passSel;
    }

    private static void ApplyCalculator(JsonObject obj, CalculatorSettings calc, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "calculator.", issues, out var enabled)) calc.Enabled = enabled;
        if (TryReadEnum<CalculatorNumberFormat>(obj, "numberFormat", "calculator.", issues, out var fmt)) calc.NumberFormat = fmt;
        if (TryReadBool(obj, "currencyEnabled", "calculator.", issues, out var curr)) calc.CurrencyEnabled = curr;
    }

    private static void ApplyEmoji(JsonObject obj, EmojiSettings em, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "emoji.", issues, out var enabled)) em.Enabled = enabled;
        if (TryReadEnum<EmojiSkinTone>(obj, "skinTone", "emoji.", issues, out var tone)) em.SkinTone = tone;
        if (TryReadInt(obj, "gridColumns", "emoji.", issues, out var cols))
        {
            if (cols < EmojiSettings.MinGridColumns || cols > EmojiSettings.MaxGridColumns)
            {
                issues.Add(new SettingsIssue("emoji.gridColumns",
                    $"Grid columns must be between {EmojiSettings.MinGridColumns} and {EmojiSettings.MaxGridColumns}; clamping."));
            }
            em.GridColumns = cols;
        }
    }

    private static void ApplyFileSearch(JsonObject obj, FileSearchSettings fs, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "fileSearch.", issues, out var enabled)) fs.Enabled = enabled;
        if (TryReadEnum<FileSearchBackend>(obj, "backend", "fileSearch.", issues, out var backend)) fs.Backend = backend;
        if (TryReadBool(obj, "includeHidden", "fileSearch.", issues, out var hidden)) fs.IncludeHidden = hidden;
        if (TryReadStringList(obj, "ignorePatterns", "fileSearch.", issues, out var patterns)) fs.IgnorePatterns = patterns;
        if (TryReadStringList(obj, "indexedFolders", "fileSearch.", issues, out var folders)) fs.IndexedFolders = folders;
        if (TryReadBool(obj, "enableNtfsService", "fileSearch.", issues, out var ntfsSvc)) fs.EnableNtfsService = ntfsSvc;
    }

    private static void ApplyWindowManagement(JsonObject obj, WindowManagementSettings wm, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "windowManagement.", issues, out var enabled)) wm.Enabled = enabled;
        if (TryReadBool(obj, "showInLauncher", "windowManagement.", issues, out var show)) wm.ShowInLauncher = show;
        if (TryReadInt(obj, "gapPx", "windowManagement.", issues, out var gap)) wm.GapPx = gap;
        if (TryReadEnum<WindowCyclingMode>(obj, "cycling", "windowManagement.", issues, out var cyc)) wm.Cycling = cyc;
        if (TryReadBool(obj, "wrapDisplays", "windowManagement.", issues, out var wrap)) wm.WrapDisplays = wrap;
        if (TryReadBool(obj, "keepAspectRatio", "windowManagement.", issues, out var ratio)) wm.KeepAspectRatio = ratio;
        if (TryReadString(obj, "activePreset", "windowManagement.", issues, out var preset)) wm.ActivePreset = preset;
    }

    private static void ApplySystemActions(JsonObject obj, SystemActionsSettings sa, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "systemActions.", issues, out var enabled)) sa.Enabled = enabled;
        if (TryReadBool(obj, "showInLauncher", "systemActions.", issues, out var show)) sa.ShowInLauncher = show;
        if (TryReadBool(obj, "showHud", "systemActions.", issues, out var hud)) sa.ShowHud = hud;
        if (TryReadBool(obj, "confirmDestructive", "systemActions.", issues, out var confirm)) sa.ConfirmDestructive = confirm;
    }

    private static void ApplyNotes(JsonObject obj, NotesSettings notes, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "notes.", issues, out var enabled)) notes.Enabled = enabled;
        if (TryReadBool(obj, "renderMarkdown", "notes.", issues, out var md)) notes.RenderMarkdown = md;
        if (TryReadBool(obj, "showFormattingBar", "notes.", issues, out var bar)) notes.ShowFormattingBar = bar;
        if (TryReadBool(obj, "alwaysOnTop", "notes.", issues, out var top)) notes.AlwaysOnTop = top;
        if (TryReadNullableString(obj, "folderPath", "notes.", issues, out var folder)) notes.FolderPath = folder;
    }

    private static void ApplyDictionary(JsonObject obj, DictionarySettings dict, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "dictionary.", issues, out var enabled)) dict.Enabled = enabled;
        if (TryReadBool(obj, "showFallback", "dictionary.", issues, out var fb)) dict.ShowFallback = fb;
        if (TryReadEnum<DictionaryScope>(obj, "defaultScope", "dictionary.", issues, out var scope)) dict.DefaultScope = scope;
    }

    private static void ApplyCustomCommands(JsonObject obj, CustomCommandsSettings cc, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "customCommands.", issues, out var enabled)) cc.Enabled = enabled;
        if (TryReadBool(obj, "showInLauncher", "customCommands.", issues, out var show)) cc.ShowInLauncher = show;
        if (TryReadBool(obj, "showShellFallback", "customCommands.", issues, out var fb)) cc.ShowShellFallback = fb;
        if (TryReadNullableString(obj, "automationsFolderPath", "customCommands.", issues, out var autoDir)) cc.AutomationsFolderPath = autoDir;
    }

    private static void ApplyMenuSearch(JsonObject obj, MenuSearchSettings ms, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "menuSearch.", issues, out var enabled)) ms.Enabled = enabled;
        if (TryReadStringList(obj, "excludedApps", "menuSearch.", issues, out var excluded)) ms.ExcludedApps = excluded;
    }

    private static void ApplyAI(JsonObject obj, AISettings ai, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "ai.", issues, out var enabled)) ai.Enabled = enabled;
        if (TryReadString(obj, "defaultProviderId", "ai.", issues, out var prov)) ai.DefaultProviderId = prov;
        if (TryReadString(obj, "defaultModel", "ai.", issues, out var model)) ai.DefaultModel = model;
        if (TryReadString(obj, "systemPrompt", "ai.", issues, out var sys)) ai.SystemPrompt = sys;
        if (TryReadBool(obj, "expandThinking", "ai.", issues, out var think)) ai.ExpandThinking = think;
        if (TryReadBool(obj, "webSearchEnabled", "ai.", issues, out var web)) ai.WebSearchEnabled = web;
        if (TryReadBool(obj, "quickActionsEnabled", "ai.", issues, out var qa)) ai.QuickActionsEnabled = qa;
        if (TryReadString(obj, "translateTargetLanguage", "ai.", issues, out var lang)) ai.TranslateTargetLanguage = lang;
        if (TryReadInt(obj, "monthlyTokenAlertThreshold", "ai.", issues, out var lim)) ai.MonthlyTokenAlertThreshold = lim;
        if (TryGetNode(obj, "providers", out var provNode) && provNode is JsonArray)
        {
            try
            {
                var parsed = provNode.Deserialize<List<AIProviderConfig>>(CoreJsonOptions.IndentedWithCamelEnums);
                if (parsed is { Count: > 0 }) ai.Providers = parsed;
            }
            catch (JsonException) { issues.Add(new SettingsIssue("ai.providers", "Invalid providers array.")); }
        }
        if (TryGetNode(obj, "mcpServers", out var mcpNode) && mcpNode is JsonArray)
        {
            try
            {
                var parsed = mcpNode.Deserialize<List<MCPServerConfig>>(CoreJsonOptions.IndentedWithCamelEnums);
                if (parsed is not null) ai.McpServers = parsed;
            }
            catch (JsonException) { issues.Add(new SettingsIssue("ai.mcpServers", "Invalid MCP servers array.")); }
        }
    }

    private static void ApplyCalendar(JsonObject obj, CalendarSettings cal, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "calendar.", issues, out var enabled)) cal.Enabled = enabled;
        if (TryReadBool(obj, "showInLauncher", "calendar.", issues, out var show)) cal.ShowInLauncher = show;
        if (TryReadEnum<CalendarSpan>(obj, "span", "calendar.", issues, out var span)) cal.Span = span;
        if (TryReadInt(obj, "joinWindowMinutes", "calendar.", issues, out var mins)) cal.JoinWindowMinutes = mins;
        if (TryReadBool(obj, "autoJoinEnabled", "calendar.", issues, out var auto)) cal.AutoJoinEnabled = auto;
        if (TryReadBool(obj, "autoJoinConfirm", "calendar.", issues, out var conf)) cal.AutoJoinConfirm = conf;
        if (TryReadBool(obj, "knownServicesOnly", "calendar.", issues, out var known)) cal.KnownServicesOnly = known;
        if (TryReadBool(obj, "preMeetingCameraPreview", "calendar.", issues, out var cam)) cal.PreMeetingCameraPreview = cam;
    }

    private static void ApplyWidgets(JsonObject obj, WidgetsSettings wid, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "widgets.", issues, out var enabled)) wid.Enabled = enabled;
        if (TryReadBool(obj, "showInRoot", "widgets.", issues, out var root)) wid.ShowInRoot = root;
        if (TryReadBool(obj, "showInCompact", "widgets.", issues, out var compact)) wid.ShowInCompact = compact;
        if (TryReadString(obj, "weatherCity", "widgets.", issues, out var city)) wid.WeatherCity = city;
        if (TryGetNode(obj, "weatherLatitude", out var latNode) && latNode is JsonValue latJv && latJv.TryGetValue(out double lat)) wid.WeatherLatitude = lat;
        if (TryGetNode(obj, "weatherLongitude", out var lonNode) && lonNode is JsonValue lonJv && lonJv.TryGetValue(out double lon)) wid.WeatherLongitude = lon;
        if (TryReadString(obj, "flightNumber", "widgets.", issues, out var flight)) wid.FlightNumber = flight;
        if (TryReadStringList(obj, "worldClockZones", "widgets.", issues, out var zones)) wid.WorldClockZones = zones;
    }

    private static void ApplyDictation(JsonObject obj, DictationSettings dic, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "dictation.", issues, out var enabled)) dic.Enabled = enabled;
        if (TryReadEnum<DictationTriggerMode>(obj, "triggerMode", "dictation.", issues, out var trig)) dic.TriggerMode = trig;
        if (TryReadString(obj, "modelId", "dictation.", issues, out var mod)) dic.ModelId = mod;
        if (TryReadString(obj, "language", "dictation.", issues, out var lang)) dic.Language = lang;
        if (TryReadEnum<DictationDestination>(obj, "destination", "dictation.", issues, out var dest)) dic.Destination = dest;
        if (TryReadBool(obj, "duckAudio", "dictation.", issues, out var duck)) dic.DuckAudio = duck;
        if (TryReadBool(obj, "adaptCapitalization", "dictation.", issues, out var cap)) dic.AdaptCapitalization = cap;
        if (TryReadBool(obj, "playSounds", "dictation.", issues, out var snd)) dic.PlaySounds = snd;
    }

    private static void ApplyExtensions(JsonObject obj, ExtensionsSettings ext, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "extensions.", issues, out var enabled)) ext.Enabled = enabled;
        if (TryReadNullableString(obj, "devModeFolder", "extensions.", issues, out var dev)) ext.DevModeFolder = dev;
    }

    private static void ApplyCloudSync(JsonObject obj, CloudSyncSettings sync, List<SettingsIssue> issues)
    {
        if (TryReadBool(obj, "enabled", "cloudSync.", issues, out var enabled)) sync.Enabled = enabled;
        if (TryReadEnum<SyncTransportKind>(obj, "transport", "cloudSync.", issues, out var tr)) sync.Transport = tr;
        if (TryReadNullableString(obj, "syncFolderPath", "cloudSync.", issues, out var dir)) sync.SyncFolderPath = dir;
        if (TryReadNullableString(obj, "webDavUrl", "cloudSync.", issues, out var url)) sync.WebDavUrl = url;
        if (TryReadNullableString(obj, "webDavUsername", "cloudSync.", issues, out var usr)) sync.WebDavUsername = usr;
        if (TryReadEnum<SyncCategory>(obj, "categories", "cloudSync.", issues, out var cat)) sync.Categories = cat;
        if (TryReadInt(obj, "autoSyncIntervalMinutes", "cloudSync.", issues, out var mins)) sync.AutoSyncIntervalMinutes = mins;
    }

    private static bool TryGetNode(JsonObject obj, string key, out JsonNode? node)
    {
        foreach (var kv in obj)
        {
            if (kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                node = kv.Value;
                return true;
            }
        }
        node = null;
        return false;
    }

    private static bool TryGetObject(JsonObject obj, string key, out JsonObject child)
    {
        if (TryGetNode(obj, key, out var node) && node is JsonObject childObj)
        {
            child = childObj;
            return true;
        }
        child = null!;
        return false;
    }

    private static bool TryReadValue<T>(
        JsonObject obj,
        string key,
        string prefix,
        List<SettingsIssue> issues,
        string expectedType,
        out T value)
    {
        value = default!;
        if (!TryGetNode(obj, key, out var node)) return false;
        if (node is JsonValue jv && jv.TryGetValue(out T? parsed) && parsed is not null)
        {
            value = parsed;
            return true;
        }
        issues.Add(new SettingsIssue($"{prefix}{key}", $"Expected {expectedType} value."));
        return false;
    }

    private static bool TryReadBool(JsonObject obj, string key, string prefix, List<SettingsIssue> issues, out bool value) =>
        TryReadValue(obj, key, prefix, issues, "boolean", out value);

    private static bool TryReadInt(JsonObject obj, string key, string prefix, List<SettingsIssue> issues, out int value) =>
        TryReadValue(obj, key, prefix, issues, "integer", out value);

    private static bool TryReadString(JsonObject obj, string key, string prefix, List<SettingsIssue> issues, out string value) =>
        TryReadValue(obj, key, prefix, issues, "string", out value);

    private static bool TryReadNullableString(JsonObject obj, string key, string prefix, List<SettingsIssue> issues, out string? value)
    {
        value = null;
        if (!TryGetNode(obj, key, out var node)) return false;
        if (node is null)
        {
            value = null;
            return true;
        }
        if (node is JsonValue jv && jv.TryGetValue(out string? s))
        {
            value = s;
            return true;
        }
        issues.Add(new SettingsIssue($"{prefix}{key}", "Expected string or null."));
        return false;
    }

    private static bool TryReadEnum<TEnum>(JsonObject obj, string key, string prefix, List<SettingsIssue> issues, out TEnum value)
        where TEnum : struct, Enum
    {
        value = default;
        if (!TryGetNode(obj, key, out var node)) return false;
        if (node is JsonValue jv && jv.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text))
        {
            if (Enum.TryParse<TEnum>(text.Trim(), ignoreCase: true, out var parsed))
            {
                value = parsed;
                return true;
            }
        }
        issues.Add(new SettingsIssue($"{prefix}{key}", $"Invalid value for {typeof(TEnum).Name}."));
        return false;
    }

    private static bool TryReadStringList(JsonObject obj, string key, string prefix, List<SettingsIssue> issues, out List<string> values)
    {
        values = [];
        if (!TryGetNode(obj, key, out var node)) return false;
        if (node is not JsonArray arr)
        {
            issues.Add(new SettingsIssue($"{prefix}{key}", "Expected array of strings."));
            return false;
        }
        foreach (var element in arr)
        {
            if (element is JsonValue jv && jv.TryGetValue(out string? item) && item is not null)
            {
                values.Add(item);
            }
            else
            {
                issues.Add(new SettingsIssue($"{prefix}{key}", "Skipped non-string array element."));
            }
        }
        return true;
    }

    private static bool TryReadStringMap(
        JsonObject obj,
        string key,
        string prefix,
        List<SettingsIssue> issues,
        out Dictionary<string, string> map)
    {
        map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!TryGetNode(obj, key, out var node)) return false;
        if (node is not JsonObject dictObj)
        {
            issues.Add(new SettingsIssue($"{prefix}{key}", "Expected object mapping string keys to string values."));
            return false;
        }
        foreach (var (k, v) in dictObj)
        {
            if (v is JsonValue jv && jv.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
            {
                map[k] = s.Trim();
            }
            else if (v is not null)
            {
                issues.Add(new SettingsIssue($"{prefix}{key}.{k}", "Expected string chord value."));
            }
        }
        return true;
    }
}
