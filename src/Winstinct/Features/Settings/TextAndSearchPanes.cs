using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Dictionary;
using Winstinct.Core.Emoji;
using Winstinct.Core.Files;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.Services.FileIndexing;

namespace Winstinct.Features.Settings;

internal static class TextAndSearchPanes
{
    public static IReadOnlyList<Control> BuildClipboard(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var c = core.Settings.Clipboard;
        var theme = pane.Theme;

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
        var chipsWrap = pane.BuildRemovableChips(
            c.ExcludedApps,
            captured => pane.Mutate(next => next.Clipboard.ExcludedApps.RemoveAll(a => string.Equals(a, captured, StringComparison.OrdinalIgnoreCase)), null),
            theme);

        var addAppPanel = SettingsUiKit.InlineTextAction(
            "",
            L.T("Process name (e.g. KeePassXC)", "进程名（如 KeePassXC）"),
            210,
            12.5,
            L.T("Exclude", "排除"),
            name =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                pane.Mutate(next => next.Clipboard.ExcludedApps.Add(name), L.T($"Excluded {name}", $"已排除 {name}"));
                pane.Refresh();
            },
            theme);

        var clipboardCount = core.Clipboard.Count;

        var clearButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        clearButtons.Children.Add(SettingsUiKit.PillButton(L.T("Clear Unpinned", "清除未固定"), () =>
        {
            core.Clipboard.ClearUnpinned();
            pane.ShowToast(L.T("Unpinned clipboard items cleared", "已清除未固定的剪贴板记录"), false);
            pane.Refresh();
        }, theme));
        clearButtons.Children.Add(SettingsUiKit.PillButton(L.T("Clear All History", "清空全部历史"), () =>
        {
            core.Clipboard.ClearAll();
            pane.ShowToast(L.T("Clipboard history cleared", "已清空全部剪贴板历史"), false);
            pane.Refresh();
        }, theme, destructive: true));

        return
        [
            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.Clipboard.Enabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Retention Period", "历史保留时长"),
                        L.T("Pinned items are always preserved regardless of retention.", "已固定的条目不受过期清理影响。"),
                        retentionOptions,
                        c.Retention,
                        val => pane.Mutate(next => next.Clipboard.Retention = val, null),
                        theme,
                        width: 175),
                    SettingsUiKit.ComboRow(
                        L.T("Default Action on Enter", "按 Enter 默认操作"),
                        L.T("Action performed when selecting a clipboard entry.", "在剪贴板历史中按下 Enter 时执行的动作。"),
                        defaultActionOptions,
                        c.DefaultAction,
                        val => pane.Mutate(next => next.Clipboard.DefaultAction = val, null),
                        theme,
                        width: 215),
                    SettingsUiKit.ToggleRow(
                        L.T("Index Copied Images with Windows OCR", "对复制的图片启用本地 OCR 索引"),
                        L.T("Opt-in local on-device text recognition so screenshots become searchable.", "可选本地离线文字识别，让截图内容支持关键字搜索。"),
                        c.OcrEnabled,
                        val => pane.Mutate(next => next.Clipboard.OcrEnabled = val, null),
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

    public static IReadOnlyList<Control> BuildSnippets(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var sn = core.Settings.Snippets;
        var theme = pane.Theme;
        var loadedSnippets = core.Snippets.LoadAll();
        var snippetCount = loadedSnippets.Count;

        var defaultActionOptions = new (SnippetDefaultAction Value, string Label)[]
        {
            (SnippetDefaultAction.Paste, L.T("Paste into active app", "直接粘贴到活动应用")),
            (SnippetDefaultAction.Copy, L.T("Copy to clipboard", "仅复制到剪贴板")),
        };

        var folderControls = pane.BuildFolderPathControls(
            sn.FolderPath,
            AppPaths.SnippetsDir,
            240,
            L.T("Open Folder", "打开目录"),
            core.SnippetsDirectory,
            custom => pane.Mutate(next => next.Snippets.FolderPath = custom, L.T("Snippets folder updated", "片段目录已更新")),
            theme);

        var sections = new List<Control>
        {
            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.Snippets.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Global Keyword Auto-Expansion", "全局关键词自动展开"),
                        L.T("Installs an opt-in low-level keyboard hook (WH_KEYBOARD_LL) to expand keywords like !email or ;sig anywhere on Windows.",
                            "启用可选的底层键盘钩子（WH_KEYBOARD_LL），在任意应用中输入如 !email、;sig 等关键词自动展开。"),
                        sn.AutoExpandEnabled,
                        val => pane.Mutate(next => next.Snippets.AutoExpandEnabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Default Action on Enter", "按 Enter 默认操作"),
                        L.T("Action performed when choosing a snippet from Search Snippets.", "在搜索片段列表中按 Enter 时的默认操作。"),
                        defaultActionOptions,
                        sn.DefaultAction,
                        val => pane.Mutate(next => next.Snippets.DefaultAction = val, null),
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
                    pane.Commands.BuildItemShortcutRecorder($"snippet:{item.Id}", item.Name, theme),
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

    public static IReadOnlyList<Control> BuildQuicklinks(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var ql = core.Settings.Quicklinks;
        var theme = pane.Theme;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(SettingsUiKit.PillButton(L.T("Seed Starter Quicklinks", "补充默认快捷链接"), () =>
        {
            var added = core.Quicklinks.SeedDefaultsIfEmpty().Count;
            pane.ShowToast(added > 0
                ? L.T($"Added {added} starter quicklinks", $"已添加 {added} 条内置快捷链接")
                : L.T("Quicklinks library already populated", "快捷链接库已有内容"), false);
            pane.Refresh();
        }, theme));

        var sections = new List<Control>
        {
            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.Quicklinks.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Quicklinks in Root Search", "在主搜索中展示快捷链接"),
                        L.T("Match quicklink names and aliases directly from the launcher.", "在主搜索框中直接匹配快捷链接名称与别名。"),
                        core.Settings.ShowQuicklinksInLauncher,
                        val => pane.Mutate(next => next.ShowQuicklinksInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Open in New Window", "在新窗口打开"),
                        L.T("Prefer launching web quicklinks in a fresh browser window when supported.", "在支持的浏览器中优先于新窗口打开网址。"),
                        ql.OpenInNewWindow,
                        val => pane.Mutate(next => next.Quicklinks.OpenInNewWindow = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Pass Selected Text as Default Argument", "自动将选中文本作为默认参数"),
                        L.T("Pre-fill dynamic {argument} prompts with the current selection when available.", "存在选中文本时自动填充动态参数输入框。"),
                        ql.PassSelectedTextAsArgument,
                        val => pane.Mutate(next => next.Quicklinks.PassSelectedTextAsArgument = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Confirm Before Deleting", "删除前提示确认"),
                        L.T("Require confirmation before permanently removing a quicklink.", "永久删除快捷链接前要求二次确认。"),
                        ql.ConfirmDelete,
                        val => pane.Mutate(next => next.Quicklinks.ConfirmDelete = val, null),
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
                    pane.Commands.BuildItemShortcutRecorder($"quicklink:{link.Id}", link.Name, theme),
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

    public static IReadOnlyList<Control> BuildCalculator(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var calc = core.Settings.Calculator;
        var theme = pane.Theme;

        var formatOptions = new (CalculatorNumberFormat Value, string Label)[]
        {
            (CalculatorNumberFormat.Grouped, L.T("Grouped (1,234,567.89)", "千分位分组 (1,234,567.89)")),
            (CalculatorNumberFormat.Plain, L.T("Plain (1234567.89)", "纯数字 (1234567.89)")),
        };

        var calcHistoryCount = core.CalculatorHistory.Count;
        var clearBtn = SettingsUiKit.PillButton(L.T("Clear Unpinned History", "清除未固定历史"), () =>
        {
            core.CalculatorHistory.ClearUnpinned();
            pane.ShowToast(L.T("Calculator history cleared", "已清除未固定的计算历史"), false);
            pane.Refresh();
        }, theme);

        return
        [
            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.Calculator.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Inline Results in Root Search", "在主搜索顶部实时显示结果"),
                        L.T("Display live answers immediately above app results as you type.", "输入表达式时直接在应用列表上方展示实时答案。"),
                        core.Settings.ShowCalculatorInLauncher,
                        val => pane.Mutate(next => next.ShowCalculatorInLauncher = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Number Formatting", "数字显示格式"),
                        L.T("Choose thousand-separator grouping or plain copy-friendly numbers.", "选择千分位分隔或便于直接复制的纯数字格式。"),
                        formatOptions,
                        calc.NumberFormat,
                        val => pane.Mutate(next => next.Calculator.NumberFormat = val, null),
                        theme,
                        width: 225),
                    SettingsUiKit.ToggleRow(
                        L.T("Currency Conversion", "启用汇率换算"),
                        L.T("Convert currencies (e.g. 100 USD to CNY) with cached Frankfurter rates and offline fallback.",
                            "支持如 100 USD to CNY 等汇率换算，优先使用本地缓存汇率并在离线时自动回退。"),
                        calc.CurrencyEnabled,
                        val => pane.Mutate(next => next.Calculator.CurrencyEnabled = val, null),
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

    public static IReadOnlyList<Control> BuildEmoji(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var em = core.Settings.Emoji;
        var theme = pane.Theme;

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
                pane.Mutate(next => next.Emoji.SkinTone = tone, null);
                pane.Refresh();
            };
            toneBar.Children.Add(btn);
        }

        var columnOptions = Enumerable.Range(EmojiSettings.MinGridColumns, EmojiSettings.MaxGridColumns - EmojiSettings.MinGridColumns + 1)
            .Select(n => (n, L.T($"{n} columns", $"{n} 列")))
            .ToList();

        return
        [
            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.Emoji.Enabled = val, null),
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
                        val => pane.Mutate(next => next.Emoji.GridColumns = val, null),
                        theme,
                        width: 145),
                ],
                theme),
        ];
    }

    public static IReadOnlyList<Control> BuildFileSearch(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var fs = core.Settings.FileSearch;
        var theme = pane.Theme;

        var initialStatus = core.FileIndexStatus;
        var ntfsProbe = core.NtfsService.QueryStatus();

        static string EngineTitle(FileIndexEngineKind engine) => engine switch
        {
            FileIndexEngineKind.NtfsService => L.EngineNtfsService,
            FileIndexEngineKind.UserSpace => L.EngineUserSpace,
            FileIndexEngineKind.Everything => L.EngineEverything,
            _ => L.EngineNone,
        };

        Border BuildStatusPill(FileIndexStatus s) => s.State switch
        {
            FileIndexState.Ready => SettingsUiKit.StatusPill(L.T("Ready", "就绪"), SettingsUiKit.SuccessBrush(theme), theme),
            FileIndexState.Indexing => SettingsUiKit.StatusPill(L.T("Indexing…", "索引中…"), SettingsUiKit.AccentBrush(theme), theme),
            FileIndexState.Degraded => SettingsUiKit.StatusPill(L.T("Degraded", "降级"), SettingsUiKit.WarningBrush(theme), theme),
            _ => SettingsUiKit.StatusPill(L.T("Unavailable", "不可用"), theme.Destructive, theme),
        };

        static string BuildStatusSubtitle(FileIndexStatus s)
        {
            var parts = new List<string>();
            if (s.IndexedCount > 0)
            {
                parts.Add(L.FileIndexingCount(s.IndexedCount));
            }
            if (s.VolumeCount > 0)
            {
                parts.Add(L.T($"{s.VolumeCount} root(s)", $"{s.VolumeCount} 个索引根"));
            }
            if (s.LastUpdatedUtc is { } updated)
            {
                parts.Add(L.T($"Updated {updated.ToLocalTime():HH:mm:ss}", $"更新于 {updated.ToLocalTime():HH:mm:ss}"));
            }
            if (parts.Count == 0 && !string.IsNullOrWhiteSpace(s.Message))
            {
                return s.Message!;
            }
            return parts.Count > 0
                ? string.Join(" · ", parts)
                : L.T("Works out of the box with zero external dependencies.", "内置本地文件索引，开箱即用无需额外软件。");
        }

        var engineTitleBlock = new TextBlock
        {
            Text = EngineTitle(initialStatus.Engine),
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextPrimary,
        };
        var statusDetail = new TextBlock
        {
            Text = BuildStatusSubtitle(initialStatus),
            FontSize = 12,
            Foreground = theme.TextSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var statusBadgeHost = new ContentControl
        {
            Content = BuildStatusPill(initialStatus),
            VerticalAlignment = VerticalAlignment.Center,
        };

        void ApplyStatusUi(FileIndexStatus s)
        {
            engineTitleBlock.Text = EngineTitle(s.Engine);
            statusDetail.Text = BuildStatusSubtitle(s);
            statusBadgeHost.Content = BuildStatusPill(s);
        }

        void RefreshStatusAsync()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    var refreshed = await core.RefreshFileIndexStatusAsync(cts.Token).ConfigureAwait(false);
                    Dispatcher.UIThread.Post(() => ApplyStatusUi(refreshed));
                }
                catch
                {
                    // Keep last known status.
                }
            });
        }

        RefreshStatusAsync();

        var engineButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        engineButtons.Children.Add(statusBadgeHost);
        engineButtons.Children.Add(SettingsUiKit.PillButton(L.RebuildIndex, () =>
        {
            pane.ShowToast(L.FileIndexingRefreshing, false);
            _ = Task.Run(async () =>
            {
                try
                {
                    await core.RebuildFileIndexAsync().ConfigureAwait(false);
                    Dispatcher.UIThread.Post(() =>
                    {
                        ApplyStatusUi(core.FileIndexStatus);
                        pane.ShowToast(L.T("File index rebuilt", "文件索引已重建"), false);
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.UIThread.Post(() => pane.ShowToast(ex.Message, true));
                }
            });
        }, theme));
        engineButtons.Children.Add(SettingsUiKit.PillButton(L.T("Refresh", "刷新"), RefreshStatusAsync, theme));

        if (fs.Backend == FileSearchBackend.Everything)
        {
            if (core.EverythingInstallation is { } evPath)
            {
                engineButtons.Children.Add(SettingsUiKit.PillButton(L.StartEverything, () =>
                {
                    core.StartEverything(evPath);
                    pane.ShowToast(L.T("Starting Everything…", "正在启动 Everything…"), false);
                    DispatcherTimer.RunOnce(RefreshStatusAsync, TimeSpan.FromSeconds(1.5));
                }, theme));
            }
            else
            {
                engineButtons.Children.Add(SettingsUiKit.PillButton(L.DownloadEverything, () =>
                    AppLauncher.Open("https://www.voidtools.com/downloads/"), theme, accent: true));
            }
        }

        var engineInfoRow = new Grid { Margin = new Thickness(14, 11), ColumnSpacing = 12 };
        engineInfoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        engineInfoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var engineLeft = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        engineLeft.Children.Add(engineTitleBlock);
        engineLeft.Children.Add(statusDetail);
        engineInfoRow.Children.Add(engineLeft);
        Grid.SetColumn(engineButtons, 1);
        engineInfoRow.Children.Add(engineButtons);

        // Full-Disk Native NTFS Service upgrade/uninstall row.
        var ntfsActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var ntfsPill = ntfsProbe.IsRunning
            ? SettingsUiKit.StatusPill(L.T("Running", "运行中"), SettingsUiKit.SuccessBrush(theme), theme)
            : ntfsProbe.IsInstalled
                ? SettingsUiKit.StatusPill(L.T("Installed · Stopped", "已安装 · 未运行"), SettingsUiKit.WarningBrush(theme), theme)
                : SettingsUiKit.StatusPill(L.T("Zero-UAC Mode", "免提权模式"), theme.TextSecondary, theme);
        ntfsActions.Children.Add(ntfsPill);

        if (ntfsProbe.IsInstalled && ntfsProbe.IsRunning)
        {
            Button? disableBtn = null;
            disableBtn = SettingsUiKit.PillButton(L.DisableFullDiskSearch, () =>
            {
                if (disableBtn is not null) disableBtn.IsEnabled = false;
                _ = Task.Run(async () =>
                {
                    var result = await core.DisableNtfsServiceAsync().ConfigureAwait(false);
                    Dispatcher.UIThread.Post(() =>
                    {
                        var isErr = result.Outcome is ServiceOperationOutcome.Failed or ServiceOperationOutcome.BinaryNotFound;
                        if (!string.IsNullOrWhiteSpace(result.Message))
                        {
                            pane.ShowToast(result.Message, isErr);
                        }
                        pane.Refresh();
                    });
                });
            }, theme, destructive: true);
            ntfsActions.Children.Add(disableBtn);
        }
        else
        {
            Button? enableBtn = null;
            enableBtn = SettingsUiKit.PillButton(L.EnableFullDiskSearch, () =>
            {
                if (enableBtn is not null) enableBtn.IsEnabled = false;
                _ = Task.Run(async () =>
                {
                    var result = await core.EnableNtfsServiceAsync().ConfigureAwait(false);
                    Dispatcher.UIThread.Post(() =>
                    {
                        var isErr = result.Outcome is ServiceOperationOutcome.Failed or ServiceOperationOutcome.BinaryNotFound;
                        if (!string.IsNullOrWhiteSpace(result.Message))
                        {
                            pane.ShowToast(result.Message, isErr);
                        }
                        pane.Refresh();
                    });
                });
            }, theme, accent: true);
            ntfsActions.Children.Add(enableBtn);

            if (ntfsProbe.IsInstalled)
            {
                ntfsActions.Children.Add(SettingsUiKit.PillButton(L.T("Uninstall", "卸载"), () =>
                {
                    _ = Task.Run(async () =>
                    {
                        var result = await core.DisableNtfsServiceAsync().ConfigureAwait(false);
                        Dispatcher.UIThread.Post(() =>
                        {
                            var isErr = result.Outcome is ServiceOperationOutcome.Failed or ServiceOperationOutcome.BinaryNotFound;
                            if (!string.IsNullOrWhiteSpace(result.Message))
                            {
                                pane.ShowToast(result.Message, isErr);
                            }
                            pane.Refresh();
                        });
                    });
                }, theme, destructive: true));
            }
        }

        var ntfsRow = SettingsUiKit.Row(
            L.T("Full-Disk Native NTFS Service", "全盘原生 NTFS 索引服务"),
            ntfsProbe.IsRunning
                ? L.T("Real-time MFT/USN journal service covers every NTFS drive automatically while routine app updates stay UAC-free.",
                      "通过 MFT/USN 日志实时追踪所有 NTFS 磁盘，常规应用更新仍保持免 UAC 静默完成。")
                : L.T("One-click UAC upgrade for instant whole-PC NTFS indexing. Without it, Winstinct uses its zero-UAC built-in indexer.",
                      "一键授权即可开启全盘 NTFS 极速索引；不开启时默认使用零权限内置索引覆盖用户目录与常用文件夹。"),
            ntfsActions,
            theme);

        var backendOptions = new (FileSearchBackend Value, string Label)[]
        {
            (FileSearchBackend.Auto, L.T("Auto (NTFS → Everything → Built-in)", "自动（NTFS 服务 → Everything → 内置索引）")),
            (FileSearchBackend.Native, L.T("Native Built-in Only (NTFS / User-Space)", "仅内置原生引擎（NTFS / 用户态）")),
            (FileSearchBackend.Everything, L.T("External Everything Only", "仅使用外部 Everything")),
        };

        // Extra indexed folders chips + add box.
        var folderChips = pane.BuildRemovableChips(
            fs.IndexedFolders,
            captured => pane.Mutate(next => next.FileSearch.IndexedFolders.RemoveAll(f => string.Equals(f, captured, StringComparison.OrdinalIgnoreCase)), null),
            theme);

        var addFolderBox = SettingsUiKit.CreateTextInput(
            placeholder: L.T(@"Folder path (e.g. D:\Projects)", @"目录路径（如 D:\Projects）"),
            width: 240,
            fontSize: 12.5);
        var addFolderPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        addFolderPanel.Children.Add(addFolderBox);
        addFolderPanel.Children.Add(SettingsUiKit.PillButton(L.T("Add Folder", "添加目录"), () =>
        {
            var raw = addFolderBox.Text?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(raw)) return;
            var expanded = Environment.ExpandEnvironmentVariables(raw);
            if (FileSearchQuery.ExpandLocalPath(expanded, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) is { } local)
            {
                expanded = local;
            }
            if (!Directory.Exists(expanded))
            {
                pane.ShowToast(L.T($"Folder not found: {expanded}", $"目录不存在：{expanded}"), true);
                return;
            }
            pane.Mutate(next =>
            {
                if (!next.FileSearch.IndexedFolders.Any(f => string.Equals(f, expanded, StringComparison.OrdinalIgnoreCase)))
                {
                    next.FileSearch.IndexedFolders.Add(expanded);
                }
            }, L.T($"Added {expanded}", $"已添加索引目录：{expanded}"));
            pane.Refresh();
        }, theme, accent: true));

        // Ignore patterns chips + add + restore defaults.
        var chips = pane.BuildRemovableChips(
            fs.IgnorePatterns,
            captured => pane.Mutate(next => next.FileSearch.IgnorePatterns.RemoveAll(p => string.Equals(p, captured, StringComparison.OrdinalIgnoreCase)), null),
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
            pane.Mutate(next => next.FileSearch.IgnorePatterns.Add(p), null);
            pane.Refresh();
        }, theme, accent: true));
        addPatPanel.Children.Add(SettingsUiKit.PillButton(L.T("Restore Defaults", "恢复默认"), () =>
        {
            pane.Mutate(next => next.FileSearch.IgnorePatterns = [.. new FileSearchSettings().IgnorePatterns],
                L.T("Default ignore patterns restored", "已恢复默认忽略规则"));
            pane.Refresh();
        }, theme));

        var indexedFolderRows = new List<Control>();
        if (fs.IndexedFolders.Count > 0)
        {
            indexedFolderRows.Add(folderChips);
        }
        indexedFolderRows.Add(SettingsUiKit.Row(L.T("Add Indexed Folder", "添加额外索引目录"), null, addFolderPanel, theme));

        return
        [
            SettingsUiKit.Section(
                L.T("File Search Engine", "文件搜索引擎"),
                L.T("Built-in native search works immediately on launch; optionally enable the Full-Disk NTFS Service or use Everything.",
                    "内置原生搜索开箱即用，也可按需开启全盘 NTFS 服务或兼容已运行的 Everything。"),
                [engineInfoRow, ntfsRow],
                theme),
            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.FileSearch.Enabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Search Backend", "搜索引擎策略"),
                        L.T("Choose automatic fallback, built-in native indexers only, or external Everything only.", "选择自动优选、仅使用内置原生引擎或仅使用外部 Everything。"),
                        backendOptions,
                        fs.Backend,
                        val =>
                        {
                            pane.Mutate(next => next.FileSearch.Backend = val, null);
                            pane.Refresh();
                        },
                        theme,
                        width: 270),
                    SettingsUiKit.ToggleRow(
                        L.T("Include File Hits in Launcher", "在主搜索中混排文件"),
                        L.T("Show top file matches below app results once 3+ characters are typed.", "输入 3 个及以上字符时在应用结果下方混排文件命中。"),
                        core.Settings.FileResultsInLauncher,
                        val => pane.Mutate(next => next.FileResultsInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Include Hidden & System Files", "包含隐藏文件"),
                        L.T("Include dotfiles and Windows hidden items in Search Files results.", "在文件搜索结果中包含以点开头或隐藏属性的文件。"),
                        fs.IncludeHidden,
                        val => pane.Mutate(next => next.FileSearch.IncludeHidden = val, null),
                        theme),
                ],
                theme),
            SettingsUiKit.Section(
                L.T("Extra Indexed Folders", "额外索引目录"),
                L.T("User-Space mode automatically indexes your profile and non-NTFS drives. Add extra roots (e.g. D:\\Projects or network/removable folders) here.",
                    "用户态模式默认索引用户主目录与非 NTFS 磁盘，可在此添加额外文件夹（如 D:\\Projects 或自定义路径）。"),
                indexedFolderRows,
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

    public static IReadOnlyList<Control> BuildFloatingNotes(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var notes = core.Settings.Notes;
        var theme = pane.Theme;
        var noteCount = core.Notes.LoadAll().Count;

        var folderControls = pane.BuildFolderPathControls(
            notes.FolderPath,
            AppPaths.NotesDir,
            230,
            L.T("Open Notes Folder", "打开便签目录"),
            core.NotesDirectory,
            custom => pane.Mutate(next => next.Notes.FolderPath = custom, L.T("Notes folder updated", "便签目录已更新")),
            theme);

        var openNotesBtn = SettingsUiKit.PillButton(L.T("Open Floating Notes", "打开悬浮便签"), () =>
        {
            if (core.OpenNoteWindow is { } openNote)
            {
                openNote(null);
            }
            else
            {
                pane.LaunchPaletteCommand(CommandId.ShowNotes);
            }
        }, theme, accent: true);

        return
        [
            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.Notes.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Render Markdown Preview", "渲染 Markdown 预览"),
                        L.T("Enable live Markdown typography, headings, code blocks, and clickable checklists.", "启用实时 Markdown 排版、标题、代码块与可点击待办勾选框。"),
                        notes.RenderMarkdown,
                        val => pane.Mutate(next => next.Notes.RenderMarkdown = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Formatting Bar", "显示格式工具栏"),
                        L.T("Display quick Markdown formatting buttons (Bold, Italic, Heading, List, Checklist, Code).", "在便签顶部显示加粗、斜体、标题、列表、复选框与代码快捷栏。"),
                        notes.ShowFormattingBar,
                        val => pane.Mutate(next => next.Notes.ShowFormattingBar = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Always on Top", "窗口始终置顶"),
                        L.T("Keep the floating notes window above normal application windows.", "让悬浮便签窗口保持在其他常规窗口之上。"),
                        notes.AlwaysOnTop,
                        val => pane.Mutate(next => next.Notes.AlwaysOnTop = val, null),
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

    public static IReadOnlyList<Control> BuildDictionary(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var dict = core.Settings.Dictionary;
        var theme = pane.Theme;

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
            pane.LaunchPaletteCommand(CommandId.DefineWord), theme, accent: true));

        return
        [
            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.Dictionary.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show “Define Word” Fallback", "显示「查词」回退命令"),
                        L.T("Offer one-key word definition lookup under fallback actions when typing a word.", "在主搜索输入单词时于回退区提供一键查词入口。"),
                        dict.ShowFallback,
                        val => pane.Mutate(next => next.Dictionary.ShowFallback = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Default Lookup Scope", "默认查询范围"),
                        L.T("Initial filter applied when opening Define Word (switch anytime with Ctrl+P).", "打开词典时的默认筛选模式（可随时按 Ctrl+P 切换）。"),
                        scopeOptions,
                        dict.DefaultScope,
                        val => pane.Mutate(next => next.Dictionary.DefaultScope = val, null),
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
}
