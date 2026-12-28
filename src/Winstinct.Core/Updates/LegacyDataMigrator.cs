using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Winstinct.Core.AI;
using Winstinct.Core.Clipboard;
using Winstinct.Core.CloudSync;
using Winstinct.Core.CustomCommands;
using Winstinct.Core.Launcher;
using Winstinct.Core.MCP;
using Winstinct.Core.Quicklinks;
using Winstinct.Core.Settings;
using Winstinct.Core.Support;

namespace Winstinct.Core.Updates;

/// <summary>Outcome status of a one-time legacy Spotright data directory migration.</summary>
public enum LegacyMigrationStatus
{
    NotNeeded,
    AlreadyMigrated,
    Migrated,
    PartialWithWarnings,
}

/// <summary>Structured report produced by <see cref="LegacyDataMigrator.MigrateIfNeeded"/>.</summary>
public sealed record LegacyMigrationResult(
    LegacyMigrationStatus Status,
    string LegacyRoot,
    string TargetRoot,
    IReadOnlyList<string> MigratedItems,
    IReadOnlyList<string> Warnings)
{
    public bool DidMigrate =>
        Status is LegacyMigrationStatus.Migrated or LegacyMigrationStatus.PartialWithWarnings
        && MigratedItems.Count > 0;
}

/// <summary>
/// Non-destructive, idempotent migrator that preserves user settings, hotkeys, aliases, snippets,
/// quicklinks, custom commands, notes, clipboard history, AI chats, DPAPI secrets, and sync state
/// when upgrading from legacy Spotright (<c>%LOCALAPPDATA%\Spotright</c>) to Winstinct
/// (<c>%LOCALAPPDATA%\Winstinct</c>).
/// <para>
/// Handles both direct Spotright -&gt; Winstinct upgrades (empty target) and post-v1.2.0 recovery
/// where Winstinct already created default/empty files on disk before migration existed.
/// Never deletes or mutates files inside the legacy directory.
/// </para>
/// </summary>
public static class LegacyDataMigrator
{
    public const string MarkerFileName = ".migrated-from-spotright.json";

    private const string LegacySupportCommandId = "command:SupportSpotright";
    private const string CurrentSupportCommandId = "command:SupportWinstinct";
    private const string LegacyArgEnvPrefix = "SPOTRIGHT_ARG_";
    private const string CurrentArgEnvPrefix = "WINSTINCT_ARG_";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly JsonSerializerOptions CustomCommandJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) },
    };

    private static readonly JsonSerializerOptions QuicklinkJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly HashSet<string> SkippedTopLevelFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "spotright.log",
        "winstinct.log",
        MarkerFileName,
        "clipboard.db",
        "clipboard.db-wal",
        "clipboard.db-shm",
        "ai-chats.db",
        "ai-chats.db-wal",
        "ai-chats.db-shm",
        "settings.json",
        "launcher-customization.json",
        "favorites.json",
        "launcher-ranking.json",
        "quicklinks.json",
        "custom-commands.json",
        "onboarding.json",
        "support-state.json",
        "cloud-sync-state.json",
        "secrets.dpapi",
    };

    private static readonly HashSet<string> SkippedTopLevelDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "updates",
    };

    /// <summary>
    /// Migrates legacy Spotright data from <paramref name="legacyRoot"/> into <paramref name="targetRoot"/>
    /// once, recording a completion receipt (<see cref="MarkerFileName"/>) in <paramref name="targetRoot"/>.
    /// </summary>
    public static LegacyMigrationResult MigrateIfNeeded(
        string legacyRoot,
        string targetRoot,
        Action<string, string>? secretsMerger = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (string.IsNullOrWhiteSpace(legacyRoot) || string.IsNullOrWhiteSpace(targetRoot))
        {
            return new LegacyMigrationResult(LegacyMigrationStatus.NotNeeded, legacyRoot ?? string.Empty, targetRoot ?? string.Empty, [], []);
        }

        var legacyFull = Path.GetFullPath(legacyRoot);
        var targetFull = Path.GetFullPath(targetRoot);
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (string.Equals(TrimTrailingSep(legacyFull), TrimTrailingSep(targetFull), pathComparison))
        {
            return new LegacyMigrationResult(LegacyMigrationStatus.NotNeeded, legacyFull, targetFull, [], []);
        }

        var markerPath = Path.Combine(targetFull, MarkerFileName);
        if (File.Exists(markerPath))
        {
            return new LegacyMigrationResult(LegacyMigrationStatus.AlreadyMigrated, legacyFull, targetFull, [], []);
        }

        if (!Directory.Exists(legacyFull) || IsReparsePoint(legacyFull))
        {
            return new LegacyMigrationResult(LegacyMigrationStatus.NotNeeded, legacyFull, targetFull, [], []);
        }

        if (!HasMigratableContent(legacyFull))
        {
            return new LegacyMigrationResult(LegacyMigrationStatus.NotNeeded, legacyFull, targetFull, [], []);
        }

        var migrated = new List<string>();
        var warnings = new List<string>();
        var retryableFailure = false;

        try
        {
            Directory.CreateDirectory(targetFull);
            if (IsReparsePoint(targetFull))
            {
                warnings.Add($"Target data directory '{targetFull}' is a reparse point; skipped migration.");
                return new LegacyMigrationResult(LegacyMigrationStatus.PartialWithWarnings, legacyFull, targetFull, migrated, warnings);
            }

            // 1. Settings (3-way field merge against defaults + legacy command/path rewriting)
            RunStep("settings.json", () => MigrateSettings(legacyFull, targetFull), migrated, warnings, ref retryableFailure);

            // 2. Launcher customizations (aliases, hidden entries, per-entry hotkeys)
            RunStep("launcher-customization.json", () => MigrateCustomization(legacyFull, targetFull), migrated, warnings, ref retryableFailure);

            // 3. Favorites & ranking history
            RunStep("favorites.json", () => MigrateFavorites(legacyFull, targetFull), migrated, warnings, ref retryableFailure);
            RunStep("launcher-ranking.json", () => MigrateRanking(legacyFull, targetFull), migrated, warnings, ref retryableFailure);

            // 4. Auto-seeded stores (seed-aware merge so default v1.2.0 seeds don't shadow legacy data)
            RunStep("quicklinks.json", () => MigrateQuicklinks(legacyFull, targetFull), migrated, warnings, ref retryableFailure);
            RunStep("custom-commands.json", () => MigrateCustomCommands(legacyFull, targetFull), migrated, warnings, ref retryableFailure);

            // 5. Auto-created state files (onboarding, support, cloud sync)
            RunStep("onboarding.json", () => MigrateOnboarding(legacyFull, targetFull), migrated, warnings, ref retryableFailure);
            RunStep("support-state.json", () => MigrateSupportState(legacyFull, targetFull), migrated, warnings, ref retryableFailure);
            RunStep("cloud-sync-state.json", () => MigrateCloudSyncState(legacyFull, targetFull), migrated, warnings, ref retryableFailure);

            // 6. DPAPI encrypted secret vault
            RunStep("secrets.dpapi", () => MigrateSecrets(legacyFull, targetFull, secretsMerger), migrated, warnings, ref retryableFailure);

            // 7. Subdirectories (snippets, notes, automations, clipboard-images, extensions, dictionary, calendar-feeds, camera-snapshots, etc.)
            MigrateSubdirectories(legacyFull, targetFull, migrated, warnings, ref retryableFailure);

            // 8. SQLite WAL databases (staged read-only copy -> WAL checkpoint -> replace-if-empty or row-level merge)
            RunStep("clipboard.db", () => MigrateClipboardDb(legacyFull, targetFull), migrated, warnings, ref retryableFailure);
            RunStep("ai-chats.db", () => MigrateAIChatsDb(legacyFull, targetFull), migrated, warnings, ref retryableFailure);

            // 9. Remaining top-level files (emoji-usage.json, calculator-history.json, window-layouts.json, etc.)
            MigrateRemainingFiles(legacyFull, targetFull, migrated, warnings, ref retryableFailure);

            if (!retryableFailure)
            {
                WriteMarker(markerPath, legacyFull, migrated, warnings, (clock ?? (() => DateTimeOffset.UtcNow))());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Migration encountered an I/O error: {ex.Message}");
            retryableFailure = true;
        }

        var status = warnings.Count == 0 && !retryableFailure
            ? LegacyMigrationStatus.Migrated
            : LegacyMigrationStatus.PartialWithWarnings;

        return new LegacyMigrationResult(status, legacyFull, targetFull, migrated, warnings);
    }

    /// <summary>Rewrites renamed legacy command identifiers (e.g. <c>command:SupportSpotright</c>) to Winstinct equivalents.</summary>
    public static string RewriteLegacyEntryId(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return id;
        var trimmed = id.Trim();
        return string.Equals(trimmed, LegacySupportCommandId, StringComparison.OrdinalIgnoreCase)
            ? CurrentSupportCommandId
            : trimmed;
    }

    // ==================== Settings 3-Way Merge ====================

    private static bool MigrateSettings(string legacyRoot, string targetRoot)
    {
        var legacyPath = Path.Combine(legacyRoot, "settings.json");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var legacyLoad = SettingsSerializer.LoadFromFile(legacyPath);
        if (legacyLoad.PreservedDocument is null) return false;

        var legacy = RewriteSettingsReferences(legacyLoad.Settings.Clone().Normalize(), legacyRoot, targetRoot);
        var legacyPreserved = StripRewrittenKeysFromPreserved(legacyLoad.PreservedDocument);
        var targetPath = Path.Combine(targetRoot, "settings.json");

        if (!File.Exists(targetPath))
        {
            var json = SettingsSerializer.Serialize(legacy, legacyPreserved);
            AtomicFile.WriteAllText(targetPath, json);
            return true;
        }

        var targetLoad = SettingsSerializer.LoadFromFile(targetPath);
        if (targetLoad.PreservedDocument is null)
        {
            var json = SettingsSerializer.Serialize(legacy, legacyPreserved);
            AtomicFile.WriteAllText(targetPath, json);
            return true;
        }

        var target = targetLoad.Settings.Clone().Normalize();
        var merged = MergeSettingsThreeWay(legacy, target);
        var mergedPreserved = StripRewrittenKeysFromPreserved(
            MergePreservedJsonObjects(legacyPreserved, targetLoad.PreservedDocument));
        var serialized = SettingsSerializer.Serialize(merged, mergedPreserved);
        AtomicFile.WriteAllText(targetPath, serialized);
        return true;
    }

    internal static WinstinctSettings MergeSettingsThreeWay(WinstinctSettings legacy, WinstinctSettings target)
    {
        var defaults = new WinstinctSettings().Normalize();
        var result = target.Clone().Normalize();

        T Pick<T>(T defVal, T legVal, T curVal) =>
            EqualityComparer<T>.Default.Equals(curVal, defVal) ? legVal : curVal;

        string PickString(string defVal, string legVal, string curVal) =>
            string.Equals(curVal, defVal, StringComparison.Ordinal) ? legVal : curVal;

        string? PickNullableString(string? defVal, string? legVal, string? curVal) =>
            string.Equals(curVal, defVal, StringComparison.Ordinal) ? legVal : curVal;

        List<string> PickList(List<string> defVal, List<string> legVal, List<string> curVal) =>
            ListsEqual(curVal, defVal) ? [.. legVal] : [.. curVal];

        // General
        result.Hotkey = PickString(defaults.Hotkey, legacy.Hotkey, target.Hotkey);
        result.Language = PickString(defaults.Language, legacy.Language, target.Language);
        result.LaunchAtLogin = Pick(defaults.LaunchAtLogin, legacy.LaunchAtLogin, target.LaunchAtLogin);
        result.ShowTrayIcon = Pick(defaults.ShowTrayIcon, legacy.ShowTrayIcon, target.ShowTrayIcon);
        result.CheckForUpdates = Pick(defaults.CheckForUpdates, legacy.CheckForUpdates, target.CheckForUpdates);
        result.PopToRootSeconds = Pick(defaults.PopToRootSeconds, legacy.PopToRootSeconds, target.PopToRootSeconds);
        result.EscapeBehavior = Pick(defaults.EscapeBehavior, legacy.EscapeBehavior, target.EscapeBehavior);
        result.FollowCursor = Pick(defaults.FollowCursor, legacy.FollowCursor, target.FollowCursor);
        result.Draggable = Pick(defaults.Draggable, legacy.Draggable, target.Draggable);

        // Appearance
        result.ThemeMode = Pick(defaults.ThemeMode, legacy.ThemeMode, target.ThemeMode);
        result.InterfaceSize = Pick(defaults.InterfaceSize, legacy.InterfaceSize, target.InterfaceSize);
        result.WindowMode = Pick(defaults.WindowMode, legacy.WindowMode, target.WindowMode);
        result.LiquidGlassIntensity = Pick(defaults.LiquidGlassIntensity, legacy.LiquidGlassIntensity, target.LiquidGlassIntensity);
        result.AnimationsEnabled = Pick(defaults.AnimationsEnabled, legacy.AnimationsEnabled, target.AnimationsEnabled);

        // Launcher
        result.SearchSensitivity = Pick(defaults.SearchSensitivity, legacy.SearchSensitivity, target.SearchSensitivity);
        result.ShowSuggestions = Pick(defaults.ShowSuggestions, legacy.ShowSuggestions, target.ShowSuggestions);
        result.FileResultsInLauncher = Pick(defaults.FileResultsInLauncher, legacy.FileResultsInLauncher, target.FileResultsInLauncher);
        result.CompactBarCommands = PickList(defaults.CompactBarCommands, legacy.CompactBarCommands, target.CompactBarCommands);
        result.FallbackCommandIds = PickList(defaults.FallbackCommandIds, legacy.FallbackCommandIds, target.FallbackCommandIds);
        result.AppSearchScopes = PickList(defaults.AppSearchScopes, legacy.AppSearchScopes, target.AppSearchScopes);
        result.ShowWindowsSettings = Pick(defaults.ShowWindowsSettings, legacy.ShowWindowsSettings, target.ShowWindowsSettings);
        result.ShowSystemActions = Pick(defaults.ShowSystemActions, legacy.ShowSystemActions, target.ShowSystemActions);
        result.ShowQuicklinksInLauncher = Pick(defaults.ShowQuicklinksInLauncher, legacy.ShowQuicklinksInLauncher, target.ShowQuicklinksInLauncher);
        result.ShowSnippetsInLauncher = Pick(defaults.ShowSnippetsInLauncher, legacy.ShowSnippetsInLauncher, target.ShowSnippetsInLauncher);
        result.ShowCalculatorInLauncher = Pick(defaults.ShowCalculatorInLauncher, legacy.ShowCalculatorInLauncher, target.ShowCalculatorInLauncher);

        // HotKeys & Hyper Key (union hotkeys: legacy base + target overlay)
        result.HyperKeyEnabled = Pick(defaults.HyperKeyEnabled, legacy.HyperKeyEnabled, target.HyperKeyEnabled);
        result.HyperKeySource = Pick(defaults.HyperKeySource, legacy.HyperKeySource, target.HyperKeySource);
        result.HyperKeyIncludeShift = Pick(defaults.HyperKeyIncludeShift, legacy.HyperKeyIncludeShift, target.HyperKeyIncludeShift);
        var mergedHotkeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in legacy.CommandHotkeys) mergedHotkeys[RewriteLegacyEntryId(k)] = v;
        foreach (var (k, v) in target.CommandHotkeys) mergedHotkeys[RewriteLegacyEntryId(k)] = v;
        result.CommandHotkeys = mergedHotkeys;

        // Clipboard
        result.Clipboard.Enabled = Pick(defaults.Clipboard.Enabled, legacy.Clipboard.Enabled, target.Clipboard.Enabled);
        result.Clipboard.Retention = Pick(defaults.Clipboard.Retention, legacy.Clipboard.Retention, target.Clipboard.Retention);
        result.Clipboard.OcrEnabled = Pick(defaults.Clipboard.OcrEnabled, legacy.Clipboard.OcrEnabled, target.Clipboard.OcrEnabled);
        result.Clipboard.DefaultAction = Pick(defaults.Clipboard.DefaultAction, legacy.Clipboard.DefaultAction, target.Clipboard.DefaultAction);
        result.Clipboard.ExcludedApps = PickList(defaults.Clipboard.ExcludedApps, legacy.Clipboard.ExcludedApps, target.Clipboard.ExcludedApps);

        // Snippets
        result.Snippets.Enabled = Pick(defaults.Snippets.Enabled, legacy.Snippets.Enabled, target.Snippets.Enabled);
        result.Snippets.AutoExpandEnabled = Pick(defaults.Snippets.AutoExpandEnabled, legacy.Snippets.AutoExpandEnabled, target.Snippets.AutoExpandEnabled);
        result.Snippets.FolderPath = PickNullableString(defaults.Snippets.FolderPath, legacy.Snippets.FolderPath, target.Snippets.FolderPath);
        result.Snippets.DefaultAction = Pick(defaults.Snippets.DefaultAction, legacy.Snippets.DefaultAction, target.Snippets.DefaultAction);

        // Quicklinks
        result.Quicklinks.Enabled = Pick(defaults.Quicklinks.Enabled, legacy.Quicklinks.Enabled, target.Quicklinks.Enabled);
        result.Quicklinks.ConfirmDelete = Pick(defaults.Quicklinks.ConfirmDelete, legacy.Quicklinks.ConfirmDelete, target.Quicklinks.ConfirmDelete);
        result.Quicklinks.OpenInNewWindow = Pick(defaults.Quicklinks.OpenInNewWindow, legacy.Quicklinks.OpenInNewWindow, target.Quicklinks.OpenInNewWindow);
        result.Quicklinks.PassSelectedTextAsArgument = Pick(defaults.Quicklinks.PassSelectedTextAsArgument, legacy.Quicklinks.PassSelectedTextAsArgument, target.Quicklinks.PassSelectedTextAsArgument);

        // Calculator
        result.Calculator.Enabled = Pick(defaults.Calculator.Enabled, legacy.Calculator.Enabled, target.Calculator.Enabled);
        result.Calculator.NumberFormat = Pick(defaults.Calculator.NumberFormat, legacy.Calculator.NumberFormat, target.Calculator.NumberFormat);
        result.Calculator.CurrencyEnabled = Pick(defaults.Calculator.CurrencyEnabled, legacy.Calculator.CurrencyEnabled, target.Calculator.CurrencyEnabled);

        // Emoji
        result.Emoji.Enabled = Pick(defaults.Emoji.Enabled, legacy.Emoji.Enabled, target.Emoji.Enabled);
        result.Emoji.SkinTone = Pick(defaults.Emoji.SkinTone, legacy.Emoji.SkinTone, target.Emoji.SkinTone);
        result.Emoji.GridColumns = Pick(defaults.Emoji.GridColumns, legacy.Emoji.GridColumns, target.Emoji.GridColumns);

        // FileSearch
        result.FileSearch.Enabled = Pick(defaults.FileSearch.Enabled, legacy.FileSearch.Enabled, target.FileSearch.Enabled);
        result.FileSearch.IncludeHidden = Pick(defaults.FileSearch.IncludeHidden, legacy.FileSearch.IncludeHidden, target.FileSearch.IncludeHidden);
        result.FileSearch.IgnorePatterns = PickList(defaults.FileSearch.IgnorePatterns, legacy.FileSearch.IgnorePatterns, target.FileSearch.IgnorePatterns);

        // WindowManagement
        result.WindowManagement.Enabled = Pick(defaults.WindowManagement.Enabled, legacy.WindowManagement.Enabled, target.WindowManagement.Enabled);
        result.WindowManagement.ShowInLauncher = Pick(defaults.WindowManagement.ShowInLauncher, legacy.WindowManagement.ShowInLauncher, target.WindowManagement.ShowInLauncher);
        result.WindowManagement.GapPx = Pick(defaults.WindowManagement.GapPx, legacy.WindowManagement.GapPx, target.WindowManagement.GapPx);
        result.WindowManagement.Cycling = Pick(defaults.WindowManagement.Cycling, legacy.WindowManagement.Cycling, target.WindowManagement.Cycling);
        result.WindowManagement.WrapDisplays = Pick(defaults.WindowManagement.WrapDisplays, legacy.WindowManagement.WrapDisplays, target.WindowManagement.WrapDisplays);
        result.WindowManagement.KeepAspectRatio = Pick(defaults.WindowManagement.KeepAspectRatio, legacy.WindowManagement.KeepAspectRatio, target.WindowManagement.KeepAspectRatio);
        result.WindowManagement.ActivePreset = PickString(defaults.WindowManagement.ActivePreset, legacy.WindowManagement.ActivePreset, target.WindowManagement.ActivePreset);

        // SystemActions
        result.SystemActions.Enabled = Pick(defaults.SystemActions.Enabled, legacy.SystemActions.Enabled, target.SystemActions.Enabled);
        result.SystemActions.ShowInLauncher = Pick(defaults.SystemActions.ShowInLauncher, legacy.SystemActions.ShowInLauncher, target.SystemActions.ShowInLauncher);
        result.SystemActions.ShowHud = Pick(defaults.SystemActions.ShowHud, legacy.SystemActions.ShowHud, target.SystemActions.ShowHud);
        result.SystemActions.ConfirmDestructive = Pick(defaults.SystemActions.ConfirmDestructive, legacy.SystemActions.ConfirmDestructive, target.SystemActions.ConfirmDestructive);

        // Notes
        result.Notes.Enabled = Pick(defaults.Notes.Enabled, legacy.Notes.Enabled, target.Notes.Enabled);
        result.Notes.RenderMarkdown = Pick(defaults.Notes.RenderMarkdown, legacy.Notes.RenderMarkdown, target.Notes.RenderMarkdown);
        result.Notes.ShowFormattingBar = Pick(defaults.Notes.ShowFormattingBar, legacy.Notes.ShowFormattingBar, target.Notes.ShowFormattingBar);
        result.Notes.AlwaysOnTop = Pick(defaults.Notes.AlwaysOnTop, legacy.Notes.AlwaysOnTop, target.Notes.AlwaysOnTop);
        result.Notes.FolderPath = PickNullableString(defaults.Notes.FolderPath, legacy.Notes.FolderPath, target.Notes.FolderPath);

        // Dictionary
        result.Dictionary.Enabled = Pick(defaults.Dictionary.Enabled, legacy.Dictionary.Enabled, target.Dictionary.Enabled);
        result.Dictionary.ShowFallback = Pick(defaults.Dictionary.ShowFallback, legacy.Dictionary.ShowFallback, target.Dictionary.ShowFallback);
        result.Dictionary.DefaultScope = Pick(defaults.Dictionary.DefaultScope, legacy.Dictionary.DefaultScope, target.Dictionary.DefaultScope);

        // CustomCommands
        result.CustomCommands.Enabled = Pick(defaults.CustomCommands.Enabled, legacy.CustomCommands.Enabled, target.CustomCommands.Enabled);
        result.CustomCommands.ShowInLauncher = Pick(defaults.CustomCommands.ShowInLauncher, legacy.CustomCommands.ShowInLauncher, target.CustomCommands.ShowInLauncher);
        result.CustomCommands.ShowShellFallback = Pick(defaults.CustomCommands.ShowShellFallback, legacy.CustomCommands.ShowShellFallback, target.CustomCommands.ShowShellFallback);
        result.CustomCommands.AutomationsFolderPath = PickNullableString(defaults.CustomCommands.AutomationsFolderPath, legacy.CustomCommands.AutomationsFolderPath, target.CustomCommands.AutomationsFolderPath);

        // MenuSearch
        result.MenuSearch.Enabled = Pick(defaults.MenuSearch.Enabled, legacy.MenuSearch.Enabled, target.MenuSearch.Enabled);
        result.MenuSearch.ExcludedApps = PickList(defaults.MenuSearch.ExcludedApps, legacy.MenuSearch.ExcludedApps, target.MenuSearch.ExcludedApps);

        // AI
        result.AI.Enabled = Pick(defaults.AI.Enabled, legacy.AI.Enabled, target.AI.Enabled);
        result.AI.DefaultProviderId = PickString(defaults.AI.DefaultProviderId, legacy.AI.DefaultProviderId, target.AI.DefaultProviderId);
        result.AI.DefaultModel = PickString(defaults.AI.DefaultModel, legacy.AI.DefaultModel, target.AI.DefaultModel);
        result.AI.SystemPrompt = PickString(defaults.AI.SystemPrompt, legacy.AI.SystemPrompt, target.AI.SystemPrompt);
        result.AI.ExpandThinking = Pick(defaults.AI.ExpandThinking, legacy.AI.ExpandThinking, target.AI.ExpandThinking);
        result.AI.WebSearchEnabled = Pick(defaults.AI.WebSearchEnabled, legacy.AI.WebSearchEnabled, target.AI.WebSearchEnabled);
        result.AI.QuickActionsEnabled = Pick(defaults.AI.QuickActionsEnabled, legacy.AI.QuickActionsEnabled, target.AI.QuickActionsEnabled);
        result.AI.TranslateTargetLanguage = PickString(defaults.AI.TranslateTargetLanguage, legacy.AI.TranslateTargetLanguage, target.AI.TranslateTargetLanguage);
        result.AI.MonthlyTokenAlertThreshold = Pick(defaults.AI.MonthlyTokenAlertThreshold, legacy.AI.MonthlyTokenAlertThreshold, target.AI.MonthlyTokenAlertThreshold);
        result.AI.Providers = MergeProviders(defaults.AI.Providers, legacy.AI.Providers, target.AI.Providers);
        result.AI.McpServers = MergeMcpServers(legacy.AI.McpServers, target.AI.McpServers);

        // Calendar
        result.Calendar.Enabled = Pick(defaults.Calendar.Enabled, legacy.Calendar.Enabled, target.Calendar.Enabled);
        result.Calendar.ShowInLauncher = Pick(defaults.Calendar.ShowInLauncher, legacy.Calendar.ShowInLauncher, target.Calendar.ShowInLauncher);
        result.Calendar.Span = Pick(defaults.Calendar.Span, legacy.Calendar.Span, target.Calendar.Span);
        result.Calendar.JoinWindowMinutes = Pick(defaults.Calendar.JoinWindowMinutes, legacy.Calendar.JoinWindowMinutes, target.Calendar.JoinWindowMinutes);
        result.Calendar.AutoJoinEnabled = Pick(defaults.Calendar.AutoJoinEnabled, legacy.Calendar.AutoJoinEnabled, target.Calendar.AutoJoinEnabled);
        result.Calendar.AutoJoinConfirm = Pick(defaults.Calendar.AutoJoinConfirm, legacy.Calendar.AutoJoinConfirm, target.Calendar.AutoJoinConfirm);
        result.Calendar.KnownServicesOnly = Pick(defaults.Calendar.KnownServicesOnly, legacy.Calendar.KnownServicesOnly, target.Calendar.KnownServicesOnly);
        result.Calendar.PreMeetingCameraPreview = Pick(defaults.Calendar.PreMeetingCameraPreview, legacy.Calendar.PreMeetingCameraPreview, target.Calendar.PreMeetingCameraPreview);

        // Widgets
        result.Widgets.Enabled = Pick(defaults.Widgets.Enabled, legacy.Widgets.Enabled, target.Widgets.Enabled);
        result.Widgets.ShowInRoot = Pick(defaults.Widgets.ShowInRoot, legacy.Widgets.ShowInRoot, target.Widgets.ShowInRoot);
        result.Widgets.ShowInCompact = Pick(defaults.Widgets.ShowInCompact, legacy.Widgets.ShowInCompact, target.Widgets.ShowInCompact);
        result.Widgets.WeatherCity = PickString(defaults.Widgets.WeatherCity, legacy.Widgets.WeatherCity, target.Widgets.WeatherCity);
        result.Widgets.WeatherLatitude = Pick(defaults.Widgets.WeatherLatitude, legacy.Widgets.WeatherLatitude, target.Widgets.WeatherLatitude);
        result.Widgets.WeatherLongitude = Pick(defaults.Widgets.WeatherLongitude, legacy.Widgets.WeatherLongitude, target.Widgets.WeatherLongitude);
        result.Widgets.FlightNumber = PickString(defaults.Widgets.FlightNumber, legacy.Widgets.FlightNumber, target.Widgets.FlightNumber);
        result.Widgets.WorldClockZones = PickList(defaults.Widgets.WorldClockZones, legacy.Widgets.WorldClockZones, target.Widgets.WorldClockZones);

        // Dictation
        result.Dictation.Enabled = Pick(defaults.Dictation.Enabled, legacy.Dictation.Enabled, target.Dictation.Enabled);
        result.Dictation.TriggerMode = Pick(defaults.Dictation.TriggerMode, legacy.Dictation.TriggerMode, target.Dictation.TriggerMode);
        result.Dictation.ModelId = PickString(defaults.Dictation.ModelId, legacy.Dictation.ModelId, target.Dictation.ModelId);
        result.Dictation.Language = PickString(defaults.Dictation.Language, legacy.Dictation.Language, target.Dictation.Language);
        result.Dictation.Destination = Pick(defaults.Dictation.Destination, legacy.Dictation.Destination, target.Dictation.Destination);
        result.Dictation.DuckAudio = Pick(defaults.Dictation.DuckAudio, legacy.Dictation.DuckAudio, target.Dictation.DuckAudio);
        result.Dictation.AdaptCapitalization = Pick(defaults.Dictation.AdaptCapitalization, legacy.Dictation.AdaptCapitalization, target.Dictation.AdaptCapitalization);
        result.Dictation.PlaySounds = Pick(defaults.Dictation.PlaySounds, legacy.Dictation.PlaySounds, target.Dictation.PlaySounds);

        // Extensions
        result.Extensions.Enabled = Pick(defaults.Extensions.Enabled, legacy.Extensions.Enabled, target.Extensions.Enabled);
        result.Extensions.DevModeFolder = PickNullableString(defaults.Extensions.DevModeFolder, legacy.Extensions.DevModeFolder, target.Extensions.DevModeFolder);

        // CloudSync
        result.CloudSync.Enabled = Pick(defaults.CloudSync.Enabled, legacy.CloudSync.Enabled, target.CloudSync.Enabled);
        result.CloudSync.Transport = Pick(defaults.CloudSync.Transport, legacy.CloudSync.Transport, target.CloudSync.Transport);
        result.CloudSync.SyncFolderPath = PickNullableString(defaults.CloudSync.SyncFolderPath, legacy.CloudSync.SyncFolderPath, target.CloudSync.SyncFolderPath);
        result.CloudSync.WebDavUrl = PickNullableString(defaults.CloudSync.WebDavUrl, legacy.CloudSync.WebDavUrl, target.CloudSync.WebDavUrl);
        result.CloudSync.WebDavUsername = PickNullableString(defaults.CloudSync.WebDavUsername, legacy.CloudSync.WebDavUsername, target.CloudSync.WebDavUsername);
        result.CloudSync.Categories = Pick(defaults.CloudSync.Categories, legacy.CloudSync.Categories, target.CloudSync.Categories);
        result.CloudSync.AutoSyncIntervalMinutes = Pick(defaults.CloudSync.AutoSyncIntervalMinutes, legacy.CloudSync.AutoSyncIntervalMinutes, target.CloudSync.AutoSyncIntervalMinutes);

        return result.Normalize();
    }

    private static WinstinctSettings RewriteSettingsReferences(WinstinctSettings settings, string legacyRoot, string targetRoot)
    {
        var rewrittenHotkeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in settings.CommandHotkeys)
        {
            rewrittenHotkeys[RewriteLegacyEntryId(k)] = v;
        }
        settings.CommandHotkeys = rewrittenHotkeys;
        settings.CompactBarCommands = settings.CompactBarCommands.Select(RewriteLegacyEntryId).ToList();
        settings.FallbackCommandIds = settings.FallbackCommandIds.Select(RewriteLegacyEntryId).ToList();

        settings.Snippets.FolderPath = RewritePathInsideLegacyRoot(settings.Snippets.FolderPath, legacyRoot, targetRoot);
        settings.Notes.FolderPath = RewritePathInsideLegacyRoot(settings.Notes.FolderPath, legacyRoot, targetRoot);
        settings.CustomCommands.AutomationsFolderPath = RewritePathInsideLegacyRoot(settings.CustomCommands.AutomationsFolderPath, legacyRoot, targetRoot);
        settings.Extensions.DevModeFolder = RewritePathInsideLegacyRoot(settings.Extensions.DevModeFolder, legacyRoot, targetRoot);
        return settings;
    }

    private static string? RewritePathInsideLegacyRoot(string? configuredPath, string legacyRoot, string targetRoot)
    {
        if (string.IsNullOrWhiteSpace(configuredPath)) return configuredPath;
        try
        {
            var full = Path.GetFullPath(configuredPath.Trim());
            var legacyPrefix = EnsureTrailingSeparator(Path.GetFullPath(legacyRoot));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (full.StartsWith(legacyPrefix, comparison))
            {
                var relative = full[legacyPrefix.Length..];
                return Path.Combine(targetRoot, relative);
            }
            if (string.Equals(TrimTrailingSep(full), TrimTrailingSep(legacyRoot), comparison))
            {
                return targetRoot;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Keep original path untouched if malformed.
        }
        return configuredPath;
    }

    private static List<AIProviderConfig> MergeProviders(
        List<AIProviderConfig> defaults,
        List<AIProviderConfig> legacy,
        List<AIProviderConfig> target)
    {
        if (target.SequenceEqual(defaults))
        {
            return [.. legacy];
        }

        var map = new Dictionary<string, AIProviderConfig>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var p in legacy)
        {
            if (string.IsNullOrWhiteSpace(p.Id)) continue;
            if (!map.ContainsKey(p.Id)) order.Add(p.Id);
            map[p.Id] = p;
        }
        var defaultById = defaults.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var p in target)
        {
            if (string.IsNullOrWhiteSpace(p.Id)) continue;
            // If target entry is still identical to built-in default and legacy modified it, keep legacy.
            if (map.ContainsKey(p.Id) && defaultById.TryGetValue(p.Id, out var defP) && p.Equals(defP))
            {
                continue;
            }
            if (!map.ContainsKey(p.Id)) order.Add(p.Id);
            map[p.Id] = p;
        }
        return order.Select(id => map[id]).ToList();
    }

    private static List<MCPServerConfig> MergeMcpServers(List<MCPServerConfig> legacy, List<MCPServerConfig> target)
    {
        if (target.Count == 0) return [.. legacy];
        if (legacy.Count == 0) return [.. target];

        var map = new Dictionary<string, MCPServerConfig>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var s in legacy)
        {
            if (string.IsNullOrWhiteSpace(s.Id)) continue;
            if (!map.ContainsKey(s.Id)) order.Add(s.Id);
            map[s.Id] = s;
        }
        foreach (var s in target)
        {
            if (string.IsNullOrWhiteSpace(s.Id)) continue;
            if (!map.ContainsKey(s.Id)) order.Add(s.Id);
            map[s.Id] = s;
        }
        return order.Select(id => map[id]).ToList();
    }

    private static JsonObject StripRewrittenKeysFromPreserved(JsonObject preserved)
    {
        var clone = (JsonObject)preserved.DeepClone();
        RemoveLegacyHotkeyKey(clone);
        foreach (var (key, node) in clone)
        {
            if (string.Equals(key, "hotkeys", StringComparison.OrdinalIgnoreCase) && node is JsonObject hotkeysSection)
            {
                RemoveLegacyHotkeyKey(hotkeysSection);
            }
        }
        return clone;
    }

    private static void RemoveLegacyHotkeyKey(JsonObject parent)
    {
        foreach (var (key, node) in parent)
        {
            if (string.Equals(key, "commandHotkeys", StringComparison.OrdinalIgnoreCase) && node is JsonObject map)
            {
                var toRemove = map
                    .Select(kv => kv.Key)
                    .Where(k => string.Equals(k, LegacySupportCommandId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var k in toRemove)
                {
                    map.Remove(k);
                }
            }
        }
    }

    private static JsonObject MergePreservedJsonObjects(JsonObject legacyDoc, JsonObject targetDoc)
    {
        var merged = (JsonObject)legacyDoc.DeepClone();
        foreach (var (key, node) in targetDoc)
        {
            if (node is JsonObject targetChild && merged[key] is JsonObject legacyChild)
            {
                merged[key] = MergePreservedJsonObjects(legacyChild, targetChild);
            }
            else if (node is not null)
            {
                merged[key] = node.DeepClone();
            }
        }
        return merged;
    }

    // ==================== Customization, Favorites, Ranking ====================

    private static bool MigrateCustomization(string legacyRoot, string targetRoot)
    {
        var legacyPath = Path.Combine(legacyRoot, "launcher-customization.json");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var legacyStore = new LauncherCustomizationStore(legacyPath);
        if (legacyStore.Aliases.Count == 0 && legacyStore.HiddenEntries.Count == 0 && legacyStore.EntryHotkeys.Count == 0)
        {
            return false;
        }

        var targetPath = Path.Combine(targetRoot, "launcher-customization.json");
        var targetStore = new LauncherCustomizationStore(targetPath);

        foreach (var (id, alias) in legacyStore.Aliases)
        {
            var rewritten = RewriteLegacyEntryId(id);
            if (targetStore.GetAlias(rewritten) is null)
            {
                targetStore.SetAlias(rewritten, alias);
            }
        }

        foreach (var hidden in legacyStore.HiddenEntries)
        {
            var rewritten = RewriteLegacyEntryId(hidden);
            if (!targetStore.IsHidden(rewritten))
            {
                targetStore.SetHidden(rewritten, true);
            }
        }

        foreach (var (id, chord) in legacyStore.EntryHotkeys)
        {
            var rewritten = RewriteLegacyEntryId(id);
            if (targetStore.GetHotkey(rewritten) is null)
            {
                targetStore.SetHotkey(rewritten, chord);
            }
        }

        return true;
    }

    private static bool MigrateFavorites(string legacyRoot, string targetRoot)
    {
        var legacyPath = Path.Combine(legacyRoot, "favorites.json");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var legacyList = TryReadJson<List<string>>(legacyPath, JsonOptions);
        if (legacyList is null || legacyList.Count == 0) return false;

        var targetPath = Path.Combine(targetRoot, "favorites.json");
        var targetList = File.Exists(targetPath) ? TryReadJson<List<string>>(targetPath, JsonOptions) ?? [] : [];

        var merged = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in legacyList.Concat(targetList))
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            var rewritten = RewriteLegacyEntryId(item);
            if (seen.Add(rewritten))
            {
                merged.Add(rewritten);
            }
        }

        AtomicFile.WriteAllText(targetPath, JsonSerializer.Serialize(merged));
        return true;
    }

    private static bool MigrateRanking(string legacyRoot, string targetRoot)
    {
        var legacyPath = Path.Combine(legacyRoot, "launcher-ranking.json");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var legacyVisits = TryReadJson<Dictionary<string, LauncherVisit>>(legacyPath, JsonOptions);
        if (legacyVisits is null || legacyVisits.Count == 0) return false;

        var targetPath = Path.Combine(targetRoot, "launcher-ranking.json");
        var targetVisits = File.Exists(targetPath)
            ? TryReadJson<Dictionary<string, LauncherVisit>>(targetPath, JsonOptions) ?? []
            : [];

        var merged = new Dictionary<string, LauncherVisit>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, visit) in legacyVisits)
        {
            if (string.IsNullOrWhiteSpace(key) || visit is null) continue;
            merged[RewriteLegacyEntryId(key)] = visit;
        }

        foreach (var (key, visit) in targetVisits)
        {
            if (string.IsNullOrWhiteSpace(key) || visit is null) continue;
            var rewritten = RewriteLegacyEntryId(key);
            if (!merged.TryGetValue(rewritten, out var existing))
            {
                merged[rewritten] = visit;
                continue;
            }

            var anchor = visit.Anchor > existing.Anchor ? visit.Anchor : existing.Anchor;
            var openedAt = visit.OpenedAt > existing.OpenedAt ? visit.OpenedAt : existing.OpenedAt;
            var terms = new List<string>();
            foreach (var t in (existing.SearchTerms ?? []).Concat(visit.SearchTerms ?? []))
            {
                if (string.IsNullOrWhiteSpace(t)) continue;
                terms.Remove(t);
                terms.Add(t);
            }
            if (terms.Count > LauncherRankingStore.TermLimit)
            {
                terms = terms.Skip(terms.Count - LauncherRankingStore.TermLimit).ToList();
            }

            merged[rewritten] = new LauncherVisit(anchor, openedAt, terms);
        }

        AtomicFile.WriteAllText(targetPath, JsonSerializer.Serialize(merged));
        return true;
    }

    // ==================== Seed-Aware Stores (Quicklinks & Custom Commands) ====================

    private static bool MigrateQuicklinks(string legacyRoot, string targetRoot)
    {
        var legacyPath = Path.Combine(legacyRoot, "quicklinks.json");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var legacyStore = new QuicklinkStore(legacyPath);
        if (!legacyStore.IsAvailable) return false;

        var targetPath = Path.Combine(targetRoot, "quicklinks.json");
        if (!File.Exists(targetPath))
        {
            AtomicFile.WriteAllText(targetPath, legacyStore.ExportJson());
            return true;
        }

        var targetStore = new QuicklinkStore(targetPath);
        if (!targetStore.IsAvailable || IsDefaultSeededQuicklinks(targetStore.All))
        {
            AtomicFile.WriteAllText(targetPath, legacyStore.ExportJson());
            return true;
        }

        // Both have custom data: start from legacy, overlay modified/new non-default entries from target.
        var defaultMap = QuicklinkStore.BuiltInDefaults().ToDictionary(q => q.Id, StringComparer.OrdinalIgnoreCase);
        var merged = new Dictionary<string, QuicklinkEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in legacyStore.All)
        {
            merged[entry.Id] = entry;
        }

        foreach (var entry in targetStore.All)
        {
            if (defaultMap.TryGetValue(entry.Id, out var defEntry) && QuicklinksMatchContent(entry, defEntry))
            {
                // Skip unmodified built-in default seeded by Winstinct v1.2.0.
                continue;
            }
            merged[entry.Id] = entry;
        }

        var list = merged.Values.ToList();
        list.Sort(QuicklinkEntry.CompareDisplayOrder);
        var archive = new QuicklinkArchive(1, list);
        AtomicFile.WriteAllText(targetPath, JsonSerializer.Serialize(archive, QuicklinkJsonOptions));
        return true;
    }

    private static bool IsDefaultSeededQuicklinks(IReadOnlyList<QuicklinkEntry> entries)
    {
        var defaults = QuicklinkStore.BuiltInDefaults();
        if (entries.Count != defaults.Count) return false;
        var defaultMap = defaults.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (!defaultMap.TryGetValue(e.Id, out var d) || !QuicklinksMatchContent(e, d))
            {
                return false;
            }
        }
        return true;
    }

    private static bool QuicklinksMatchContent(QuicklinkEntry a, QuicklinkEntry b) =>
        string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Name, b.Name, StringComparison.Ordinal)
        && string.Equals(a.Link, b.Link, StringComparison.Ordinal)
        && string.Equals(a.OpenWith, b.OpenWith, StringComparison.Ordinal)
        && string.Equals(a.Keyword, b.Keyword, StringComparison.Ordinal)
        && string.Equals(a.Alias, b.Alias, StringComparison.Ordinal)
        && a.ShowInLauncher == b.ShowInLauncher
        && a.IsEnabled == b.IsEnabled
        && a.IsPinned == b.IsPinned;

    private static bool MigrateCustomCommands(string legacyRoot, string targetRoot)
    {
        var legacyPath = Path.Combine(legacyRoot, "custom-commands.json");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var legacyStore = new CustomCommandStore(legacyPath);
        if (!legacyStore.IsAvailable) return false;

        var legacyEntries = legacyStore.All.Select(UpgradeLegacyBuiltInCommand).ToList();
        var targetPath = Path.Combine(targetRoot, "custom-commands.json");

        if (!File.Exists(targetPath))
        {
            WriteCustomCommands(targetPath, legacyEntries);
            return true;
        }

        var targetStore = new CustomCommandStore(targetPath);
        if (!targetStore.IsAvailable || IsDefaultSeededCustomCommands(targetStore.All))
        {
            WriteCustomCommands(targetPath, legacyEntries);
            return true;
        }

        var defaultMap = CustomCommandStore.BuiltInExamples().ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var merged = new Dictionary<string, CustomCommandEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in legacyEntries)
        {
            merged[entry.Id] = entry;
        }

        foreach (var entry in targetStore.All)
        {
            if (defaultMap.TryGetValue(entry.Id, out var defEntry) && CustomCommandsMatchContent(entry, defEntry))
            {
                continue;
            }
            merged[entry.Id] = entry;
        }

        var list = merged.Values.ToList();
        list.Sort(CustomCommandEntry.CompareDisplayOrder);
        WriteCustomCommands(targetPath, list);
        return true;
    }

    private static CustomCommandEntry UpgradeLegacyBuiltInCommand(CustomCommandEntry entry)
    {
        if (string.Equals(entry.Id, "example-stop-process", StringComparison.OrdinalIgnoreCase)
            && entry.Command.Contains(LegacyArgEnvPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return entry with
            {
                Command = entry.Command.Replace(LegacyArgEnvPrefix, CurrentArgEnvPrefix, StringComparison.OrdinalIgnoreCase),
            };
        }
        return entry;
    }

    private static bool IsDefaultSeededCustomCommands(IReadOnlyList<CustomCommandEntry> entries)
    {
        var defaults = CustomCommandStore.BuiltInExamples();
        if (entries.Count != defaults.Count) return false;
        var defaultMap = defaults.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (!defaultMap.TryGetValue(e.Id, out var d) || !CustomCommandsMatchContent(e, d))
            {
                return false;
            }
        }
        return true;
    }

    private static bool CustomCommandsMatchContent(CustomCommandEntry a, CustomCommandEntry b) =>
        string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Name, b.Name, StringComparison.Ordinal)
        && string.Equals(a.Command, b.Command, StringComparison.Ordinal)
        && a.Shell == b.Shell
        && a.OutputMode == b.OutputMode
        && string.Equals(a.WorkingDirectory, b.WorkingDirectory, StringComparison.Ordinal)
        && a.RequiresConfirmation == b.RequiresConfirmation
        && string.Equals(a.Alias, b.Alias, StringComparison.Ordinal)
        && a.IsEnabled == b.IsEnabled
        && a.IsPinned == b.IsPinned
        && (a.Arguments ?? []).SequenceEqual(b.Arguments ?? []);

    private static void WriteCustomCommands(string path, List<CustomCommandEntry> entries)
    {
        entries.Sort(CustomCommandEntry.CompareDisplayOrder);
        var archive = new CustomCommandArchive(1, entries);
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(archive, CustomCommandJsonOptions));
    }

    // ==================== Auto-Created State Files ====================

    private static bool MigrateOnboarding(string legacyRoot, string targetRoot)
    {
        var legacyPath = Path.Combine(legacyRoot, "onboarding.json");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var targetPath = Path.Combine(targetRoot, "onboarding.json");
        if (!File.Exists(targetPath))
        {
            CopyFileShared(legacyPath, targetPath);
            return true;
        }

        var legacy = new OnboardingStore(legacyPath).Snapshot();
        var target = new OnboardingStore(targetPath).Snapshot();

        var hasCompleted = legacy.HasCompletedOnboarding || target.HasCompletedOnboarding;
        var completedVersion = target.CompletedVersion ?? legacy.CompletedVersion;
        DateTimeOffset? lastCheck = (legacy.LastUpdateCheckUtc, target.LastUpdateCheckUtc) switch
        {
            (DateTimeOffset l, DateTimeOffset t) => l >= t ? l : t,
            (DateTimeOffset l, null) => l,
            (null, DateTimeOffset t) => t,
            _ => null,
        };
        var dismissed = target.DismissedUpdateVersion ?? legacy.DismissedUpdateVersion;
        var promptCount = Math.Max(legacy.SupportPromptCount, target.SupportPromptCount);

        var merged = new OnboardingState(completedVersion, hasCompleted, lastCheck, dismissed, promptCount);
        AtomicFile.WriteAllText(targetPath, JsonSerializer.Serialize(merged, JsonOptions));
        return true;
    }

    private static bool MigrateSupportState(string legacyRoot, string targetRoot)
    {
        var legacyPath = Path.Combine(legacyRoot, "support-state.json");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var legacy = TryReadJson<SupportReminderState>(legacyPath, JsonOptions);
        if (legacy is null) return false;

        var targetPath = Path.Combine(targetRoot, "support-state.json");
        if (!File.Exists(targetPath))
        {
            CopyFileShared(legacyPath, targetPath);
            return true;
        }

        var target = TryReadJson<SupportReminderState>(targetPath, JsonOptions);
        if (target is null)
        {
            CopyFileShared(legacyPath, targetPath);
            return true;
        }

        DateTimeOffset? lastShown = (legacy.LastShownUtc, target.LastShownUtc) switch
        {
            (DateTimeOffset l, DateTimeOffset t) => l >= t ? l : t,
            (DateTimeOffset l, null) => l,
            (null, DateTimeOffset t) => t,
            _ => null,
        };

        var merged = new SupportReminderState(
            FirstRunUtc: legacy.FirstRunUtc <= target.FirstRunUtc ? legacy.FirstRunUtc : target.FirstRunUtc,
            LaunchCount: Math.Max(legacy.LaunchCount, target.LaunchCount),
            ImpressionCount: Math.Max(legacy.ImpressionCount, target.ImpressionCount),
            LastShownUtc: lastShown,
            Dismissed: legacy.Dismissed || target.Dismissed,
            Supported: legacy.Supported || target.Supported);

        AtomicFile.WriteAllText(targetPath, JsonSerializer.Serialize(merged, JsonOptions));
        return true;
    }

    private static bool MigrateCloudSyncState(string legacyRoot, string targetRoot)
    {
        var legacyPath = Path.Combine(legacyRoot, "cloud-sync-state.json");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var targetPath = Path.Combine(targetRoot, "cloud-sync-state.json");
        if (!File.Exists(targetPath))
        {
            CopyFileShared(legacyPath, targetPath);
            return true;
        }

        var targetSnap = new SyncStateStore(targetPath).Snapshot();
        if (targetSnap.LastSyncUtc is null && targetSnap.SyncedKeys.Count == 0 && targetSnap.KnownDevices.Count == 0)
        {
            CopyFileShared(legacyPath, targetPath);
            return true;
        }

        return false;
    }

    private static bool MigrateSecrets(string legacyRoot, string targetRoot, Action<string, string>? secretsMerger)
    {
        var legacyPath = Path.Combine(legacyRoot, "secrets.dpapi");
        if (!File.Exists(legacyPath) || IsReparsePoint(legacyPath)) return false;

        var targetPath = Path.Combine(targetRoot, "secrets.dpapi");
        if (!File.Exists(targetPath))
        {
            CopyFileShared(legacyPath, targetPath);
            return true;
        }

        if (secretsMerger is not null)
        {
            secretsMerger(legacyPath, targetPath);
            return true;
        }

        return false;
    }

    // ==================== SQLite WAL Databases ====================

    private static bool MigrateClipboardDb(string legacyRoot, string targetRoot)
    {
        var legacyDb = Path.Combine(legacyRoot, "clipboard.db");
        if (!File.Exists(legacyDb) || IsReparsePoint(legacyDb)) return false;

        var stageDir = Path.Combine(targetRoot, $".migrate-clipboard-{Guid.NewGuid():N}");
        try
        {
            var stagedLegacy = StageSqliteCopy(legacyDb, stageDir, "clipboard.db");
            CheckpointStagedSqlite(stagedLegacy);

            if (CountSqliteRows(stagedLegacy, "entries") <= 0)
            {
                return false;
            }

            var targetDb = Path.Combine(targetRoot, "clipboard.db");
            if (!File.Exists(targetDb) || CountSqliteRows(targetDb, "entries") == 0)
            {
                ReplaceSqliteFile(stagedLegacy, targetDb);
                return true;
            }

            // Ensure target schema (including FTS5 triggers) exists, then merge legacy rows in.
            using (new ClipboardStore(targetDb)) { }
            MergeClipboardRows(stagedLegacy, targetDb);
            return true;
        }
        finally
        {
            TryDeleteDirectory(stageDir);
        }
    }

    private static void MergeClipboardRows(string sourceDbPath, string targetDbPath)
    {
        using var srcConn = OpenSqlite(sourceDbPath, readOnly: true);
        using var dstConn = OpenSqlite(targetDbPath, readOnly: false);

        var existingByHash = new Dictionary<string, (string Id, int IsPinned, int CopyCount, string? OcrText, long CreatedAt)>(StringComparer.Ordinal);
        var existingIds = new HashSet<string>(StringComparer.Ordinal);
        using (var readExisting = dstConn.CreateCommand())
        {
            readExisting.CommandText = "SELECT id, content_hash, is_pinned, copy_count, ocr_text, created_at FROM entries;";
            using var r = readExisting.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetString(0);
                var hash = r.GetString(1);
                var pinned = r.GetInt32(2);
                var count = r.GetInt32(3);
                var ocr = r.IsDBNull(4) ? null : r.GetString(4);
                var createdAt = r.GetInt64(5);
                existingIds.Add(id);
                existingByHash.TryAdd(hash, (id, pinned, count, ocr, createdAt));
            }
        }

        using var tx = dstConn.BeginTransaction();
        using var readSrc = srcConn.CreateCommand();
        readSrc.CommandText = """
            SELECT id, kind, text, title, content_hash, source_app,
                   image_relative_path, image_width, image_height, file_paths,
                   color_argb, ocr_text, char_count, word_count, line_count,
                   is_pinned, created_at, last_copied_at, copy_count, bump_seq
            FROM entries
            ORDER BY created_at ASC, bump_seq ASC;
            """;

        using var reader = readSrc.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var hash = reader.GetString(4);
            var ocrText = reader.IsDBNull(11) ? null : reader.GetString(11);
            var isPinned = reader.GetInt32(15);
            var createdAt = reader.GetInt64(16);
            var copyCount = reader.GetInt32(18);

            if (existingByHash.TryGetValue(hash, out var existing))
            {
                var mergedPinned = Math.Max(existing.IsPinned, isPinned);
                var mergedCount = Math.Max(existing.CopyCount, copyCount);
                var mergedOcr = !string.IsNullOrWhiteSpace(existing.OcrText) ? existing.OcrText : ocrText;
                var mergedCreated = Math.Min(existing.CreatedAt, createdAt);

                using var upd = dstConn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE entries
                    SET is_pinned = $pinned,
                        copy_count = $count,
                        ocr_text = $ocr,
                        created_at = $createdAt
                    WHERE id = $id;
                    """;
                upd.Parameters.AddWithValue("$pinned", mergedPinned);
                upd.Parameters.AddWithValue("$count", mergedCount);
                upd.Parameters.AddWithValue("$ocr", (object?)mergedOcr ?? DBNull.Value);
                upd.Parameters.AddWithValue("$createdAt", mergedCreated);
                upd.Parameters.AddWithValue("$id", existing.Id);
                upd.ExecuteNonQuery();
                existingByHash[hash] = (existing.Id, mergedPinned, mergedCount, mergedOcr, mergedCreated);
                continue;
            }

            if (!existingIds.Add(id))
            {
                id = Guid.NewGuid().ToString("N");
                existingIds.Add(id);
            }

            using var ins = dstConn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO entries (
                    id, kind, text, title, content_hash, source_app,
                    image_relative_path, image_width, image_height, file_paths,
                    color_argb, ocr_text, char_count, word_count, line_count,
                    is_pinned, created_at, last_copied_at, copy_count, bump_seq
                )
                VALUES (
                    $id, $kind, $text, $title, $hash, $sourceApp,
                    $imagePath, $imageWidth, $imageHeight, $filePaths,
                    $colorArgb, $ocrText, $charCount, $wordCount, $lineCount,
                    $isPinned, $createdAt, $lastCopiedAt, $copyCount, $bumpSeq
                );
                """;
            ins.Parameters.AddWithValue("$id", id);
            ins.Parameters.AddWithValue("$kind", reader.GetInt32(1));
            ins.Parameters.AddWithValue("$text", reader.IsDBNull(2) ? DBNull.Value : reader.GetString(2));
            ins.Parameters.AddWithValue("$title", reader.GetString(3));
            ins.Parameters.AddWithValue("$hash", hash);
            ins.Parameters.AddWithValue("$sourceApp", reader.IsDBNull(5) ? DBNull.Value : reader.GetString(5));
            ins.Parameters.AddWithValue("$imagePath", reader.IsDBNull(6) ? DBNull.Value : reader.GetString(6));
            ins.Parameters.AddWithValue("$imageWidth", reader.IsDBNull(7) ? DBNull.Value : reader.GetInt32(7));
            ins.Parameters.AddWithValue("$imageHeight", reader.IsDBNull(8) ? DBNull.Value : reader.GetInt32(8));
            ins.Parameters.AddWithValue("$filePaths", reader.GetString(9));
            ins.Parameters.AddWithValue("$colorArgb", reader.IsDBNull(10) ? DBNull.Value : reader.GetInt64(10));
            ins.Parameters.AddWithValue("$ocrText", (object?)ocrText ?? DBNull.Value);
            ins.Parameters.AddWithValue("$charCount", reader.GetInt32(12));
            ins.Parameters.AddWithValue("$wordCount", reader.GetInt32(13));
            ins.Parameters.AddWithValue("$lineCount", reader.GetInt32(14));
            ins.Parameters.AddWithValue("$isPinned", isPinned);
            ins.Parameters.AddWithValue("$createdAt", createdAt);
            ins.Parameters.AddWithValue("$lastCopiedAt", reader.GetInt64(17));
            ins.Parameters.AddWithValue("$copyCount", copyCount);
            ins.Parameters.AddWithValue("$bumpSeq", reader.GetInt64(19));
            ins.ExecuteNonQuery();

            existingByHash[hash] = (id, isPinned, copyCount, ocrText, createdAt);
        }

        tx.Commit();
    }

    private static bool MigrateAIChatsDb(string legacyRoot, string targetRoot)
    {
        var legacyDb = Path.Combine(legacyRoot, "ai-chats.db");
        if (!File.Exists(legacyDb) || IsReparsePoint(legacyDb)) return false;

        var stageDir = Path.Combine(targetRoot, $".migrate-aichats-{Guid.NewGuid():N}");
        try
        {
            var stagedLegacy = StageSqliteCopy(legacyDb, stageDir, "ai-chats.db");
            CheckpointStagedSqlite(stagedLegacy);

            var legacyTotal = CountSqliteRows(stagedLegacy, "sessions")
                + CountSqliteRows(stagedLegacy, "presets")
                + CountSqliteRows(stagedLegacy, "usage_events");
            if (legacyTotal <= 0)
            {
                return false;
            }

            var targetDb = Path.Combine(targetRoot, "ai-chats.db");
            var targetTotal = File.Exists(targetDb)
                ? CountSqliteRows(targetDb, "sessions")
                  + CountSqliteRows(targetDb, "presets")
                  + CountSqliteRows(targetDb, "usage_events")
                : 0;

            if (!File.Exists(targetDb) || targetTotal == 0)
            {
                ReplaceSqliteFile(stagedLegacy, targetDb);
                return true;
            }

            using (new AIChatStore(targetDb)) { }
            MergeAIChatRows(stagedLegacy, targetDb);
            return true;
        }
        finally
        {
            TryDeleteDirectory(stageDir);
        }
    }

    private static void MergeAIChatRows(string sourceDbPath, string targetDbPath)
    {
        using var srcConn = OpenSqlite(sourceDbPath, readOnly: true);
        using var dstConn = OpenSqlite(targetDbPath, readOnly: false);

        using var fk = dstConn.CreateCommand();
        fk.CommandText = "PRAGMA foreign_keys = ON;";
        fk.ExecuteNonQuery();

        using var tx = dstConn.BeginTransaction();

        // Sessions
        using (var readSessions = srcConn.CreateCommand())
        {
            readSessions.CommandText = "SELECT id, title, preset_id, model, created_at_ms, updated_at_ms FROM sessions;";
            using var r = readSessions.ExecuteReader();
            while (r.Read())
            {
                using var ins = dstConn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT OR IGNORE INTO sessions (id, title, preset_id, model, created_at_ms, updated_at_ms)
                    VALUES ($id, $title, $presetId, $model, $createdAt, $updatedAt);
                    """;
                ins.Parameters.AddWithValue("$id", r.GetString(0));
                ins.Parameters.AddWithValue("$title", r.GetString(1));
                ins.Parameters.AddWithValue("$presetId", r.IsDBNull(2) ? DBNull.Value : r.GetString(2));
                ins.Parameters.AddWithValue("$model", r.GetString(3));
                ins.Parameters.AddWithValue("$createdAt", r.GetInt64(4));
                ins.Parameters.AddWithValue("$updatedAt", r.GetInt64(5));
                ins.ExecuteNonQuery();
            }
        }

        // Messages
        using (var readMessages = srcConn.CreateCommand())
        {
            readMessages.CommandText = """
                SELECT id, session_id, seq, role, content, thinking_content,
                       citations_json, suggested_replies_json, model,
                       tokens_in, tokens_out, created_at_ms
                FROM messages;
                """;
            using var r = readMessages.ExecuteReader();
            while (r.Read())
            {
                using var ins = dstConn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT OR IGNORE INTO messages (
                        id, session_id, seq, role, content, thinking_content,
                        citations_json, suggested_replies_json, model,
                        tokens_in, tokens_out, created_at_ms
                    )
                    VALUES (
                        $id, $sessionId, $seq, $role, $content, $thinking,
                        $citations, $replies, $model,
                        $tokIn, $tokOut, $createdAt
                    );
                    """;
                ins.Parameters.AddWithValue("$id", r.GetString(0));
                ins.Parameters.AddWithValue("$sessionId", r.GetString(1));
                ins.Parameters.AddWithValue("$seq", r.GetInt64(2));
                ins.Parameters.AddWithValue("$role", r.GetInt32(3));
                ins.Parameters.AddWithValue("$content", r.GetString(4));
                ins.Parameters.AddWithValue("$thinking", r.IsDBNull(5) ? DBNull.Value : r.GetString(5));
                ins.Parameters.AddWithValue("$citations", r.GetString(6));
                ins.Parameters.AddWithValue("$replies", r.GetString(7));
                ins.Parameters.AddWithValue("$model", r.IsDBNull(8) ? DBNull.Value : r.GetString(8));
                ins.Parameters.AddWithValue("$tokIn", r.GetInt32(9));
                ins.Parameters.AddWithValue("$tokOut", r.GetInt32(10));
                ins.Parameters.AddWithValue("$createdAt", r.GetInt64(11));
                ins.ExecuteNonQuery();
            }
        }

        // Presets
        using (var readPresets = srcConn.CreateCommand())
        {
            readPresets.CommandText = "SELECT id, name, system_prompt, model, temperature, web_search_enabled, updated_at_ms FROM presets;";
            using var r = readPresets.ExecuteReader();
            while (r.Read())
            {
                using var ins = dstConn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT OR IGNORE INTO presets (id, name, system_prompt, model, temperature, web_search_enabled, updated_at_ms)
                    VALUES ($id, $name, $prompt, $model, $temp, $webSearch, $updatedAt);
                    """;
                ins.Parameters.AddWithValue("$id", r.GetString(0));
                ins.Parameters.AddWithValue("$name", r.GetString(1));
                ins.Parameters.AddWithValue("$prompt", r.GetString(2));
                ins.Parameters.AddWithValue("$model", r.IsDBNull(3) ? DBNull.Value : r.GetString(3));
                ins.Parameters.AddWithValue("$temp", r.GetDouble(4));
                ins.Parameters.AddWithValue("$webSearch", r.GetInt32(5));
                ins.Parameters.AddWithValue("$updatedAt", r.GetInt64(6));
                ins.ExecuteNonQuery();
            }
        }

        // Usage events (idempotent check prevents duplicates if a migration retries after an unrelated lock)
        using (var readUsage = srcConn.CreateCommand())
        {
            readUsage.CommandText = "SELECT provider_id, model, session_id, tokens_in, tokens_out, estimated_cost_usd, created_at_ms FROM usage_events;";
            using var r = readUsage.ExecuteReader();
            while (r.Read())
            {
                using var ins = dstConn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO usage_events (provider_id, model, session_id, tokens_in, tokens_out, estimated_cost_usd, created_at_ms)
                    SELECT $providerId, $model, $sessionId, $tokIn, $tokOut, $cost, $createdAt
                    WHERE NOT EXISTS (
                        SELECT 1 FROM usage_events
                        WHERE provider_id = $providerId
                          AND model = $model
                          AND COALESCE(session_id, '') = COALESCE($sessionId, '')
                          AND tokens_in = $tokIn
                          AND tokens_out = $tokOut
                          AND created_at_ms = $createdAt
                    );
                    """;
                ins.Parameters.AddWithValue("$providerId", r.GetString(0));
                ins.Parameters.AddWithValue("$model", r.GetString(1));
                ins.Parameters.AddWithValue("$sessionId", r.IsDBNull(2) ? DBNull.Value : r.GetString(2));
                ins.Parameters.AddWithValue("$tokIn", r.GetInt32(3));
                ins.Parameters.AddWithValue("$tokOut", r.GetInt32(4));
                ins.Parameters.AddWithValue("$cost", r.GetDouble(5));
                ins.Parameters.AddWithValue("$createdAt", r.GetInt64(6));
                ins.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    private static string StageSqliteCopy(string sourceDbPath, string stageDir, string fileName)
    {
        Directory.CreateDirectory(stageDir);
        var stagedDb = Path.Combine(stageDir, fileName);
        CopyFileShared(sourceDbPath, stagedDb);

        var wal = sourceDbPath + "-wal";
        if (File.Exists(wal) && !IsReparsePoint(wal))
        {
            CopyFileShared(wal, stagedDb + "-wal");
        }

        var shm = sourceDbPath + "-shm";
        if (File.Exists(shm) && !IsReparsePoint(shm))
        {
            CopyFileShared(shm, stagedDb + "-shm");
        }

        return stagedDb;
    }

    private static void CheckpointStagedSqlite(string stagedDbPath)
    {
        using var conn = OpenSqlite(stagedDbPath, readOnly: false);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA journal_mode = DELETE;";
        cmd.ExecuteNonQuery();
    }

    private static void ReplaceSqliteFile(string stagedCleanDbPath, string targetDbPath)
    {
        TryDeleteFile(targetDbPath + "-wal");
        TryDeleteFile(targetDbPath + "-shm");
        var tempTarget = targetDbPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(stagedCleanDbPath, tempTarget, overwrite: true);
            File.Move(tempTarget, targetDbPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempTarget);
            throw;
        }
    }

    private static int CountSqliteRows(string dbPath, string tableName)
    {
        if (!File.Exists(dbPath)) return 0;
        try
        {
            using var conn = OpenSqlite(dbPath, readOnly: true);
            using var check = conn.CreateCommand();
            check.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
            check.Parameters.AddWithValue("$name", tableName);
            if (check.ExecuteScalar() is null) return 0;

            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM \"{tableName}\";";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch (SqliteException)
        {
            return 0;
        }
    }

    private static SqliteConnection OpenSqlite(string dbPath, bool readOnly)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false,
        };
        var conn = new SqliteConnection(builder.ToString());
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 3000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    // ==================== Subdirectories & Remaining Files ====================

    private static void MigrateSubdirectories(
        string legacyRoot,
        string targetRoot,
        List<string> migrated,
        List<string> warnings,
        ref bool retryableFailure)
    {
        foreach (var dir in Directory.EnumerateDirectories(legacyRoot, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.') || SkippedTopLevelDirs.Contains(name))
            {
                continue;
            }
            if (IsReparsePoint(dir)) continue;

            var copiedCount = 0;
            try
            {
                copiedCount = CopyMissingDirectoryContents(dir, Path.Combine(targetRoot, name), warnings, ref retryableFailure);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Failed to migrate directory '{name}': {ex.Message}");
                retryableFailure = true;
            }

            if (copiedCount > 0)
            {
                migrated.Add($"{name}/ ({copiedCount})");
            }
        }
    }

    private static int CopyMissingDirectoryContents(
        string sourceDir,
        string destDir,
        List<string> warnings,
        ref bool retryableFailure)
    {
        if (IsReparsePoint(sourceDir)) return 0;
        if (Directory.Exists(destDir) && IsReparsePoint(destDir)) return 0;

        var copied = 0;
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(file);
            if (string.IsNullOrWhiteSpace(fileName)
                || fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                || IsReparsePoint(file))
            {
                continue;
            }

            var targetFile = Path.Combine(destDir, fileName);
            if (File.Exists(targetFile)) continue;

            try
            {
                Directory.CreateDirectory(destDir);
                CopyFileShared(file, targetFile);
                copied++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Could not copy '{fileName}': {ex.Message}");
                retryableFailure = true;
            }
        }

        foreach (var sub in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var subName = Path.GetFileName(sub);
            if (string.IsNullOrWhiteSpace(subName) || subName.StartsWith('.') || IsReparsePoint(sub))
            {
                continue;
            }
            copied += CopyMissingDirectoryContents(sub, Path.Combine(destDir, subName), warnings, ref retryableFailure);
        }

        return copied;
    }

    private static void MigrateRemainingFiles(
        string legacyRoot,
        string targetRoot,
        List<string> migrated,
        List<string> warnings,
        ref bool retryableFailure)
    {
        foreach (var file in Directory.EnumerateFiles(legacyRoot, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (string.IsNullOrWhiteSpace(name)
                || name.StartsWith('.')
                || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
                || SkippedTopLevelFiles.Contains(name)
                || IsReparsePoint(file))
            {
                continue;
            }

            var targetFile = Path.Combine(targetRoot, name);
            if (File.Exists(targetFile)) continue;

            try
            {
                CopyFileShared(file, targetFile);
                migrated.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Could not copy '{name}': {ex.Message}");
                retryableFailure = true;
            }
        }
    }

    // ==================== Utilities ====================

    private static void RunStep(
        string itemName,
        Func<bool> action,
        List<string> migrated,
        List<string> warnings,
        ref bool retryableFailure)
    {
        try
        {
            if (action())
            {
                migrated.Add(itemName);
            }
        }
        catch (SqliteException ex)
        {
            warnings.Add($"Failed to migrate '{itemName}': {ex.Message}");
            // Only retry on transient SQLite lock/busy codes (SQLITE_BUSY=5, SQLITE_LOCKED=6), not corrupt legacy DBs.
            if (ex.SqliteErrorCode is 5 or 6)
            {
                retryableFailure = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Failed to migrate '{itemName}': {ex.Message}");
            retryableFailure = true;
        }
        catch (JsonException ex)
        {
            warnings.Add($"Skipped malformed '{itemName}': {ex.Message}");
        }
    }

    private static bool HasMigratableContent(string legacyRoot)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(legacyRoot, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (string.IsNullOrWhiteSpace(name)
                    || name.StartsWith('.')
                    || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!IsReparsePoint(file)) return true;
            }

            foreach (var dir in Directory.EnumerateDirectories(legacyRoot, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.') || SkippedTopLevelDirs.Contains(name) || IsReparsePoint(dir))
                {
                    continue;
                }
                if (Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any())
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    private static void CopyFileShared(string sourcePath, string targetPath)
    {
        var parent = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var tempPath = targetPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
            }
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static T? TryReadJson<T>(string path, JsonSerializerOptions options)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return JsonSerializer.Deserialize<T>(reader.ReadToEnd(), options);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private static void WriteMarker(
        string markerPath,
        string legacyRoot,
        IReadOnlyList<string> migratedItems,
        IReadOnlyList<string> warnings,
        DateTimeOffset nowUtc)
    {
        var marker = new
        {
            version = 1,
            source = "Spotright",
            legacyRoot,
            migratedAtUtc = nowUtc.ToUniversalTime(),
            migratedItems,
            warnings,
        };
        AtomicFile.WriteAllText(markerPath, JsonSerializer.Serialize(marker, JsonOptions));
    }

    private static bool ListsEqual(List<string> a, List<string> b) =>
        a.Count == b.Count && a.SequenceEqual(b, StringComparer.OrdinalIgnoreCase);

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string TrimTrailingSep(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best-effort cleanup */ }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { /* best-effort cleanup */ }
    }
}
