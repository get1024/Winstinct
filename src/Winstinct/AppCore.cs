using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Winstinct.Core.AI;
using Winstinct.Core.Calculator;
using Winstinct.Core.Calendar;
using Winstinct.Core.Clipboard;
using Winstinct.Core.CloudSync;
using Winstinct.Core.CustomCommands;
using Winstinct.Core.DeepLinks;
using Winstinct.Core.Dictation;
using Winstinct.Core.Dictionary;
using Winstinct.Core.Emoji;
using Winstinct.Core.Extensions;
using Winstinct.Core.Launcher;
using Winstinct.Core.MCP;
using Winstinct.Core.Notes;
using Winstinct.Core.QuickActions;
using Winstinct.Core.Quicklinks;
using Winstinct.Core.Settings;
using Winstinct.Core.Snippets;
using Winstinct.Core.SystemActions;
using Winstinct.Core.Updates;
using Winstinct.Core.Widgets;
using Winstinct.Core.WindowManagement;
using Winstinct.Features.AI;
using Winstinct.Features.Automations;
using Winstinct.Features.Backup;
using Winstinct.Features.Calculator;
using Winstinct.Features.Calendar;
using Winstinct.Features.Camera;
using Winstinct.Features.Clipboard;
using Winstinct.Features.CloudSync;
using Winstinct.Features.CustomCommands;
using Winstinct.Features.DeepLinks;
using Winstinct.Features.Dictation;
using Winstinct.Features.Dictionary;
using Winstinct.Features.Emoji;
using Winstinct.Features.Extensions;
using Winstinct.Features.HotKeys;
using Winstinct.Features.Hud;
using Winstinct.Features.MCP;
using Winstinct.Features.MenuSearch;
using Winstinct.Features.Notes;
using Winstinct.Features.Onboarding;
using Winstinct.Features.QuickActions;
using Winstinct.Features.Quicklinks;
using Winstinct.Features.Settings;
using Winstinct.Features.Snippets;
using Winstinct.Features.Support;
using Winstinct.Features.SystemActions;
using Winstinct.Features.Uninstall;
using Winstinct.Features.Updates;
using Winstinct.Features.Widgets;
using Winstinct.Features.WindowManagement;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;

namespace Winstinct;

/// <summary>
/// The composition root: wires shared services and Wave 1 core stores once and gives each resource
/// a single owner. Feature modules register callbacks here so every caller gets the same policy.
/// </summary>
public sealed class AppCore
{
    private static readonly Func<DateTimeOffset> UtcNow = () => DateTimeOffset.UtcNow;

    private readonly List<IDisposable> _disposables = [];
    private string? _everythingPath;
    private WinstinctSettings _lastSavedSnapshot;

    public WinstinctSettings Settings { get; private set; }
    public LegacyMigrationResult LegacyMigration { get; }
    public LauncherRankingStore Ranking { get; }
    public FavoritesStore Favorites { get; }
    public LauncherCustomizationStore Customization { get; }
    public ClipboardStore Clipboard { get; }
    public SequentialPasteQueue SequentialPaste { get; } = new();
    public SnippetStore Snippets { get; private set; }
    public QuicklinkStore Quicklinks { get; }
    public CalculatorHistoryStore CalculatorHistory { get; }
    public EmojiUsageStore EmojiUsage { get; }
    public CurrencyRateSnapshot CurrencyRates { get; set; } = CurrencyRateSnapshot.Fallback;

    // Wave 2 Core Stores
    public WindowActionMemory WindowMemory { get; } = new();
    public WindowLayoutStore WindowLayouts { get; }
    public RoomParkingLedger RoomParking { get; }
    public NoteStore Notes { get; private set; }
    public DictionaryEngine Dictionary { get; }
    public CustomCommandStore CustomCommands { get; }
    public DeepLinkConsentStore DeepLinkConsents { get; }
    public OnboardingStore Onboarding { get; }

    // Wave 3 Core Stores
    public AIChatStore AIChats { get; }
    public MCPTrustStore MCPTrust { get; }
    public QuickActionStore QuickActions { get; }
    public LocalCalendarStore Calendar { get; }
    public WidgetLayoutStore WidgetLayouts { get; }
    public DictationVolumeLedger DictationVolume { get; }
    public ExtensionRegistryStore Extensions { get; private set; }
    public SyncStateStore SyncState { get; }

    public AppIndex Index { get; }
    public IconCache Icons { get; }
    public EverythingClient Everything { get; } = new();
    public FileSearchService Files { get; }
    public PaletteWindow Palette { get; private set; } = null!;

    public string SnippetsDirectory =>
        string.IsNullOrWhiteSpace(Settings.Snippets.FolderPath) ? AppPaths.SnippetsDir : Settings.Snippets.FolderPath;

    public string NotesDirectory =>
        string.IsNullOrWhiteSpace(Settings.Notes.FolderPath) ? AppPaths.NotesDir : Settings.Notes.FolderPath;

    public string AutomationsDirectory =>
        string.IsNullOrWhiteSpace(Settings.CustomCommands.AutomationsFolderPath) ? AppPaths.AutomationsDir : Settings.CustomCommands.AutomationsFolderPath;

    /// <summary>Raised whenever settings are applied from Settings UI or hot-reloaded from settings.json.</summary>
    public event Action<SettingsDiff>? SettingsChanged;

    /// <summary>Hook invoked to open the native Settings window (optionally selecting a tab id).</summary>
    public Action<string?>? SettingsOpener { get; set; }

    /// <summary>Hook invoked for feature commands (Wave 1 &amp; Wave 2).</summary>
    public Func<CommandId, IPaletteHost, string, bool>? CommandHandler { get; set; }

    /// <summary>Hook invoked to execute one of the 39 Window Management commands.</summary>
    public Action<WindowCommandId, IPaletteHost?>? WindowCommandHandler { get; set; }

    /// <summary>Hook invoked to execute one of the 32 System Actions.</summary>
    public Action<SystemActionId, IPaletteHost?>? SystemActionHandler { get; set; }

    /// <summary>Shared Liquid Glass status HUD (glyph, title, optional subtitle).</summary>
    public Action<string, string, string?>? ShowHud { get; set; }

    /// <summary>Shared Liquid Glass volume/mic HUD (level 0..1, isMuted, isMic).</summary>
    public Action<double, bool, bool>? ShowVolumeHud { get; set; }

    /// <summary>Runs a saved Custom Command by ID (with ConPTY output or toast).</summary>
    public Action<string, IPaletteHost?>? RunCustomCommandById { get; set; }

    /// <summary>Runs an ad-hoc shell command string in the ConPTY output window.</summary>
    public Action<string, IPaletteHost?>? RunShellCommandHandler { get; set; }

    /// <summary>Opens the App Uninstaller screen targeted at a specific application.</summary>
    public Action<AppEntry, IPaletteHost>? UninstallAppHandler { get; set; }

    /// <summary>Dispatches a winstinct:// deep link URI (with consent policy enforcement).</summary>
    public Func<string, IPaletteHost?, Task>? DeepLinkHandler { get; set; }

    /// <summary>Opens or focuses the floating Markdown Quick Notes window.</summary>
    public Action<string?>? OpenNoteWindow { get; set; }

    /// <summary>Opens the 4-step Welcome Guide onboarding wizard.</summary>
    public Action? OpenWelcomeWizard { get; set; }

    /// <summary>Triggers an on-demand GitHub Releases update check.</summary>
    public Func<bool, Task>? CheckForUpdatesHandler { get; set; }

    // Wave 3 Feature Hooks
    /// <summary>Provides the live 12-track Liquid Glass Widget Row / Join Meeting banner on empty root search.</summary>
    public Func<PaletteTheme, IPaletteHost, Control?>? RootWidgetRowProvider { get; set; }

    /// <summary>Opens or focuses the multi-session Liquid Glass AI Chat window.</summary>
    public Action<string?>? OpenAIChatWindow { get; set; }

    /// <summary>Runs a Quick Action by ID (reads selection or prompts, shows Diff/Replace panel).</summary>
    public Action<string, IPaletteHost?>? RunQuickActionHandler { get; set; }

    /// <summary>Opens the floating mirrored Liquid Glass Camera preview window.</summary>
    public Action? OpenCameraWindow { get; set; }

    /// <summary>Starts or stops Local Dictation with the 21-band audio HUD.</summary>
    public Action? ToggleDictationHandler { get; set; }

    /// <summary>Runs an on-demand E2EE Cloud Sync reconciliation cycle.</summary>
    public Func<bool, Task>? SyncNowHandler { get; set; }

    /// <summary>Opens the Support Winstinct window.</summary>
    public Action? OpenSupportWindow { get; set; }

    /// <summary>Hook providing the live inline top banner (e.g. Calculator result) inside LauncherScreen.</summary>
    public Func<string, PaletteTheme, IPaletteHost, Control?>? InlineBannerProvider { get; set; }

    /// <summary>Hook invoked when Enter should activate the inline banner (returns true if handled).</summary>
    public Func<string, IPaletteHost, bool>? InlineBannerActivator { get; set; }

    /// <summary>Shared text injection hook: injects text into the previously active app, optionally backing up cursor.</summary>
    public Action<string, int?>? InjectText { get; set; }

    /// <summary>Shared clipboard paste hook: places text on clipboard and sends Ctrl+V to previously active app.</summary>
    public Action<string>? PasteText { get; set; }

    /// <summary>Notifies the clipboard monitor to ignore the next self-triggered clipboard write.</summary>
    public Action? SuppressNextClipboardCapture { get; set; }

    public AppCore()
    {
        LegacyMigration = LegacyDataMigrator.MigrateIfNeeded(
            AppPaths.LegacyRoot,
            AppPaths.Root,
            SecretVault.MergeFromLegacyFile);
        if (LegacyMigration.DidMigrate)
        {
            Log.Write($"Migrated legacy Spotright data ({LegacyMigration.MigratedItems.Count} items): {string.Join(", ", LegacyMigration.MigratedItems)}");
        }
        if (LegacyMigration.Warnings.Count > 0)
        {
            Log.Write($"Legacy Spotright migration warnings: {string.Join(" | ", LegacyMigration.Warnings)}");
        }

        Directory.CreateDirectory(AppPaths.Root);
        Directory.CreateDirectory(AppPaths.ClipboardImagesDir);

        Settings = SettingsStore.Load();
        _lastSavedSnapshot = Settings.Clone();
        L.SetLanguage(Settings.Language);

        Ranking = new LauncherRankingStore(AppPaths.Ranking, () => DateTimeOffset.Now);
        Favorites = new FavoritesStore();
        Customization = new LauncherCustomizationStore(AppPaths.Customization);
        Clipboard = new ClipboardStore(AppPaths.ClipboardDb, UtcNow);
        Snippets = new SnippetStore(SnippetsDirectory, UtcNow);

        var quicklinksExisted = File.Exists(AppPaths.Quicklinks);
        Quicklinks = new QuicklinkStore(AppPaths.Quicklinks, UtcNow);
        if (!quicklinksExisted && Quicklinks.IsAvailable)
        {
            Quicklinks.SeedDefaultsIfEmpty();
        }

        CalculatorHistory = new CalculatorHistoryStore(AppPaths.CalculatorHistory, UtcNow);
        EmojiUsage = new EmojiUsageStore(AppPaths.EmojiUsage, UtcNow);
        if (EmojiUsage.PreferredSkinTone != Settings.Emoji.SkinTone)
        {
            EmojiUsage.SetSkinTone(Settings.Emoji.SkinTone);
        }

        WindowLayouts = new WindowLayoutStore(AppPaths.WindowLayouts, UtcNow);
        RoomParking = new RoomParkingLedger(AppPaths.RoomParking, UtcNow);
        Notes = new NoteStore(NotesDirectory, UtcNow);
        Dictionary = new DictionaryEngine(AppPaths.DictionaryDir);

        var cmdsExisted = File.Exists(AppPaths.CustomCommands);
        CustomCommands = new CustomCommandStore(AppPaths.CustomCommands, UtcNow);
        if (!cmdsExisted && CustomCommands.IsAvailable)
        {
            CustomCommands.SeedExamplesIfEmpty();
        }

        DeepLinkConsents = new DeepLinkConsentStore(AppPaths.DeepLinkConsents, UtcNow);
        Onboarding = new OnboardingStore(AppPaths.Onboarding);

        // Wave 3 Stores
        Directory.CreateDirectory(AppPaths.ExtensionsDir);
        AIChats = new AIChatStore(AppPaths.AIChatsDb, UtcNow);
        MCPTrust = new MCPTrustStore(AppPaths.MCPTrust, UtcNow);
        QuickActions = new QuickActionStore(AppPaths.QuickActions);
        Calendar = new LocalCalendarStore(AppPaths.Calendar, UtcNow);
        WidgetLayouts = new WidgetLayoutStore(AppPaths.Widgets);
        DictationVolume = new DictationVolumeLedger(AppPaths.DictationLedger, UtcNow);
        Extensions = new ExtensionRegistryStore(AppPaths.ExtensionsDir, AppPaths.ExtensionsState, Settings.Extensions.DevModeFolder);
        SyncState = new SyncStateStore(AppPaths.CloudSyncState);

        Index = new AppIndex(Ranking, Favorites, Settings, Customization);
        Icons = new IconCache();
        Files = new FileSearchService(Everything);
    }

    public void Start()
    {
        LoginItem.Apply(Settings.LaunchAtLogin);
        Palette = new PaletteWindow(this);

        // Wave 1 modules
        SettingsFeature.Attach(this);
        ClipboardFeature.Attach(this);
        SnippetsFeature.Attach(this);
        CalculatorFeature.Attach(this);
        var (multiHotKeys, _) = HotKeysFeature.Attach(this);
        Index.Changed += () => multiHotKeys.Reload();

        // Wave 2 modules
        HudFeature.Attach(this);
        WindowManagementFeature.Attach(this);
        SystemActionsFeature.Attach(this);
        NotesFeature.Attach(this);
        CustomCommandsFeature.Attach(this);
        UninstallFeature.Attach(this);
        DeepLinksFeature.Attach(this);
        UpdatesFeature.Attach(this);
        OnboardingFeature.Attach(this);

        // Wave 3 modules
        WidgetsFeature.Attach(this);
        AIFeature.Attach(this);
        MCPFeature.Attach(this);
        QuickActionsFeature.Attach(this);
        CalendarFeature.Attach(this);
        CameraFeature.Attach(this);
        DictationFeature.Attach(this);
        CloudSyncFeature.Attach(this);
        SupportFeature.Attach(this);

        CommandHandler = DispatchCommand;

        _ = Index.RefreshAsync();
    }

    private bool DispatchCommand(CommandId command, IPaletteHost host, string argument)
    {
        switch (command)
        {
            case CommandId.ClipboardHistory:
                host.PushScreen(ClipboardFeature.CreateHistoryScreen(this, host), argument);
                return true;
            case CommandId.PasteSequentially:
                host.PushScreen(ClipboardFeature.CreateSequentialPasteScreen(this, host), argument);
                return true;
            case CommandId.SearchSnippets:
                host.PushScreen(SnippetsFeature.CreateSearchScreen(this, host), argument);
                return true;
            case CommandId.CreateSnippet:
                host.PushScreen(SnippetsFeature.CreateEditorScreen(this, host));
                return true;
            case CommandId.SearchQuicklinks:
                host.PushScreen(QuicklinksFeature.CreateSearchScreen(this, host), argument);
                return true;
            case CommandId.CreateQuicklink:
                host.PushScreen(QuicklinksFeature.CreateEditorScreen(this, host));
                return true;
            case CommandId.SearchEmoji:
                host.PushScreen(EmojiFeature.CreateScreen(this, host), argument);
                return true;
            case CommandId.CalculatorHistory:
                host.PushScreen(CalculatorFeature.CreateHistoryScreen(this, host), argument);
                return true;

            // Wave 2 Power User Commands
            case CommandId.SwitchWindows:
                host.PushScreen(WindowManagementFeature.CreateSwitcherScreen(this, host, backwards: false), argument);
                return true;
            case CommandId.SwitchWindowsBackwards:
                host.PushScreen(WindowManagementFeature.CreateSwitcherScreen(this, host, backwards: true), argument);
                return true;
            case CommandId.WindowLayouts:
                host.PushScreen(WindowManagementFeature.CreateLayoutsScreen(this, host), argument);
                return true;
            case CommandId.WindowRooms:
                host.PushScreen(WindowManagementFeature.CreateRoomsScreen(this, host), argument);
                return true;
            case CommandId.SearchMenuItems:
                host.PushScreen(MenuSearchFeature.CreateScreen(this, host), argument);
                return true;
            case CommandId.ShowNotes:
                NotesFeature.ShowOrFocus(this);
                host.Dismiss();
                return true;
            case CommandId.CreateNote:
                NotesFeature.ShowOrFocus(this, createNew: true);
                host.Dismiss();
                return true;
            case CommandId.SearchNotes:
                host.PushScreen(NotesFeature.CreateSearchScreen(this, host), argument);
                return true;
            case CommandId.DefineWord:
                host.PushScreen(DictionaryFeature.CreateScreen(this, host, argument), argument);
                return true;
            case CommandId.SearchCustomCommands:
                host.PushScreen(CustomCommandsFeature.CreateSearchScreen(this, host), argument);
                return true;
            case CommandId.CreateCustomCommand:
                host.PushScreen(CustomCommandsFeature.CreateEditorScreen(this, host));
                return true;
            case CommandId.RunShellCommand:
                if (string.IsNullOrWhiteSpace(argument))
                {
                    host.PushScreen(CustomCommandsFeature.CreateSearchScreen(this, host), "");
                }
                else
                {
                    RunShellCommandHandler?.Invoke(argument, host);
                }
                return true;
            case CommandId.UninstallApplications:
                host.PushScreen(UninstallFeature.CreateScreen(this, host), argument);
                return true;
            case CommandId.WindowsAutomations:
                host.PushScreen(AutomationsFeature.CreateScreen(this, host), argument);
                return true;
            case CommandId.ExportBackup:
                host.PushScreen(BackupFeature.CreateExportScreen(this, host));
                return true;
            case CommandId.ImportBackup:
                host.PushScreen(BackupFeature.CreateImportScreen(this, host));
                return true;
            case CommandId.ImportRaycast:
                host.PushScreen(BackupFeature.CreateRaycastImportScreen(this, host));
                return true;
            case CommandId.WelcomeGuide:
                OpenWelcomeWizard?.Invoke();
                host.Dismiss();
                return true;
            case CommandId.CheckForUpdates:
                _ = CheckForUpdatesHandler?.Invoke(true);
                return true;

            // Wave 3 AI, MCP, Calendar, Camera, Widgets, Dictation, Extensions & Sync Commands
            case CommandId.QuickAI:
                host.PushScreen(AIFeature.CreateQuickAIScreen(this, host, argument), argument);
                return true;
            case CommandId.AIChat:
                AIFeature.ShowChatWindow(this);
                host.Dismiss();
                return true;
            case CommandId.QuickActions:
                host.PushScreen(QuickActionsFeature.CreateScreen(this, host), argument);
                return true;
            case CommandId.FixGrammar:
                RunQuickActionHandler?.Invoke("builtin-fix-grammar", host);
                return true;
            case CommandId.RewriteText:
                RunQuickActionHandler?.Invoke("builtin-rewrite", host);
                return true;
            case CommandId.TranslateText:
                RunQuickActionHandler?.Invoke("builtin-translate", host);
                return true;
            case CommandId.SummarizeText:
                RunQuickActionHandler?.Invoke("builtin-summarize", host);
                return true;
            case CommandId.McpServers:
                host.PushScreen(MCPFeature.CreateServersScreen(this, host), argument);
                return true;
            case CommandId.MySchedule:
                host.PushScreen(CalendarFeature.CreateScheduleScreen(this, host), argument);
                return true;
            case CommandId.JoinNextMeeting:
                CalendarFeature.JoinNextMeeting(this, host);
                return true;
            case CommandId.CreateEvent:
                host.PushScreen(CalendarFeature.CreateEventScreen(this, host));
                return true;
            case CommandId.OpenCamera:
                OpenCameraWindow?.Invoke();
                host.Dismiss();
                return true;
            case CommandId.ManageWidgets:
                host.PushScreen(WidgetsFeature.CreateManageScreen(this, host));
                return true;
            case CommandId.StartDictation:
                host.Dismiss();
                ToggleDictationHandler?.Invoke();
                return true;
            case CommandId.SearchExtensions:
                host.PushScreen(ExtensionsFeature.CreateScreen(this, host), argument);
                return true;
            case CommandId.SyncNow:
                _ = SyncNowHandler?.Invoke(true);
                return true;
            case CommandId.SupportWinstinct:
                OpenSupportWindow?.Invoke();
                host.Dismiss();
                return true;

            default:
                return false;
        }
    }

    public void RegisterDisposable(IDisposable disposable)
    {
        ArgumentNullException.ThrowIfNull(disposable);
        _disposables.Add(disposable);
    }

    public void RegisterDisposable(Action onDispose)
    {
        ArgumentNullException.ThrowIfNull(onDispose);
        _disposables.Add(new ActionDisposable(onDispose));
    }

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;
        public void Dispose() => Interlocked.Exchange(ref _onDispose, null)?.Invoke();
    }

    /// <summary>Applies a modified settings snapshot, saves atomically if requested, and notifies all listeners.</summary>
    public SettingsDiff ApplySettings(WinstinctSettings updated, bool save = true)
    {
        ArgumentNullException.ThrowIfNull(updated);
        var next = updated.Clone().Normalize();
        var diff = SettingsDiff.Compute(_lastSavedSnapshot, next);
        var languageChanged = !string.Equals(_lastSavedSnapshot.Language, next.Language, StringComparison.OrdinalIgnoreCase);
        var snippetsPathChanged = !string.Equals(_lastSavedSnapshot.Snippets.FolderPath, next.Snippets.FolderPath, StringComparison.OrdinalIgnoreCase);
        var notesPathChanged = !string.Equals(_lastSavedSnapshot.Notes.FolderPath, next.Notes.FolderPath, StringComparison.OrdinalIgnoreCase);
        var extDevChanged = !string.Equals(_lastSavedSnapshot.Extensions.DevModeFolder, next.Extensions.DevModeFolder, StringComparison.OrdinalIgnoreCase);
        var loginChanged = _lastSavedSnapshot.LaunchAtLogin != next.LaunchAtLogin;

        Settings = next;
        _lastSavedSnapshot = next.Clone();

        if (save) SettingsStore.Save(Settings);
        if (languageChanged) L.SetLanguage(Settings.Language);
        if (loginChanged) LoginItem.Apply(Settings.LaunchAtLogin);
        if (snippetsPathChanged) Snippets = new SnippetStore(SnippetsDirectory, UtcNow);
        if (notesPathChanged) Notes = new NoteStore(NotesDirectory, UtcNow);
        if (extDevChanged) Extensions = new ExtensionRegistryStore(AppPaths.ExtensionsDir, AppPaths.ExtensionsState, Settings.Extensions.DevModeFolder);
        if (EmojiUsage.PreferredSkinTone != Settings.Emoji.SkinTone) EmojiUsage.SetSkinTone(Settings.Emoji.SkinTone);

        Index.UpdateSettings(Settings, rebuildLocale: languageChanged);

        if (diff.HasChanges)
        {
            SettingsChanged?.Invoke(diff);
        }

        return diff;
    }

    /// <summary>Reloads settings.json from disk and applies any differences live.</summary>
    public SettingsDiff ReloadSettingsFromDisk()
    {
        var fresh = SettingsStore.Load();
        return ApplySettings(fresh, save: false);
    }

    /// <summary>The installed or running Everything.exe, found once.</summary>
    public string? EverythingInstallation => _everythingPath ??= EverythingClient.FindInstallation() ?? RunningEverything();

    private static string? RunningEverything()
    {
        var processes = Process.GetProcessesByName("Everything");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.MainModule?.FileName is { } fileName) return fileName;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Skip elevated or exiting processes.
                }
            }
            return null;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    public void StartEverything(string path)
    {
        using var _ = Process.Start(new ProcessStartInfo(path, "-startup") { UseShellExecute = true });
        Palette.ShowNotice(L.StartEverything);
    }

    /// <summary>Hands a query to Everything's own window, for the searches its syntax does best.</summary>
    public void OpenEverything(string query)
    {
        if (EverythingInstallation is not { } path) return;
        var start = new ProcessStartInfo(path) { UseShellExecute = true };
        start.ArgumentList.Add("-search");
        start.ArgumentList.Add(query);
        using var _ = Process.Start(start);
    }

    public void OpenSettings(string? tabId = null)
    {
        if (SettingsOpener is { } opener) opener(tabId);
        else OpenSettingsFile();
    }

    public void OpenSettingsFile()
    {
        SettingsStore.Save(Settings);
        AppLauncher.Open(AppPaths.Settings);
    }

    public void Quit()
    {
        static void TryDispose(IDisposable resource)
        {
            try { resource.Dispose(); }
            catch { /* shutting down */ }
        }

        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            TryDispose(_disposables[i]);
        }
        _disposables.Clear();

        TryDispose(Clipboard);
        TryDispose(Dictionary);
        TryDispose(AIChats);

        Palette.Shutdown();
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }
}
