using System.Security.Principal;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Winstinct.Core.AI;
using Winstinct.Core.Calendar;
using Winstinct.Core.CloudSync;
using Winstinct.Core.CustomCommands;
using Winstinct.Core.Dictation;
using Winstinct.Core.Dictionary;
using Winstinct.Core.Emoji;
using Winstinct.Core.MCP;
using Winstinct.Core.Search;
using Winstinct.Core.Settings;
using Winstinct.Core.Updates;
using Winstinct.Core.Widgets;
using Winstinct.Core.WindowManagement;
using Winstinct.Features.CloudSync;
using Winstinct.Features.Updates;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;
using Winstinct.UI.LiquidGlass;
using Path = System.IO.Path;

namespace Winstinct.Features.Settings;

/// <summary>
/// Constructs live, theme-aware Settings panes for all 24 tabs across General, Launcher,
/// Features, and System sections. Every tab mutates <see cref="AppCore.Settings"/>,
/// <see cref="AppCore.Customization"/>, DPAPI <see cref="SecretVault"/>, and feature stores
/// atomically with immediate live effect.
/// </summary>
internal sealed class SettingsPaneBuilder(
    AppCore core,
    Func<PaletteTheme> getTheme,
    Action<Action<WinstinctSettings>, string?> mutateSettings,
    Action<string, bool> showToast,
    Action refreshCurrentPane,
    Action rebuildChrome)
{
    private PaletteTheme Theme => getTheme();

    public IReadOnlyList<Control> Build(string tabId) => tabId switch
    {
        "general" => BuildGeneral(),
        "appearance" => BuildAppearance(),
        "hotkeys" => BuildHotKeys(),
        "launcher-overview" => BuildLauncherOverview(),
        "applications" => BuildLauncherTable(
            core.Index.Applications,
            L.T("Filter applications…", "筛选应用程序…"),
            L.T("No applications match this filter.", "没有匹配的应用程序。"),
            showAppIcons: true),
        "windows-settings" => BuildLauncherTable(
            core.Index.WindowsSettings,
            L.T("Filter Windows settings…", "筛选 Windows 设置…"),
            L.T("No Windows settings match this filter.", "没有匹配的 Windows 设置项。"),
            showAppIcons: false),
        "commands" => BuildStandaloneCommands(),
        "clipboard" => BuildClipboard(),
        "snippets" => BuildSnippets(),
        "quicklinks" => BuildQuicklinks(),
        "calculator" => BuildCalculator(),
        "emoji" => BuildEmoji(),
        "file-search" => BuildFileSearch(),
        "window-management" => BuildWindowManagement(),
        "system-actions" => BuildSystemActions(),
        "floating-notes" => BuildFloatingNotes(),
        "dictionary" => BuildDictionary(),
        "custom-commands" => BuildCustomCommands(),
        "ai-mcp" => BuildAiMcp(),
        "calendar-widgets" => BuildCalendarWidgets(),
        "permissions" => BuildPermissions(),
        "backup-sync" => BuildBackupSync(),
        "advanced" => BuildAdvanced(),
        "about" => BuildAbout(),
        _ => BuildGeneral(),
    };

    // ==================== 1. General ====================

    private IReadOnlyList<Control> BuildGeneral()
    {
        var s = core.Settings;
        var theme = Theme;

        var mainHotkey = BuildMainHotkeyRecorder(theme, chord => L.T($"Hotkey updated to {chord}", $"快捷键已更新为 {chord}"));

        var langOptions = new (string Value, string Label)[]
        {
            ("system", L.T("System Default", "跟随系统")),
            ("en", "English"),
            ("zh-Hans", "简体中文"),
            ("ja", "日本語"),
            ("ko", "한국어"),
            ("de", "Deutsch"),
            ("es", "Español"),
            ("fr", "Français"),
            ("pt", "Português"),
            ("ru", "Русский"),
        };

        var popOptions = new (int Value, string Label)[]
        {
            (0, L.T("Immediately", "立即重置")),
            (5, L.T("5 seconds", "5 秒")),
            (15, L.T("15 seconds", "15 秒")),
            (30, L.T("30 seconds", "30 秒")),
            (60, L.T("1 minute", "1 分钟")),
            (90, L.T("90 seconds", "90 秒")),
            (300, L.T("5 minutes", "5 分钟")),
        };
        if (!popOptions.Any(p => p.Value == s.PopToRootSeconds))
        {
            popOptions = [.. popOptions, (s.PopToRootSeconds, $"{s.PopToRootSeconds}s")];
        }

        var escapeOptions = new (EscapeBehavior Value, string Label)[]
        {
            (EscapeBehavior.ClearThenBackThenCollapseThenHide, L.T("Step back gradually", "逐级清空并返回")),
            (EscapeBehavior.CloseAndPopToRoot, L.T("Close and reset immediately", "立即隐藏并重置")),
        };

        return
        [
            SettingsUiKit.Section(
                L.T("Startup & Activation", "启动与唤醒"),
                L.T("Control how Winstinct opens and lives in the background.", "控制 Winstinct 的唤醒方式与后台驻留行为。"),
                [
                    SettingsUiKit.Row(
                        L.T("Winstinct Hotkey", "唤起快捷键"),
                        L.T("Global shortcut to summon or dismiss the command palette.", "用于随时呼出或隐藏命令面板的全局快捷键。"),
                        mainHotkey,
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Language", "界面语言"),
                        L.T("Display language for commands, menus, and settings.", "用于命令、菜单和设置界面的显示语言。"),
                        langOptions,
                        s.Language,
                        val =>
                        {
                            mutateSettings(next => next.Language = val, L.T("Language updated", "界面语言已更新"));
                            rebuildChrome();
                        },
                        theme,
                        width: 190),
                    SettingsUiKit.ToggleRow(
                        L.T("Launch at Login", "开机自动启动"),
                        L.T("Start Winstinct silently in the tray when you sign in to Windows.", "登录 Windows 时静默启动到系统托盘。"),
                        s.LaunchAtLogin,
                        val => mutateSettings(next => next.LaunchAtLogin = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show System Tray Icon", "显示系统托盘图标"),
                        L.T("Keep a quick-access Winstinct icon in the Windows notification area.", "在 Windows 通知区域保留快捷托盘图标。"),
                        s.ShowTrayIcon,
                        val => mutateSettings(next => next.ShowTrayIcon = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Check for Updates Automatically", "自动检查更新"),
                        L.T("Periodically check GitHub Releases for signed Winstinct updates.", "定期检查 GitHub Releases 的签名更新。"),
                        s.CheckForUpdates,
                        val => mutateSettings(next => next.CheckForUpdates = val, null),
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Window & Navigation Behavior", "窗口与导航行为"),
                null,
                [
                    SettingsUiKit.ComboRow(
                        L.T("Pop to Root Search", "自动返回根搜索"),
                        L.T("Reset back to root search after the palette stays hidden for this duration.", "命令面板隐藏超过设定时间后自动回到主搜索。"),
                        popOptions,
                        s.PopToRootSeconds,
                        val => mutateSettings(next => next.PopToRootSeconds = val, null),
                        theme,
                        width: 190),
                    SettingsUiKit.ComboRow(
                        L.T("Escape Key Behavior", "Escape 键行为"),
                        L.T("Choose whether Esc clears query / steps back or closes immediately.", "选择按 Esc 时逐级返回还是直接关闭面板。"),
                        escapeOptions,
                        s.EscapeBehavior,
                        val => mutateSettings(next => next.EscapeBehavior = val, null),
                        theme,
                        width: 225),
                    SettingsUiKit.ToggleRow(
                        L.T("Follow Active Cursor Monitor", "跟随鼠标所在显示器"),
                        L.T("Summon Winstinct on the monitor currently under your mouse pointer.", "在当前鼠标所在的显示器居中唤起命令面板。"),
                        s.FollowCursor,
                        val => mutateSettings(next => next.FollowCursor = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Allow Dragging Palette", "允许拖动面板"),
                        L.T("Drag the empty header space to reposition the floating palette.", "拖动顶部搜索栏空白区域以移动命令面板位置。"),
                        s.Draggable,
                        val => mutateSettings(next => next.Draggable = val, null),
                        theme),
                ],
                theme),
        ];
    }

    // ==================== 2. Appearance ====================

    private IReadOnlyList<Control> BuildAppearance()
    {
        var s = core.Settings;
        var theme = Theme;

        var themeOptions = new (ThemeMode Value, string Label)[]
        {
            (ThemeMode.System, L.T("Follow Windows", "跟随 Windows")),
            (ThemeMode.Dark, L.T("Dark Glass", "深色玻璃")),
            (ThemeMode.Light, L.T("Light Glass", "浅色玻璃")),
        };

        var sizeOptions = new (InterfaceSize Value, string Label)[]
        {
            (InterfaceSize.Standard, L.T("Standard (750×475)", "标准 (750×475)")),
            (InterfaceSize.Large, L.T("Large", "较大")),
            (InterfaceSize.Larger, L.T("Larger", "超大")),
        };

        var modeOptions = new (WindowMode Value, string Label)[]
        {
            (WindowMode.Compact, L.T("Compact Bar (expands on query)", "紧凑栏（输入时展开）")),
            (WindowMode.Expanded, L.T("Always Expanded", "始终展开")),
        };

        var glassOptions = new (LiquidGlassIntensity Value, string Label)[]
        {
            (LiquidGlassIntensity.Regular, L.T("Regular (Full Snell Refraction)", "标准（完整光学折射）")),
            (LiquidGlassIntensity.Subtle, L.T("Subtle (Lighter Dispersion)", "柔和（轻微色散）")),
            (LiquidGlassIntensity.Reduced, L.T("Reduced (High-Contrast Frost)", "减弱（高对比磨砂）")),
        };

        // Genuine interactive Liquid Glass preview over a luminous studio backdrop.
        var previewHost = BuildOpticalPreviewCard(s.LiquidGlassIntensity, theme);

        return
        [
            SettingsUiKit.Section(L.T("Live Optical Preview", "实时光学预览"), null, [previewHost], theme),
            SettingsUiKit.Section(
                L.T("Theme & Material", "主题与材质"),
                L.T("Tune Winstinct's SkSL Liquid Glass renderer and window presentation.", "调整 Winstinct 的 SkSL 液态玻璃渲染与窗口样式。"),
                [
                    SettingsUiKit.ComboRow(
                        L.T("Theme Mode", "主题外观"),
                        L.T("Switch immediately between Windows system appearance, Dark Glass, or Light Glass.", "在跟随系统、深色玻璃与浅色玻璃之间实时切换。"),
                        themeOptions,
                        s.ThemeMode,
                        val =>
                        {
                            mutateSettings(next => next.ThemeMode = val, null);
                            rebuildChrome();
                        },
                        theme,
                        width: 195),
                    SettingsUiKit.ComboRow(
                        L.T("Liquid Glass Intensity", "液态玻璃强度"),
                        L.T("Controls Snell edge refraction, chromatic dispersion, and translucent depth.", "控制边缘折射、微弱色散与背景通透层次。"),
                        glassOptions,
                        s.LiquidGlassIntensity,
                        val =>
                        {
                            mutateSettings(next => next.LiquidGlassIntensity = val, null);
                            rebuildChrome();
                        },
                        theme,
                        width: 245),
                    SettingsUiKit.ComboRow(
                        L.T("Window Mode", "默认窗口模式"),
                        L.T("Start as a minimal floating search capsule or full results list.", "选择唤起时显示紧凑搜索胶囊还是完整列表。"),
                        modeOptions,
                        s.WindowMode,
                        val => mutateSettings(next => next.WindowMode = val, null),
                        theme,
                        width: 230),
                    SettingsUiKit.ComboRow(
                        L.T("Interface Size", "界面尺寸"),
                        L.T("Adjust overall typography and row scale for high-DPI monitors.", "针对高分屏调整字号与行高比例。"),
                        sizeOptions,
                        s.InterfaceSize,
                        val => mutateSettings(next => next.InterfaceSize = val, null),
                        theme,
                        width: 195),
                    SettingsUiKit.ToggleRow(
                        L.T("Smooth Animations", "启用平滑动效"),
                        L.T("Enable fluid transitions when opening menus or switching screens.", "在展开菜单和切换页面时启用流畅过渡效果。"),
                        s.AnimationsEnabled,
                        val => mutateSettings(next => next.AnimationsEnabled = val, null),
                        theme),
                ],
                theme),
        ];
    }

    // ==================== 3. HotKeys & Hyper Key ====================

    private IReadOnlyList<Control> BuildHotKeys()
    {
        var s = core.Settings;
        var theme = Theme;

        var mainRecorder = BuildMainHotkeyRecorder(theme, chord => L.T($"Launcher hotkey set to {chord}", $"主快捷键已设为 {chord}"));

        var hyperSources = new (HyperKeySource Value, string Label)[]
        {
            (HyperKeySource.CapsLock, "Caps Lock"),
            (HyperKeySource.RightAlt, L.T("Right Alt", "右 Alt")),
            (HyperKeySource.RightCtrl, L.T("Right Ctrl", "右 Ctrl")),
        };

        // Summary of all bound entry/command hotkeys.
        var boundRows = new List<Control>();
        var customSnap = core.Customization.TakeSnapshot();
        var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, chord) in s.CommandHotkeys) merged[id] = chord;
        foreach (var (id, chord) in customSnap.EntryHotkeys) merged[id] = chord;

        if (merged.Count == 0)
        {
            boundRows.Add(BuildEmptyNote(
                L.T(
                    "No per-app or per-command hotkeys assigned yet. Record shortcuts directly inside Applications, Windows Settings, or Commands.",
                    "尚未为单个应用或命令绑定快捷键。可在「应用程序」「Windows 设置」或「内置命令」页直接录制。"),
                theme));
        }
        else
        {
            foreach (var (entryId, chord) in merged)
            {
                var entry = core.Index.Find(entryId);
                var label = entry?.Name ?? entryId;
                var rec = BuildItemShortcutRecorder(
                    entryId,
                    label,
                    theme,
                    width: null,
                    initialChord: chord,
                    clearedToast: L.T("Shortcut cleared", "快捷键已清除"),
                    afterChange: refreshCurrentPane);
                boundRows.Add(SettingsUiKit.Row(label, entry?.KindLabel ?? entryId, rec, theme));
            }
        }

        return
        [
            SettingsUiKit.Section(
                L.T("Primary Launcher Trigger", "主面板唤醒"),
                null,
                [
                    SettingsUiKit.Row(
                        L.T("Toggle Winstinct", "打开 / 隐藏 Winstinct"),
                        L.T("Works system-wide across every standard Windows app.", "在任意常规 Windows 应用中均可全局唤起。"),
                        mainRecorder,
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Hyper Key", "Hyper 修饰键"),
                L.T("Hold a single trigger key to synthesize Ctrl+Alt+Win chords without colliding with app shortcuts.", "按住单个触发键即可合成 Ctrl+Alt+Win 组合键，避免与常规应用快捷键冲突。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Hyper Key", "启用 Hyper 键"),
                        L.T("Installs a lightweight low-level keyboard hook only while enabled.", "仅在开启时安装轻量级底层键盘钩子。"),
                        s.HyperKeyEnabled,
                        val => mutateSettings(next => next.HyperKeyEnabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Trigger Key", "触发按键"),
                        L.T("Physical key remapped while held with another key.", "与其他按键同时按下时映射为 Hyper 的物理键。"),
                        hyperSources,
                        s.HyperKeySource,
                        val => mutateSettings(next => next.HyperKeySource = val, null),
                        theme,
                        width: 175),
                    SettingsUiKit.ToggleRow(
                        L.T("Include Shift (Ctrl+Alt+Win+Shift)", "包含 Shift（四键组合）"),
                        L.T("Add Shift to the synthesized Hyper modifier chord.", "在合成的 Hyper 组合中同时附加 Shift。"),
                        s.HyperKeyIncludeShift,
                        val => mutateSettings(next => next.HyperKeyIncludeShift = val, null),
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T($"Bound Direct Shortcuts ({merged.Count})", $"已绑定的直达快捷键 ({merged.Count})"),
                L.T("Launch apps, commands, or Windows settings directly without opening the palette.", "无需打开面板即可直接启动对应的应用、命令或系统设置。"),
                boundRows,
                theme),
        ];
    }

    // ==================== 4. Launcher Overview & Fallbacks ====================

    private IReadOnlyList<Control> BuildLauncherOverview()
    {
        var s = core.Settings;
        var theme = Theme;

        var sensOptions = new (SearchSensitivity Value, string Label)[]
        {
            (SearchSensitivity.High, L.T("High (strict prefix & word starts)", "高（严格前缀与词首匹配）")),
            (SearchSensitivity.Medium, L.T("Medium (balanced fuzzy + Pinyin)", "中（平衡模糊与拼音）")),
            (SearchSensitivity.Low, L.T("Low (broadest fuzzy matching)", "低（最大模糊容错）")),
        };

        // Fallback ordering rows with Up/Down reorder.
        void MoveFallback(int from, int to)
        {
            mutateSettings(next =>
            {
                if (from >= 0 && from < next.FallbackCommandIds.Count && to >= 0 && to < next.FallbackCommandIds.Count)
                {
                    (next.FallbackCommandIds[to], next.FallbackCommandIds[from]) =
                        (next.FallbackCommandIds[from], next.FallbackCommandIds[to]);
                }
            }, null);
            refreshCurrentPane();
        }

        var fallbackRows = new List<Control>();
        var fallbacks = s.FallbackCommandIds;
        for (var i = 0; i < fallbacks.Count; i++)
        {
            var idx = i;
            var id = fallbacks[i];
            var entry = core.Index.Find(id);
            var title = entry?.Name ?? id;

            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var upBtn = SettingsUiKit.PillButton("↑", () => { if (idx > 0) MoveFallback(idx, idx - 1); }, theme);
            upBtn.IsEnabled = idx > 0;
            upBtn.Padding = new Thickness(8, 4);

            var downBtn = SettingsUiKit.PillButton("↓", () => { if (idx < fallbacks.Count - 1) MoveFallback(idx, idx + 1); }, theme);
            downBtn.IsEnabled = idx < fallbacks.Count - 1;
            downBtn.Padding = new Thickness(8, 4);

            var rmBtn = SettingsUiKit.PillButton("×", () =>
            {
                mutateSettings(next => next.FallbackCommandIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase)), null);
                refreshCurrentPane();
            }, theme, destructive: true);
            rmBtn.Padding = new Thickness(8, 4);

            controls.Children.Add(upBtn);
            controls.Children.Add(downBtn);
            controls.Children.Add(rmBtn);
            fallbackRows.Add(SettingsUiKit.Row($"{idx + 1}. {title}", id, controls, theme));
        }

        // Add fallback helper row.
        var addFallbackPanel = BuildInlineTextAction(
            "",
            L.T("Add fallback ID (e.g. command:search-files)", "添加回退 ID（如 command:search-files）"),
            240,
            12.5,
            L.T("Add", "添加"),
            text =>
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                mutateSettings(next => next.FallbackCommandIds.Add(text), L.T("Fallback added", "已添加回退项"));
                refreshCurrentPane();
            },
            theme);
        fallbackRows.Add(SettingsUiKit.Row(L.T("Add Fallback Command", "添加回退命令"), null, addFallbackPanel, theme));

        // Ranking & Index maintenance.
        var actionsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actionsPanel.Children.Add(SettingsUiKit.PillButton(L.T("Reload Applications", "重新扫描应用"), () =>
        {
            _ = core.Index.RefreshAsync();
            showToast(L.T("Refreshing application catalog…", "正在重新扫描应用程序…"), false);
        }, theme));
        actionsPanel.Children.Add(SettingsUiKit.PillButton(L.T("Reset Learned Ranking", "重置学习排序"), () =>
        {
            core.Ranking.ResetAll();
            core.Index.InvalidateCustomization();
            showToast(L.T("Learned ranking cleared", "已重置学习排序数据"), false);
            refreshCurrentPane();
        }, theme, destructive: true));

        return
        [
            SettingsUiKit.Section(
                L.T("Search & Inline Sources", "搜索与结果来源"),
                null,
                [
                    SettingsUiKit.ComboRow(
                        L.T("Search Sensitivity", "搜索匹配灵敏度"),
                        L.T("Controls how strictly fuzzy queries match app and command names.", "控制模糊查询匹配应用和命令名称的严格程度。"),
                        sensOptions,
                        s.SearchSensitivity,
                        val => mutateSettings(next => next.SearchSensitivity = val, null),
                        theme,
                        width: 245),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Suggestions", "显示智能建议"),
                        L.T("Show frequently and recently used items when the search box is empty.", "搜索框为空时展示高频和近期使用建议。"),
                        s.ShowSuggestions,
                        val => mutateSettings(next => next.ShowSuggestions = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Include File Results in Root Search", "在主搜索中混排文件结果"),
                        L.T("Blend top Everything file hits once your query has 3+ characters.", "输入 3 个及以上字符时自动混排 Everything 文件命中项。"),
                        s.FileResultsInLauncher,
                        val => mutateSettings(next => next.FileResultsInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Include Windows Settings", "包含 Windows 系统设置"),
                        L.T("Index 55 curated ms-settings and Control Panel panes in root search.", "在主搜索中索引 55 项常用 Windows 系统设置与控制面板项。"),
                        s.ShowWindowsSettings,
                        val => mutateSettings(next => next.ShowWindowsSettings = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Inline Calculator", "主搜索内联计算器"),
                        L.T("Evaluate math, units, currency, dates, and colors directly at the top.", "在搜索顶部实时计算数学、单位、汇率、日期与颜色。"),
                        s.ShowCalculatorInLauncher,
                        val => mutateSettings(next => next.ShowCalculatorInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Quicklinks in Launcher", "在主搜索中显示快捷链接"),
                        L.T("Surface saved quicklinks alongside apps and commands.", "将已保存的快捷链接与应用、命令一起检索。"),
                        s.ShowQuicklinksInLauncher,
                        val => mutateSettings(next => next.ShowQuicklinksInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Snippets in Launcher", "在主搜索中显示文本片段"),
                        L.T("Allow searching snippets directly from root search.", "允许在主搜索中直接检索文本片段。"),
                        s.ShowSnippetsInLauncher,
                        val => mutateSettings(next => next.ShowSnippetsInLauncher = val, null),
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Fallback Commands", "回退命令顺序"),
                L.T("Shown under “Use query with…” when typing a query.", "在搜索结果底部的「用…搜索」区域按顺序展示。"),
                fallbackRows,
                theme),

            SettingsUiKit.Section(
                L.T("Catalog & Ranking Maintenance", "索引与排序维护"),
                null,
                [
                    SettingsUiKit.Row(
                        L.T("Indexed Items", "已索引项目"),
                        L.T(
                            $"{core.Index.Applications.Count} apps · {core.Index.WindowsSettings.Count} Windows settings · {core.Index.Commands.Count} commands · {core.Ranking.Visits.Count} learned entries",
                            $"{core.Index.Applications.Count} 个应用 · {core.Index.WindowsSettings.Count} 项系统设置 · {core.Index.Commands.Count} 条命令 · {core.Ranking.Visits.Count} 条学习记录"),
                        actionsPanel,
                        theme),
                ],
                theme),
        ];
    }

    // ==================== 5–7. Launcher Tables (Apps / Windows Settings / Commands) ====================

    private IReadOnlyList<Control> BuildLauncherTable(
        IReadOnlyList<AppEntry> entries,
        string filterPlaceholder,
        string emptyLabel,
        bool showAppIcons)
    {
        var theme = Theme;
        var sorted = entries.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        var filterBox = SubWindowChrome.CreateFormTextBox(watermark: filterPlaceholder, fontSize: 13);
        var filterFieldGrid = new Grid { ColumnSpacing = 8 };
        filterFieldGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterFieldGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterFieldGrid.Children.Add(new TextBlock
        {
            Text = "\uE721",
            FontFamily = SettingsUiKit.GlyphFont,
            FontSize = 12.5,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(filterBox, 1);
        filterFieldGrid.Children.Add(filterBox);
        var filterField = SubWindowChrome.CreateFormField(filterFieldGrid, padding: new Thickness(10, 0), minHeight: 34);

        var summaryText = new TextBlock
        {
            FontSize = 12,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var rowsHost = new StackPanel { Spacing = 0 };

        void RebuildRows()
        {
            rowsHost.Children.Clear();
            var raw = filterBox.Text?.Trim() ?? "";
            var folded = SearchNormalization.Fold(raw);
            var queryText = raw.Length > 0 ? new SearchText(raw, transliterated: true) : SearchText.Empty;
            var filtered = new List<AppEntry>(sorted.Count);
            var customSnap = core.Customization.TakeSnapshot();

            foreach (var entry in sorted)
            {
                if (raw.Length == 0)
                {
                    filtered.Add(entry);
                    continue;
                }
                var alias = customSnap.GetAlias(entry.PreferenceKey);
                if (SearchNormalization.Fold(entry.Name).Contains(folded, StringComparison.Ordinal)
                    || (entry.Subtitle is not null && SearchNormalization.Fold(entry.Subtitle).Contains(folded, StringComparison.Ordinal))
                    || (alias is not null && SearchNormalization.Fold(alias).Contains(folded, StringComparison.Ordinal))
                    || LauncherMatch.Match(queryText, entry.Profile.Title) is not null)
                {
                    filtered.Add(entry);
                }
            }

            var customizedCount = sorted.Count(e =>
                customSnap.IsHidden(e.PreferenceKey)
                || !string.IsNullOrWhiteSpace(customSnap.GetAlias(e.PreferenceKey))
                || !string.IsNullOrWhiteSpace(customSnap.GetHotkey(e.PreferenceKey)));

            summaryText.Text = L.T(
                $"{filtered.Count} of {sorted.Count} shown · {customizedCount} customized",
                $"显示 {filtered.Count} / {sorted.Count} 项 · {customizedCount} 项已自定义");

            if (filtered.Count == 0)
            {
                rowsHost.Children.Add(new TextBlock
                {
                    Text = emptyLabel,
                    FontSize = 13,
                    Foreground = theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 22),
                });
                return;
            }

            // Cap visible rows when unfiltered for instant responsiveness; typing narrows immediately.
            const int maxRendered = 120;
            var limit = Math.Min(filtered.Count, maxRendered);
            for (var i = 0; i < limit; i++)
            {
                if (i > 0)
                {
                    rowsHost.Children.Add(new Rectangle
                    {
                        Height = 1,
                        Fill = theme.Separator,
                        Margin = new Thickness(12, 0),
                    });
                }
                rowsHost.Children.Add(BuildEntryTableRow(filtered[i], showAppIcons, theme));
            }
            if (filtered.Count > maxRendered)
            {
                rowsHost.Children.Add(new TextBlock
                {
                    Text = L.T(
                        $"Showing first {maxRendered} of {filtered.Count} items — type in the filter box above to narrow.",
                        $"已显示前 {maxRendered} / {filtered.Count} 项，请在上方输入关键字快速筛选。"),
                    FontSize = 12,
                    Foreground = theme.TextTertiary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(12, 10),
                });
            }
        }

        filterBox.TextChanged += (_, _) => RebuildRows();

        var toolbar = new Grid { ColumnSpacing = 12 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.Children.Add(filterField);
        Grid.SetColumn(summaryText, 1);
        toolbar.Children.Add(summaryText);

        // Column header strip
        var headerStrip = BuildEntryTableHeaderStrip(L.T("Item", "项目"), theme);

        var tableStack = new StackPanel { Spacing = 0 };
        tableStack.Children.Add(headerStrip);
        tableStack.Children.Add(new Rectangle { Height = 1, Fill = theme.Separator });
        tableStack.Children.Add(rowsHost);

        RebuildRows();

        return
        [
            toolbar,
            SettingsUiKit.CreateGlassCard(tableStack, cornerRadius: 12),
        ];
    }

    private Grid BuildEntryTableRow(AppEntry entry, bool showAppIcons, PaletteTheme theme)
    {
        var key = entry.PreferenceKey;
        var row = new Grid
        {
            Margin = new Thickness(12, 8, 12, 8),
            ColumnSpacing = 10,
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

        // Column 0: Icon + Name + Subtitle
        var info = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (showAppIcons && entry.App is { } app)
        {
            var img = new Image
            {
                Width = 22,
                Height = 22,
                Stretch = Stretch.Uniform,
                UseLayoutRounding = true,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            var cached = core.Icons.Cached(app.ShellPath, 32);
            if (cached is not null)
            {
                img.Source = cached;
            }
            else
            {
                _ = LoadIconAsync(img, app.ShellPath);
            }
            info.Children.Add(img);
        }
        else
        {
            info.Children.Add(SettingsUiKit.CreateIconBadge(entry.Glyph ?? "\uE756", entry.Tint, size: 22));
        }

        var textCol = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 250,
        });
        if (!string.IsNullOrWhiteSpace(entry.Subtitle))
        {
            textCol.Children.Add(new TextBlock
            {
                Text = entry.Subtitle,
                FontSize = 11,
                Foreground = theme.TextTertiary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 250,
            });
        }
        info.Children.Add(textCol);
        row.Children.Add(info);

        // Column 1: Inline Alias TextBox
        var aliasBox = SettingsUiKit.CreateTextInput(
            text: core.Customization.GetAlias(key) ?? "",
            placeholder: L.T("Alias", "别名"),
            fontSize: 12,
            minHeight: 30);
        aliasBox.Height = 30;
        aliasBox.CornerRadius = new CornerRadius(8);
        aliasBox.Padding = new Thickness(8, 4);
        void CommitAlias()
        {
            var next = aliasBox.Text?.Trim();
            if (string.Equals(core.Customization.GetAlias(key) ?? "", next ?? "", StringComparison.Ordinal)) return;
            core.Customization.SetAlias(key, next);
            core.Index.InvalidateCustomization();
            showToast(string.IsNullOrEmpty(next)
                ? L.T($"Alias removed for {entry.Name}", $"已移除 {entry.Name} 的别名")
                : L.T($"Alias “{next}” saved", $"别名“{next}”已保存"), false);
        }
        aliasBox.LostFocus += (_, _) => CommitAlias();
        aliasBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitAlias();
                e.Handled = true;
            }
        };
        Grid.SetColumn(aliasBox, 1);
        row.Children.Add(aliasBox);

        // Column 2: Inline Hotkey ShortcutRecorder
        var recorder = BuildItemShortcutRecorder(key, entry.Name, theme, width: null);
        Grid.SetColumn(recorder, 2);
        row.Children.Add(recorder);

        // Column 3: Visible ToggleSwitch
        var visibleToggle = SettingsUiKit.CreateToggleSwitch(!core.Customization.IsHidden(key), isOn =>
        {
            core.Customization.SetHidden(key, !isOn);
            core.Index.InvalidateCustomization();
        });
        visibleToggle.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(visibleToggle, 3);
        row.Children.Add(visibleToggle);

        return row;
    }

    private async Task LoadIconAsync(Image target, string shellPath)
    {
        var bmp = await core.Icons.GetAsync(shellPath, 32, transient: false);
        if (bmp is not null)
        {
            Dispatcher.UIThread.Post(() => target.Source = bmp);
        }
    }

    private static TextBlock ColumnHeaderLabel(string text, PaletteTheme theme, HorizontalAlignment align = HorizontalAlignment.Left) => new()
    {
        Text = text,
        FontSize = 11.5,
        FontWeight = FontWeight.SemiBold,
        Foreground = theme.TextSecondary,
        HorizontalAlignment = align,
    };

    /// <summary>
    /// Standalone Built-in Commands page: lists only general commands not owned by a dedicated feature tab.
    /// Feature-owned commands live inside their own feature pages (Clipboard, Emoji, Snippets, etc.).
    /// </summary>
    private IReadOnlyList<Control> BuildStandaloneCommands()
    {
        var theme = Theme;
        var controls = new List<Control>
        {
            SettingsUiKit.Section(
                L.T("General Built-in Commands", "通用内置命令"),
                L.T(
                    "Feature-specific commands (Clipboard History, Emoji, Snippets, Quicklinks, File Search, Notes, Dictionary, AI, Calendar, Dictation, etc.) are configured directly inside each feature's own page under Features.",
                    "各功能专属命令（剪贴板历史、表情与符号、文本片段、快捷链接、文件搜索、悬浮便签、词典、AI、日历、语音听写等）均已直接归类到左侧「功能」对应页面中配置别名与快捷键。"),
                [],
                theme),
        };
        controls.AddRange(BuildLauncherTable(
            CommandCatalog.UnownedBuiltInEntries(),
            L.T("Filter general built-in commands…", "筛选通用内置命令…"),
            L.T("No built-in commands match this filter.", "没有匹配的通用内置命令。"),
            showAppIcons: false));
        return controls;
    }

    private static Grid BuildEntryTableHeaderStrip(string firstColumnTitle, PaletteTheme theme)
    {
        var headerStrip = new Grid
        {
            Margin = new Thickness(12, 8, 12, 8),
            ColumnSpacing = 10,
        };
        headerStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        headerStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
        headerStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

        headerStrip.Children.Add(ColumnHeaderLabel(firstColumnTitle, theme));
        headerStrip.Children.Add(WithColumn(ColumnHeaderLabel(L.T("Alias", "别名"), theme), 1));
        headerStrip.Children.Add(WithColumn(ColumnHeaderLabel(L.T("Hotkey", "快捷键"), theme), 2));
        headerStrip.Children.Add(WithColumn(ColumnHeaderLabel(L.T("Show", "显示"), theme, HorizontalAlignment.Right), 3));
        return headerStrip;
    }

    private Control BuildFeatureCommandsSection(
        string title,
        string? subtitle,
        IReadOnlyList<AppEntry> entries,
        PaletteTheme theme)
    {
        var rows = new List<Control>(entries.Count + 1)
        {
            BuildEntryTableHeaderStrip(L.T("Command", "命令"), theme),
        };
        foreach (var entry in entries)
        {
            rows.Add(BuildEntryTableRow(entry, showAppIcons: false, theme));
        }

        return SettingsUiKit.Section(title, subtitle, rows, theme);
    }

    private ShortcutRecorder BuildMainHotkeyRecorder(PaletteTheme theme, Func<string, string> toastForChord)
    {
        var recorder = new ShortcutRecorder(theme, core.Settings.Hotkey, allowClear: false)
        {
            ConflictChecker = chord => CheckGlobalConflict(chord, excludingMain: true),
        };
        recorder.ShortcutChanged += chord =>
        {
            if (string.IsNullOrWhiteSpace(chord)) return;
            mutateSettings(next => next.Hotkey = chord, toastForChord(chord));
        };
        return recorder;
    }

    /// <summary>Builds an inline ShortcutRecorder bound to an arbitrary customization/hotkey key (e.g. customcmd:*, quicklink:*, snippet:*).</summary>
    private ShortcutRecorder BuildItemShortcutRecorder(
        string targetKey,
        string displayName,
        PaletteTheme theme,
        double? width = 136,
        string? initialChord = null,
        string? clearedToast = null,
        Action? afterChange = null)
    {
        var currentChord = initialChord
            ?? core.Customization.GetHotkey(targetKey)
            ?? (core.Settings.CommandHotkeys.TryGetValue(targetKey, out var fromSettings) ? fromSettings : null);
        var recorder = new ShortcutRecorder(theme, currentChord, allowClear: true)
        {
            ConflictChecker = chord => CheckGlobalConflict(chord, excludingEntryId: targetKey),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (width is { } fixedWidth) recorder.Width = fixedWidth;
        recorder.ShortcutChanged += chord =>
        {
            core.Customization.SetHotkey(targetKey, chord);
            mutateSettings(next =>
            {
                if (string.IsNullOrWhiteSpace(chord)) next.CommandHotkeys.Remove(targetKey);
                else next.CommandHotkeys[targetKey] = chord;
            }, chord is null
                ? clearedToast ?? L.T($"Shortcut cleared for {displayName}", $"已清除 {displayName} 的快捷键")
                : L.T($"Bound {displayName} → {chord}", $"已绑定 {displayName} → {chord}"));
            afterChange?.Invoke();
        };
        return recorder;
    }

    // ==================== 8. Clipboard History ====================

    private IReadOnlyList<Control> BuildClipboard()
    {
        var c = core.Settings.Clipboard;
        var theme = Theme;

        var retentionOptions = new (ClipboardRetention Value, string Label)[]
        {
            (ClipboardRetention.OneDay, L.T("1 Day", "1 天")),
            (ClipboardRetention.SevenDays, L.T("7 Days", "7 天")),
            (ClipboardRetention.ThirtyDays, L.T("30 Days", "30 天")),
            (ClipboardRetention.NinetyDays, L.T("90 Days", "90 天")),
            (ClipboardRetention.SixMonths, L.T("6 Months", "6 个月")),
            (ClipboardRetention.OneYear, L.T("1 Year", "1 年")),
            (ClipboardRetention.Forever, L.T("Forever", "永久保留")),
        };

        var defaultActionOptions = new (ClipboardDefaultAction Value, string Label)[]
        {
            (ClipboardDefaultAction.Paste, L.T("Paste into active app", "直接粘贴到活动应用")),
            (ClipboardDefaultAction.Copy, L.T("Copy to clipboard", "仅复制到剪贴板")),
            (ClipboardDefaultAction.PastePlainText, L.T("Paste as plain text", "粘贴为纯文本")),
        };

        // Excluded apps chip list + add box.
        var chipsWrap = BuildRemovableChips(
            c.ExcludedApps,
            captured => mutateSettings(next => next.Clipboard.ExcludedApps.RemoveAll(a => string.Equals(a, captured, StringComparison.OrdinalIgnoreCase)), null),
            theme);

        var addAppPanel = BuildInlineTextAction(
            "",
            L.T("Process name (e.g. KeePassXC)", "进程名（如 KeePassXC）"),
            210,
            12.5,
            L.T("Exclude", "排除"),
            name =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                mutateSettings(next => next.Clipboard.ExcludedApps.Add(name), L.T($"Excluded {name}", $"已排除 {name}"));
                refreshCurrentPane();
            },
            theme);

        var clipboardCount = core.Clipboard.Count;

        var clearButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        clearButtons.Children.Add(SettingsUiKit.PillButton(L.T("Clear Unpinned", "清除未固定"), () =>
        {
            core.Clipboard.ClearUnpinned();
            showToast(L.T("Unpinned clipboard items cleared", "已清除未固定的剪贴板记录"), false);
            refreshCurrentPane();
        }, theme));
        clearButtons.Children.Add(SettingsUiKit.PillButton(L.T("Clear All History", "清空全部历史"), () =>
        {
            core.Clipboard.ClearAll();
            showToast(L.T("Clipboard history cleared", "已清空全部剪贴板历史"), false);
            refreshCurrentPane();
        }, theme, destructive: true));

        return
        [
            BuildFeatureCommandsSection(
                L.T("Commands & Shortcuts", "命令与快捷键"),
                L.T("Assign aliases or global hotkeys to open Clipboard History or Paste Sequentially anywhere.", "为「剪贴板历史」与「顺序粘贴」配置搜索别名或全局直达快捷键。"),
                CommandCatalog.EntriesFor(CommandId.ClipboardHistory, CommandId.PasteSequentially),
                theme),

            SettingsUiKit.Section(
                L.T("Recording & Search", "记录与检索"),
                L.T("Stored locally on-device in SQLite + FTS5. Never uploaded.", "所有记录均仅存储在本机 SQLite + FTS5 数据库中，绝不上传。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Clipboard History", "启用剪贴板历史"),
                        L.T("Monitor copies (text, links, colors, images, and files) in the background.", "在后台自动记录文本、链接、颜色、图片与文件复制。"),
                        c.Enabled,
                        val => mutateSettings(next => next.Clipboard.Enabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Retention Period", "历史保留时长"),
                        L.T("Pinned items are always preserved regardless of retention.", "已固定的条目不受过期清理影响。"),
                        retentionOptions,
                        c.Retention,
                        val => mutateSettings(next => next.Clipboard.Retention = val, null),
                        theme,
                        width: 175),
                    SettingsUiKit.ComboRow(
                        L.T("Default Action on Enter", "按 Enter 默认操作"),
                        L.T("Action performed when selecting a clipboard entry.", "在剪贴板历史中按下 Enter 时执行的动作。"),
                        defaultActionOptions,
                        c.DefaultAction,
                        val => mutateSettings(next => next.Clipboard.DefaultAction = val, null),
                        theme,
                        width: 215),
                    SettingsUiKit.ToggleRow(
                        L.T("Index Copied Images with Windows OCR", "对复制的图片启用本地 OCR 索引"),
                        L.T("Opt-in local on-device text recognition so screenshots become searchable.", "可选本地离线文字识别，让截图内容支持关键字搜索。"),
                        c.OcrEnabled,
                        val => mutateSettings(next => next.Clipboard.OcrEnabled = val, null),
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Privacy — Excluded Applications", "隐私 — 排除应用程序"),
                L.T("Copies made while any of these processes is active are never recorded.", "当下列进程处于前台时复制的内容将被自动忽略。"),
                [
                    chipsWrap,
                    SettingsUiKit.Row(L.T("Add Excluded Process", "添加排除进程"), null, addAppPanel, theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Storage Management", "存储管理"),
                null,
                [
                    SettingsUiKit.Row(
                        L.T("Stored Clipboard Entries", "当前已保存记录"),
                        L.T($"{clipboardCount} items in {AppPaths.ClipboardDb}", $"共 {clipboardCount} 条记录（{AppPaths.ClipboardDb}）"),
                        clearButtons,
                        theme),
                ],
                theme),
        ];
    }

    // ==================== 9. Snippets ====================

    private IReadOnlyList<Control> BuildSnippets()
    {
        var sn = core.Settings.Snippets;
        var theme = Theme;
        var loadedSnippets = core.Snippets.LoadAll();
        var snippetCount = loadedSnippets.Count;

        var defaultActionOptions = new (SnippetDefaultAction Value, string Label)[]
        {
            (SnippetDefaultAction.Paste, L.T("Paste into active app", "直接粘贴到活动应用")),
            (SnippetDefaultAction.Copy, L.T("Copy to clipboard", "仅复制到剪贴板")),
        };

        var folderControls = BuildFolderPathControls(
            sn.FolderPath,
            AppPaths.SnippetsDir,
            240,
            L.T("Open Folder", "打开目录"),
            core.SnippetsDirectory,
            custom => mutateSettings(next => next.Snippets.FolderPath = custom, L.T("Snippets folder updated", "片段目录已更新")),
            theme);

        var sections = new List<Control>
        {
            BuildFeatureCommandsSection(
                L.T("Commands & Shortcuts", "命令与快捷键"),
                L.T("Bind global shortcuts or aliases for Search Snippets and Create Snippet.", "为「搜索文本片段」与「新建文本片段」配置别名与全局快捷键。"),
                CommandCatalog.EntriesFor(CommandId.SearchSnippets, CommandId.CreateSnippet),
                theme),

            SettingsUiKit.Section(
                L.T("Snippets & Dynamic Templates", "文本片段与动态模板"),
                L.T($"Supports {{clipboard}}, {{date}}, {{time}}, {{uuid}}, {{random}}, {{cursor}}, and {{argument}}. Currently {snippetCount} snippets loaded.",
                    $"支持 {{clipboard}}、{{date}}、{{time}}、{{uuid}}、{{random}}、{{cursor}} 与 {{argument}} 占位符。当前已加载 {snippetCount} 个片段。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Snippets", "启用文本片段"),
                        L.T("Turn on snippet search, editing, and dynamic template expansion.", "开启文本片段检索、编辑与动态模板展开。"),
                        sn.Enabled,
                        val => mutateSettings(next => next.Snippets.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Global Keyword Auto-Expansion", "全局关键词自动展开"),
                        L.T("Installs an opt-in low-level keyboard hook (WH_KEYBOARD_LL) to expand keywords like !email or ;sig anywhere on Windows.",
                            "启用可选的底层键盘钩子（WH_KEYBOARD_LL），在任意应用中输入如 !email、;sig 等关键词自动展开。"),
                        sn.AutoExpandEnabled,
                        val => mutateSettings(next => next.Snippets.AutoExpandEnabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Default Action on Enter", "按 Enter 默认操作"),
                        L.T("Action performed when choosing a snippet from Search Snippets.", "在搜索片段列表中按 Enter 时的默认操作。"),
                        defaultActionOptions,
                        sn.DefaultAction,
                        val => mutateSettings(next => next.Snippets.DefaultAction = val, null),
                        theme,
                        width: 215),
                    SettingsUiKit.Row(
                        L.T("Snippets Folder (Markdown)", "片段存储目录（Markdown）"),
                        core.SnippetsDirectory,
                        folderControls,
                        theme),
                ],
                theme),
        };

        if (loadedSnippets.Count > 0)
        {
            var snippetRows = new List<Control>(Math.Min(loadedSnippets.Count, 30));
            foreach (var item in loadedSnippets.Take(30))
            {
                var fileLabel = string.IsNullOrWhiteSpace(item.FilePath) ? item.Id : Path.GetFileName(item.FilePath);
                var subtitle = string.IsNullOrWhiteSpace(item.Keyword)
                    ? fileLabel
                    : L.T($"Keyword: {item.Keyword} · {fileLabel}", $"展开词：{item.Keyword} · {fileLabel}");
                snippetRows.Add(SettingsUiKit.Row(
                    item.Name,
                    subtitle,
                    BuildItemShortcutRecorder($"snippet:{item.Id}", item.Name, theme),
                    theme));
            }
            sections.Add(SettingsUiKit.Section(
                L.T($"Saved Snippet Shortcuts ({loadedSnippets.Count})", $"已保存片段快捷键 ({loadedSnippets.Count})"),
                L.T("Pressing a snippet's global shortcut expands and pastes it directly into the active app.", "按下单个片段的全局快捷键将直接展开并粘贴到当前活动应用。"),
                snippetRows,
                theme));
        }

        return sections;
    }

    // ==================== 10. Quicklinks ====================

    private IReadOnlyList<Control> BuildQuicklinks()
    {
        var ql = core.Settings.Quicklinks;
        var theme = Theme;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(SettingsUiKit.PillButton(L.T("Seed Starter Quicklinks", "补充默认快捷链接"), () =>
        {
            var added = core.Quicklinks.SeedDefaultsIfEmpty().Count;
            showToast(added > 0
                ? L.T($"Added {added} starter quicklinks", $"已添加 {added} 条内置快捷链接")
                : L.T("Quicklinks library already populated", "快捷链接库已有内容"), false);
            refreshCurrentPane();
        }, theme));

        var sections = new List<Control>
        {
            BuildFeatureCommandsSection(
                L.T("Commands & Shortcuts", "命令与快捷键"),
                L.T("Configure aliases and global hotkeys for Search Quicklinks and Create Quicklink.", "为「搜索快捷链接」与「新建快捷链接」配置别名和全局快捷键。"),
                CommandCatalog.EntriesFor(CommandId.SearchQuicklinks, CommandId.CreateQuicklink),
                theme),

            SettingsUiKit.Section(
                L.T("Quicklinks Behavior", "快捷链接行为"),
                L.T("Supports {query}, {argument}, {clipboard}, and {selection} with automatic URL encoding.",
                    "支持 {query}、{argument}、{clipboard}、{selection} 占位符及自动 URL 编码。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Quicklinks", "启用快捷链接"),
                        L.T("Enable Search Quicklinks and Create Quicklink commands.", "启用「搜索快捷链接」和「新建快捷链接」命令。"),
                        ql.Enabled,
                        val => mutateSettings(next => next.Quicklinks.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Quicklinks in Root Search", "在主搜索中展示快捷链接"),
                        L.T("Match quicklink names and aliases directly from the launcher.", "在主搜索框中直接匹配快捷链接名称与别名。"),
                        core.Settings.ShowQuicklinksInLauncher,
                        val => mutateSettings(next => next.ShowQuicklinksInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Open in New Window", "在新窗口打开"),
                        L.T("Prefer launching web quicklinks in a fresh browser window when supported.", "在支持的浏览器中优先于新窗口打开网址。"),
                        ql.OpenInNewWindow,
                        val => mutateSettings(next => next.Quicklinks.OpenInNewWindow = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Pass Selected Text as Default Argument", "自动将选中文本作为默认参数"),
                        L.T("Pre-fill dynamic {argument} prompts with the current selection when available.", "存在选中文本时自动填充动态参数输入框。"),
                        ql.PassSelectedTextAsArgument,
                        val => mutateSettings(next => next.Quicklinks.PassSelectedTextAsArgument = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Confirm Before Deleting", "删除前提示确认"),
                        L.T("Require confirmation before permanently removing a quicklink.", "永久删除快捷链接前要求二次确认。"),
                        ql.ConfirmDelete,
                        val => mutateSettings(next => next.Quicklinks.ConfirmDelete = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Saved Quicklinks", "已保存的快捷链接"),
                        L.T($"{core.Quicklinks.All.Count} quicklinks stored in {AppPaths.Quicklinks}", $"共 {core.Quicklinks.All.Count} 条（{AppPaths.Quicklinks}）"),
                        actions,
                        theme),
                ],
                theme),
        };

        if (core.Quicklinks.All.Count > 0)
        {
            var qlRows = new List<Control>(Math.Min(core.Quicklinks.All.Count, 30));
            foreach (var link in core.Quicklinks.All.Take(30))
            {
                var subtitle = string.IsNullOrWhiteSpace(link.Alias)
                    ? link.Link
                    : $"{link.Alias}  ·  {link.Link}";
                qlRows.Add(SettingsUiKit.Row(
                    link.Name,
                    subtitle,
                    BuildItemShortcutRecorder($"quicklink:{link.Id}", link.Name, theme),
                    theme));
            }
            sections.Add(SettingsUiKit.Section(
                L.T($"Quicklink Shortcuts ({core.Quicklinks.All.Count})", $"快捷链接独立快捷键 ({core.Quicklinks.All.Count})"),
                L.T("Bind a global shortcut to open any quicklink directly (dynamic placeholders prompt for input).", "为单条快捷链接绑定全局直达快捷键（含动态参数的链接将自动呼出参数框）。"),
                qlRows,
                theme));
        }

        return sections;
    }

    // ==================== 11. Calculator ====================

    private IReadOnlyList<Control> BuildCalculator()
    {
        var calc = core.Settings.Calculator;
        var theme = Theme;

        var formatOptions = new (CalculatorNumberFormat Value, string Label)[]
        {
            (CalculatorNumberFormat.Grouped, L.T("Grouped (1,234,567.89)", "千分位分组 (1,234,567.89)")),
            (CalculatorNumberFormat.Plain, L.T("Plain (1234567.89)", "纯数字 (1234567.89)")),
        };

        var calcHistoryCount = core.CalculatorHistory.Count;
        var clearBtn = SettingsUiKit.PillButton(L.T("Clear Unpinned History", "清除未固定历史"), () =>
        {
            core.CalculatorHistory.ClearUnpinned();
            showToast(L.T("Calculator history cleared", "已清除未固定的计算历史"), false);
            refreshCurrentPane();
        }, theme);

        return
        [
            BuildFeatureCommandsSection(
                L.T("Commands & Shortcuts", "命令与快捷键"),
                L.T("Assign an alias or global hotkey to jump straight to Calculator History.", "为「计算器历史」配置别名或全局快捷键。"),
                CommandCatalog.EntriesFor(CommandId.CalculatorHistory),
                theme),

            SettingsUiKit.Section(
                L.T("Calculator & Conversions", "计算器与换算"),
                L.T("Inline math, bitwise bases, 15 unit categories, world timezones, dates, and color formats.",
                    "支持表达式计算、进制与位运算、15 类单位换算、全球时区、日期差与颜色转换。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Calculator", "启用计算器"),
                        L.T("Enable Calculator History and inline expression evaluation.", "启用计算器历史和内联实时计算。"),
                        calc.Enabled,
                        val => mutateSettings(next => next.Calculator.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Inline Results in Root Search", "在主搜索顶部实时显示结果"),
                        L.T("Display live answers immediately above app results as you type.", "输入表达式时直接在应用列表上方展示实时答案。"),
                        core.Settings.ShowCalculatorInLauncher,
                        val => mutateSettings(next => next.ShowCalculatorInLauncher = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Number Formatting", "数字显示格式"),
                        L.T("Choose thousand-separator grouping or plain copy-friendly numbers.", "选择千分位分隔或便于直接复制的纯数字格式。"),
                        formatOptions,
                        calc.NumberFormat,
                        val => mutateSettings(next => next.Calculator.NumberFormat = val, null),
                        theme,
                        width: 225),
                    SettingsUiKit.ToggleRow(
                        L.T("Currency Conversion", "启用汇率换算"),
                        L.T("Convert currencies (e.g. 100 USD to CNY) with cached Frankfurter rates and offline fallback.",
                            "支持如 100 USD to CNY 等汇率换算，优先使用本地缓存汇率并在离线时自动回退。"),
                        calc.CurrencyEnabled,
                        val => mutateSettings(next => next.Calculator.CurrencyEnabled = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Calculation History", "计算历史记录"),
                        L.T($"{calcHistoryCount} saved calculations", $"当前已保存 {calcHistoryCount} 条计算记录"),
                        clearBtn,
                        theme),
                ],
                theme),
        ];
    }

    // ==================== 12. Emoji & Symbols ====================

    private IReadOnlyList<Control> BuildEmoji()
    {
        var em = core.Settings.Emoji;
        var theme = Theme;

        var tones = new (EmojiSkinTone Tone, string Preview, string Name)[]
        {
            (EmojiSkinTone.Default, "👋", L.T("Default", "默认")),
            (EmojiSkinTone.Light, "👋🏻", L.T("Light", "浅肤色")),
            (EmojiSkinTone.MediumLight, "👋🏼", L.T("Medium-Light", "中浅肤色")),
            (EmojiSkinTone.Medium, "👋🏽", L.T("Medium", "中等肤色")),
            (EmojiSkinTone.MediumDark, "👋🏾", L.T("Medium-Dark", "中深肤色")),
            (EmojiSkinTone.Dark, "👋🏿", L.T("Dark", "深肤色")),
        };

        var toneBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var (tone, preview, label) in tones)
        {
            var selected = em.SkinTone == tone;
            var btn = new Button
            {
                Content = preview,
                FontSize = 18,
                Width = 34,
                Height = 34,
                MinHeight = 34,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(9),
            };
            btn.Classes.Add("glass-pill");
            if (selected)
            {
                btn.Classes.Add("selected");
                btn.Background = theme.Selection;
                btn.BorderBrush = SettingsUiKit.AccentBrush(theme);
                btn.BorderThickness = new Thickness(1.5);
            }
            ToolTip.SetTip(btn, label);
            btn.Click += (_, _) =>
            {
                mutateSettings(next => next.Emoji.SkinTone = tone, null);
                refreshCurrentPane();
            };
            toneBar.Children.Add(btn);
        }

        var columnOptions = Enumerable.Range(EmojiSettings.MinGridColumns, EmojiSettings.MaxGridColumns - EmojiSettings.MinGridColumns + 1)
            .Select(n => (n, L.T($"{n} columns", $"{n} 列")))
            .ToList();

        return
        [
            BuildFeatureCommandsSection(
                L.T("Commands & Shortcuts", "命令与快捷键"),
                L.T("Bind a global shortcut (e.g. Ctrl+Alt+E) or alias to open the Emoji & Symbols picker anywhere.", "为「表情与符号」配置别名或全局快捷键，随时一键唤出表情网格。"),
                CommandCatalog.EntriesFor(CommandId.SearchEmoji),
                theme),

            SettingsUiKit.Section(
                L.T("Emoji & Symbols Picker", "表情与符号选择器"),
                L.T($"650+ bilingual English/Chinese emoji & developer symbols · {core.EmojiUsage.PinnedGlyphs.Count} pinned · {core.EmojiUsage.Frequent.Count} used.",
                    $"内置 650+ 中英双语表情与开发者符号 · 已固定 {core.EmojiUsage.PinnedGlyphs.Count} 个 · 常用记录 {core.EmojiUsage.Frequent.Count} 个。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Emoji & Symbols", "启用表情与符号"),
                        L.T("Show the Search Emoji & Symbols command in the launcher.", "在启动器中启用「表情与符号」命令。"),
                        em.Enabled,
                        val => mutateSettings(next => next.Emoji.Enabled = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Default Skin Tone", "默认肤色"),
                        L.T("Applied automatically to skin-tone-capable emoji.", "自动应用于支持 Fitzpatrick 肤色修饰的表情。"),
                        toneBar,
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Grid Density", "网格列数"),
                        L.T("Number of emoji tiles displayed per row.", "表情网格每行显示的图标数量。"),
                        columnOptions,
                        em.GridColumns,
                        val => mutateSettings(next => next.Emoji.GridColumns = val, null),
                        theme,
                        width: 145),
                ],
                theme),
        ];
    }

    // ==================== 13. File Search ====================

    private IReadOnlyList<Control> BuildFileSearch()
    {
        var fs = core.Settings.FileSearch;
        var theme = Theme;

        // Live Everything IPC status widget.
        var statusBadgeHost = new ContentControl
        {
            Content = SettingsUiKit.StatusPill(L.T("Checking…", "检测中…"), theme.TextSecondary, theme),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusDetail = new TextBlock
        {
            Text = core.EverythingInstallation is { } path
                ? L.T($"Installed at {path}", $"已安装：{path}")
                : L.T("Everything.exe not detected yet", "未检测到 Everything.exe"),
            FontSize = 12,
            Foreground = theme.TextSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        void ProbeEverything()
        {
            statusBadgeHost.Content = SettingsUiKit.StatusPill(L.T("Checking…", "检测中…"), theme.TextSecondary, theme);
            _ = Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                EverythingStatus status;
                try
                {
                    var ans = await core.Everything.SearchAsync("", 1, newestFirst: false, cts.Token);
                    status = ans.Status;
                }
                catch
                {
                    status = EverythingStatus.Failed;
                }
                Dispatcher.UIThread.Post(() =>
                {
                    statusBadgeHost.Content = status switch
                    {
                        EverythingStatus.Ready => SettingsUiKit.StatusPill(L.T("Connected · Ready", "已连接 · 就绪"), SettingsUiKit.SuccessBrush(theme), theme),
                        EverythingStatus.Indexing => SettingsUiKit.StatusPill(L.T("Indexing…", "索引构建中…"), SettingsUiKit.WarningBrush(theme), theme),
                        EverythingStatus.NotRunning => SettingsUiKit.StatusPill(L.T("Not Running", "未运行"), SettingsUiKit.WarningBrush(theme), theme),
                        _ => SettingsUiKit.StatusPill(L.T("Unavailable", "不可用"), theme.Destructive, theme),
                    };
                });
            });
        }

        ProbeEverything();

        var evButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        evButtons.Children.Add(statusBadgeHost);
        if (core.EverythingInstallation is { } evPath)
        {
            evButtons.Children.Add(SettingsUiKit.PillButton(L.T("Start Everything", "启动 Everything"), () =>
            {
                core.StartEverything(evPath);
                showToast(L.T("Starting Everything…", "正在启动 Everything…"), false);
                DispatcherTimer.RunOnce(ProbeEverything, TimeSpan.FromSeconds(1.5));
            }, theme));
        }
        else
        {
            evButtons.Children.Add(SettingsUiKit.PillButton(L.T("Download Everything", "下载 Everything"), () =>
                AppLauncher.Open("https://www.voidtools.com/downloads/"), theme, accent: true));
        }
        evButtons.Children.Add(SettingsUiKit.PillButton(L.T("Re-check", "重新检测"), ProbeEverything, theme));

        // Ignore patterns chips + add + restore defaults.
        var chips = BuildRemovableChips(
            fs.IgnorePatterns,
            captured => mutateSettings(next => next.FileSearch.IgnorePatterns.RemoveAll(p => string.Equals(p, captured, StringComparison.OrdinalIgnoreCase)), null),
            theme);

        var addPatBox = SettingsUiKit.CreateTextInput(
            placeholder: L.T("Folder/pattern (e.g. dist)", "目录或模式（如 dist）"),
            width: 190,
            fontSize: 12.5);
        var addPatPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        addPatPanel.Children.Add(addPatBox);
        addPatPanel.Children.Add(SettingsUiKit.PillButton(L.T("Add", "添加"), () =>
        {
            var p = addPatBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(p)) return;
            mutateSettings(next => next.FileSearch.IgnorePatterns.Add(p), null);
            refreshCurrentPane();
        }, theme, accent: true));
        addPatPanel.Children.Add(SettingsUiKit.PillButton(L.T("Restore Defaults", "恢复默认"), () =>
        {
            mutateSettings(next => next.FileSearch.IgnorePatterns = [.. new FileSearchSettings().IgnorePatterns],
                L.T("Default ignore patterns restored", "已恢复默认忽略规则"));
            refreshCurrentPane();
        }, theme));

        var evInfoRow = new Grid { Margin = new Thickness(14, 11), ColumnSpacing = 12 };
        evInfoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        evInfoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var evLeft = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        evLeft.Children.Add(new TextBlock
        {
            Text = L.T("voidtools Everything IPC Service", "voidtools Everything IPC 索引服务"),
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextPrimary,
        });
        evLeft.Children.Add(statusDetail);
        evInfoRow.Children.Add(evLeft);
        Grid.SetColumn(evButtons, 1);
        evInfoRow.Children.Add(evButtons);

        return
        [
            SettingsUiKit.Section(L.T("Everything Service", "Everything 服务状态"), null, [evInfoRow], theme),
            BuildFeatureCommandsSection(
                L.T("Commands & Shortcuts", "命令与快捷键"),
                L.T("Assign an alias or global hotkey to jump straight into Search Files (or press Tab in root search).", "为「搜索文件」配置别名或全局直达快捷键（主搜索中也可直接按 Tab 切换）。"),
                CommandCatalog.EntriesFor(CommandId.SearchFiles),
                theme),
            SettingsUiKit.Section(
                L.T("Search Options", "搜索选项"),
                null,
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable File Search", "启用文件搜索"),
                        L.T("Enable the Search Files screen (Tab from root search).", "启用「搜索文件」界面（主搜索中按 Tab 切换）。"),
                        fs.Enabled,
                        val => mutateSettings(next => next.FileSearch.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Include File Hits in Launcher", "在主搜索中混排文件"),
                        L.T("Show top file matches below app results once 3+ characters are typed.", "输入 3 个及以上字符时在应用结果下方混排文件命中。"),
                        core.Settings.FileResultsInLauncher,
                        val => mutateSettings(next => next.FileResultsInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Include Hidden & System Files", "包含隐藏文件"),
                        L.T("Include dotfiles and Windows hidden items in Search Files results.", "在文件搜索结果中包含以点开头或隐藏属性的文件。"),
                        fs.IncludeHidden,
                        val => mutateSettings(next => next.FileSearch.IncludeHidden = val, null),
                        theme),
                ],
                theme),
            SettingsUiKit.Section(
                L.T("Noise Ignore Patterns", "忽略目录与模式"),
                L.T("Demoted or excluded from quick file hits so build artifacts never crowd real documents.", "降低或排除构建产物与依赖目录，避免淹没真实文档。"),
                [
                    chips,
                    SettingsUiKit.Row(L.T("Add Ignore Pattern", "添加忽略模式"), null, addPatPanel, theme),
                ],
                theme),
        ];
    }

    // ==================== 14. Window Management ====================

    private IReadOnlyList<Control> BuildWindowManagement()
    {
        var wm = core.Settings.WindowManagement;
        var theme = Theme;

        var cyclingOptions = new (WindowCyclingMode Value, string Label)[]
        {
            (WindowCyclingMode.Off, L.T("Off (exact placement only)", "关闭（仅精确吸附）")),
            (WindowCyclingMode.Sizes, L.T("Cycle Sizes (50% → 66% → 33%)", "循环尺寸（50% → 66% → 33%）")),
            (WindowCyclingMode.Displays, L.T("Cycle Across Displays", "跨显示器循环移动")),
        };

        // Window Gap (0–64 px) numeric stepper + quick presets.
        var gapPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var gapNumeric = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 64,
            Increment = 2,
            Value = Math.Clamp(wm.GapPx, 0, 64),
            FormatString = "0",
            Width = 104,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        gapNumeric.ValueChanged += (_, _) =>
        {
            if (gapNumeric.Value is not { } raw) return;
            var clamped = Math.Clamp((int)Math.Round((double)raw), 0, 64);
            if (clamped == core.Settings.WindowManagement.GapPx) return;
            mutateSettings(next => next.WindowManagement.GapPx = clamped, null);
        };
        gapPanel.Children.Add(gapNumeric);
        gapPanel.Children.Add(new TextBlock
        {
            Text = "px",
            FontSize = 12,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        });
        foreach (var presetPx in new[] { 0, 8, 16 })
        {
            var capturedPx = presetPx;
            var btn = SettingsUiKit.PillButton($"{capturedPx}", () =>
            {
                mutateSettings(next => next.WindowManagement.GapPx = capturedPx, null);
                refreshCurrentPane();
            }, theme, accent: wm.GapPx == capturedPx);
            btn.Padding = new Thickness(8, 4);
            gapPanel.Children.Add(btn);
        }

        // One-click Shortcut Presets (FancyZones / Rectangle / Magnet / Spectacle).
        var presetsWrap = new WrapPanel { Margin = new Thickness(14, 10, 14, 6) };
        var presetSpecs = new (WindowShortcutPreset Preset, string Title)[]
        {
            (WindowShortcutPreset.FancyZones, "FancyZones"),
            (WindowShortcutPreset.Rectangle, "Rectangle"),
            (WindowShortcutPreset.Magnet, "Magnet"),
            (WindowShortcutPreset.Spectacle, "Spectacle"),
        };

        foreach (var (preset, title) in presetSpecs)
        {
            var capturedPreset = preset;
            var capturedTitle = title;
            var count = WindowShortcutPresets.GetPreset(capturedPreset).Count;
            var isActive = string.Equals(wm.ActivePreset, capturedPreset.ToString(), StringComparison.OrdinalIgnoreCase);
            var btn = SettingsUiKit.PillButton($"{capturedTitle} ({count})", () => ApplyWindowShortcutPreset(capturedPreset), theme, accent: isActive);
            btn.Margin = new Thickness(0, 0, 8, 6);
            presetsWrap.Children.Add(btn);
        }

        var clearPresetBtn = SettingsUiKit.PillButton(L.T("Clear All", "清空预设"), () =>
        {
            ClearWindowCommandShortcuts();
            mutateSettings(next =>
            {
                next.WindowManagement.ActivePreset = "";
                RemoveWindowCommandHotkeys(next);
            }, L.T("Window management shortcuts cleared", "已清空窗口管理快捷键"));
            core.Index.InvalidateCustomization();
            refreshCurrentPane();
        }, theme, destructive: true);
        clearPresetBtn.Margin = new Thickness(0, 0, 0, 6);
        presetsWrap.Children.Add(clearPresetBtn);

        // Layouts & Rooms overview row.
        var layoutButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        layoutButtons.Children.Add(SettingsUiKit.PillButton(L.T("Manage Layouts", "管理布局"), () =>
            LaunchPaletteCommand(CommandId.WindowLayouts), theme));
        layoutButtons.Children.Add(SettingsUiKit.PillButton(L.T("Manage Rooms", "管理工作空间"), () =>
            LaunchPaletteCommand(CommandId.WindowRooms), theme));

        var layoutSummary = L.T(
            $"{core.WindowLayouts.Layouts.Count} saved layouts · {core.WindowLayouts.Rooms.Count} workspace rooms · {core.RoomParking.Count} parked windows",
            $"{core.WindowLayouts.Layouts.Count} 个已保存布局 · {core.WindowLayouts.Rooms.Count} 个工作空间 · {core.RoomParking.Count} 个暂存窗口");

        var controls = new List<Control>
        {
            SettingsUiKit.Section(
                L.T("Tiling & Multi-Monitor", "分屏与多显示器"),
                L.T("Precision window placement with Windows 11 DWM invisible-border compensation.", "支持 Windows 11 DWM 隐形边框精准补偿的多显示器分屏与窗口移动。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Window Management", "启用窗口管理"),
                        L.T("Enable tiling commands, Window Switcher, Layouts, and Workspace Rooms.", "启用分屏命令、窗口切换器、布局快照与工作空间功能。"),
                        wm.Enabled,
                        val => mutateSettings(next => next.WindowManagement.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Window Commands in Launcher", "在主搜索中显示窗口命令"),
                        L.T("Index all 39 window snapping and moving commands in root search.", "在主搜索中索引全部 39 项窗口分屏与移动命令。"),
                        wm.ShowInLauncher,
                        val => mutateSettings(next => next.WindowManagement.ShowInLauncher = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Window Gap", "窗口间距"),
                        L.T("Inner margin in pixels between tiled windows and monitor edges (0–64 px).", "平铺窗口之间以及与屏幕边缘的像素间距（0–64 px）。"),
                        gapPanel,
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Repeated Shortcut Cycling", "重复按键循环行为"),
                        L.T("Behavior when pressing the same snapping shortcut twice in a row.", "连续两次触发同一分屏命令时的循环切换策略。"),
                        cyclingOptions,
                        wm.Cycling,
                        val => mutateSettings(next => next.WindowManagement.Cycling = val, null),
                        theme,
                        width: 245),
                    SettingsUiKit.ToggleRow(
                        L.T("Wrap Across Displays", "跨显示器循环折返"),
                        L.T("Wrap from the last display back to the first when moving windows across monitors.", "在多显示器间移动窗口到达末尾屏幕时自动循环回到首屏。"),
                        wm.WrapDisplays,
                        val => mutateSettings(next => next.WindowManagement.WrapDisplays = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Keep Aspect Ratio on Display Move", "跨屏移动时保持宽高比"),
                        L.T("Preserve proportional window dimensions when moving between monitors of different sizes.", "在不同分辨率显示器之间移动窗口时保持原有比例。"),
                        wm.KeepAspectRatio,
                        val => mutateSettings(next => next.WindowManagement.KeepAspectRatio = val, null),
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("One-Click Shortcut Presets", "一键快捷键预设"),
                string.IsNullOrWhiteSpace(wm.ActivePreset)
                    ? L.T("Apply a familiar tiling keymap across Winstinct's window commands with one click.", "一键套用经典的窗口管理快捷键方案。")
                    : L.T($"Active preset: {wm.ActivePreset}. You can customize any individual shortcut in the table below.", $"当前预设：{wm.ActivePreset}。您仍可在下方列表中微调任意单条快捷键。"),
                [presetsWrap],
                theme),

            SettingsUiKit.Section(
                L.T("Layouts & Workspace Rooms", "窗口布局与工作空间"),
                null,
                [
                    SettingsUiKit.Row(
                        L.T("Saved Workspaces", "已保存的工作区"),
                        layoutSummary,
                        layoutButtons,
                        theme),
                ],
                theme),

            BuildFeatureCommandsSection(
                L.T("Layouts, Rooms & Window Switcher Shortcuts", "布局、工作空间与窗口切换快捷键"),
                L.T("Assign global hotkeys and aliases for Window Layouts, Workspace Rooms, and MRU Window Switcher.", "为「窗口布局」「工作空间」「切换窗口」与「反向切换窗口」绑定全局快捷键和别名。"),
                CommandCatalog.EntriesFor(
                    CommandId.WindowLayouts,
                    CommandId.WindowRooms,
                    CommandId.SwitchWindows,
                    CommandId.SwitchWindowsBackwards),
                theme),

            new TextBlock
            {
                Text = L.T($"All {core.Index.WindowCommands.Count} Window Commands", $"全部 {core.Index.WindowCommands.Count} 项窗口管理命令"),
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextPrimary,
                Margin = new Thickness(2, 4, 2, -6),
            },
        };

        controls.AddRange(BuildLauncherTable(
            core.Index.WindowCommands,
            L.T("Filter window commands (e.g. Left Half, Quarter, Display)…", "筛选窗口命令（如左半屏、三分之一、显示器）…"),
            L.T("No window commands match this filter.", "没有匹配的窗口命令。"),
            showAppIcons: false));

        return controls;
    }

    private void ApplyWindowShortcutPreset(WindowShortcutPreset preset)
    {
        var bindings = WindowShortcutPresets.GetPresetByEntryId(preset);
        ClearWindowCommandShortcuts();
        foreach (var (entryId, chord) in bindings)
        {
            core.Customization.SetHotkey(entryId, chord);
        }

        mutateSettings(next =>
        {
            RemoveWindowCommandHotkeys(next);
            foreach (var (entryId, chord) in bindings)
            {
                next.CommandHotkeys[entryId] = chord;
            }
            next.WindowManagement.ActivePreset = preset.ToString();
        }, L.T($"Applied {preset} preset ({bindings.Count} shortcuts)", $"已应用 {preset} 预设（{bindings.Count} 条快捷键）"));

        core.Index.InvalidateCustomization();
        refreshCurrentPane();
    }

    private void ClearWindowCommandShortcuts()
    {
        foreach (var entry in core.Index.WindowCommands)
        {
            core.Customization.SetHotkey(entry.PreferenceKey, null);
        }
    }

    private static void RemoveWindowCommandHotkeys(WinstinctSettings settings)
    {
        var keys = settings.CommandHotkeys.Keys
            .Where(k => k.StartsWith("window:", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var k in keys)
        {
            settings.CommandHotkeys.Remove(k);
        }
    }

    // ==================== 15. System Actions ====================

    private IReadOnlyList<Control> BuildSystemActions()
    {
        var sa = core.Settings.SystemActions;
        var ms = core.Settings.MenuSearch;
        var theme = Theme;

        var previewHudBtn = SettingsUiKit.PillButton(L.T("Preview Status Pill", "预览底部状态胶囊"), () =>
        {
            if (!core.Settings.SystemActions.ShowHud)
            {
                showToast(L.T("Enable Footer Status Pill first to preview", "请先启用底部状态胶囊再预览"), false);
                return;
            }
            core.Palette?.Toggle(forceShow: true);
            core.Palette?.ShowVolumeNotice(0.68, isMuted: false, isMic: false);
        }, theme);

        // Menu Search excluded apps chips.
        var menuChips = BuildRemovableChips(
            ms.ExcludedApps,
            captured => mutateSettings(next => next.MenuSearch.ExcludedApps.RemoveAll(a => string.Equals(a, captured, StringComparison.OrdinalIgnoreCase)), null),
            theme);

        var addMenuExcludePanel = BuildInlineTextAction(
            "",
            L.T("Process name (e.g. Taskmgr)", "进程名（如 Taskmgr）"),
            200,
            12.5,
            L.T("Exclude", "排除"),
            name =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                mutateSettings(next => next.MenuSearch.ExcludedApps.Add(name), L.T($"Excluded {name} from Menu Search", $"已从菜单搜索排除 {name}"));
                refreshCurrentPane();
            },
            theme);

        var controls = new List<Control>
        {
            SettingsUiKit.Section(
                L.T("System Controls & Status Feedback", "系统控制与状态反馈"),
                L.T("Execute native Windows power, audio, media, shell, and hardware controls directly from Winstinct.", "直接从 Winstinct 执行原生 Windows 电源、音量、媒体、外观与设备控制。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable System Actions", "启用系统操作"),
                        L.T("Allow running built-in Windows system commands.", "允许运行内置的 Windows 系统操作命令。"),
                        sa.Enabled,
                        val => mutateSettings(next => next.SystemActions.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show System Actions in Launcher", "在主搜索中显示系统操作"),
                        L.T("Index all 32 power, audio, media, and shell commands in root search.", "在主搜索中索引全部 32 项电源、音量、媒体与系统命令。"),
                        sa.ShowInLauncher,
                        val => mutateSettings(next =>
                        {
                            next.SystemActions.ShowInLauncher = val;
                            next.ShowSystemActions = val;
                        }, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Footer Status Pill", "在底部栏显示状态提示胶囊"),
                        L.T("Display inline Liquid Glass feedback inside the palette footer when adjusting volume, mute, or system toggles.", "调节音量、静音或触发系统开关时，在启动器底部液态玻璃胶囊内即时显示状态，不再弹出外部悬浮窗。"),
                        sa.ShowHud,
                        val => mutateSettings(next => next.SystemActions.ShowHud = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Confirm Destructive Actions", "危险操作前提示确认"),
                        L.T("Require confirmation before Restart, Shut Down, Log Out, Empty Recycle Bin, or Quit All Apps.", "执行重启、关机、注销、清空回收站或退出全部应用前弹出确认界面。"),
                        sa.ConfirmDestructive,
                        val => mutateSettings(next => next.SystemActions.ConfirmDestructive = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Integrated Footer Pill Preview", "底部液态玻璃胶囊预览"),
                        L.T("Preview how volume and status feedback appear inline inside Winstinct's footer bar.", "在 Winstinct 启动器底部的液态玻璃胶囊内预览音量与状态提示效果。"),
                        previewHudBtn,
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Application Menu Search", "应用菜单搜索"),
                L.T("Crawl and invoke native Win32 menu bar items from the foreground app.", "实时检索并触发当前前台应用的原生菜单栏命令。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Menu Search", "启用应用菜单搜索"),
                        L.T("Expose the Search App Menus command inside the launcher.", "在启动器中启用「搜索应用菜单」命令。"),
                        ms.Enabled,
                        val => mutateSettings(next => next.MenuSearch.Enabled = val, null),
                        theme),
                    menuChips,
                    SettingsUiKit.Row(L.T("Add Excluded Process", "添加排除进程"), null, addMenuExcludePanel, theme),
                ],
                theme),

            BuildFeatureCommandsSection(
                L.T("Menu Search Command & Shortcut", "应用菜单搜索快捷键"),
                L.T("Bind a global hotkey to search menus of the active window instantly.", "为「搜索应用菜单」绑定全局快捷键，一键搜索当前窗口菜单栏。"),
                CommandCatalog.EntriesFor(CommandId.SearchMenuItems),
                theme),

            new TextBlock
            {
                Text = L.T($"All {core.Index.SystemActions.Count} System Actions", $"全部 {core.Index.SystemActions.Count} 项系统操作"),
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextPrimary,
                Margin = new Thickness(2, 4, 2, -6),
            },
        };

        controls.AddRange(BuildLauncherTable(
            core.Index.SystemActions,
            L.T("Filter system actions (e.g. Volume, Sleep, Bluetooth, Dark Mode)…", "筛选系统操作（如音量、休眠、蓝牙、深色模式）…"),
            L.T("No system actions match this filter.", "没有匹配的系统操作。"),
            showAppIcons: false));

        return controls;
    }

    // ==================== 16. Floating Notes ====================

    private IReadOnlyList<Control> BuildFloatingNotes()
    {
        var notes = core.Settings.Notes;
        var theme = Theme;
        var noteCount = core.Notes.LoadAll().Count;

        var folderControls = BuildFolderPathControls(
            notes.FolderPath,
            AppPaths.NotesDir,
            230,
            L.T("Open Notes Folder", "打开便签目录"),
            core.NotesDirectory,
            custom => mutateSettings(next => next.Notes.FolderPath = custom, L.T("Notes folder updated", "便签目录已更新")),
            theme);

        var openNotesBtn = SettingsUiKit.PillButton(L.T("Open Floating Notes", "打开悬浮便签"), () =>
        {
            if (core.OpenNoteWindow is { } openNote)
            {
                openNote(null);
            }
            else
            {
                LaunchPaletteCommand(CommandId.ShowNotes);
            }
        }, theme, accent: true);

        return
        [
            BuildFeatureCommandsSection(
                L.T("Commands & Shortcuts", "命令与快捷键"),
                L.T("Bind global shortcuts to toggle Floating Notes, create a note, or search notes anywhere.", "为「悬浮便签」「新建便签」与「搜索便签」绑定全局快捷键或搜索别名。"),
                CommandCatalog.EntriesFor(CommandId.ShowNotes, CommandId.CreateNote, CommandId.SearchNotes),
                theme),

            SettingsUiKit.Section(
                L.T("Floating Markdown Notes", "悬浮 Markdown 便签"),
                L.T("Always-on-top scratchpad notes stored as clean plain UTF-8 .md files with zero lock-in.", "置顶悬浮 Markdown 便签，以纯文本 UTF-8 .md 文件直接保存，无私有数据库锁定。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Floating Notes", "启用悬浮便签"),
                        L.T("Enable Show Floating Notes, Create Quick Note, and Search Notes commands.", "启用「显示悬浮便签」「新建便签」与「搜索便签」命令。"),
                        notes.Enabled,
                        val => mutateSettings(next => next.Notes.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Render Markdown Preview", "渲染 Markdown 预览"),
                        L.T("Enable live Markdown typography, headings, code blocks, and clickable checklists.", "启用实时 Markdown 排版、标题、代码块与可点击待办勾选框。"),
                        notes.RenderMarkdown,
                        val => mutateSettings(next => next.Notes.RenderMarkdown = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Formatting Bar", "显示格式工具栏"),
                        L.T("Display quick Markdown formatting buttons (Bold, Italic, Heading, List, Checklist, Code).", "在便签顶部显示加粗、斜体、标题、列表、复选框与代码快捷栏。"),
                        notes.ShowFormattingBar,
                        val => mutateSettings(next => next.Notes.ShowFormattingBar = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Always on Top", "窗口始终置顶"),
                        L.T("Keep the floating notes window above normal application windows.", "让悬浮便签窗口保持在其他常规窗口之上。"),
                        notes.AlwaysOnTop,
                        val => mutateSettings(next => next.Notes.AlwaysOnTop = val, null),
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Storage & Quick Launch", "存储目录与快速打开"),
                null,
                [
                    SettingsUiKit.Row(
                        L.T("Notes Folder (Markdown)", "便签存储目录（Markdown）"),
                        core.NotesDirectory,
                        folderControls,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Saved Notes", "当前已保存便签"),
                        L.T($"{noteCount} Markdown note(s) stored locally", $"本地已保存 {noteCount} 篇 Markdown 便签"),
                        openNotesBtn,
                        theme),
                ],
                theme),
        ];
    }

    // ==================== 17. Dictionary ====================

    private IReadOnlyList<Control> BuildDictionary()
    {
        var dict = core.Settings.Dictionary;
        var theme = Theme;

        var scopeOptions = new (DictionaryScope Value, string Label)[]
        {
            (DictionaryScope.All, L.T("All (Dictionary + Thesaurus)", "全部（词典 + 同义词）")),
            (DictionaryScope.Dictionary, L.T("Dictionary Definitions", "仅词典释义")),
            (DictionaryScope.Thesaurus, L.T("Thesaurus (Synonyms & Antonyms)", "仅同义词 / 反义词")),
        };

        var folderActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        folderActions.Children.Add(SettingsUiKit.PillButton(L.T("Open Dictionary Folder", "打开词典目录"), () =>
        {
            Directory.CreateDirectory(AppPaths.DictionaryDir);
            AppLauncher.Open(AppPaths.DictionaryDir);
        }, theme));
        folderActions.Children.Add(SettingsUiKit.PillButton(L.T("Define Word", "打开查词"), () =>
            LaunchPaletteCommand(CommandId.DefineWord), theme, accent: true));

        return
        [
            BuildFeatureCommandsSection(
                L.T("Commands & Shortcuts", "命令与快捷键"),
                L.T("Assign an alias or global hotkey to open Define Word directly.", "为「查词释义」配置搜索别名或全局快捷键。"),
                CommandCatalog.EntriesFor(CommandId.DefineWord),
                theme),

            SettingsUiKit.Section(
                L.T("Offline Dictionary & Thesaurus", "离线词典与同义词库"),
                L.T("Instant zero-network English/Chinese definitions, IPA phonetics, synonyms, and morphological stemming.", "零网络依赖的极速中英词典，支持音标、同义词、反义词与英文词形还原。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Dictionary", "启用离线词典"),
                        L.T("Expose the Define Word command inside Winstinct.", "在 Winstinct 中启用「查词 / 词典」命令。"),
                        dict.Enabled,
                        val => mutateSettings(next => next.Dictionary.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show “Define Word” Fallback", "显示「查词」回退命令"),
                        L.T("Offer one-key word definition lookup under fallback actions when typing a word.", "在主搜索输入单词时于回退区提供一键查词入口。"),
                        dict.ShowFallback,
                        val => mutateSettings(next => next.Dictionary.ShowFallback = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Default Lookup Scope", "默认查询范围"),
                        L.T("Initial filter applied when opening Define Word (switch anytime with Ctrl+P).", "打开词典时的默认筛选模式（可随时按 Ctrl+P 切换）。"),
                        scopeOptions,
                        dict.DefaultScope,
                        val => mutateSettings(next => next.Dictionary.DefaultScope = val, null),
                        theme,
                        width: 245),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Built-in Lexicon & External Packs", "内置词库与扩展词典包"),
                L.T("Drop optional SQLite dictionary packs (.db / .sqlite) into the dictionary folder to expand coverage offline.", "可将可选的 SQLite 词典包（.db / .sqlite）放入词典目录以离线扩展词量。"),
                [
                    SettingsUiKit.Row(
                        L.T("Built-in Bilingual Lexicon", "内置中英双语词库"),
                        L.T("Ships bundled inside Winstinct with IPA phonetics, Chinese glosses, and stemmer.", "随 Winstinct 内置，包含音标、中文释义、例句与词形还原引擎。"),
                        SettingsUiKit.StatusPill(
                            L.T($"{DictionaryEngine.BuiltInEntries.Count} entries", $"{DictionaryEngine.BuiltInEntries.Count} 词条"),
                            SettingsUiKit.SuccessBrush(theme),
                            theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("External SQLite Dictionary Packs", "外部 SQLite 词典包"),
                        L.T($"{core.Dictionary.LoadedPackCount} external pack(s) loaded from {AppPaths.DictionaryDir}",
                            $"已从 {AppPaths.DictionaryDir} 加载 {core.Dictionary.LoadedPackCount} 个外部词典包"),
                        folderActions,
                        theme),
                ],
                theme),
        ];
    }

    // ==================== 18. Custom Commands ====================

    private IReadOnlyList<Control> BuildCustomCommands()
    {
        var cc = core.Settings.CustomCommands;
        var theme = Theme;

        var autoControls = BuildFolderPathControls(
            cc.AutomationsFolderPath,
            AppPaths.AutomationsDir,
            230,
            L.T("Open Folder", "打开目录"),
            core.AutomationsDirectory,
            custom => mutateSettings(next => next.CustomCommands.AutomationsFolderPath = custom, L.T("Automations folder updated", "自动化脚本目录已更新")),
            theme);

        var commandActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (core.CustomCommands.All.Count == 0)
        {
            commandActions.Children.Add(SettingsUiKit.PillButton(L.T("Seed Starter Examples", "添加示例命令"), () =>
            {
                var added = core.CustomCommands.SeedExamplesIfEmpty().Count;
                core.Index.InvalidateCustomization();
                showToast(added > 0
                    ? L.T($"Added {added} starter commands", $"已添加 {added} 条示例命令")
                    : L.T("Custom commands already populated", "自定义命令列表已有内容"), false);
                refreshCurrentPane();
            }, theme));
        }
        commandActions.Children.Add(SettingsUiKit.PillButton(L.T("Create Custom Command", "新建自定义命令"), () =>
            LaunchPaletteCommand(CommandId.CreateCustomCommand), theme, accent: true));

        var commandRows = new List<Control>
        {
            SettingsUiKit.Row(
                L.T("Manage Script Commands", "管理自定义脚本命令"),
                L.T($"{core.CustomCommands.All.Count} saved command(s) in {AppPaths.CustomCommands}",
                    $"共 {core.CustomCommands.All.Count} 条命令（{AppPaths.CustomCommands}）"),
                commandActions,
                theme),
        };

        if (core.CustomCommands.All.Count == 0)
        {
            commandRows.Add(BuildEmptyNote(
                L.T(
                    "No custom commands saved yet. Click “Create Custom Command” to add PowerShell, CMD, WSL, or executable scripts.",
                    "尚未保存自定义命令。点击「新建自定义命令」添加 PowerShell、CMD、WSL 或可执行脚本。"),
                theme));
        }
        else
        {
            foreach (var cmd in core.CustomCommands.All)
            {
                var captured = cmd;
                var metaParts = new List<string> { captured.Shell.ToString(), captured.OutputMode.ToString() };
                if (captured.EffectiveAlias is { } alias) metaParts.Add($"alias: {alias}");
                if (captured.Arguments.Count > 0) metaParts.Add(L.T($"{captured.Arguments.Count} arg(s)", $"{captured.Arguments.Count} 参数"));
                var previewCmd = captured.Command.Length > 56 ? captured.Command[..56] + "…" : captured.Command;
                var subtitle = $"{string.Join(" · ", metaParts)}  —  {previewCmd}";

                var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                var enableToggle = SettingsUiKit.CreateToggleSwitch(captured.IsEnabled, nextEnabled =>
                {
                    var latest = core.CustomCommands.Find(captured.Id);
                    if (latest is null || nextEnabled == latest.IsEnabled) return;
                    core.CustomCommands.Update(latest with { IsEnabled = nextEnabled });
                    core.Index.InvalidateCustomization();
                });

                var delBtn = SettingsUiKit.PillButton(L.T("Delete", "删除"), () =>
                {
                    if (core.CustomCommands.Delete(captured.Id))
                    {
                        core.Index.InvalidateCustomization();
                        showToast(L.T($"Deleted “{captured.Name}”", $"已删除「{captured.Name}」"), false);
                        refreshCurrentPane();
                    }
                }, theme, destructive: true);
                delBtn.Padding = new Thickness(9, 4);

                trailing.Children.Add(BuildItemShortcutRecorder($"customcmd:{captured.Id}", captured.Name, theme));
                trailing.Children.Add(enableToggle);
                trailing.Children.Add(delBtn);

                var row = new Grid { Margin = new Thickness(14, 10, 14, 10), ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var badge = SettingsUiKit.CreateIconBadge(captured.IconGlyph ?? "\uE756", IconTint.Orange, size: 24);
                badge.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(badge);

                var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                labels.Children.Add(new TextBlock
                {
                    Text = captured.Name,
                    FontSize = 13.5,
                    FontWeight = FontWeight.Medium,
                    Foreground = theme.TextPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                labels.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 11.5,
                    Foreground = theme.TextSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                Grid.SetColumn(labels, 1);
                row.Children.Add(labels);

                Grid.SetColumn(trailing, 2);
                row.Children.Add(trailing);
                commandRows.Add(row);
            }
        }

        return
        [
            BuildFeatureCommandsSection(
                L.T("Commands & Shortcuts", "命令与快捷键"),
                L.T("Assign aliases or hotkeys for Custom Commands, Shell Runner, and Windows Automations.", "为「自定义命令」「新建命令」「运行终端命令」与「Windows 自动化」配置别名和快捷键。"),
                CommandCatalog.EntriesFor(
                    CommandId.SearchCustomCommands,
                    CommandId.CreateCustomCommand,
                    CommandId.RunShellCommand,
                    CommandId.WindowsAutomations),
                theme),

            SettingsUiKit.Section(
                L.T("Custom Commands & Automations", "自定义命令与自动化"),
                L.T("Run PowerShell, CMD, WSL, or native executables with streaming ANSI output and safe Job Object process cleanup.",
                    "支持运行 PowerShell、CMD、WSL 或本地可执行程序，具备流式彩色输出与安全进程树清理。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Custom Commands", "启用自定义命令"),
                        L.T("Enable Search Custom Commands, Create Custom Command, and Windows Automations.", "启用自定义命令搜索、新建与 Windows 自动化发现。"),
                        cc.Enabled,
                        val => mutateSettings(next => next.CustomCommands.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Custom Commands in Launcher", "在主搜索中显示自定义命令"),
                        L.T("Surface enabled custom commands and their aliases in root search.", "在主搜索中直接匹配已启用的自定义命令及其别名。"),
                        cc.ShowInLauncher,
                        val => mutateSettings(next => next.CustomCommands.ShowInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show “Run in Shell” Fallback", "显示「在终端运行」回退命令"),
                        L.T("Allow running an ad-hoc shell command directly from the fallback section.", "允许从搜索底部回退区直接运行临时终端命令。"),
                        cc.ShowShellFallback,
                        val => mutateSettings(next => next.CustomCommands.ShowShellFallback = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Automations Scripts Folder", "自动化脚本目录"),
                        core.AutomationsDirectory,
                        autoControls,
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T($"Saved Custom Commands ({core.CustomCommands.All.Count})", $"已保存的自定义命令 ({core.CustomCommands.All.Count})"),
                null,
                commandRows,
                theme),
        ];
    }

    // ==================== 19. AI & MCP ====================

    private IReadOnlyList<Control> BuildAiMcp()
    {
        var ai = core.Settings.AI;
        var theme = Theme;

        var providers = ai.Providers.Count > 0 ? ai.Providers : AIProviderConfig.BuiltInDefaults().ToList();
        var activeProvider = providers.FirstOrDefault(p => string.Equals(p.Id, ai.DefaultProviderId, StringComparison.OrdinalIgnoreCase))
            ?? providers[0];

        var providerOptions = providers
            .Select(p => (p.Id, $"{p.Name} ({p.Kind})"))
            .ToList();

        // DPAPI SecretVault API key for the active provider (never persisted in settings.json).
        var keySlot = $"ai:{activeProvider.Id}:apiKey";
        var hasSavedKey = SecretVault.Has(keySlot);
        var keyIsOptional = activeProvider.Kind is AIProviderKind.Ollama or AIProviderKind.InstalledCli;

        var apiKeyBox = SettingsUiKit.CreateTextInput(
            placeholder: hasSavedKey
                ? L.T("•••••••••••••••• (saved in vault)", "••••••••••••••••（已加密保存）")
                : keyIsOptional
                    ? L.T("Optional for local provider", "本地提供方可选")
                    : L.T("Enter API key (DPAPI encrypted)…", "输入 API Key（DPAPI 加密保存）…"),
            width: 220,
            fontSize: 12.5,
            passwordChar: '•');
        var keyControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        keyControls.Children.Add(SettingsUiKit.StatusPill(
            hasSavedKey ? L.T("Saved", "已保存") : keyIsOptional ? L.T("Optional", "可选") : L.T("Not Set", "未配置"),
            hasSavedKey ? SettingsUiKit.SuccessBrush(theme) : keyIsOptional ? theme.TextSecondary : SettingsUiKit.WarningBrush(theme),
            theme));
        keyControls.Children.Add(apiKeyBox);
        keyControls.Children.Add(SettingsUiKit.PillButton(L.T("Save Key", "保存密钥"), () =>
        {
            var raw = apiKeyBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                showToast(L.T("Enter an API key first", "请先输入 API Key"), true);
                return;
            }
            SecretVault.Set(keySlot, raw);
            showToast(L.T($"API key for {activeProvider.Name} encrypted in Windows DPAPI vault", $"{activeProvider.Name} 的密钥已通过 Windows DPAPI 加密保存"), false);
            refreshCurrentPane();
        }, theme, accent: true));
        if (hasSavedKey)
        {
            keyControls.Children.Add(SettingsUiKit.PillButton(L.T("Clear", "清除"), () =>
            {
                SecretVault.Remove(keySlot);
                showToast(L.T($"Cleared API key for {activeProvider.Name}", $"已清除 {activeProvider.Name} 的密钥"), false);
                refreshCurrentPane();
            }, theme, destructive: true));
        }

        // Default model input
        var modelControls = BuildInlineTextAction(
            ai.DefaultModel,
            activeProvider.DefaultModel,
            210,
            12.5,
            L.T("Apply", "应用"),
            nextModel =>
            {
                if (string.IsNullOrWhiteSpace(nextModel)) return;
                mutateSettings(next => next.AI.DefaultModel = nextModel, L.T($"Default model set to {nextModel}", $"默认模型已设为 {nextModel}"));
            },
            theme);

        // System prompt editor
        var promptBox = SettingsUiKit.CreateTextEditor(
            text: ai.SystemPrompt,
            placeholder: L.T("Optional global system instructions appended to Quick AI and new chats…", "可选的全局系统提示词，应用于快捷 AI 与新对话…"),
            height: 74,
            fontSize: 12.5);
        var promptStack = new StackPanel { Spacing = 8, Margin = new Thickness(14, 10, 14, 12) };
        promptStack.Children.Add(new TextBlock
        {
            Text = L.T("Default System Prompt", "默认系统提示词"),
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextPrimary,
        });
        promptStack.Children.Add(promptBox);
        var savePromptBtn = SettingsUiKit.PillButton(L.T("Save System Prompt", "保存系统提示词"), () =>
        {
            var nextPrompt = promptBox.Text?.Trim() ?? "";
            mutateSettings(next => next.AI.SystemPrompt = nextPrompt, L.T("System prompt saved", "系统提示词已保存"));
        }, theme, accent: true);
        savePromptBtn.HorizontalAlignment = HorizontalAlignment.Right;
        promptStack.Children.Add(savePromptBtn);

        // Quick launch buttons
        var aiLaunchButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        aiLaunchButtons.Children.Add(SettingsUiKit.PillButton(L.T("Quick AI", "快捷 AI"), () =>
            LaunchPaletteCommand(CommandId.QuickAI), theme));
        aiLaunchButtons.Children.Add(SettingsUiKit.PillButton(L.T("Open AI Chat", "打开 AI 对话"), () =>
        {
            if (core.OpenAIChatWindow is { } openChat) openChat(null);
            else LaunchPaletteCommand(CommandId.AIChat);
        }, theme, accent: true));

        // Translate target language input
        var translateControls = BuildInlineTextAction(
            ai.TranslateTargetLanguage,
            "English / 简体中文 / 日本語",
            175,
            12.5,
            L.T("Apply", "应用"),
            lang =>
            {
                if (string.IsNullOrWhiteSpace(lang)) return;
                mutateSettings(next => next.AI.TranslateTargetLanguage = lang, L.T($"Translate language set to {lang}", $"默认翻译语言已设为 {lang}"));
            },
            theme);

        // Monthly Token Usage summary
        var monthStartUtc = new DateTimeOffset(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var usage = core.AIChats.GetUsageSummary(monthStartUtc);
        var usageRows = new List<Control>
        {
            SettingsUiKit.Row(
                L.T("Current Month Usage", "本月累计用量"),
                L.T(
                    $"{usage.TotalTokens:N0} total tokens ({usage.TotalTokensIn:N0} in · {usage.TotalTokensOut:N0} out) across {usage.TotalRequests} request(s)",
                    $"共 {usage.TotalTokens:N0} tokens（输入 {usage.TotalTokensIn:N0} · 输出 {usage.TotalTokensOut:N0}），累计 {usage.TotalRequests} 次请求"),
                SettingsUiKit.StatusPill($"${usage.TotalEstimatedCostUsd:0.00}", SettingsUiKit.AccentBrush(theme), theme),
                theme),
        };
        foreach (var modelUsage in usage.ByModel.Take(8))
        {
            usageRows.Add(SettingsUiKit.Row(
                $"{modelUsage.ProviderId} / {modelUsage.Model}",
                L.T($"{modelUsage.RequestCount} request(s) · {modelUsage.TokensIn:N0} in · {modelUsage.TokensOut:N0} out",
                    $"{modelUsage.RequestCount} 次请求 · 输入 {modelUsage.TokensIn:N0} · 输出 {modelUsage.TokensOut:N0}"),
                SettingsUiKit.StatusPill($"{modelUsage.TotalTokens:N0} tok", theme.TextSecondary, theme),
                theme));
        }

        // MCP Servers list + inline Add form
        var mcpRows = new List<Control>();
        if (ai.McpServers.Count == 0)
        {
            mcpRows.Add(BuildEmptyNote(
                L.T(
                    "No MCP servers configured yet. Add a remote HTTP/SSE endpoint or local Stdio command below, then mention @handle in AI Chat.",
                    "尚未配置 MCP 服务器。在下方添加远程 HTTP/SSE 或本地 Stdio 服务器后，即可在 AI 对话中通过 @handle 调用工具。"),
                theme,
                verticalMargin: 10));
        }
        else
        {
            foreach (var srv in ai.McpServers)
            {
                var capturedSrv = srv;
                var detail = capturedSrv.Transport == MCPTransportKind.HttpSse
                    ? $"@{capturedSrv.Handle} · HTTP/SSE · {capturedSrv.EndpointUrl}"
                    : $"@{capturedSrv.Handle} · Stdio · {capturedSrv.Command} {string.Join(' ', capturedSrv.Arguments)}".Trim();

                var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                var toggle = SettingsUiKit.CreateToggleSwitch(capturedSrv.Enabled, enabled =>
                {
                    mutateSettings(next =>
                    {
                        var idx = next.AI.McpServers.FindIndex(x => string.Equals(x.Id, capturedSrv.Id, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0) next.AI.McpServers[idx] = next.AI.McpServers[idx] with { Enabled = enabled };
                    }, null);
                });

                var removeBtn = SettingsUiKit.PillButton(L.T("Remove", "移除"), () =>
                {
                    mutateSettings(next => next.AI.McpServers.RemoveAll(x => string.Equals(x.Id, capturedSrv.Id, StringComparison.OrdinalIgnoreCase)),
                        L.T($"Removed MCP server @{capturedSrv.Handle}", $"已移除 MCP 服务器 @{capturedSrv.Handle}"));
                    refreshCurrentPane();
                }, theme, destructive: true);
                removeBtn.Padding = new Thickness(9, 4);

                trailing.Children.Add(toggle);
                trailing.Children.Add(removeBtn);
                mcpRows.Add(SettingsUiKit.Row(capturedSrv.Name, detail, trailing, theme));
            }
        }

        // Inline Add MCP Server row
        var mcpHandleBox = SettingsUiKit.CreateTextInput(placeholder: L.T("handle (e.g. github)", "句柄（如 github）"), width: 125, fontSize: 12);
        var mcpNameBox = SettingsUiKit.CreateTextInput(placeholder: L.T("Display Name", "显示名称"), width: 125, fontSize: 12);
        var mcpTransportCombo = new ComboBox
        {
            Width = 105,
            MinHeight = 30,
            FontSize = 12,
            ItemsSource = new[] { "HTTP / SSE", "Stdio" },
            SelectedIndex = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var mcpTargetBox = SettingsUiKit.CreateTextInput(placeholder: L.T("https://… or command + args", "https://… 或命令与参数"), width: 215, fontSize: 12);

        var addMcpWrap = new WrapPanel { Margin = new Thickness(14, 10, 14, 10) };
        foreach (var ctrl in new Control[] { mcpHandleBox, mcpNameBox, mcpTransportCombo, mcpTargetBox })
        {
            ctrl.Margin = new Thickness(0, 0, 6, 6);
            addMcpWrap.Children.Add(ctrl);
        }
        var addMcpBtn = SettingsUiKit.PillButton(L.T("Add Server", "添加服务器"), () =>
        {
            var handle = MCPSlug.NormalizeHandle(mcpHandleBox.Text);
            var target = mcpTargetBox.Text?.Trim() ?? "";
            if (!MCPSlug.IsValidHandle(handle))
            {
                showToast(L.T("Enter a valid lowercase handle (e.g. github or local-fs)", "请输入有效的英文小写句柄（如 github）"), true);
                return;
            }
            if (string.IsNullOrWhiteSpace(target))
            {
                showToast(L.T("Enter an endpoint URL or Stdio command", "请输入服务器 URL 或 Stdio 命令"), true);
                return;
            }

            var isStdio = mcpTransportCombo.SelectedIndex == 1;
            var name = string.IsNullOrWhiteSpace(mcpNameBox.Text) ? handle : mcpNameBox.Text.Trim();
            MCPServerConfig cfg;
            if (isStdio)
            {
                var tokens = CommandInvocationBuilder.TokenizeCommandLine(target);
                if (tokens.Count == 0) return;
                cfg = new MCPServerConfig(
                    Id: Guid.NewGuid().ToString("N")[..10],
                    Handle: handle,
                    Name: name,
                    Transport: MCPTransportKind.Stdio,
                    EndpointUrl: null,
                    Command: tokens[0],
                    Arguments: tokens.Skip(1).ToList(),
                    EnvVars: new Dictionary<string, string>(),
                    Enabled: true);
            }
            else
            {
                cfg = new MCPServerConfig(
                    Id: Guid.NewGuid().ToString("N")[..10],
                    Handle: handle,
                    Name: name,
                    Transport: MCPTransportKind.HttpSse,
                    EndpointUrl: target,
                    Command: null,
                    Arguments: [],
                    EnvVars: new Dictionary<string, string>(),
                    Enabled: true);
            }

            mutateSettings(next =>
            {
                next.AI.McpServers.RemoveAll(s => string.Equals(s.Handle, handle, StringComparison.OrdinalIgnoreCase));
                next.AI.McpServers.Add(cfg);
            }, L.T($"Added MCP server @{handle}", $"已添加 MCP 服务器 @{handle}"));
            refreshCurrentPane();
        }, theme, accent: true);
        addMcpBtn.Margin = new Thickness(0, 0, 6, 6);
        addMcpWrap.Children.Add(addMcpBtn);
        var browseMcpBtn = SettingsUiKit.PillButton(L.T("Inspect Servers", "查看服务器"), () =>
            LaunchPaletteCommand(CommandId.McpServers), theme);
        browseMcpBtn.Margin = new Thickness(0, 0, 0, 6);
        addMcpWrap.Children.Add(browseMcpBtn);
        mcpRows.Add(addMcpWrap);

        // MCP Trust rules (core.MCPTrust.ListAllowed())
        var trustRules = core.MCPTrust.ListAllowed();
        var trustRows = new List<Control>();
        if (trustRules.Count == 0)
        {
            trustRows.Add(BuildEmptyNote(
                L.T(
                    "No persistent MCP tool approvals saved yet. Tools prompt for Allow Once, Always Allow, or Deny before executing.",
                    "当前无持久化的 MCP 工具授权。首次调用工具时将询问「仅允许一次」「始终允许」或「拒绝」。"),
                theme));
        }
        else
        {
            foreach (var rule in trustRules)
            {
                var capturedRule = rule;
                var granted = capturedRule.GrantedAtUtc == DateTimeOffset.UnixEpoch
                    ? L.T("Always allowed", "已始终允许")
                    : L.T($"Allowed on {capturedRule.GrantedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}", $"授权于 {capturedRule.GrantedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}");
                var revokeBtn = SettingsUiKit.PillButton(L.T("Revoke", "撤销"), () =>
                {
                    if (core.MCPTrust.Revoke(capturedRule.ServerHandle, capturedRule.ToolName))
                    {
                        showToast(L.T($"Revoked @{capturedRule.ServerHandle} · {capturedRule.ToolName}", $"已撤销 @{capturedRule.ServerHandle} · {capturedRule.ToolName}"), false);
                        refreshCurrentPane();
                    }
                }, theme, destructive: true);
                revokeBtn.Padding = new Thickness(9, 4);
                trustRows.Add(SettingsUiKit.Row($"@{capturedRule.ServerHandle} · {capturedRule.ToolName}", granted, revokeBtn, theme));
            }

            if (trustRules.Count >= 2)
            {
                trustRows.Add(SettingsUiKit.Row(
                    L.T("Revoke All MCP Tool Approvals", "撤销全部 MCP 工具授权"),
                    L.T("Clear all Always Allow grants across every MCP server.", "清除所有 MCP 服务器的持久化工具授权。"),
                    SettingsUiKit.PillButton(L.T("Revoke All", "全部撤销"), () =>
                    {
                        core.MCPTrust.Clear();
                        showToast(L.T("All MCP trust rules revoked", "已撤销全部 MCP 授权规则"), false);
                        refreshCurrentPane();
                    }, theme, destructive: true),
                    theme));
            }
        }

        var aiSessionCount = core.AIChats.ListSessions(50).Count;
        var aiPresetCount = core.AIChats.ListPresets().Count;

        return
        [
            SettingsUiKit.Section(
                L.T("AI Providers & Chat", "AI 服务提供方与对话"),
                L.T("Bring-your-own-key streaming AI for OpenAI, Anthropic, Gemini, OpenRouter, Ollama, and local CLIs. API keys stay encrypted in Windows DPAPI.",
                    "自带密钥的流式 AI 引擎，支持 OpenAI、Anthropic、Gemini、OpenRouter、本地 Ollama 与 CLI；密钥均经 Windows DPAPI 加密存储。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Winstinct AI", "启用 Winstinct AI"),
                        L.T("Enable Quick AI, multi-session AI Chat, and Quick Actions.", "启用快捷 AI、多会话 AI 对话窗与划词快捷操作。"),
                        ai.Enabled,
                        val => mutateSettings(next => next.AI.Enabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Default Provider", "默认服务提供方"),
                        L.T($"Endpoint: {(string.IsNullOrWhiteSpace(activeProvider.BaseUrl) ? activeProvider.CliExecutable : activeProvider.BaseUrl)}",
                            $"端点：{(string.IsNullOrWhiteSpace(activeProvider.BaseUrl) ? activeProvider.CliExecutable : activeProvider.BaseUrl)}"),
                        providerOptions,
                        activeProvider.Id,
                        val =>
                        {
                            var chosen = providers.FirstOrDefault(p => string.Equals(p.Id, val, StringComparison.OrdinalIgnoreCase));
                            mutateSettings(next =>
                            {
                                next.AI.DefaultProviderId = val;
                                if (chosen is not null && !string.IsNullOrWhiteSpace(chosen.DefaultModel))
                                {
                                    next.AI.DefaultModel = chosen.DefaultModel;
                                }
                            }, null);
                            refreshCurrentPane();
                        },
                        theme,
                        width: 245),
                    SettingsUiKit.Row(
                        L.T($"{activeProvider.Name} API Key", $"{activeProvider.Name} API 密钥"),
                        L.T("Stored strictly in Windows DPAPI vault (secrets.dpapi) — never written to settings.json.", "仅加密保存于 Windows DPAPI 密钥库（secrets.dpapi），绝不写入 settings.json。"),
                        keyControls,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Default Model", "默认模型"),
                        L.T("Model ID used for Quick AI, new chat sessions, and Quick Actions.", "用于快捷 AI、新对话及划词操作的默认模型名称。"),
                        modelControls,
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Expand Thinking Blocks", "展开推理过程块"),
                        L.T("Automatically expand reasoning / <think> sections inside AI replies.", "在 AI 回复中默认展开推理思考过程块。"),
                        ai.ExpandThinking,
                        val => mutateSettings(next => next.AI.ExpandThinking = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Web Search Tool", "启用联网检索"),
                        L.T("Allow supported models and presets to include live web citations.", "允许支持的模型与预设附带实时网络来源引用。"),
                        ai.WebSearchEnabled,
                        val => mutateSettings(next => next.AI.WebSearchEnabled = val, null),
                        theme),
                    promptStack,
                    SettingsUiKit.Row(
                        L.T("Launch AI Workspace", "快速打开 AI 工作区"),
                        L.T($"{aiSessionCount} saved session(s) · {aiPresetCount} preset(s)",
                            $"已保存 {aiSessionCount} 个会话 · {aiPresetCount} 个预设"),
                        aiLaunchButtons,
                        theme),
                ],
                theme),

            BuildFeatureCommandsSection(
                L.T("AI & MCP Commands & Shortcuts", "AI 与 MCP 命令快捷键"),
                L.T("Bind global shortcuts to summon Quick AI, AI Chat window, or MCP Servers.", "为「快捷 AI」「AI 对话」与「MCP 服务器」配置别名与全局快捷键。"),
                CommandCatalog.EntriesFor(CommandId.QuickAI, CommandId.AIChat, CommandId.McpServers),
                theme),

            SettingsUiKit.Section(
                L.T("Quick Actions (Selection Rewrite & Diff)", "划词快捷操作与 Diff 替换"),
                null,
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable AI Quick Actions", "启用 AI 快捷操作"),
                        L.T("Enable Fix Grammar, Rewrite, Translate, Summarize, and custom text actions with live Diff preview.", "启用语法纠错、润色改写、翻译、摘要及自定义划词操作与实时对比面板。"),
                        ai.QuickActionsEnabled,
                        val => mutateSettings(next => next.AI.QuickActionsEnabled = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Translate Target Language", "默认翻译目标语言"),
                        L.T("Default language used by the built-in Translate Quick Action.", "内置「AI 翻译」快捷操作的默认目标语言。"),
                        translateControls,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Quick Actions Library", "快捷操作库"),
                        L.T($"{core.QuickActions.All.Count} configured action(s)", $"已配置 {core.QuickActions.All.Count} 项快捷操作"),
                        SettingsUiKit.PillButton(L.T("Open Quick Actions", "打开快捷操作"), () =>
                            LaunchPaletteCommand(CommandId.QuickActions), theme),
                        theme),
                ],
                theme),

            BuildFeatureCommandsSection(
                L.T("Quick Action Shortcuts", "划词快捷操作快捷键"),
                L.T("Trigger directly on selected text in any app without opening the main launcher.", "在任意应用中选中文本后直接按键触发，无需弹出主面板即可进行改写与 Diff 对比。"),
                CommandCatalog.EntriesFor(
                    CommandId.QuickActions,
                    CommandId.FixGrammar,
                    CommandId.RewriteText,
                    CommandId.TranslateText,
                    CommandId.SummarizeText),
                theme),

            SettingsUiKit.Section(L.T("Monthly Token Usage", "本月 Token 用量统计"), null, usageRows, theme),

            SettingsUiKit.Section(
                L.T($"MCP Tool Servers ({ai.McpServers.Count})", $"MCP 工具服务器 ({ai.McpServers.Count})"),
                L.T("Connect Model Context Protocol (HTTP/SSE or Stdio) tool servers and invoke them with @handle.", "连接 HTTP/SSE 或 Stdio 类型的 MCP 工具服务器，并在对话中使用 @handle 触发。"),
                mcpRows,
                theme),

            SettingsUiKit.Section(
                L.T($"Trusted MCP Tools ({trustRules.Count})", $"已授权的 MCP 工具 ({trustRules.Count})"),
                null,
                trustRows,
                theme),
        ];
    }

    // ==================== 20. Calendar, Widgets, Dictation & Extensions ====================

    private IReadOnlyList<Control> BuildCalendarWidgets()
    {
        var cal = core.Settings.Calendar;
        var wid = core.Settings.Widgets;
        var dict = core.Settings.Dictation;
        var ext = core.Settings.Extensions;
        var theme = Theme;

        // ---- Calendar controls ----
        var spanOptions = new (CalendarSpan Value, string Label)[]
        {
            (CalendarSpan.Today, L.T("Today", "今天")),
            (CalendarSpan.TwoDays, L.T("Next 2 Days", "未来 2 天")),
            (CalendarSpan.SevenDays, L.T("Next 7 Days", "未来 7 天")),
        };

        var joinWindowNumeric = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 30,
            Increment = 1,
            Value = Math.Clamp(cal.JoinWindowMinutes, 1, 30),
            FormatString = "0",
            Width = 100,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        joinWindowNumeric.ValueChanged += (_, _) =>
        {
            if (joinWindowNumeric.Value is not { } raw) return;
            var mins = Math.Clamp((int)Math.Round((double)raw), 1, 30);
            if (mins == core.Settings.Calendar.JoinWindowMinutes) return;
            mutateSettings(next => next.Calendar.JoinWindowMinutes = mins, null);
        };
        var joinWindowPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        joinWindowPanel.Children.Add(joinWindowNumeric);
        joinWindowPanel.Children.Add(new TextBlock
        {
            Text = L.T("min", "分钟"),
            FontSize = 12,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var calLaunchButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        calLaunchButtons.Children.Add(SettingsUiKit.PillButton(L.T("Open Schedule", "打开日程"), () =>
            LaunchPaletteCommand(CommandId.MySchedule), theme, accent: true));
        calLaunchButtons.Children.Add(SettingsUiKit.PillButton(L.T("Open Camera", "打开相机预览"), () =>
        {
            if (core.OpenCameraWindow is { } openCam) openCam();
            else LaunchPaletteCommand(CommandId.OpenCamera);
        }, theme));

        // ---- Widgets controls ----
        var cityControls = BuildInlineTextAction(
            wid.WeatherCity,
            "Shanghai",
            155,
            12.5,
            L.T("Apply", "应用"),
            city =>
            {
                if (string.IsNullOrWhiteSpace(city)) return;
                mutateSettings(next =>
                {
                    next.Widgets.WeatherCity = city;
                    if (TryLookupMajorCityCoords(city, out var lat, out var lon))
                    {
                        next.Widgets.WeatherLatitude = lat;
                        next.Widgets.WeatherLongitude = lon;
                    }
                }, L.T($"Weather city updated to {city}", $"天气城市已更新为 {city}"));
            },
            theme);

        var flightControls = BuildInlineTextAction(
            wid.FlightNumber,
            L.T("e.g. UA857 / CA1234", "如 CA1234 / UA857"),
            155,
            12.5,
            L.T("Apply", "应用"),
            raw =>
            {
                var code = raw.ToUpperInvariant();
                mutateSettings(next => next.Widgets.FlightNumber = code,
                    string.IsNullOrEmpty(code)
                        ? L.T("Tracked flight cleared", "已清除航班跟踪")
                        : L.T($"Tracking flight {code}", $"已设置跟踪航班 {code}"));
            },
            theme);

        // World Clock timezone chips
        var tzChips = BuildRemovableChips(
            wid.WorldClockZones,
            capturedTz => mutateSettings(next => next.Widgets.WorldClockZones.RemoveAll(z => string.Equals(z, capturedTz, StringComparison.OrdinalIgnoreCase)), null),
            theme);
        var addTzPanel = BuildInlineTextAction(
            "",
            L.T("IANA or Windows TZ (e.g. Asia/Shanghai)", "时区 ID（如 Asia/Shanghai）"),
            225,
            12.5,
            L.T("Add Zone", "添加时区"),
            tz =>
            {
                if (string.IsNullOrWhiteSpace(tz)) return;
                if (!WorldClockFormatter.TryResolveTimeZone(tz, out _))
                {
                    showToast(L.T($"Unrecognized timezone “{tz}”", $"无法识别时区「{tz}」"), true);
                    return;
                }
                mutateSettings(next => next.Widgets.WorldClockZones.Add(tz), L.T($"Added timezone {tz}", $"已添加时区 {tz}"));
                refreshCurrentPane();
            },
            theme);

        var slotsSummary = string.Join(" · ", core.WidgetLayouts.Slots.Select(s => $"{WidgetCatalog.GetDefaultTitle(s.Kind)}({s.SpanColumns})"));

        // ---- Local Dictation controls ----
        var triggerOptions = new (DictationTriggerMode Value, string Label)[]
        {
            (DictationTriggerMode.Toggle, L.T("Toggle (Press to Start / Stop)", "开关模式（按一下开始/停止）")),
            (DictationTriggerMode.HoldToTalk, L.T("Hold to Talk", "按住说话")),
        };

        var modelOptions = DictationCatalog.All
            .Select(m => (m.Id, m.SizeMb == 0 ? L.T($"{m.Name} (Built-in)", $"{m.Name}（系统内置）") : $"{m.Name} ({m.SizeMb} MB)"))
            .ToList();

        var dictationLangOptions = new (string Value, string Label)[]
        {
            ("auto", L.T("Auto (System Default)", "自动（跟随系统）")),
            ("en-US", "English (US)"),
            ("zh-CN", "简体中文 (zh-CN)"),
            ("ja-JP", "日本語 (ja-JP)"),
            ("ko-KR", "한국어 (ko-KR)"),
            ("de-DE", "Deutsch (de-DE)"),
            ("fr-FR", "Français (fr-FR)"),
            ("es-ES", "Español (es-ES)"),
        };

        var destOptions = new (DictationDestination Value, string Label)[]
        {
            (DictationDestination.Paste, L.T("Paste into active app", "直接粘贴到活动应用")),
            (DictationDestination.Copy, L.T("Copy to clipboard", "仅复制到剪贴板")),
            (DictationDestination.PasteAndCopy, L.T("Paste and keep on clipboard", "粘贴并保留在剪贴板")),
        };

        var testDictationBtn = SettingsUiKit.PillButton(L.T("Test Dictation", "测试语音听写"), () =>
        {
            if (core.ToggleDictationHandler is { } toggleDict) toggleDict();
            else LaunchPaletteCommand(CommandId.StartDictation);
        }, theme, accent: true);

        // ---- Extensions controls ----
        var devFolderControls = BuildFolderPathControls(
            ext.DevModeFolder,
            L.T("Optional local extension dev folder…", "可选的本地开发扩展目录…"),
            225,
            L.T("Open Extensions Folder", "打开扩展目录"),
            AppPaths.ExtensionsDir,
            path => mutateSettings(next => next.Extensions.DevModeFolder = path, L.T("Extension dev folder updated", "扩展开发目录已更新")),
            theme);

        var extRows = new List<Control>
        {
            SettingsUiKit.ToggleRow(
                L.T("Enable Extensions", "启用扩展插件"),
                L.T("Allow running out-of-process JSON-RPC extensions with explicit per-capability permission gates.", "允许运行基于独立进程 JSON-RPC 沙盒的扩展，并按能力实施权限隔离。"),
                ext.Enabled,
                val => mutateSettings(next => next.Extensions.Enabled = val, null),
                theme),
            SettingsUiKit.Row(
                L.T("Dev Mode Extension Folder", "开发者扩展目录"),
                AppPaths.ExtensionsDir,
                devFolderControls,
                theme),
        };

        var discovered = core.Extensions.Extensions;
        if (discovered.Count == 0)
        {
            var emptyExtBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            emptyExtBtns.Children.Add(SettingsUiKit.PillButton(L.T("Rescan", "重新扫描"), () =>
            {
                core.Extensions.Scan();
                showToast(L.T($"Scanned: {core.Extensions.Extensions.Count} extension(s)", $"扫描完成：发现 {core.Extensions.Extensions.Count} 个扩展"), false);
                refreshCurrentPane();
            }, theme));
            emptyExtBtns.Children.Add(SettingsUiKit.PillButton(L.T("Browse Extensions", "浏览扩展"), () =>
                LaunchPaletteCommand(CommandId.SearchExtensions), theme, accent: true));
            extRows.Add(SettingsUiKit.Row(
                L.T("Installed Extensions (0)", "已安装扩展 (0)"),
                L.T("Open Browse Extensions to scaffold a working sample extension or place manifest.json packages in the folder.", "点击「浏览扩展」可一键生成示例扩展，或将扩展包放入扩展目录。"),
                emptyExtBtns,
                theme));
        }
        else
        {
            foreach (var reg in discovered)
            {
                var capturedExt = reg;
                var meta = $"{capturedExt.Manifest.Version} · {capturedExt.Manifest.Runtime} · {capturedExt.Manifest.Commands.Count} cmd(s)";
                if (capturedExt.IsDevMode) meta = $"[DEV] {meta}";

                extRows.Add(SettingsUiKit.ToggleRow(
                    capturedExt.Manifest.Name,
                    meta,
                    capturedExt.IsEnabled,
                    nextEnabled => core.Extensions.SetEnabled(capturedExt.Manifest.Id, nextEnabled),
                    theme));
            }
        }

        var calEventCount = core.Calendar.GetEvents().Count;
        var calFeedCount = core.Calendar.GetFeeds().Count;

        return
        [
            SettingsUiKit.Section(
                L.T("Calendar, Meetings & Camera", "日历日程、自动入会与相机预览"),
                L.T("Detects 12+ conferencing providers (Zoom, Teams, Google Meet, Webex, Tencent Meeting, Feishu, DingTalk) with one-click join.",
                    "自动识别 Zoom、Teams、Google Meet、腾讯会议、飞书、钉钉等 12+ 会议链接并支持一键入会。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Calendar", "启用日历与会议"),
                        L.T("Enable My Schedule, Join Next Meeting, Create Event, and Agenda widget.", "启用「我的日程」「加入下一场会议」「新建日程」与日程小组件。"),
                        cal.Enabled,
                        val => mutateSettings(next => next.Calendar.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Calendar Commands in Launcher", "在主搜索中显示日历命令"),
                        L.T("Surface calendar and meeting actions directly in root search.", "在主搜索中索引日程与会议快捷命令。"),
                        cal.ShowInLauncher,
                        val => mutateSettings(next => next.Calendar.ShowInLauncher = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Agenda Lookahead Span", "日程预览跨度"),
                        L.T("Default day range shown in My Schedule.", "打开「我的日程」时默认展示的天数范围。"),
                        spanOptions,
                        cal.Span,
                        val => mutateSettings(next => next.Calendar.Span = val, null),
                        theme,
                        width: 175),
                    SettingsUiKit.Row(
                        L.T("Join Window", "入会提醒窗口"),
                        L.T("Minutes before start time that a meeting becomes joinable in the Agenda widget and Join Next Meeting.", "会议开始前多少分钟内显示一键入会按钮（1–30 分钟）。"),
                        joinWindowPanel,
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Auto-Join Scheduled Meetings", "自动加入日程会议"),
                        L.T("Automatically trigger or prompt to join meetings as they enter the join window.", "会议进入提醒窗口时自动提示或触发入会。"),
                        cal.AutoJoinEnabled,
                        val => mutateSettings(next => next.Calendar.AutoJoinEnabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Confirm Before Auto-Joining", "自动入会前弹窗确认"),
                        L.T("Show a confirmation notice rather than opening meeting apps silently.", "先弹出提示确认，而非静默拉起会议客户端。"),
                        cal.AutoJoinConfirm,
                        val => mutateSettings(next => next.Calendar.AutoJoinConfirm = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Known Conferencing Services Only", "仅限已知会议平台"),
                        L.T("Ignore unrecognized generic URLs when auto-joining meetings.", "自动入会时忽略未知的普通链接，仅响应可信会议服务。"),
                        cal.KnownServicesOnly,
                        val => mutateSettings(next => next.Calendar.KnownServicesOnly = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Pre-Meeting Camera Preview", "入会前打开相机镜子预览"),
                        L.T("Open Winstinct's mirrored camera preview window right before launching a video meeting.", "加入视频会议前自动打开悬浮镜像相机预览。"),
                        cal.PreMeetingCameraPreview,
                        val => mutateSettings(next => next.Calendar.PreMeetingCameraPreview = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Schedule & Camera Tools", "日程与相机快捷入口"),
                        L.T($"{calEventCount} local event(s) · {calFeedCount} .ics feed(s)",
                            $"{calEventCount} 条本地日程 · {calFeedCount} 个 .ics 订阅源"),
                        calLaunchButtons,
                        theme),
                ],
                theme),

            BuildFeatureCommandsSection(
                L.T("Calendar & Camera Shortcuts", "日历与相机命令快捷键"),
                L.T("Assign aliases and global hotkeys for My Schedule, Join Next Meeting, Create Event, and Camera Mirror.", "为「我的日程」「加入下一场会议」「新建日程」与「镜像相机」配置别名和全局快捷键。"),
                CommandCatalog.EntriesFor(
                    CommandId.MySchedule,
                    CommandId.JoinNextMeeting,
                    CommandId.CreateEvent,
                    CommandId.OpenCamera),
                theme),

            SettingsUiKit.Section(
                L.T("12-Track Liquid Glass Dashboard Widgets", "12 栏液态玻璃仪表盘小组件"),
                L.T("Up to 4 modular frosted cards spanning 12 columns across live CPU/RAM/Network graphs, World Clocks, Weather, Media, Agenda, and Notes.",
                    "最多 4 张模块化玻璃卡片横跨 12 栏网格，支持 CPU/内存/网络实时曲线、世界时钟、天气、媒体、日程与便签。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Dashboard Widgets", "启用仪表盘小组件"),
                        L.T("Power live telemetry, media controls, and modular cards.", "开启系统遥测、媒体控制与模块化卡片引擎。"),
                        wid.Enabled,
                        val => mutateSettings(next => next.Widgets.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Widget Row in Root Search", "在主搜索顶部显示小组件栏"),
                        L.T("Display your 12-track widget strip whenever the search box is empty.", "当搜索框为空时在主面板顶部呈现 12 栏小组件。"),
                        wid.ShowInRoot,
                        val => mutateSettings(next => next.Widgets.ShowInRoot = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show in Compact Mode", "紧凑模式下保持显示"),
                        L.T("Keep the widget row visible even when compact mode is active.", "在紧凑窗口模式下也保留展示小组件。"),
                        wid.ShowInCompact,
                        val => mutateSettings(next => next.Widgets.ShowInCompact = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Weather City", "天气城市"),
                        L.T($"Live conditions from MET Norway ({wid.WeatherLatitude:0.##}, {wid.WeatherLongitude:0.##})",
                            $"实时天气来自 MET Norway（{wid.WeatherLatitude:0.##}, {wid.WeatherLongitude:0.##}）"),
                        cityControls,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Flight Tracker Number", "航班跟踪号"),
                        L.T("Commercial IATA/ICAO flight code displayed by the Flight Tracker widget.", "在航班动态小组件中展示的航班编号。"),
                        flightControls,
                        theme),
                    tzChips,
                    SettingsUiKit.Row(L.T("Add World Clock Timezone", "添加世界时钟时区"), null, addTzPanel, theme),
                    SettingsUiKit.Row(
                        L.T("Active 12-Track Row", "当前 12 栏布局"),
                        slotsSummary,
                        SettingsUiKit.PillButton(L.T("Manage 12-Track Widgets", "管理 12 栏小组件"), () =>
                            LaunchPaletteCommand(CommandId.ManageWidgets), theme, accent: true),
                        theme),
                ],
                theme),

            BuildFeatureCommandsSection(
                L.T("Widgets Command & Shortcut", "小组件命令快捷键"),
                null,
                CommandCatalog.EntriesFor(CommandId.ManageWidgets),
                theme),

            SettingsUiKit.Section(
                L.T("Local Voice Dictation", "本地语音听写"),
                L.T("On-device Windows Speech / local ONNX dictation with a 21-band live Liquid Glass audio HUD and automatic audio ducking.",
                    "支持 Windows 内置语音与本地 ONNX 模型的离线语音听写，配备 21 频段液态玻璃波形 HUD 与自动降音。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Local Dictation", "启用本地语音听写"),
                        L.T("Allow starting voice dictation via command or hotkey.", "允许通过命令或快捷键启动语音听写。"),
                        dict.Enabled,
                        val => mutateSettings(next => next.Dictation.Enabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Trigger Mode", "触发模式"),
                        L.T("Choose toggle start/stop or hold-to-talk dictation.", "选择开关式或按住说话式录音交互。"),
                        triggerOptions,
                        dict.TriggerMode,
                        val => mutateSettings(next => next.Dictation.TriggerMode = val, null),
                        theme,
                        width: 240),
                    SettingsUiKit.ComboRow(
                        L.T("Speech Engine / Model", "语音引擎与模型"),
                        L.T("Select built-in Windows Speech or an offline ONNX speech model.", "选择系统内置语音识别或本地离线 ONNX 模型。"),
                        modelOptions,
                        dict.ModelId,
                        val => mutateSettings(next => next.Dictation.ModelId = val, null),
                        theme,
                        width: 245),
                    SettingsUiKit.ComboRow(
                        L.T("Recognition Language", "识别语言"),
                        L.T("Spoken language hint passed to the recognizer.", "传递给语音识别引擎的语言偏好。"),
                        dictationLangOptions,
                        dict.Language,
                        val => mutateSettings(next => next.Dictation.Language = val, null),
                        theme,
                        width: 205),
                    SettingsUiKit.ComboRow(
                        L.T("Transcript Destination", "转写结果输出方式"),
                        L.T("How finalized dictated text is inserted once recording finishes.", "听写结束后如何输出转写文本。"),
                        destOptions,
                        dict.Destination,
                        val => mutateSettings(next => next.Dictation.Destination = val, null),
                        theme,
                        width: 230),
                    SettingsUiKit.ToggleRow(
                        L.T("Duck System Audio While Dictating", "录音时自动降低系统音量"),
                        L.T("Temporarily lowers system volume to 20% and restores automatically (with crash-safe ledger).", "录音期间自动将音量降至 20%，结束后自动恢复并具备崩溃恢复保护。"),
                        dict.DuckAudio,
                        val => mutateSettings(next => next.Dictation.DuckAudio = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Contextual Capitalization", "智能大小写格式化"),
                        L.T("Automatically capitalize sentences and preserve acronyms.", "自动处理英文句首大写并保留专业缩写格式。"),
                        dict.AdaptCapitalization,
                        val => mutateSettings(next => next.Dictation.AdaptCapitalization = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Play Start / Stop Sounds", "播放开始与结束提示音"),
                        L.T("Play subtle audio cues when dictation starts and stops.", "在开始和结束录音时播放轻柔系统提示音。"),
                        dict.PlaySounds,
                        val => mutateSettings(next => next.Dictation.PlaySounds = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Voice Input Check", "听写测试"),
                        L.T("Summon the 21-band Liquid Glass Dictation HUD immediately.", "立即唤起 21 频段液态玻璃听写 HUD 进行测试。"),
                        testDictationBtn,
                        theme),
                ],
                theme),

            BuildFeatureCommandsSection(
                L.T("Dictation Shortcut", "语音听写触发快捷键"),
                L.T("Start or stop local voice dictation from any app without opening the main launcher.", "在任意应用中直接触发语音听写 HUD，无需弹出主搜索面板。"),
                CommandCatalog.EntriesFor(CommandId.StartDictation),
                theme),

            SettingsUiKit.Section(
                L.T($"Extensions ({discovered.Count})", $"扩展插件 ({discovered.Count})"),
                core.Extensions.Diagnostics.Count == 0
                    ? L.T("Out-of-process NDJSON JSON-RPC extensions with explicit capability gates.", "采用独立进程 JSON-RPC 通信与显式能力权限管控。")
                    : L.T($"{core.Extensions.Diagnostics.Count} manifest diagnostic(s) isolated safely.", $"已安全隔离 {core.Extensions.Diagnostics.Count} 条清单校验错误。"),
                extRows,
                theme),

            BuildFeatureCommandsSection(
                L.T("Extensions Command & Shortcut", "扩展插件命令快捷键"),
                null,
                CommandCatalog.EntriesFor(CommandId.SearchExtensions),
                theme),
        ];
    }

    private static bool TryLookupMajorCityCoords(string city, out double lat, out double lon)
    {
        switch (city.Trim().ToLowerInvariant())
        {
            case "shanghai" or "上海": (lat, lon) = (31.2304, 121.4737); return true;
            case "beijing" or "北京": (lat, lon) = (39.9042, 116.4074); return true;
            case "shenzhen" or "深圳": (lat, lon) = (22.5431, 114.0579); return true;
            case "hangzhou" or "杭州": (lat, lon) = (30.2741, 120.1551); return true;
            case "hong kong" or "香港": (lat, lon) = (22.3193, 114.1694); return true;
            case "tokyo" or "东京": (lat, lon) = (35.6762, 139.6503); return true;
            case "seoul" or "首尔": (lat, lon) = (37.5665, 126.9780); return true;
            case "singapore" or "新加坡": (lat, lon) = (1.3521, 103.8198); return true;
            case "london" or "伦敦": (lat, lon) = (51.5072, -0.1276); return true;
            case "paris" or "巴黎": (lat, lon) = (48.8566, 2.3522); return true;
            case "berlin" or "柏林": (lat, lon) = (52.5200, 13.4050); return true;
            case "new york" or "纽约": (lat, lon) = (40.7128, -74.0060); return true;
            case "san francisco" or "旧金山": (lat, lon) = (37.7749, -122.4194); return true;
            case "seattle" or "西雅图": (lat, lon) = (47.6062, -122.3321); return true;
            case "sydney" or "悉尼": (lat, lon) = (-33.8688, 151.2093); return true;
            default: (lat, lon) = (0, 0); return false;
        }
    }

    // ==================== System: Permissions & Status ====================

    private IReadOnlyList<Control> BuildPermissions()
    {
        var theme = Theme;
        var isElevated = IsProcessElevated();
        var hotkeyValid = HotKeyChord.Parse(core.Settings.Hotkey) is not null;

        var evPill = core.EverythingInstallation is not null
            ? SettingsUiKit.StatusPill(L.T("Installed", "已安装"), SettingsUiKit.SuccessBrush(theme), theme)
            : SettingsUiKit.StatusPill(L.T("Not Found", "未安装"), SettingsUiKit.WarningBrush(theme), theme);

        return
        [
            SettingsUiKit.Section(
                L.T("Integration Health Dashboard", "系统集成健康状态"),
                L.T("Winstinct runs cleanly as a standard user (asInvoker) with zero hidden network telemetry.",
                    "Winstinct 默认以标准用户权限（asInvoker）运行，零后台网络遥测。"),
                [
                    SettingsUiKit.Row(
                        L.T("Global Hotkey Registration", "全局快捷键注册"),
                        L.T($"Current chord: {core.Settings.Hotkey}", $"当前快捷键：{core.Settings.Hotkey}"),
                        SettingsUiKit.StatusPill(
                            hotkeyValid ? L.T("Valid", "正常") : L.T("Invalid", "无效"),
                            hotkeyValid ? SettingsUiKit.SuccessBrush(theme) : theme.Destructive,
                            theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Windows Elevation / UIPI", "进程权限 / UIPI"),
                        isElevated
                            ? L.T("Running as Administrator (can interact with elevated windows).", "当前以管理员运行（可响应提权窗口）。")
                            : L.T("Running as Standard User (recommended; Windows UIPI blocks hooks over elevated admin apps).",
                                  "当前以标准用户运行（推荐；Windows UIPI 会拦截普通权限进程对管理员窗口的热键）。"),
                        SettingsUiKit.StatusPill(
                            isElevated ? L.T("Administrator", "管理员") : L.T("Standard User", "标准用户"),
                            isElevated ? SettingsUiKit.WarningBrush(theme) : SettingsUiKit.SuccessBrush(theme),
                            theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Everything File Indexer", "Everything 文件索引"),
                        core.EverythingInstallation ?? L.T("Install voidtools Everything for sub-millisecond NTFS file search.", "安装 voidtools Everything 以获得毫秒级 NTFS 文件检索。"),
                        evPill,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Clipboard Format Listener", "剪贴板监听服务"),
                        L.T("Uses native Win32 AddClipboardFormatListener with password-manager exclusion.", "采用原生 Win32 剪贴板监听并内置密码管理器排除列表。"),
                        SettingsUiKit.StatusPill(
                            core.Settings.Clipboard.Enabled ? L.T("Active", "运行中") : L.T("Disabled", "已关闭"),
                            core.Settings.Clipboard.Enabled ? SettingsUiKit.SuccessBrush(theme) : theme.TextSecondary,
                            theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Snippet Keystroke Auto-Expansion Hook", "文本片段自动展开钩子"),
                        L.T("Opt-in WH_KEYBOARD_LL hook — installed ONLY when Snippets + Auto-Expand are both enabled.", "仅在同时启用「文本片段」和「全局自动展开」时才会安装。"),
                        SettingsUiKit.StatusPill(
                            core.Settings.Snippets.Enabled && core.Settings.Snippets.AutoExpandEnabled ? L.T("Active", "运行中") : L.T("Inactive", "未启用"),
                            core.Settings.Snippets.Enabled && core.Settings.Snippets.AutoExpandEnabled ? SettingsUiKit.AccentBrush(theme) : theme.TextSecondary,
                            theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Local Data Directory", "本地数据目录"),
                        AppPaths.Root,
                        SettingsUiKit.PillButton(L.T("Open Folder", "打开目录"), () => AppLauncher.Open(AppPaths.Root), theme),
                        theme),
                ],
                theme),
        ];
    }

    // ==================== System: Backup & Sync ====================

    private IReadOnlyList<Control> BuildBackupSync()
    {
        var theme = Theme;

        var backupBtn = SettingsUiKit.PillButton(L.T("Export Snapshot", "导出配置快照"), () =>
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var target = Path.Combine(AppPaths.Root, $"winstinct-backup-{stamp}.json");
            File.WriteAllText(target, SettingsSerializer.Serialize(core.Settings));
            AppLauncher.Reveal(target);
            showToast(L.T($"Exported {Path.GetFileName(target)}", $"已导出 {Path.GetFileName(target)}"), false);
        }, theme, accent: true);

        var cs = core.Settings.CloudSync;
        var transportOptions = new (SyncTransportKind Value, string Label)[]
        {
            (SyncTransportKind.Disabled, L.T("Disabled", "已停用")),
            (SyncTransportKind.Folder, L.T("Synced Folder (OneDrive / Dropbox / Syncthing)", "同步文件夹（OneDrive / Dropbox / Syncthing）")),
            (SyncTransportKind.WebDav, L.T("WebDAV Server (HTTPS)", "WebDAV 服务器（HTTPS）")),
        };

        var syncFolderControls = BuildInlineTextAction(
            cs.SyncFolderPath ?? "",
            L.T(@"e.g. C:\Users\You\OneDrive\WinstinctSync", @"如 C:\Users\You\OneDrive\WinstinctSync"),
            240,
            12,
            L.T("Apply", "应用"),
            path => mutateSettings(next => next.CloudSync.SyncFolderPath = string.IsNullOrWhiteSpace(path) ? null : path,
                L.T("Sync folder updated", "云同步文件夹已更新")),
            theme);

        var webdavUrlControls = BuildInlineTextAction(
            cs.WebDavUrl ?? "",
            "https://dav.example.com/winstinct/",
            240,
            12,
            L.T("Apply", "应用"),
            url => mutateSettings(next => next.CloudSync.WebDavUrl = string.IsNullOrWhiteSpace(url) ? null : url,
                L.T("WebDAV URL updated", "WebDAV 地址已更新")),
            theme);

        var webdavUserBox = SettingsUiKit.CreateTextInput(
            text: cs.WebDavUsername ?? "",
            placeholder: L.T("Username", "用户名"),
            width: 140,
            fontSize: 12);
        var hasWebDavPw = SecretVault.Has(CloudSyncService.WebDavPasswordVaultKey);
        var webdavPwBox = SettingsUiKit.CreateTextInput(
            placeholder: hasWebDavPw ? "•••••••• (saved)" : L.T("Password (DPAPI)", "密码（DPAPI）"),
            width: 140,
            fontSize: 12,
            passwordChar: '•');
        var webdavAuthControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        webdavAuthControls.Children.Add(webdavUserBox);
        webdavAuthControls.Children.Add(webdavPwBox);
        webdavAuthControls.Children.Add(SettingsUiKit.PillButton(L.T("Save", "保存"), () =>
        {
            var user = webdavUserBox.Text?.Trim();
            mutateSettings(next => next.CloudSync.WebDavUsername = string.IsNullOrWhiteSpace(user) ? null : user, null);
            var pw = webdavPwBox.Text;
            if (!string.IsNullOrEmpty(pw))
            {
                SecretVault.Set(CloudSyncService.WebDavPasswordVaultKey, pw);
            }
            showToast(L.T("WebDAV credentials saved", "WebDAV 凭据已保存"), false);
            refreshCurrentPane();
        }, theme, accent: true));

        // E2EE Passphrase stored strictly in SecretVault (CloudSyncService.PassphraseVaultKey).
        var hasPassphrase = SecretVault.Has(CloudSyncService.PassphraseVaultKey);
        var passphraseBox = SettingsUiKit.CreateTextInput(
            placeholder: hasPassphrase
                ? L.T("•••••••••••••••• (set in DPAPI vault)", "••••••••••••••••（已存入 DPAPI 密钥库）")
                : L.T("Enter strong E2EE sync passphrase…", "输入端到端加密同步口令…"),
            width: 220,
            fontSize: 12.5,
            passwordChar: '•');
        var passphraseControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        passphraseControls.Children.Add(SettingsUiKit.StatusPill(
            hasPassphrase ? L.T("Vault Ready", "已配置") : L.T("Required", "未设置"),
            hasPassphrase ? SettingsUiKit.SuccessBrush(theme) : SettingsUiKit.WarningBrush(theme),
            theme));
        passphraseControls.Children.Add(passphraseBox);
        passphraseControls.Children.Add(SettingsUiKit.PillButton(L.T("Save", "保存"), () =>
        {
            var pass = passphraseBox.Text;
            if (string.IsNullOrWhiteSpace(pass) || pass.Length < 8)
            {
                showToast(L.T("Passphrase should be at least 8 characters", "加密口令建议至少 8 位字符"), true);
                return;
            }
            SecretVault.Set(CloudSyncService.PassphraseVaultKey, pass);
            showToast(L.T("E2EE sync passphrase saved in DPAPI vault", "端到端加密口令已通过 DPAPI 安全保存"), false);
            refreshCurrentPane();
        }, theme, accent: true));
        if (hasPassphrase)
        {
            passphraseControls.Children.Add(SettingsUiKit.PillButton(L.T("Clear", "清除"), () =>
            {
                SecretVault.Remove(CloudSyncService.PassphraseVaultKey);
                showToast(L.T("Sync passphrase cleared", "已清除同步加密口令"), false);
                refreshCurrentPane();
            }, theme, destructive: true));
        }

        // Sync Categories checkboxes
        var categorySpecs = new (SyncCategory Flag, string Label)[]
        {
            (SyncCategory.Settings, L.T("Settings", "偏好设置")),
            (SyncCategory.Customization, L.T("Aliases & Hotkeys", "别名与快捷键")),
            (SyncCategory.Snippets, L.T("Snippets", "文本片段")),
            (SyncCategory.Quicklinks, L.T("Quicklinks", "快捷链接")),
            (SyncCategory.WindowLayouts, L.T("Window Layouts", "窗口布局")),
            (SyncCategory.CustomCommands, L.T("Custom Commands", "自定义命令")),
            (SyncCategory.Notes, L.T("Notes", "悬浮便签")),
            (SyncCategory.Widgets, L.T("Widgets", "小组件")),
            (SyncCategory.ClipboardText, L.T("Clipboard Text (Opt-in)", "剪贴板文本（可选）")),
        };
        var categoriesWrap = new WrapPanel { Margin = new Thickness(14, 10, 14, 8) };
        foreach (var (flag, label) in categorySpecs)
        {
            var capturedFlag = flag;
            var cb = new CheckBox
            {
                Content = label,
                IsChecked = cs.Categories.HasFlag(capturedFlag),
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 16, 6),
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                var checkedNow = cb.IsChecked == true;
                mutateSettings(next =>
                {
                    if (checkedNow) next.CloudSync.Categories |= capturedFlag;
                    else next.CloudSync.Categories &= ~capturedFlag;
                }, null);
            };
            categoriesWrap.Children.Add(cb);
        }

        // Device ID & Last Sync readout + Sync Now button
        var shortDeviceId = core.SyncState.DeviceId.Length > 12 ? core.SyncState.DeviceId[..12] : core.SyncState.DeviceId;
        var lastSyncLabel = core.SyncState.LastSyncUtc is { } lastSync
            ? lastSync.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : L.T("Never", "从未同步");
        var syncNowBtn = SettingsUiKit.PillButton(L.T("Sync Now", "立即同步"), () =>
        {
            if (core.SyncNowHandler is { } handler)
            {
                showToast(L.T("Running E2EE Cloud Sync…", "正在执行端到端加密同步…"), false);
                _ = Task.Run(async () =>
                {
                    try { await handler(true); }
                    finally { Dispatcher.UIThread.Post(refreshCurrentPane); }
                });
            }
            else
            {
                LaunchPaletteCommand(CommandId.SyncNow);
            }
        }, theme, accent: true);

        var cloudSyncRows = new List<Control>
        {
            SettingsUiKit.ToggleRow(
                L.T("Enable E2EE Cloud Sync", "启用端到端加密云同步"),
                L.T("All payloads are encrypted locally with AES-256-GCM + PBKDF2 before leaving your device.", "所有同步数据离开本机前均使用 AES-256-GCM + PBKDF2 在客户端完成加密。"),
                cs.Enabled,
                val => mutateSettings(next => next.CloudSync.Enabled = val, null),
                theme),
            SettingsUiKit.ComboRow(
                L.T("Sync Transport", "同步传输方式"),
                L.T("Use a locally synced cloud folder (OneDrive/Dropbox/iCloud) or your own WebDAV server.", "通过本地同步目录（如 OneDrive/Dropbox）或自建 WebDAV 服务器同步。"),
                transportOptions,
                cs.Transport,
                val =>
                {
                    mutateSettings(next => next.CloudSync.Transport = val, null);
                    refreshCurrentPane();
                },
                theme,
                width: 265),
        };

        if (cs.Transport == SyncTransportKind.Folder)
        {
            cloudSyncRows.Add(SettingsUiKit.Row(
                L.T("Sync Folder Path", "同步文件夹路径"),
                L.T("Encrypted .spsync vault files are reconciled atomically inside this folder.", "加密的 .spsync 文件将在该目录中自动安全同步与合并。"),
                syncFolderControls,
                theme));
        }
        else if (cs.Transport == SyncTransportKind.WebDav)
        {
            cloudSyncRows.Add(SettingsUiKit.Row(
                L.T("WebDAV Endpoint URL", "WebDAV 服务器地址"),
                L.T("HTTPS folder URL where encrypted .spsync files are stored.", "用于存放加密 .spsync 对象的 HTTPS 目录地址。"),
                webdavUrlControls,
                theme));
            cloudSyncRows.Add(SettingsUiKit.Row(
                L.T("WebDAV Credentials", "WebDAV 账号密码"),
                L.T("Password is stored strictly inside Windows DPAPI vault.", "密码仅保存在 Windows DPAPI 加密密钥库中。"),
                webdavAuthControls,
                theme));
        }

        cloudSyncRows.Add(SettingsUiKit.Row(
            L.T("E2EE Sync Passphrase", "端到端加密口令"),
            L.T("Use the exact same passphrase on all your Windows PCs. Never leaves your device.", "在多台 Windows 设备上填写相同口令即可解密同步，口令永不上传。"),
            passphraseControls,
            theme));
        cloudSyncRows.Add(categoriesWrap);
        cloudSyncRows.Add(SettingsUiKit.Row(
            L.T("Device & Sync Status", "设备与同步状态"),
            L.T($"Device ID: {shortDeviceId} · Last sync: {lastSyncLabel} · {core.SyncState.KnownDevices.Count} device(s) · {core.SyncState.SyncedKeys.Count} item(s)",
                $"设备 ID：{shortDeviceId} · 上次同步：{lastSyncLabel} · {core.SyncState.KnownDevices.Count} 台设备 · {core.SyncState.SyncedKeys.Count} 个同步项"),
            syncNowBtn,
            theme));

        return
        [
            SettingsUiKit.Section(
                L.T("End-to-End Encrypted Cloud Sync", "端到端加密云同步 (E2EE)"),
                L.T("Zero-knowledge client-side encrypted sync across Windows PCs — API keys and local-only hardware preferences are excluded automatically.",
                    "零知识客户端加密多端同步，API 密钥与本机硬件专属配置自动隔离不上传。"),
                cloudSyncRows,
                theme),

            SettingsUiKit.Section(
                L.T("Portable Backups & Migration", "便携备份与配置迁移"),
                L.T("Export or restore full .winstinct archives (settings, quicklinks, snippets, notes, layouts, custom commands) or import Raycast .rayconfig files.",
                    "导出或还原完整 .winstinct 备份归档（设置、快捷链接、文本片段、便签、布局与自定义命令），或导入 Raycast .rayconfig 文件。"),
                [
                    SettingsUiKit.Row(
                        L.T("Export .winstinct Backup", "导出 .winstinct 备份"),
                        L.T("Choose categories to package into a portable .winstinct archive (secrets & clipboard history excluded by default).", "自选导出分类打包为便携 .winstinct 归档（默认自动排除敏感凭据与剪贴板历史）。"),
                        SettingsUiKit.PillButton(L.T("Export .winstinct Backup", "导出 .winstinct 备份"), () =>
                            LaunchPaletteCommand(CommandId.ExportBackup), theme, accent: true),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Import .winstinct Backup", "导入 .winstinct 备份"),
                        L.T("Inspect and selectively restore settings, snippets, quicklinks, layouts, and custom commands from an archive.", "预览归档清单并按需恢复设置、片段、快捷链接、布局与自定义命令。"),
                        SettingsUiKit.PillButton(L.T("Import .winstinct Backup", "导入 .winstinct 备份"), () =>
                            LaunchPaletteCommand(CommandId.ImportBackup), theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Import Raycast .rayconfig", "导入 Raycast .rayconfig"),
                        L.T("Migrate Quicklinks and Snippets from an exported Raycast .rayconfig or JSON file (optional password supported).", "从导出的 Raycast .rayconfig 或 JSON 文件一键迁移快捷链接与文本片段（支持密码解密）。"),
                        SettingsUiKit.PillButton(L.T("Import Raycast .rayconfig", "导入 Raycast .rayconfig"), () =>
                            LaunchPaletteCommand(CommandId.ImportRaycast), theme),
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Local Configuration Snapshot", "本地配置快照"),
                L.T("All Winstinct stores use clean human-readable JSON, Markdown, and SQLite files in your profile.",
                    "Winstinct 所有数据均以可读的 JSON、Markdown 与 SQLite 文件保存在本地用户目录。"),
                [
                    SettingsUiKit.Row(
                        L.T("Export Settings JSON Backup", "导出设置 JSON 备份"),
                        L.T("Writes a timestamped copy of your current configuration and reveals it in Explorer.", "生成带时间戳的当前配置副本并在资源管理器中定位。"),
                        backupBtn,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Open Data Directory", "打开本地数据目录"),
                        L.T($"Settings, Quicklinks ({core.Quicklinks.All.Count}), Snippets, Calculator History, and Ranking.",
                            $"包含设置、快捷链接（{core.Quicklinks.All.Count}）、文本片段、计算历史与排序文件。"),
                        SettingsUiKit.PillButton(L.T("Open Folder", "打开目录"), () => AppLauncher.Open(AppPaths.Root), theme),
                        theme),
                ],
                theme),

            BuildFeatureCommandsSection(
                L.T("Backup & Sync Shortcuts", "备份与同步命令快捷键"),
                L.T("Assign aliases or hotkeys for Cloud Sync Now, Backup Export/Import, and Raycast migration.", "为「立即云同步」「导出/导入备份」与「导入 Raycast 配置」配置别名或快捷键。"),
                CommandCatalog.EntriesFor(
                    CommandId.SyncNow,
                    CommandId.ExportBackup,
                    CommandId.ImportBackup,
                    CommandId.ImportRaycast),
                theme),
        ];
    }

    // ==================== System: Advanced ====================

    private IReadOnlyList<Control> BuildAdvanced()
    {
        var theme = Theme;
        var diag = SettingsStore.LoadWithDiagnostics();

        var diagRows = new List<Control>
        {
            SettingsUiKit.Row(
                L.T("Schema Validation", "配置架构校验"),
                diag.Issues.Count == 0
                    ? L.T("settings.json parsed cleanly with zero warnings or invalid keys.", "settings.json 解析正常，无任何警告或无效字段。")
                    : L.T($"Found {diag.Issues.Count} non-fatal issue(s); valid settings remain intact.", $"检测到 {diag.Issues.Count} 处非致命问题，其余有效配置不受影响。"),
                SettingsUiKit.StatusPill(
                    diag.Issues.Count == 0 ? L.T("Valid · 0 Issues", "正常 · 0 问题") : L.T($"{diag.Issues.Count} Issue(s)", $"{diag.Issues.Count} 处问题"),
                    diag.Issues.Count == 0 ? SettingsUiKit.SuccessBrush(theme) : SettingsUiKit.WarningBrush(theme),
                    theme),
                theme),
        };

        foreach (var issue in diag.Issues)
        {
            diagRows.Add(new TextBlock
            {
                Text = $"• {issue.Path}: {issue.Message}",
                FontFamily = SettingsUiKit.MonoFont,
                FontSize = 11.5,
                Foreground = SettingsUiKit.WarningBrush(theme),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(14, 6),
            });
        }

        var fileButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        fileButtons.Children.Add(SettingsUiKit.PillButton(L.T("Open settings.json", "打开 settings.json"), () =>
        {
            core.OpenSettingsFile();
            showToast(L.T("Opened settings.json", "已打开 settings.json"), false);
        }, theme, accent: true));
        fileButtons.Children.Add(SettingsUiKit.PillButton(L.T("Reload from Disk", "从磁盘重载"), () =>
        {
            var diff = core.ReloadSettingsFromDisk();
            showToast(diff.HasChanges
                ? L.T($"Reloaded ({diff.Changes.Count} changes applied)", $"已重载并应用 {diff.Changes.Count} 项更改")
                : L.T("Settings already up to date", "配置已是最新状态"), false);
            rebuildChrome();
        }, theme));
        fileButtons.Children.Add(SettingsUiKit.PillButton(L.T("Open Data Folder", "打开数据目录"), () =>
            AppLauncher.Open(AppPaths.Root), theme));

        // Deep Links (winstinct://) persistent consent rules.
        var allowedRules = core.DeepLinkConsents.AllowedRules;
        var deepLinkRows = new List<Control>();
        if (allowedRules.Count == 0)
        {
            deepLinkRows.Add(BuildEmptyNote(
                L.T(
                    "No persistent “Always Allow” rules saved yet. Risky winstinct:// links (system actions, custom commands, scripts) always prompt for consent before running.",
                    "当前尚无持久化的「始终允许」规则。涉及系统操作、自定义命令或脚本的高风险 winstinct:// 深度链接在执行前均会请求确认。"),
                theme));
        }
        else
        {
            foreach (var rule in allowedRules)
            {
                var capturedRule = rule;
                var rightPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                rightPanel.Children.Add(SettingsUiKit.StatusPill(capturedRule.Kind.ToString(), SettingsUiKit.AccentBrush(theme), theme));
                var revokeBtn = SettingsUiKit.PillButton(L.T("Revoke", "撤销"), () =>
                {
                    if (core.DeepLinkConsents.Revoke(capturedRule.Kind, capturedRule.TargetId))
                    {
                        showToast(L.T($"Revoked consent for {capturedRule.TargetId}", $"已撤销 {capturedRule.TargetId} 的自动授权"), false);
                        refreshCurrentPane();
                    }
                }, theme, destructive: true);
                revokeBtn.Padding = new Thickness(9, 4);
                rightPanel.Children.Add(revokeBtn);

                var grantedText = capturedRule.GrantedAtUtc == DateTimeOffset.UnixEpoch
                    ? L.T("Always allowed", "已永久授权")
                    : L.T($"Allowed on {capturedRule.GrantedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}", $"授权于 {capturedRule.GrantedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}");

                deepLinkRows.Add(SettingsUiKit.Row(
                    $"winstinct://{capturedRule.Kind.ToString().ToLowerInvariant()}/{capturedRule.TargetId}",
                    grantedText,
                    rightPanel,
                    theme));
            }

            if (allowedRules.Count >= 2)
            {
                deepLinkRows.Add(SettingsUiKit.Row(
                    L.T("Revoke All Saved Consents", "撤销全部自动授权"),
                    L.T("Reset all saved “Always Allow” rules so future deep links prompt again.", "清空全部已保存的「始终允许」规则，后续调用将重新询问确认。"),
                    SettingsUiKit.PillButton(L.T("Revoke All", "全部撤销"), () =>
                    {
                        core.DeepLinkConsents.Clear();
                        showToast(L.T("All deep link consents revoked", "已撤销全部深度链接授权"), false);
                        refreshCurrentPane();
                    }, theme, destructive: true),
                    theme));
            }
        }

        return
        [
            SettingsUiKit.Section(
                L.T("Settings File (settings.json)", "配置文件（settings.json）"),
                L.T("Hand-edited keys and comments are preserved safely via atomic writes.", "通过原子写入保存，完整保留手动编辑与未知扩展字段。"),
                [
                    SettingsUiKit.Row(
                        L.T("File Location", "文件路径"),
                        AppPaths.Settings,
                        fileButtons,
                        theme),
                ],
                theme),

            SettingsUiKit.Section(L.T("Live Diagnostics", "实时校验诊断"), null, diagRows, theme),

            SettingsUiKit.Section(
                L.T($"Deep Links (winstinct://) · {allowedRules.Count} Allowed", $"深度链接 (winstinct://) · {allowedRules.Count} 条已授权"),
                L.T("Manage targets you previously trusted with “Always Allow” when triggered from external apps or scripts.",
                    "管理您曾对外部应用或脚本触发的 winstinct:// 链接授予的「始终允许」权限。"),
                deepLinkRows,
                theme),

            SettingsUiKit.Section(
                L.T("Danger Zone", "重置操作"),
                null,
                [
                    SettingsUiKit.Row(
                        L.T("Reset All Settings to Defaults", "恢复全部默认设置"),
                        L.T("Restores default preferences without deleting your clipboard, snippets, or quicklinks.", "仅恢复默认偏好设置，不会删除剪贴板、片段或快捷链接数据。"),
                        SettingsUiKit.PillButton(L.T("Reset Defaults", "恢复默认"), () =>
                        {
                            core.ApplySettings(new WinstinctSettings(), save: true);
                            showToast(L.T("All settings reset to defaults", "所有设置已恢复为默认值"), false);
                            rebuildChrome();
                        }, theme, destructive: true),
                        theme),
                ],
                theme),
        ];
    }

    // ==================== System: About Winstinct ====================

    private IReadOnlyList<Control> BuildAbout()
    {
        var theme = Theme;

        var hero = new Grid { Margin = new Thickness(18, 18), ColumnSpacing = 16 };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (SettingsUiKit.AppLogoBitmap is { } logoBitmap)
        {
            var logo = new Image
            {
                Width = 56,
                Height = 56,
                Stretch = Stretch.Uniform,
                Source = logoBitmap,
            };
            RenderOptions.SetBitmapInterpolationMode(logo, BitmapInterpolationMode.HighQuality);
            hero.Children.Add(logo);
        }
        else
        {
            hero.Children.Add(SettingsUiKit.CreateIconBadge("\uE721", IconTint.Blue, size: 56));
        }

        var currentVersion = UpdateService.GetCurrentVersion();
        var installMode = AuthenticodeVerifier.DetectCurrentInstallMode();
        var pendingUpdate = UpdateService.LatestAvailable;

        var titleStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "Winstinct",
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = L.T(
                $"Version {currentVersion} · .NET 10 · Avalonia 12.2.2 · SkiaSharp Liquid Glass",
                $"版本 {currentVersion} · .NET 10 · Avalonia 12.2.2 · SkiaSharp 液态玻璃"),
            FontSize = 12.5,
            Foreground = theme.TextSecondary,
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = L.T("Native Windows 10/11 quick launcher — fast, local-first, open source (AGPL-3.0).", "原生 Windows 10/11 快速启动器 —— 极速、本地优先、开源免费（AGPL-3.0）。"),
            FontSize = 12,
            Foreground = theme.TextTertiary,
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(titleStack, 1);
        hero.Children.Add(titleStack);

        var heroActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        heroActions.Children.Add(SettingsUiKit.PillButton(L.T("Support Winstinct", "支持 Winstinct"), () =>
        {
            if (core.OpenSupportWindow is { } openSupport) openSupport();
            else LaunchPaletteCommand(CommandId.SupportWinstinct);
        }, theme));
        heroActions.Children.Add(SettingsUiKit.PillButton("GitHub", () =>
            AppLauncher.Open("https://github.com/get1024/Winstinct"), theme, accent: true, trailingGlyph: "\uE8A7"));
        Grid.SetColumn(heroActions, 2);
        hero.Children.Add(heroActions);

        var modeSubtitle = installMode switch
        {
            UpdateInstallMode.PerUserInstaller => L.T("Per-user installer · Supports 1-click silent in-app updates (no UAC).", "当前用户安装版 · 支持应用内一键静默更新（免 UAC）。"),
            UpdateInstallMode.PerMachineInstaller => L.T("System-wide installer · Supports 1-click silent in-app updates (with UAC).", "系统级安装版 · 支持应用内一键静默更新（需 UAC 确认）。"),
            _ => L.T("Portable build · Download signed installer or portable .zip from GitHub Releases.", "便携版运行 · 可一键下载安装版升级或从 GitHub Releases 获取最新便携包。"),
        };

        var updateActionButton = pendingUpdate is not null
            ? SettingsUiKit.PillButton(
                L.T($"Update to v{pendingUpdate.Version}", $"立即更新至 v{pendingUpdate.Version}"),
                () => UpdateWindow.ShowOrFocus(core, pendingUpdate, currentVersion),
                theme,
                accent: true)
            : SettingsUiKit.PillButton(
                L.T("Check for Updates", "检查更新"),
                () =>
                {
                    showToast(L.T("Checking for updates…", "正在检查更新…"), false);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var outcome = await UpdateService.CheckForUpdatesAsync(core, manual: true);
                            Dispatcher.UIThread.Post(() =>
                            {
                                refreshCurrentPane();
                                if (!outcome.Succeeded)
                                {
                                    showToast(
                                        L.T($"Update check failed ({outcome.Error ?? "offline"})", $"检查更新失败（{outcome.Error ?? "网络不可用"}）"),
                                        true);
                                }
                                else if (!outcome.UpdateAvailable)
                                {
                                    showToast(
                                        L.T($"Winstinct is up to date (v{outcome.CurrentVersion})", $"Winstinct 已是最新版本（v{outcome.CurrentVersion}）"),
                                        false);
                                }
                            });
                        }
                        catch (Exception ex)
                        {
                            Dispatcher.UIThread.Post(() => showToast(ex.Message, true));
                        }
                    });
                },
                theme,
                accent: true);

        return
        [
            SettingsUiKit.Section(null, null, [hero], theme),
            SettingsUiKit.Section(
                L.T("Software Updates", "软件更新"),
                L.T(
                    "In-app updates verify SHA-256 checksums and Windows Authenticode signatures before silent restart.",
                    "应用内静默更新会自动校验 SHA-256 与 Windows Authenticode 签名，覆盖安装后约 2 秒内自动重启。"),
                [
                    SettingsUiKit.Row(
                        pendingUpdate is not null
                            ? L.T($"Update Available: v{pendingUpdate.Version}", $"发现新版本：v{pendingUpdate.Version}")
                            : L.T($"Current Version: v{currentVersion}", $"当前版本：v{currentVersion}"),
                        modeSubtitle,
                        updateActionButton,
                        theme),
                ],
                theme),
            SettingsUiKit.Section(
                L.T("License & Third-Party Notices", "开源协议与第三方声明"),
                null,
                [
                    SettingsUiKit.Row(
                        L.T("License", "开源许可证"),
                        "GNU Affero General Public License v3.0 (AGPL-3.0)",
                        SettingsUiKit.StatusPill("AGPL-3.0", SettingsUiKit.AccentBrush(theme), theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Repository", "开源仓库"),
                        "https://github.com/get1024/Winstinct",
                        SettingsUiKit.PillButton(L.T("Open Repository", "访问仓库"), () =>
                            AppLauncher.Open("https://github.com/get1024/Winstinct"), theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("voidtools Everything SDK", "voidtools Everything SDK"),
                        L.T("Bundled IPC client DLLs (MIT License), natively EV-signed by voidtools PTY LTD.", "内置 MIT 协议 IPC 客户端 DLL，保留 voidtools PTY LTD 原生签名。"),
                        SettingsUiKit.StatusPill("MIT", theme.TextSecondary, theme),
                        theme),
                ],
                theme),
            SettingsUiKit.Section(
                L.T("Code Signing & Privacy Policy", "代码签名与隐私政策"),
                null,
                [
                    new TextBlock
                    {
                        Text = L.T(
                            "Free code signing provided by SignPath.io, certificate by SignPath Foundation.\n\n" +
                            "Privacy commitment: Winstinct does not transfer any personal data to external servers by default. All launcher indexes, clipboard history, snippets, quicklinks, and settings remain strictly on your device unless you explicitly enable optional network features such as live currency rates.",
                            "由 SignPath.io 提供免费开源代码签名服务，证书由 SignPath Foundation 签发。\n\n" +
                            "隐私承诺：Winstinct 默认不向任何外部服务器传输个人数据。所有应用索引、剪贴板历史、文本片段、快捷链接与配置均仅保存在您的本机设备上，除非您主动启用诸如实时汇率查询等可选网络功能。"),
                        FontSize = 12.5,
                        Foreground = theme.TextSecondary,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(14, 12),
                        LineHeight = 19,
                    },
                ],
                theme),
        ];
    }

    // ==================== Helpers ====================

    private Border BuildOpticalPreviewCard(LiquidGlassIntensity intensity, PaletteTheme theme)
    {
        var isDark = theme.IsDark;

        // Luminous translucent studio backdrop with layered light orbs + diagonal highlight ribbon
        // so LiquidGlassSurface displays genuine backdrop blur, Snell rim refraction, and dispersion.
        var backdropLayer = new Grid { IsHitTestVisible = false };

        backdropLayer.Children.Add(new Border
        {
            Background = isDark
                ? new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(204, 18, 22, 36), 0),
                        new GradientStop(Color.FromArgb(196, 12, 16, 26), 0.55),
                        new GradientStop(Color.FromArgb(204, 20, 18, 34), 1),
                    },
                }
                : new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(212, 232, 240, 252), 0),
                        new GradientStop(Color.FromArgb(204, 220, 232, 248), 0.55),
                        new GradientStop(Color.FromArgb(212, 240, 232, 248), 1),
                    },
                },
        });

        backdropLayer.Children.Add(new Ellipse
        {
            Width = 300,
            Height = 180,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-50, -56, 0, 0),
            Fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(isDark ? Color.FromArgb(180, 96, 166, 255) : Color.FromArgb(148, 108, 174, 255), 0),
                    new GradientStop(isDark ? Color.FromArgb(52, 96, 166, 255) : Color.FromArgb(44, 108, 174, 255), 0.55),
                    new GradientStop(Colors.Transparent, 1),
                },
            },
        });

        backdropLayer.Children.Add(new Ellipse
        {
            Width = 280,
            Height = 170,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -44, -48),
            Fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(isDark ? Color.FromArgb(168, 158, 118, 255) : Color.FromArgb(142, 174, 134, 255), 0),
                    new GradientStop(isDark ? Color.FromArgb(46, 158, 118, 255) : Color.FromArgb(40, 174, 134, 255), 0.55),
                    new GradientStop(Colors.Transparent, 1),
                },
            },
        });

        backdropLayer.Children.Add(new Ellipse
        {
            Width = 220,
            Height = 120,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(24, 0, 0, -34),
            Fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(isDark ? Color.FromArgb(142, 74, 212, 232) : Color.FromArgb(124, 88, 206, 236), 0),
                    new GradientStop(Colors.Transparent, 1),
                },
            },
        });

        // Luminous diagonal architectural band crossing beneath the glass bevel to reveal optical refraction.
        backdropLayer.Children.Add(new Border
        {
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(-40, 0, -40, 0),
            CornerRadius = new CornerRadius(12),
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = new RotateTransform(-11),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Colors.Transparent, 0),
                    new GradientStop(isDark ? Color.FromArgb(130, 116, 190, 255) : Color.FromArgb(128, 86, 166, 255), 0.25),
                    new GradientStop(isDark ? Color.FromArgb(150, 206, 158, 255) : Color.FromArgb(128, 178, 136, 255), 0.58),
                    new GradientStop(isDark ? Color.FromArgb(120, 96, 224, 236) : Color.FromArgb(118, 76, 204, 226), 0.85),
                    new GradientStop(Colors.Transparent, 1),
                },
            },
        });

        // Real LiquidGlassSurface (Dialog variant) showing live optical frost, refraction, and Fresnel rim.
        var previewSurface = SubWindowChrome.CreateGlassSurface(LiquidGlassVariant.Dialog, cornerRadius: 20);
        previewSurface.IsDark = !isDark;
        previewSurface.IsDark = isDark;
        ApplyPreviewGlassIntensity(previewSurface, intensity, isDark);
        previewSurface.AttachedToVisualTree += (_, _) => ApplyPreviewGlassIntensity(previewSurface, intensity, isDark);

        // Interactive LiquidGlassSurface Capsule holding Regular / Subtle / Reduced intensity pills.
        var switcherCapsule = SubWindowChrome.CreateGlassSurface(LiquidGlassVariant.Capsule, cornerRadius: 15);
        switcherCapsule.IsDark = !isDark;
        switcherCapsule.IsDark = isDark;
        ApplyPreviewGlassIntensity(switcherCapsule, intensity, isDark);
        switcherCapsule.AttachedToVisualTree += (_, _) => ApplyPreviewGlassIntensity(switcherCapsule, intensity, isDark);

        var switcherRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Margin = new Thickness(3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var intensityPills = new (LiquidGlassIntensity Mode, string Label)[]
        {
            (LiquidGlassIntensity.Regular, L.T("Regular", "标准")),
            (LiquidGlassIntensity.Subtle, L.T("Subtle", "柔和")),
            (LiquidGlassIntensity.Reduced, L.T("Reduced", "减弱")),
        };
        foreach (var (mode, label) in intensityPills)
        {
            var captured = mode;
            var isSelected = intensity == captured;
            var pill = SubWindowChrome.CreateBarButton(
                new TextBlock
                {
                    Text = label,
                    FontSize = 11.5,
                    FontWeight = isSelected ? FontWeight.SemiBold : FontWeight.Medium,
                    Foreground = isSelected ? theme.TextPrimary : theme.TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                onClick: () =>
                {
                    if (core.Settings.LiquidGlassIntensity == captured) return;
                    mutateSettings(next => next.LiquidGlassIntensity = captured, null);
                    rebuildChrome();
                },
                compact: true,
                selected: isSelected);
            pill.Height = 24;
            pill.MinHeight = 24;
            pill.CornerRadius = new CornerRadius(12);
            pill.Padding = new Thickness(9, 0);
            switcherRow.Children.Add(pill);
        }
        switcherCapsule.Content = switcherRow;

        var headerRow = new Grid
        {
            Margin = new Thickness(16, 12, 14, 10),
            ColumnSpacing = 10,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children =
            {
                new TextBlock
                {
                    Text = "\uE721",
                    FontFamily = SettingsUiKit.GlyphFont,
                    FontSize = 15,
                    Foreground = theme.TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                WithColumn(new TextBlock
                {
                    Text = L.T("Winstinct Liquid Glass · 26px G² Squircle", "Winstinct 液态玻璃 · 26px G² 连续超椭圆"),
                    FontSize = 14,
                    FontWeight = FontWeight.Medium,
                    Foreground = theme.TextPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                }, 1),
                WithColumn(SettingsUiKit.StatusPill(
                    isDark ? L.T("Dark Glass", "深色玻璃") : L.T("Light Glass", "浅色玻璃"),
                    SettingsUiKit.AccentBrush(theme),
                    theme), 2),
            },
        };

        var opticalNote = intensity switch
        {
            LiquidGlassIntensity.Subtle => L.T("Snell 0.55× · Gentle Dispersion · Soft Translucent Frost", "0.55× 折射 · 柔和色散 · 轻透磨砂层次"),
            LiquidGlassIntensity.Reduced => L.T("Snell 0.12× · Zero Dispersion · High-Contrast Frost", "0.12× 折射 · 零色散 · 高对比度磨砂"),
            _ => L.T("Snell 1.0× · Specular Fresnel Rim · Full Translucent Depth", "1.0× 折射 · 菲涅尔高光边 · 完整通透景深"),
        };

        var footerRow = new Grid
        {
            Margin = new Thickness(16, 8, 10, 9),
            ColumnSpacing = 10,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children =
            {
                new TextBlock
                {
                    Text = opticalNote,
                    FontSize = 11.5,
                    Foreground = theme.TextSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                WithColumn(switcherCapsule, 1),
            },
        };

        var surfaceStack = new StackPanel { Spacing = 0 };
        surfaceStack.Children.Add(headerRow);
        surfaceStack.Children.Add(new Rectangle { Height = 1, Fill = theme.Separator });
        surfaceStack.Children.Add(footerRow);

        previewSurface.Content = new Border
        {
            CornerRadius = previewSurface.EffectiveCornerRadius(),
            ClipToBounds = true,
            Child = surfaceStack,
        };
        previewSurface.Margin = new Thickness(22, 18);
        previewSurface.VerticalAlignment = VerticalAlignment.Center;

        var stage = new Grid { MinHeight = 136 };
        stage.Children.Add(backdropLayer);
        stage.Children.Add(previewSurface);

        return new Border
        {
            Margin = new Thickness(14),
            CornerRadius = new CornerRadius(12),
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = stage,
        };
    }

    private static void ApplyPreviewGlassIntensity(
        LiquidGlassSurface surface,
        LiquidGlassIntensity intensity,
        bool isDark)
    {
        var preset = LiquidGlassSurface.ResolvePreset(surface.GlassVariant, isDark);
        var isCapsule = surface.GlassVariant == LiquidGlassVariant.Capsule;
        switch (intensity)
        {
            case LiquidGlassIntensity.Subtle:
                surface.BlurSigma = preset.BlurSigma * 0.92;
                surface.Refraction = preset.Refraction * 0.55;
                surface.Dispersion = preset.Dispersion * 0.50;
                surface.TintAlpha = isCapsule ? (isDark ? 0.10 : 0.22) : (isDark ? 0.44 : 0.58);
                surface.SharpMix = isCapsule ? 0.10 : 0.08;
                surface.RimBoost = 0.88;
                break;
            case LiquidGlassIntensity.Reduced:
                surface.BlurSigma = preset.BlurSigma * 1.25;
                surface.Refraction = preset.Refraction * 0.12;
                surface.Dispersion = 0.0;
                surface.TintAlpha = isCapsule ? (isDark ? 0.16 : 0.34) : (isDark ? 0.68 : 0.78);
                surface.SharpMix = 0.02;
                surface.RimBoost = 0.65;
                break;
            default:
                surface.BlurSigma = preset.BlurSigma * 0.72;
                surface.Refraction = preset.Refraction * 1.40;
                surface.Dispersion = preset.Dispersion * 1.45;
                surface.TintAlpha = isCapsule ? (isDark ? 0.08 : 0.16) : (isDark ? 0.30 : 0.42);
                surface.SharpMix = 0.14;
                surface.RimBoost = 1.15;
                break;
        }
    }

    private static StackPanel BuildInlineTextAction(
        string initialText,
        string placeholder,
        double width,
        double fontSize,
        string buttonLabel,
        Action<string> onSubmit,
        PaletteTheme theme)
    {
        var box = SettingsUiKit.CreateTextInput(
            text: initialText,
            placeholder: placeholder,
            width: width,
            fontSize: fontSize);
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(box);
        panel.Children.Add(SettingsUiKit.PillButton(buttonLabel, () => onSubmit(box.Text?.Trim() ?? ""), theme, accent: true));
        return panel;
    }

    private StackPanel BuildFolderPathControls(
        string? currentPath,
        string placeholder,
        double boxWidth,
        string openLabel,
        string folderToOpen,
        Action<string?> onApply,
        PaletteTheme theme)
    {
        var panel = BuildInlineTextAction(
            currentPath ?? "",
            placeholder,
            boxWidth,
            12,
            L.T("Apply", "应用"),
            custom =>
            {
                onApply(string.IsNullOrWhiteSpace(custom) ? null : custom);
                refreshCurrentPane();
            },
            theme);
        panel.Children.Add(SettingsUiKit.PillButton(openLabel, () =>
        {
            Directory.CreateDirectory(folderToOpen);
            AppLauncher.Open(folderToOpen);
        }, theme));
        return panel;
    }

    private WrapPanel BuildRemovableChips(IEnumerable<string> items, Action<string> onRemove, PaletteTheme theme)
    {
        var chips = new WrapPanel { Margin = new Thickness(14, 8, 14, 4) };
        foreach (var item in items)
        {
            var captured = item;
            chips.Children.Add(SettingsUiKit.InlineChip(captured, () =>
            {
                onRemove(captured);
                refreshCurrentPane();
            }, theme));
        }
        return chips;
    }

    private static TextBlock BuildEmptyNote(string text, PaletteTheme theme, double verticalMargin = 12) => new()
    {
        Text = text,
        FontSize = 12.5,
        Foreground = theme.TextSecondary,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(14, verticalMargin),
    };

    private void LaunchPaletteCommand(CommandId command)
    {
        if (core.Palette is null) return;
        core.Palette.Toggle(forceShow: true);
        core.CommandHandler?.Invoke(command, core.Palette, "");
    }

    private string? CheckGlobalConflict(string chord, bool excludingMain = false, string? excludingEntryId = null)
    {
        if (!excludingMain && string.Equals(LauncherCustomizationStore.NormalizeChord(chord), LauncherCustomizationStore.NormalizeChord(core.Settings.Hotkey), StringComparison.OrdinalIgnoreCase))
        {
            return L.T("Used by Winstinct Hotkey", "与主唤起快捷键冲突");
        }
        var existingId = core.Customization.FindHotkeyConflict(chord, excludingEntryId);
        if (existingId is not null)
        {
            var name = core.Index.Find(existingId)?.Name ?? existingId;
            return L.T($"Used by {name}", $"与 {name} 冲突");
        }
        return null;
    }

    private static bool IsProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static T WithColumn<T>(T control, int column) where T : Control
    {
        Grid.SetColumn(control, column);
        return control;
    }
}
