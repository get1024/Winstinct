using Spotright.Core.Launcher;
using Spotright.Core.Search;
using Spotright.Core.Settings;
using Spotright.Core.SystemActions;
using Spotright.Core.WindowManagement;
using Spotright.Services;

namespace Spotright.Launcher;

/// <summary>The only thing that says what an entry is; sections, priority and labels follow from it.</summary>
public enum EntryKind { Application, Command, WindowsSetting, WindowCommand, SystemAction }

public enum CommandId
{
    SearchFiles,
    ClipboardHistory,
    PasteSequentially,
    SearchSnippets,
    CreateSnippet,
    SearchQuicklinks,
    CreateQuicklink,
    SearchEmoji,
    CalculatorHistory,
    SwitchWindows,
    SwitchWindowsBackwards,
    WindowLayouts,
    WindowRooms,
    SearchMenuItems,
    ShowNotes,
    CreateNote,
    SearchNotes,
    DefineWord,
    SearchCustomCommands,
    CreateCustomCommand,
    RunShellCommand,
    UninstallApplications,
    WindowsAutomations,
    ExportBackup,
    ImportBackup,
    ImportRaycast,
    WelcomeGuide,
    CheckForUpdates,
    QuickAI,
    AIChat,
    QuickActions,
    FixGrammar,
    RewriteText,
    TranslateText,
    SummarizeText,
    McpServers,
    MySchedule,
    JoinNextMeeting,
    CreateEvent,
    OpenCamera,
    ManageWidgets,
    StartDictation,
    SearchExtensions,
    SyncNow,
    SupportSpotright,
    ReloadApplications,
    Settings,
    Quit,
    OpenInBrowser,
    OpenInEverything,
}

/// <summary>One launcher row's subject: an installed app, built-in command, window command, system action, or Windows setting.</summary>
public sealed class AppEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Subtitle { get; init; }
    public required EntryKind Kind { get; init; }
    public AppRecord? App { get; init; }
    public CommandId? Command { get; init; }
    public WindowsSettingsEntry? WindowsSetting { get; init; }
    public WindowCommandInfo? WindowCommand { get; init; }
    public SystemActionInfo? SystemAction { get; init; }
    /// <summary>A command's Segoe Fluent glyph and its tile tint.</summary>
    public string? Glyph { get; init; }
    public IconTint Tint { get; init; }
    /// <summary>A contextual row's payload, such as the URL Open in Browser opens.</summary>
    public string? Argument { get; init; }
    public SearchProfile Profile { get; init; } = SearchProfile.Unnamed;

    /// <summary>Favorites, ranking and aliases key on this.</summary>
    public string PreferenceKey => Id;

    /// <summary>Apps win the ties: a first-party app is never shadowed by a command named after it.</summary>
    public int RankPriority => Kind switch
    {
        EntryKind.Application => 4,
        EntryKind.Command => 3,
        _ => 2,
    };

    public string KindLabel => Kind switch
    {
        EntryKind.Application => L.Application,
        EntryKind.WindowsSetting => L.WindowsSetting,
        EntryKind.WindowCommand => L.WindowCommand,
        EntryKind.SystemAction => L.SystemAction,
        _ => L.Command,
    };
}

/// <summary>The thirteen command tile tints; palette values live in <see cref="UI.PaletteTheme"/>.</summary>
public enum IconTint { Red, Orange, Yellow, Green, Mint, Teal, Cyan, Blue, Indigo, Purple, Pink, Brown, Gray }

/// <summary>Built-in commands. Contextual and fallback rows are built per keystroke, never indexed.</summary>
public static class CommandCatalog
{
    public static IReadOnlyList<AppEntry> BuildAll() =>
    [
        Make(CommandId.SearchFiles, L.SearchFiles, "\uE721", IconTint.Blue, ["Search Files", "Everything", "find", "文件搜索"]),
        Make(CommandId.ClipboardHistory, L.ClipboardHistory, "\uE77F", IconTint.Indigo, ["Clipboard History", "clipboard", "paste", "copy", "剪贴板"]),
        Make(CommandId.PasteSequentially, L.PasteSequentially, "\uE8FD", IconTint.Cyan, ["Paste Sequentially", "queue paste", "顺序粘贴"]),
        Make(CommandId.SearchSnippets, L.SearchSnippets, "\uE8C1", IconTint.Purple, ["Search Snippets", "snippets", "text expansion", "文本片段"]),
        Make(CommandId.CreateSnippet, L.CreateSnippet, "\uE710", IconTint.Purple, ["Create Snippet", "new snippet", "新建片段"]),
        Make(CommandId.SearchQuicklinks, L.SearchQuicklinks, "\uE71B", IconTint.Teal, ["Search Quicklinks", "quicklinks", "bookmarks", "urls", "快捷链接"]),
        Make(CommandId.CreateQuicklink, L.CreateQuicklink, "\uE710", IconTint.Teal, ["Create Quicklink", "new quicklink", "新建链接"]),
        Make(CommandId.SearchEmoji, L.SearchEmoji, "\uE76E", IconTint.Yellow, ["Search Emoji & Symbols", "emoji", "symbols", "kaomoji", "表情", "符号"]),
        Make(CommandId.CalculatorHistory, L.CalculatorHistory, "\uE8EF", IconTint.Orange, ["Calculator History", "calculator", "math", "计算历史"]),

        // Wave 2 Power User Commands
        Make(CommandId.SwitchWindows, L.SwitchWindows, "\uE7C4", IconTint.Cyan, ["Switch Windows", "window switcher", "alt tab", "切换窗口"]),
        Make(CommandId.SwitchWindowsBackwards, L.SwitchWindowsBackwards, "\uE7C4", IconTint.Cyan, ["Switch Windows Backwards", "previous window", "反向切换窗口"]),
        Make(CommandId.WindowLayouts, L.WindowLayouts, "\uE737", IconTint.Cyan, ["Window Layouts", "save layout", "restore layout", "窗口布局"]),
        Make(CommandId.WindowRooms, L.WindowRooms, "\uE74C", IconTint.Indigo, ["Window Rooms", "switch room", "workspace", "工作空间"]),
        Make(CommandId.SearchMenuItems, L.SearchMenuItems, "\uE700", IconTint.Blue, ["Search App Menus", "menu items", "ribbon", "应用菜单"]),
        Make(CommandId.ShowNotes, L.ShowNotes, "\uE70B", IconTint.Yellow, ["Show Floating Notes", "quick notes", "scratchpad", "悬浮便签"]),
        Make(CommandId.CreateNote, L.CreateNote, "\uE70F", IconTint.Yellow, ["Create Quick Note", "new note", "新建便签"]),
        Make(CommandId.SearchNotes, L.SearchNotes, "\uE70B", IconTint.Yellow, ["Search Notes", "find note", "搜索便签"]),
        Make(CommandId.DefineWord, L.DefineWord, "\uE82D", IconTint.Green, ["Define Word", "dictionary", "thesaurus", "synonyms", "词典", "查词"]),
        Make(CommandId.SearchCustomCommands, L.SearchCustomCommands, "\uE756", IconTint.Orange, ["Custom Commands", "scripts", "shell commands", "自定义命令"]),
        Make(CommandId.CreateCustomCommand, L.CreateCustomCommand, "\uE710", IconTint.Orange, ["Create Custom Command", "new script", "新建命令"]),
        Make(CommandId.RunShellCommand, L.RunShellCommand, "\uE756", IconTint.Orange, ["Run Shell Command", "powershell", "terminal", "运行命令"]),
        Make(CommandId.UninstallApplications, L.UninstallApplications, "\uE74D", IconTint.Red, ["Uninstall Applications", "remove app", "clean leftovers", "卸载应用"]),
        Make(CommandId.WindowsAutomations, L.WindowsAutomations, "\uE945", IconTint.Mint, ["Windows Automations", "scheduled tasks", "scripts", "自动化"]),
        Make(CommandId.ExportBackup, L.ExportBackup, "\uEDE1", IconTint.Teal, ["Export Backup", "backup spotright", "导出备份"]),
        Make(CommandId.ImportBackup, L.ImportBackup, "\uE8B5", IconTint.Teal, ["Import Backup", "restore backup", "导入备份"]),
        Make(CommandId.ImportRaycast, L.ImportRaycast, "\uE8B5", IconTint.Pink, ["Import from Raycast", "rayconfig", "导入配置"]),
        Make(CommandId.WelcomeGuide, L.WelcomeGuide, "\uE8F2", IconTint.Blue, ["Welcome Guide", "onboarding", "getting started", "新手引导"]),
        Make(CommandId.CheckForUpdates, L.CheckForUpdates, "\uE895", IconTint.Green, ["Check for Updates", "update spotright", "检查更新"]),

        // Wave 3 AI, MCP, Calendar, Camera, Widgets, Dictation, Extensions & Sync Commands
        Make(CommandId.QuickAI, L.QuickAI, "\uE99A", IconTint.Purple, ["Quick AI", "ask ai", "llm", "gpt", "claude", "gemini", "快捷 AI", "提问"]),
        Make(CommandId.AIChat, L.AIChat, "\uE8BD", IconTint.Purple, ["AI Chat", "chat window", "assistant", "AI 对话", "聊天"]),
        Make(CommandId.QuickActions, L.QuickActions, "\uE945", IconTint.Pink, ["AI Quick Actions", "text actions", "划词操作", "快捷操作"]),
        Make(CommandId.FixGrammar, L.FixGrammar, "\uE70F", IconTint.Pink, ["Fix Grammar", "proofread", "spelling", "修正语法", "纠错"]),
        Make(CommandId.RewriteText, L.RewriteText, "\uE8AC", IconTint.Pink, ["Rewrite", "polish", "rephrase", "改写润色"]),
        Make(CommandId.TranslateText, L.TranslateText, "\uE8C1", IconTint.Blue, ["Translate", "translation", "AI 翻译", "翻译"]),
        Make(CommandId.SummarizeText, L.SummarizeText, "\uE8FD", IconTint.Indigo, ["Summarize", "tldr", "summary", "总结摘要"]),
        Make(CommandId.McpServers, L.McpServers, "\uE968", IconTint.Indigo, ["MCP Servers", "model context protocol", "tools", "MCP 工具"]),
        Make(CommandId.MySchedule, L.MySchedule, "\uE787", IconTint.Mint, ["My Schedule", "calendar", "meetings", "agenda", "日程", "日历", "会议"]),
        Make(CommandId.JoinNextMeeting, L.JoinNextMeeting, "\uE714", IconTint.Green, ["Join Next Meeting", "zoom", "teams", "meet", "入会", "加入会议"]),
        Make(CommandId.CreateEvent, L.CreateEvent, "\uE710", IconTint.Mint, ["Create Calendar Event", "new meeting", "新建日程"]),
        Make(CommandId.OpenCamera, L.OpenCamera, "\uE722", IconTint.Teal, ["Open Camera", "webcam", "mirror", "photo", "相机", "摄像头"]),
        Make(CommandId.ManageWidgets, L.ManageWidgets, "\uE80A", IconTint.Cyan, ["Manage Widgets", "dashboard", "weather", "clocks", "小组件", "仪表盘"]),
        Make(CommandId.StartDictation, L.StartDictation, "\uE720", IconTint.Red, ["Start Local Dictation", "voice typing", "speech to text", "语音听写", "听写"]),
        Make(CommandId.SearchExtensions, L.SearchExtensions, "\uEA86", IconTint.Orange, ["Extensions", "plugins", "add-ons", "插件", "扩展"]),
        Make(CommandId.SyncNow, L.SyncNow, "\uE753", IconTint.Cyan, ["Cloud Sync Now", "e2ee sync", "onedrive", "webdav", "云同步"]),
        Make(CommandId.SupportSpotright, L.SupportSpotright, "\uEB51", IconTint.Pink, ["Support Spotright", "sponsor", "star github", "支持项目"]),

        Make(CommandId.ReloadApplications, L.ReloadApplications, "\uE72C", IconTint.Gray, ["Reload Applications", "refresh apps", "重新载入"]),
        Make(CommandId.Settings, L.SpotrightSettings, "\uE713", IconTint.Gray, ["Spotright Settings", "preferences", "settings", "设置"]),
        Make(CommandId.Quit, L.QuitSpotright, "\uE7E8", IconTint.Red, ["Quit Spotright", "exit", "退出"]),
    ];

    public static IReadOnlyList<AppEntry> All => BuildAll();

    /// <summary>
    /// Returns the Settings tab ID that owns <paramref name="id"/>, so its alias, global hotkey,
    /// and launcher visibility live inside that feature's own Settings page. Returns <see langword="null"/>
    /// for standalone/general commands listed under Settings › Built-in Commands.
    /// </summary>
    public static string? OwnerTab(CommandId id) => id switch
    {
        CommandId.ClipboardHistory or CommandId.PasteSequentially => "clipboard",
        CommandId.SearchSnippets or CommandId.CreateSnippet => "snippets",
        CommandId.SearchQuicklinks or CommandId.CreateQuicklink => "quicklinks",
        CommandId.CalculatorHistory => "calculator",
        CommandId.SearchEmoji => "emoji",
        CommandId.SearchFiles => "file-search",
        CommandId.WindowLayouts or CommandId.WindowRooms
            or CommandId.SwitchWindows or CommandId.SwitchWindowsBackwards => "window-management",
        CommandId.SearchMenuItems => "system-actions",
        CommandId.ShowNotes or CommandId.CreateNote or CommandId.SearchNotes => "floating-notes",
        CommandId.DefineWord => "dictionary",
        CommandId.SearchCustomCommands or CommandId.CreateCustomCommand
            or CommandId.RunShellCommand or CommandId.WindowsAutomations => "custom-commands",
        CommandId.QuickAI or CommandId.AIChat or CommandId.McpServers
            or CommandId.QuickActions or CommandId.FixGrammar or CommandId.RewriteText
            or CommandId.TranslateText or CommandId.SummarizeText => "ai-mcp",
        CommandId.MySchedule or CommandId.JoinNextMeeting or CommandId.CreateEvent
            or CommandId.OpenCamera or CommandId.ManageWidgets
            or CommandId.StartDictation or CommandId.SearchExtensions => "calendar-widgets",
        CommandId.ExportBackup or CommandId.ImportBackup
            or CommandId.ImportRaycast or CommandId.SyncNow => "backup-sync",
        _ => null,
    };

    /// <summary>Returns catalog entries for the exact <paramref name="ids"/> in caller-specified order.</summary>
    public static IReadOnlyList<AppEntry> EntriesFor(params CommandId[] ids)
    {
        var byId = BuildAll()
            .Where(e => e.Command.HasValue)
            .ToDictionary(e => e.Command!.Value);
        var list = new List<AppEntry>(ids.Length);
        foreach (var id in ids)
        {
            if (byId.TryGetValue(id, out var entry)) list.Add(entry);
        }
        return list;
    }

    /// <summary>Returns all built-in commands owned by <paramref name="tabId"/>.</summary>
    public static IReadOnlyList<AppEntry> EntriesForOwner(string tabId) =>
        BuildAll()
            .Where(e => e.Command is { } cmd && string.Equals(OwnerTab(cmd), tabId, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>Returns standalone built-in commands that do not belong to a dedicated feature settings page.</summary>
    public static IReadOnlyList<AppEntry> UnownedBuiltInEntries() =>
        BuildAll()
            .Where(e => e.Command is { } cmd && OwnerTab(cmd) is null)
            .ToList();

    /// <summary>A built-in command keeps its English source as an alternate title, so it is found in every language.</summary>
    private static AppEntry Make(CommandId id, string name, string glyph, IconTint tint, string[] keywords) => new()
    {
        Id = "command:" + id,
        Name = name,
        Kind = EntryKind.Command,
        Command = id,
        Glyph = glyph,
        Tint = tint,
        Profile = EntryNaming.Profile(new EntryNaming.Sources(name)
        {
            AlternateTitles = [keywords[0]],
            Keywords = keywords,
        }),
    };

    public static AppEntry OpenInBrowser(Uri url) => new()
    {
        Id = "contextual:browser",
        Name = L.OpenInBrowser,
        Subtitle = url.ToString(),
        Kind = EntryKind.Command,
        Command = CommandId.OpenInBrowser,
        Glyph = "\uE774",
        Tint = IconTint.Blue,
        Argument = url.ToString(),
    };

    public static AppEntry SearchFilesFallback(string query) => new()
    {
        Id = "fallback:searchFiles",
        Name = L.SearchFiles,
        Kind = EntryKind.Command,
        Command = CommandId.SearchFiles,
        Glyph = "\uE721",
        Tint = IconTint.Blue,
        Argument = query,
    };

    public static AppEntry OpenInEverythingFallback(string query) => new()
    {
        Id = "fallback:everything",
        Name = L.OpenInEverything,
        Kind = EntryKind.Command,
        Command = CommandId.OpenInEverything,
        Glyph = "\uE8B7",
        Tint = IconTint.Orange,
        Argument = query,
    };

    public static AppEntry DefineWordFallback(string query) => new()
    {
        Id = "fallback:define",
        Name = L.DefineWord,
        Subtitle = query,
        Kind = EntryKind.Command,
        Command = CommandId.DefineWord,
        Glyph = "\uE82D",
        Tint = IconTint.Green,
        Argument = query,
    };

    public static AppEntry RunShellFallback(string query) => new()
    {
        Id = "fallback:shell",
        Name = L.RunShellCommand,
        Subtitle = query,
        Kind = EntryKind.Command,
        Command = CommandId.RunShellCommand,
        Glyph = "\uE756",
        Tint = IconTint.Orange,
        Argument = query,
    };

    public static AppEntry QuickAIFallback(string query) => new()
    {
        Id = "fallback:quickAi",
        Name = L.QuickAI,
        Subtitle = query,
        Kind = EntryKind.Command,
        Command = CommandId.QuickAI,
        Glyph = "\uE99A",
        Tint = IconTint.Purple,
        Argument = query,
    };

    public static AppEntry FromApp(AppRecord app) => new()
    {
        Id = app.Id,
        Name = app.Name,
        Kind = EntryKind.Application,
        App = app,
        Profile = EntryNaming.Profile(new EntryNaming.Sources(app.Name)
        {
            AlternateTitles = app.AlternateTitles,
            Keywords = app.Keywords,
        }),
    };

    public static AppEntry FromWindowsSetting(WindowsSettingsEntry entry) => new()
    {
        Id = entry.EntryId,
        Name = L.IsChinese ? entry.ChineseName : entry.Name,
        Subtitle = L.IsChinese ? entry.Name : entry.Category.ToString(),
        Kind = EntryKind.WindowsSetting,
        WindowsSetting = entry,
        Glyph = entry.IconGlyph,
        Tint = entry.Category switch
        {
            WindowsSettingsCategory.NetworkAndInternet => IconTint.Blue,
            WindowsSettingsCategory.BluetoothAndDevices => IconTint.Indigo,
            WindowsSettingsCategory.Personalization => IconTint.Pink,
            WindowsSettingsCategory.PrivacyAndSecurity => IconTint.Green,
            WindowsSettingsCategory.WindowsUpdate => IconTint.Cyan,
            WindowsSettingsCategory.SystemTools => IconTint.Orange,
            _ => IconTint.Gray,
        },
        Profile = WindowsSettingsCatalog.ProfileFor(entry),
    };

    public static AppEntry FromWindowCommand(WindowCommandInfo info) => new()
    {
        Id = info.EntryId,
        Name = L.IsChinese ? info.ChineseName : info.Name,
        Subtitle = L.IsChinese ? info.Name : info.Category.ToString(),
        Kind = EntryKind.WindowCommand,
        WindowCommand = info,
        Glyph = info.Glyph,
        Tint = IconTint.Cyan,
        Profile = info.SearchProfile,
    };

    public static AppEntry FromSystemAction(SystemActionInfo info) => new()
    {
        Id = info.EntryId,
        Name = L.IsChinese ? info.ChineseName : info.Name,
        Subtitle = L.IsChinese ? info.Name : info.Category.ToString(),
        Kind = EntryKind.SystemAction,
        SystemAction = info,
        Glyph = info.Glyph,
        Tint = info.Category switch
        {
            SystemActionCategory.Power => IconTint.Red,
            SystemActionCategory.Audio => IconTint.Indigo,
            SystemActionCategory.Media => IconTint.Pink,
            _ => IconTint.Mint,
        },
        Profile = info.Profile,
    };
}
