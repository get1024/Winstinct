using Spotright.Core.AI;
using Spotright.Core.Calendar;
using Spotright.Core.CloudSync;
using Spotright.Core.Dictation;
using Spotright.Core.Dictionary;
using Spotright.Core.Emoji;
using Spotright.Core.MCP;
using Spotright.Core.Search;
using Spotright.Core.WindowManagement;

namespace Spotright.Core.Settings;

public enum EscapeBehavior
{
    ClearThenBackThenCollapseThenHide,
    CloseAndPopToRoot,
}

public enum ThemeMode
{
    System,
    Dark,
    Light,
}

public enum InterfaceSize
{
    Standard,
    Large,
    Larger,
}

public enum WindowMode
{
    Compact,
    Expanded,
}

public enum LiquidGlassIntensity
{
    Regular,
    Subtle,
    Reduced,
}

public enum HyperKeySource
{
    CapsLock,
    RightAlt,
    RightCtrl,
}

public enum ClipboardRetention
{
    OneDay,
    SevenDays,
    ThirtyDays,
    NinetyDays,
    SixMonths,
    OneYear,
    Forever,
}

public enum ClipboardDefaultAction
{
    Paste,
    Copy,
    PastePlainText,
}

public enum SnippetDefaultAction
{
    Paste,
    Copy,
}

public enum CalculatorNumberFormat
{
    Grouped,
    Plain,
}

[Flags]
public enum SettingsSection
{
    None = 0,
    General = 1 << 0,
    Appearance = 1 << 1,
    Launcher = 1 << 2,
    HotKeys = 1 << 3,
    Clipboard = 1 << 4,
    Snippets = 1 << 5,
    Quicklinks = 1 << 6,
    Calculator = 1 << 7,
    Emoji = 1 << 8,
    FileSearch = 1 << 9,
    WindowManagement = 1 << 10,
    SystemActions = 1 << 11,
    Notes = 1 << 12,
    Dictionary = 1 << 13,
    CustomCommands = 1 << 14,
    MenuSearch = 1 << 15,
    AI = 1 << 16,
    Calendar = 1 << 17,
    Widgets = 1 << 18,
    Dictation = 1 << 19,
    Extensions = 1 << 20,
    CloudSync = 1 << 21,
}

public sealed class ClipboardSettings
{
    public bool Enabled { get; set; } = true;
    public ClipboardRetention Retention { get; set; } = ClipboardRetention.NinetyDays;
    public bool OcrEnabled { get; set; }
    public ClipboardDefaultAction DefaultAction { get; set; } = ClipboardDefaultAction.Paste;
    public List<string> ExcludedApps { get; set; } = ["KeePass", "KeePassXC", "1Password", "Bitwarden"];

    public ClipboardSettings Clone() => new()
    {
        Enabled = Enabled,
        Retention = Retention,
        OcrEnabled = OcrEnabled,
        DefaultAction = DefaultAction,
        ExcludedApps = [.. ExcludedApps],
    };
}

public sealed class SnippetsSettings
{
    public bool Enabled { get; set; }
    public bool AutoExpandEnabled { get; set; }
    public string? FolderPath { get; set; }
    public SnippetDefaultAction DefaultAction { get; set; } = SnippetDefaultAction.Paste;

    public SnippetsSettings Clone() => new()
    {
        Enabled = Enabled,
        AutoExpandEnabled = AutoExpandEnabled,
        FolderPath = FolderPath,
        DefaultAction = DefaultAction,
    };
}

public sealed class QuicklinksSettings
{
    public bool Enabled { get; set; } = true;
    public bool ConfirmDelete { get; set; } = true;
    public bool OpenInNewWindow { get; set; }
    public bool PassSelectedTextAsArgument { get; set; }

    public QuicklinksSettings Clone() => new()
    {
        Enabled = Enabled,
        ConfirmDelete = ConfirmDelete,
        OpenInNewWindow = OpenInNewWindow,
        PassSelectedTextAsArgument = PassSelectedTextAsArgument,
    };
}

public sealed class CalculatorSettings
{
    public bool Enabled { get; set; } = true;
    public CalculatorNumberFormat NumberFormat { get; set; } = CalculatorNumberFormat.Grouped;
    public bool CurrencyEnabled { get; set; } = true;

    public CalculatorSettings Clone() => new()
    {
        Enabled = Enabled,
        NumberFormat = NumberFormat,
        CurrencyEnabled = CurrencyEnabled,
    };
}

public sealed class EmojiSettings
{
    public const int MinGridColumns = 6;
    public const int MaxGridColumns = 10;

    public bool Enabled { get; set; } = true;
    public EmojiSkinTone SkinTone { get; set; } = EmojiSkinTone.Default;
    public int GridColumns { get; set; } = 8;

    public EmojiSettings Clone() => new()
    {
        Enabled = Enabled,
        SkinTone = SkinTone,
        GridColumns = GridColumns,
    };
}

public sealed class FileSearchSettings
{
    public bool Enabled { get; set; } = true;
    public bool IncludeHidden { get; set; }
    public List<string> IgnorePatterns { get; set; } = ["node_modules", ".git", "bin", "obj", ".vs", "__pycache__"];

    public FileSearchSettings Clone() => new()
    {
        Enabled = Enabled,
        IncludeHidden = IncludeHidden,
        IgnorePatterns = [.. IgnorePatterns],
    };
}

public sealed class WindowManagementSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowInLauncher { get; set; } = true;
    public int GapPx { get; set; } = 8;
    public WindowCyclingMode Cycling { get; set; } = WindowCyclingMode.Sizes;
    public bool WrapDisplays { get; set; } = true;
    public bool KeepAspectRatio { get; set; }
    public string ActivePreset { get; set; } = string.Empty;

    public WindowManagementSettings Clone() => new()
    {
        Enabled = Enabled,
        ShowInLauncher = ShowInLauncher,
        GapPx = GapPx,
        Cycling = Cycling,
        WrapDisplays = WrapDisplays,
        KeepAspectRatio = KeepAspectRatio,
        ActivePreset = ActivePreset,
    };
}

public sealed class SystemActionsSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowInLauncher { get; set; } = true;
    public bool ShowHud { get; set; } = true;
    public bool ConfirmDestructive { get; set; } = true;

    public SystemActionsSettings Clone() => new()
    {
        Enabled = Enabled,
        ShowInLauncher = ShowInLauncher,
        ShowHud = ShowHud,
        ConfirmDestructive = ConfirmDestructive,
    };
}

public sealed class NotesSettings
{
    public bool Enabled { get; set; } = true;
    public bool RenderMarkdown { get; set; } = true;
    public bool ShowFormattingBar { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = true;
    public string? FolderPath { get; set; }

    public NotesSettings Clone() => new()
    {
        Enabled = Enabled,
        RenderMarkdown = RenderMarkdown,
        ShowFormattingBar = ShowFormattingBar,
        AlwaysOnTop = AlwaysOnTop,
        FolderPath = FolderPath,
    };
}

public sealed class DictionarySettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowFallback { get; set; } = true;
    public DictionaryScope DefaultScope { get; set; } = DictionaryScope.All;

    public DictionarySettings Clone() => new()
    {
        Enabled = Enabled,
        ShowFallback = ShowFallback,
        DefaultScope = DefaultScope,
    };
}

public sealed class CustomCommandsSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowInLauncher { get; set; } = true;
    public bool ShowShellFallback { get; set; } = true;
    public string? AutomationsFolderPath { get; set; }

    public CustomCommandsSettings Clone() => new()
    {
        Enabled = Enabled,
        ShowInLauncher = ShowInLauncher,
        ShowShellFallback = ShowShellFallback,
        AutomationsFolderPath = AutomationsFolderPath,
    };
}

public sealed class MenuSearchSettings
{
    public bool Enabled { get; set; } = true;
    public List<string> ExcludedApps { get; set; } = ["Taskmgr", "LockApp"];

    public MenuSearchSettings Clone() => new()
    {
        Enabled = Enabled,
        ExcludedApps = [.. ExcludedApps],
    };
}

public sealed class AISettings
{
    public bool Enabled { get; set; } = true;
    public string DefaultProviderId { get; set; } = "openai";
    public string DefaultModel { get; set; } = "gpt-4o-mini";
    public string SystemPrompt { get; set; } = string.Empty;
    public bool ExpandThinking { get; set; } = true;
    public bool WebSearchEnabled { get; set; }
    public bool QuickActionsEnabled { get; set; } = true;
    public string TranslateTargetLanguage { get; set; } = "English";
    public int MonthlyTokenAlertThreshold { get; set; } = 1_000_000;
    public List<AIProviderConfig> Providers { get; set; } = [.. AIProviderConfig.BuiltInDefaults()];
    public List<MCPServerConfig> McpServers { get; set; } = [];

    public AISettings Clone() => new()
    {
        Enabled = Enabled,
        DefaultProviderId = DefaultProviderId,
        DefaultModel = DefaultModel,
        SystemPrompt = SystemPrompt,
        ExpandThinking = ExpandThinking,
        WebSearchEnabled = WebSearchEnabled,
        QuickActionsEnabled = QuickActionsEnabled,
        TranslateTargetLanguage = TranslateTargetLanguage,
        MonthlyTokenAlertThreshold = MonthlyTokenAlertThreshold,
        Providers = [.. Providers],
        McpServers = [.. McpServers],
    };
}

public sealed class CalendarSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowInLauncher { get; set; } = true;
    public CalendarSpan Span { get; set; } = CalendarSpan.TwoDays;
    public int JoinWindowMinutes { get; set; } = 10;
    public bool AutoJoinEnabled { get; set; }
    public bool AutoJoinConfirm { get; set; } = true;
    public bool KnownServicesOnly { get; set; } = true;
    public bool PreMeetingCameraPreview { get; set; }

    public CalendarSettings Clone() => new()
    {
        Enabled = Enabled,
        ShowInLauncher = ShowInLauncher,
        Span = Span,
        JoinWindowMinutes = JoinWindowMinutes,
        AutoJoinEnabled = AutoJoinEnabled,
        AutoJoinConfirm = AutoJoinConfirm,
        KnownServicesOnly = KnownServicesOnly,
        PreMeetingCameraPreview = PreMeetingCameraPreview,
    };
}

public sealed class WidgetsSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowInRoot { get; set; } = true;
    public bool ShowInCompact { get; set; }
    public string WeatherCity { get; set; } = "Shanghai";
    public double WeatherLatitude { get; set; } = 31.2304;
    public double WeatherLongitude { get; set; } = 121.4737;
    public string FlightNumber { get; set; } = string.Empty;
    public List<string> WorldClockZones { get; set; } = ["America/New_York", "Europe/London", "Asia/Tokyo"];

    public WidgetsSettings Clone() => new()
    {
        Enabled = Enabled,
        ShowInRoot = ShowInRoot,
        ShowInCompact = ShowInCompact,
        WeatherCity = WeatherCity,
        WeatherLatitude = WeatherLatitude,
        WeatherLongitude = WeatherLongitude,
        FlightNumber = FlightNumber,
        WorldClockZones = [.. WorldClockZones],
    };
}

public sealed class DictationSettings
{
    public bool Enabled { get; set; }
    public DictationTriggerMode TriggerMode { get; set; } = DictationTriggerMode.Toggle;
    public string ModelId { get; set; } = "windows-speech";
    public string Language { get; set; } = "auto";
    public DictationDestination Destination { get; set; } = DictationDestination.Paste;
    public bool DuckAudio { get; set; } = true;
    public bool AdaptCapitalization { get; set; } = true;
    public bool PlaySounds { get; set; } = true;

    public DictationSettings Clone() => new()
    {
        Enabled = Enabled,
        TriggerMode = TriggerMode,
        ModelId = ModelId,
        Language = Language,
        Destination = Destination,
        DuckAudio = DuckAudio,
        AdaptCapitalization = AdaptCapitalization,
        PlaySounds = PlaySounds,
    };
}

public sealed class ExtensionsSettings
{
    public bool Enabled { get; set; } = true;
    public string? DevModeFolder { get; set; }

    public ExtensionsSettings Clone() => new()
    {
        Enabled = Enabled,
        DevModeFolder = DevModeFolder,
    };
}

public sealed class CloudSyncSettings
{
    public bool Enabled { get; set; }
    public SyncTransportKind Transport { get; set; } = SyncTransportKind.Disabled;
    public string? SyncFolderPath { get; set; }
    public string? WebDavUrl { get; set; }
    public string? WebDavUsername { get; set; }
    public SyncCategory Categories { get; set; } = SyncCategory.DefaultSafe;
    public int AutoSyncIntervalMinutes { get; set; } = 15;

    public CloudSyncSettings Clone() => new()
    {
        Enabled = Enabled,
        Transport = Transport,
        SyncFolderPath = SyncFolderPath,
        WebDavUrl = WebDavUrl,
        WebDavUsername = WebDavUsername,
        Categories = Categories,
        AutoSyncIntervalMinutes = AutoSyncIntervalMinutes,
    };
}

/// <summary>
/// Full Spotright configuration schema, backward-compatible with Spotright's original 8 camelCase <c>settings.json</c> keys.
/// </summary>
public sealed class SpotrightSettings
{
    public const int MaxCompactBarCommands = 4;

    public static readonly IReadOnlySet<string> SupportedLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "system", "en", "zh-Hans", "ja", "ko", "de", "es", "fr", "pt", "ru",
    };

    // ==================== General ====================
    public string Hotkey { get; set; } = "Alt+Space";
    public string Language { get; set; } = "system";
    public bool LaunchAtLogin { get; set; }
    public bool ShowTrayIcon { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public int PopToRootSeconds { get; set; } = 90;
    public EscapeBehavior EscapeBehavior { get; set; } = EscapeBehavior.ClearThenBackThenCollapseThenHide;
    public bool FollowCursor { get; set; } = true;
    public bool Draggable { get; set; } = true;

    // ==================== Appearance ====================
    public ThemeMode ThemeMode { get; set; } = ThemeMode.System;
    public InterfaceSize InterfaceSize { get; set; } = InterfaceSize.Standard;
    public WindowMode WindowMode { get; set; } = WindowMode.Compact;
    public LiquidGlassIntensity LiquidGlassIntensity { get; set; } = LiquidGlassIntensity.Regular;
    public bool AnimationsEnabled { get; set; } = true;

    // ==================== Launcher ====================
    public SearchSensitivity SearchSensitivity { get; set; } = SearchSensitivity.Medium;
    public bool ShowSuggestions { get; set; } = true;
    public bool FileResultsInLauncher { get; set; } = true;
    public List<string> CompactBarCommands { get; set; } = [];
    public List<string> FallbackCommandIds { get; set; } = ["command:search-files", "builtin-google"];
    public List<string> AppSearchScopes { get; set; } = [];
    public bool ShowWindowsSettings { get; set; } = true;
    public bool ShowSystemActions { get; set; } = true;
    public bool ShowQuicklinksInLauncher { get; set; } = true;
    public bool ShowSnippetsInLauncher { get; set; } = true;
    public bool ShowCalculatorInLauncher { get; set; } = true;

    // ==================== HotKeys & Hyper Key ====================
    public bool HyperKeyEnabled { get; set; }
    public HyperKeySource HyperKeySource { get; set; } = HyperKeySource.CapsLock;
    public bool HyperKeyIncludeShift { get; set; }
    public Dictionary<string, string> CommandHotkeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // ==================== Feature Settings ====================
    public ClipboardSettings Clipboard { get; set; } = new();
    public SnippetsSettings Snippets { get; set; } = new();
    public QuicklinksSettings Quicklinks { get; set; } = new();
    public CalculatorSettings Calculator { get; set; } = new();
    public EmojiSettings Emoji { get; set; } = new();
    public FileSearchSettings FileSearch { get; set; } = new();
    public WindowManagementSettings WindowManagement { get; set; } = new();
    public SystemActionsSettings SystemActions { get; set; } = new();
    public NotesSettings Notes { get; set; } = new();
    public DictionarySettings Dictionary { get; set; } = new();
    public CustomCommandsSettings CustomCommands { get; set; } = new();
    public MenuSearchSettings MenuSearch { get; set; } = new();
    public AISettings AI { get; set; } = new();
    public CalendarSettings Calendar { get; set; } = new();
    public WidgetsSettings Widgets { get; set; } = new();
    public DictationSettings Dictation { get; set; } = new();
    public ExtensionsSettings Extensions { get; set; } = new();
    public CloudSyncSettings CloudSync { get; set; } = new();

    /// <summary>Clamps numeric ranges, trims strings, and enforces collection bounds cleanly.</summary>
    public SpotrightSettings Normalize()
    {
        Hotkey = string.IsNullOrWhiteSpace(Hotkey) ? "Alt+Space" : Hotkey.Trim();
        Language = NormalizeLanguage(Language);
        PopToRootSeconds = Math.Clamp(PopToRootSeconds, 0, 86_400);

        CompactBarCommands = CompactBarCommands
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxCompactBarCommands)
            .ToList();

        FallbackCommandIds = FallbackCommandIds
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        AppSearchScopes = AppSearchScopes
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var cleanHotkeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in CommandHotkeys)
        {
            if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
            {
                cleanHotkeys[k.Trim()] = v.Trim();
            }
        }
        CommandHotkeys = cleanHotkeys;

        Clipboard ??= new ClipboardSettings();
        Clipboard.ExcludedApps = Clipboard.ExcludedApps
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        Snippets ??= new SnippetsSettings();
        Snippets.FolderPath = string.IsNullOrWhiteSpace(Snippets.FolderPath) ? null : Snippets.FolderPath.Trim();

        Quicklinks ??= new QuicklinksSettings();
        Calculator ??= new CalculatorSettings();

        Emoji ??= new EmojiSettings();
        Emoji.GridColumns = Math.Clamp(Emoji.GridColumns, EmojiSettings.MinGridColumns, EmojiSettings.MaxGridColumns);

        FileSearch ??= new FileSearchSettings();
        FileSearch.IgnorePatterns = FileSearch.IgnorePatterns
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        WindowManagement ??= new WindowManagementSettings();
        WindowManagement.GapPx = Math.Clamp(WindowManagement.GapPx, 0, 64);
        WindowManagement.ActivePreset = (WindowManagement.ActivePreset ?? string.Empty).Trim();

        SystemActions ??= new SystemActionsSettings();

        Notes ??= new NotesSettings();
        Notes.FolderPath = string.IsNullOrWhiteSpace(Notes.FolderPath) ? null : Notes.FolderPath.Trim();

        Dictionary ??= new DictionarySettings();

        CustomCommands ??= new CustomCommandsSettings();
        CustomCommands.AutomationsFolderPath = string.IsNullOrWhiteSpace(CustomCommands.AutomationsFolderPath)
            ? null
            : CustomCommands.AutomationsFolderPath.Trim();

        MenuSearch ??= new MenuSearchSettings();
        MenuSearch.ExcludedApps = MenuSearch.ExcludedApps
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        AI ??= new AISettings();
        AI.DefaultProviderId = string.IsNullOrWhiteSpace(AI.DefaultProviderId) ? "openai" : AI.DefaultProviderId.Trim();
        AI.DefaultModel = string.IsNullOrWhiteSpace(AI.DefaultModel) ? "gpt-4o-mini" : AI.DefaultModel.Trim();
        AI.TranslateTargetLanguage = string.IsNullOrWhiteSpace(AI.TranslateTargetLanguage) ? "English" : AI.TranslateTargetLanguage.Trim();
        AI.MonthlyTokenAlertThreshold = Math.Clamp(AI.MonthlyTokenAlertThreshold, 10_000, 100_000_000);
        if (AI.Providers is null || AI.Providers.Count == 0) AI.Providers = [.. AIProviderConfig.BuiltInDefaults()];
        AI.McpServers ??= [];

        Calendar ??= new CalendarSettings();
        Calendar.JoinWindowMinutes = Math.Clamp(Calendar.JoinWindowMinutes, 1, 30);

        Widgets ??= new WidgetsSettings();
        Widgets.WeatherCity = string.IsNullOrWhiteSpace(Widgets.WeatherCity) ? "Shanghai" : Widgets.WeatherCity.Trim();
        Widgets.WeatherLatitude = Math.Clamp(Widgets.WeatherLatitude, -90.0, 90.0);
        Widgets.WeatherLongitude = Math.Clamp(Widgets.WeatherLongitude, -180.0, 180.0);
        Widgets.FlightNumber = (Widgets.FlightNumber ?? string.Empty).Trim().ToUpperInvariant();
        Widgets.WorldClockZones = (Widgets.WorldClockZones ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();

        Dictation ??= new DictationSettings();
        Dictation.ModelId = string.IsNullOrWhiteSpace(Dictation.ModelId) ? "windows-speech" : Dictation.ModelId.Trim();
        Dictation.Language = string.IsNullOrWhiteSpace(Dictation.Language) ? "auto" : Dictation.Language.Trim();

        Extensions ??= new ExtensionsSettings();
        Extensions.DevModeFolder = string.IsNullOrWhiteSpace(Extensions.DevModeFolder) ? null : Extensions.DevModeFolder.Trim();

        CloudSync ??= new CloudSyncSettings();
        CloudSync.SyncFolderPath = string.IsNullOrWhiteSpace(CloudSync.SyncFolderPath) ? null : CloudSync.SyncFolderPath.Trim();
        CloudSync.WebDavUrl = string.IsNullOrWhiteSpace(CloudSync.WebDavUrl) ? null : CloudSync.WebDavUrl.Trim();
        CloudSync.WebDavUsername = string.IsNullOrWhiteSpace(CloudSync.WebDavUsername) ? null : CloudSync.WebDavUsername.Trim();
        CloudSync.AutoSyncIntervalMinutes = Math.Clamp(CloudSync.AutoSyncIntervalMinutes, 1, 1440);

        return this;
    }

    public SpotrightSettings Clone() => new()
    {
        Hotkey = Hotkey,
        Language = Language,
        LaunchAtLogin = LaunchAtLogin,
        ShowTrayIcon = ShowTrayIcon,
        CheckForUpdates = CheckForUpdates,
        PopToRootSeconds = PopToRootSeconds,
        EscapeBehavior = EscapeBehavior,
        FollowCursor = FollowCursor,
        Draggable = Draggable,
        ThemeMode = ThemeMode,
        InterfaceSize = InterfaceSize,
        WindowMode = WindowMode,
        LiquidGlassIntensity = LiquidGlassIntensity,
        AnimationsEnabled = AnimationsEnabled,
        SearchSensitivity = SearchSensitivity,
        ShowSuggestions = ShowSuggestions,
        FileResultsInLauncher = FileResultsInLauncher,
        CompactBarCommands = [.. CompactBarCommands],
        FallbackCommandIds = [.. FallbackCommandIds],
        AppSearchScopes = [.. AppSearchScopes],
        ShowWindowsSettings = ShowWindowsSettings,
        ShowSystemActions = ShowSystemActions,
        ShowQuicklinksInLauncher = ShowQuicklinksInLauncher,
        ShowSnippetsInLauncher = ShowSnippetsInLauncher,
        ShowCalculatorInLauncher = ShowCalculatorInLauncher,
        HyperKeyEnabled = HyperKeyEnabled,
        HyperKeySource = HyperKeySource,
        HyperKeyIncludeShift = HyperKeyIncludeShift,
        CommandHotkeys = new Dictionary<string, string>(CommandHotkeys, StringComparer.OrdinalIgnoreCase),
        Clipboard = Clipboard.Clone(),
        Snippets = Snippets.Clone(),
        Quicklinks = Quicklinks.Clone(),
        Calculator = Calculator.Clone(),
        Emoji = Emoji.Clone(),
        FileSearch = FileSearch.Clone(),
        WindowManagement = WindowManagement.Clone(),
        SystemActions = SystemActions.Clone(),
        Notes = Notes.Clone(),
        Dictionary = Dictionary.Clone(),
        CustomCommands = CustomCommands.Clone(),
        MenuSearch = MenuSearch.Clone(),
        AI = AI.Clone(),
        Calendar = Calendar.Clone(),
        Widgets = Widgets.Clone(),
        Dictation = Dictation.Clone(),
        Extensions = Extensions.Clone(),
        CloudSync = CloudSync.Clone(),
    };

    private static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "system";
        var trimmed = language.Trim();
        if (trimmed.Equals("zh-cn", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh_cn", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh-hans", StringComparison.OrdinalIgnoreCase))
        {
            return "zh-Hans";
        }
        foreach (var supported in SupportedLanguages)
        {
            if (supported.Equals(trimmed, StringComparison.OrdinalIgnoreCase)) return supported;
        }
        return "system";
    }
}
