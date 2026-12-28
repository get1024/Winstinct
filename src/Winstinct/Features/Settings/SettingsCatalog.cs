using Winstinct.Core.Launcher;
using Winstinct.Core.Search;
using Winstinct.Launcher;

namespace Winstinct.Features.Settings;

public enum SettingsGroup
{
    General,
    Launcher,
    Features,
    System,
}

public sealed record SettingsTabItem(
    string Id,
    SettingsGroup Group,
    string TitleEn,
    string TitleZh,
    string SubtitleEn,
    string SubtitleZh,
    string Glyph,
    IconTint Tint,
    int? RoadmapWave,
    string[] Keywords)
{
    public string Title => L.T(TitleEn, TitleZh);
    public string Subtitle => L.T(SubtitleEn, SubtitleZh);

    public SearchProfile BuildSearchProfile() => EntryNaming.Profile(new EntryNaming.Sources(TitleEn)
    {
        AlternateTitles = [TitleZh, SubtitleEn, SubtitleZh],
        Keywords = Keywords,
    });
}

/// <summary>
/// Authoritative catalog of all 24 Settings sidebar tabs across 4 sections, with bilingual titles
/// and rich search keywords powering live fuzzy + Pinyin settings search.
/// </summary>
public static class SettingsCatalog
{
    public static string GroupTitle(SettingsGroup group) => group switch
    {
        SettingsGroup.General => L.T("General", "通用"),
        SettingsGroup.Launcher => L.T("Launcher", "启动器"),
        SettingsGroup.Features => L.T("Features", "功能"),
        _ => L.T("System", "系统"),
    };

    public static readonly IReadOnlyList<SettingsTabItem> AllTabs =
    [
        // 1. General (3 tabs)
        new("general", SettingsGroup.General,
            "General", "通用",
            "Global shortcut, language, startup, pop-to-root, and window behavior",
            "全局快捷键、语言、开机启动、重置返回与窗口行为",
            "\uE713", IconTint.Gray, null,
            ["hotkey", "shortcut", "language", "locale", "chinese", "english", "login", "startup", "tray", "updates", "pop to root", "escape", "follow cursor", "draggable", "语言", "开机启动", "托盘", "快捷键"]),
        new("appearance", SettingsGroup.General,
            "Appearance", "外观",
            "Dark and Light themes, Liquid Glass optics, window mode, and sizing",
            "深色与浅色主题、液态玻璃光学效果、窗口模式与界面尺寸",
            "\uE790", IconTint.Pink, null,
            ["theme", "dark", "light", "system", "liquid glass", "blur", "refraction", "compact", "expanded", "size", "animations", "主题", "外观", "深色", "浅色", "液态玻璃", "紧凑"]),
        new("hotkeys", SettingsGroup.General,
            "HotKeys & Hyper Key", "快捷键与 Hyper 键",
            "Global triggers, Caps Lock Hyper Key chord synthesis, and bound shortcuts",
            "全局触发器、Caps Lock Hyper 键合成与已绑定快捷键总览",
            "\uE765", IconTint.Indigo, null,
            ["hotkeys", "shortcuts", "hyper key", "caps lock", "right alt", "right ctrl", "shift", "bindings", "conflicts", "快捷键", "热键"]),

        // 2. Launcher (4 tabs)
        new("launcher-overview", SettingsGroup.Launcher,
            "Overview & Fallbacks", "总览与回退",
            "Search sensitivity, inline sources, fallback ordering, and ranking",
            "搜索灵敏度、内联结果源、回退命令排序与学习排序",
            "\uE721", IconTint.Blue, null,
            ["launcher", "search", "sensitivity", "suggestions", "fallbacks", "scopes", "folders", "ranking", "reset", "启动器", "回退", "灵敏度", "排序"]),
        new("applications", SettingsGroup.Launcher,
            "Applications", "应用程序",
            "Assign aliases, direct global hotkeys, and search visibility per application",
            "为每个应用配置别名、全局快捷键与搜索可见性",
            "\uE71D", IconTint.Blue, null,
            ["apps", "applications", "alias", "hide", "visibility", "shortcut", "programs", "应用", "程序", "别名", "隐藏"]),
        new("windows-settings", SettingsGroup.Launcher,
            "Windows Settings", "Windows 设置",
            "Quick-jump ms-settings and Control Panel panes with aliases and shortcuts",
            "快速跳转 Windows 系统设置与控制面板项的别名与快捷键",
            "\uE713", IconTint.Cyan, null,
            ["windows settings", "ms-settings", "control panel", "system settings", "display", "bluetooth", "wifi", "系统设置", "控制面板"]),
        new("commands", SettingsGroup.Launcher,
            "Commands", "内置命令",
            "General standalone commands (feature commands live inside each feature's own page)",
            "通用独立命令（剪贴板、表情、AI 等专属命令快捷键已归类至各自功能页）",
            "\uE756", IconTint.Purple, null,
            ["commands", "built-in", "alias", "hotkey", "visibility", "命令", "内置"]),

        // 3. Features (13 tabs: all 13 live!)
        new("clipboard", SettingsGroup.Features,
            "Clipboard History", "剪贴板历史",
            "History retention, image OCR indexing, default paste behavior, and excluded apps",
            "保留期限、图片 OCR 索引、默认粘贴操作与隐私排除应用",
            "\uE77F", IconTint.Indigo, null,
            ["clipboard", "history", "paste", "copy", "ocr", "retention", "excluded", "password", "sequential", "剪贴板", "粘贴", "排除"]),
        new("snippets", SettingsGroup.Features,
            "Snippets", "文本片段",
            "Dynamic template placeholders, Markdown folder, and global keyword auto-expansion",
            "动态模板占位符、Markdown 存储目录与全局关键词自动展开",
            "\uE8C1", IconTint.Purple, null,
            ["snippets", "text expansion", "auto expand", "keyword", "template", "markdown", "folder", "hook", "片段", "自动展开", "模板"]),
        new("quicklinks", SettingsGroup.Features,
            "Quicklinks", "快捷链接",
            "Parameterized URL and path templates, browser handoff, and deletion prompts",
            "参数化网址与本地路径模板、新窗口打开与删除确认",
            "\uE71B", IconTint.Teal, null,
            ["quicklinks", "urls", "bookmarks", "web", "arguments", "selected text", "快捷链接", "书签"]),
        new("calculator", SettingsGroup.Features,
            "Calculator", "计算器",
            "Inline math, unit conversions, number formatting, timezones, and live currency rates",
            "内联数学计算、单位换算、数字格式、时区与实时汇率",
            "\uE8EF", IconTint.Orange, null,
            ["calculator", "math", "units", "currency", "exchange", "frankfurter", "number format", "timezone", "color", "计算器", "汇率", "单位"]),
        new("emoji", SettingsGroup.Features,
            "Emoji & Symbols", "表情与符号",
            "Skin tone preference, grid density, and bilingual Unicode search",
            "默认肤色、网格列数与中英双语表情符号检索",
            "\uE76E", IconTint.Yellow, null,
            ["emoji", "symbols", "skin tone", "grid", "columns", "kaomoji", "表情", "符号", "肤色"]),
        new("file-search", SettingsGroup.Features,
            "File Search", "文件搜索",
            "Everything IPC service integration, hidden files, and noise ignore patterns",
            "Everything IPC 索引服务状态、隐藏文件与目录忽略规则",
            "\uE8B7", IconTint.Blue, null,
            ["files", "everything", "ntfs", "hidden", "ignore", "node_modules", "search", "文件搜索", "忽略"]),
        new("window-management", SettingsGroup.Features,
            "Window Management", "窗口管理",
            "Multi-monitor tiling, snapping, saved layouts, rooms, and window switcher",
            "多显示器分屏吸附、布局预设、工作空间与窗口切换器",
            "\uE737", IconTint.Cyan, null,
            ["window", "tiling", "snap", "layouts", "rooms", "switcher", "gap", "cycling", "fancyzones", "rectangle", "magnet", "spectacle", "窗口管理", "分屏", "布局", "工作空间"]),
        new("system-actions", SettingsGroup.Features,
            "System Actions", "系统操作",
            "Audio volume HUD, power actions, theme toggle, Bluetooth, and drive eject",
            "音量与麦克风 HUD、电源操作、主题切换、蓝牙与磁盘弹出",
            "\uE7E8", IconTint.Red, null,
            ["system", "actions", "volume", "sleep", "lock", "shutdown", "bluetooth", "hud", "confirm", "menu search", "系统操作", "音量", "关机", "蓝牙"]),
        new("floating-notes", SettingsGroup.Features,
            "Floating Notes", "悬浮便签",
            "Always-on-top Markdown scratchpad notes with instant switcher",
            "置顶 Markdown 悬浮便签与快速切换",
            "\uE70B", IconTint.Yellow, null,
            ["notes", "markdown", "scratchpad", "floating", "always on top", "formatting", "便签", "笔记", "置顶"]),
        new("dictionary", SettingsGroup.Features,
            "Dictionary", "词典",
            "Offline English/Chinese definitions, synonyms, and phonetic lookup",
            "离线中英词典释义、同义词与音标查询",
            "\uE82D", IconTint.Green, null,
            ["dictionary", "define", "thesaurus", "words", "synonyms", "sqlite", "pack", "词典", "同义词", "释义"]),
        new("custom-commands", SettingsGroup.Features,
            "Custom Commands", "自定义命令",
            "Script commands with ConPTY streaming output, inline args, and Windows Automations",
            "支持 ConPTY 实时输出流、内联参数的脚本命令与自动化",
            "\uE756", IconTint.Orange, null,
            ["custom", "scripts", "shell", "powershell", "cmd", "wsl", "conpty", "automations", "自定义命令", "脚本", "自动化"]),
        new("ai-mcp", SettingsGroup.Features,
            "AI & MCP", "AI 与 MCP",
            "Quick AI, multi-provider chat, Quick Actions diff panel, and MCP tool servers",
            "快捷 AI、多模型对话、划词快捷操作与 MCP 工具协议",
            "\uE99A", IconTint.Purple, null,
            ["ai", "chat", "llm", "mcp", "quick actions", "providers", "openai", "anthropic", "gemini", "ollama", "api key", "tokens", "trust", "人工智能", "大模型", "翻译"]),
        new("calendar-widgets", SettingsGroup.Features,
            "Calendar & Widgets", "日历、小组件与扩展",
            "Meeting agenda, camera mirror, 12-track Liquid Glass widgets, local dictation, and extensions",
            "日程会议、相机预览、12 栏液态玻璃小组件、本地语音听写与扩展插件",
            "\uE787", IconTint.Mint, null,
            ["calendar", "meetings", "widgets", "weather", "clocks", "flight", "media", "camera", "dictation", "voice", "speech", "whisper", "extensions", "plugins", "日历", "小组件", "相机", "听写", "扩展"]),

        // 4. System (4 tabs)
        new("permissions", SettingsGroup.System,
            "Permissions & Status", "权限与状态",
            "Live health checks for Everything, hotkeys, clipboard, hooks, and UIPI elevation",
            "Everything 索引、热键、剪贴板、键盘钩子与权限状态诊断",
            "\uE72E", IconTint.Green, null,
            ["permissions", "status", "health", "diagnostics", "uipi", "admin", "everything", "hook", "权限", "状态", "诊断"]),
        new("backup-sync", SettingsGroup.System,
            "Backup & Sync", "备份与同步",
            "Portable .winstinct backups, .rayconfig migration, and E2EE Cloud Sync",
            "便携 .winstinct 备份、配置迁移与端到端加密云同步",
            "\uE753", IconTint.Cyan, null,
            ["backup", "export", "import", "sync", "cloud", "e2ee", "passphrase", "onedrive", "webdav", "rayconfig", "备份", "同步", "导出", "加密"]),
        new("advanced", SettingsGroup.System,
            "Advanced", "高级",
            "Direct settings.json access, live schema diagnostics, and data directory tools",
            "直接管理 settings.json、实时校验诊断与本地数据目录",
            "\uE943", IconTint.Gray, null,
            ["advanced", "settings.json", "json", "diagnostics", "reload", "data folder", "reset", "高级", "配置文件"]),
        new("about", SettingsGroup.System,
            "About Winstinct", "关于 Winstinct",
            "Version, AGPL-3.0 open-source license, GitHub repository, and SignPath signing policy",
            "版本信息、AGPL-3.0 开源协议、GitHub 仓库与 SignPath 签名政策",
            "\uE946", IconTint.Blue, null,
            ["about", "version", "license", "agpl", "github", "signpath", "privacy", "code signing", "关于", "版本", "签名"]),
    ];

    public static SettingsTabItem FindById(string? id) =>
        AllTabs.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ?? AllTabs[0];

    public static IReadOnlyList<SettingsTabItem> Filter(string? rawQuery)
    {
        var trimmed = rawQuery?.Trim() ?? "";
        if (trimmed.Length == 0) return AllTabs;

        var query = new LauncherOrder.Query(trimmed);
        var ranked = LauncherOrder.Ranked(
            AllTabs,
            query,
            SearchSensitivity.Low,
            AllTabs.Count,
            t => t.BuildSearchProfile(),
            t => new LauncherOrder.Signals(null, LauncherUsage.Unused, 1, t.Title));

        var seen = ranked.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folded = SearchNormalization.Fold(trimmed);
        foreach (var tab in AllTabs)
        {
            if (seen.Contains(tab.Id)) continue;
            if (SearchNormalization.Fold(tab.TitleEn).Contains(folded, StringComparison.Ordinal)
                || SearchNormalization.Fold(tab.TitleZh).Contains(folded, StringComparison.Ordinal)
                || SearchNormalization.Fold(tab.SubtitleEn).Contains(folded, StringComparison.Ordinal)
                || SearchNormalization.Fold(tab.SubtitleZh).Contains(folded, StringComparison.Ordinal)
                || tab.Keywords.Any(k => SearchNormalization.Fold(k).Contains(folded, StringComparison.Ordinal)))
            {
                ranked.Add(tab);
            }
        }
        return ranked;
    }
}
