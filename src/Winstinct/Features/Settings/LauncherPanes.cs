using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Winstinct.Core.Search;
using Winstinct.Launcher;

namespace Winstinct.Features.Settings;

internal static class LauncherPanes
{
    public static IReadOnlyList<Control> BuildLauncherOverview(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var s = core.Settings;
        var theme = pane.Theme;

        var sensOptions = new (SearchSensitivity Value, string Label)[]
        {
            (SearchSensitivity.High, L.T("High (strict prefix & word starts)", "高（严格前缀与词首匹配）")),
            (SearchSensitivity.Medium, L.T("Medium (balanced fuzzy + Pinyin)", "中（平衡模糊与拼音）")),
            (SearchSensitivity.Low, L.T("Low (broadest fuzzy matching)", "低（最大模糊容错）")),
        };

        // Fallback ordering rows with Up/Down reorder.
        void MoveFallback(int from, int to)
        {
            pane.Mutate(next =>
            {
                if (from >= 0 && from < next.FallbackCommandIds.Count && to >= 0 && to < next.FallbackCommandIds.Count)
                {
                    (next.FallbackCommandIds[to], next.FallbackCommandIds[from]) =
                        (next.FallbackCommandIds[from], next.FallbackCommandIds[to]);
                }
            }, null);
            pane.Refresh();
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
                pane.Mutate(next => next.FallbackCommandIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase)), null);
                pane.Refresh();
            }, theme, destructive: true);
            rmBtn.Padding = new Thickness(8, 4);

            controls.Children.Add(upBtn);
            controls.Children.Add(downBtn);
            controls.Children.Add(rmBtn);
            fallbackRows.Add(SettingsUiKit.Row($"{idx + 1}. {title}", id, controls, theme));
        }

        // Add fallback helper row.
        var addFallbackPanel = SettingsUiKit.InlineTextAction(
            "",
            L.T("Add fallback ID (e.g. command:search-files)", "添加回退 ID（如 command:search-files）"),
            240,
            12.5,
            L.T("Add", "添加"),
            text =>
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                pane.Mutate(next => next.FallbackCommandIds.Add(text), L.T("Fallback added", "已添加回退项"));
                pane.Refresh();
            },
            theme);
        fallbackRows.Add(SettingsUiKit.Row(L.T("Add Fallback Command", "添加回退命令"), null, addFallbackPanel, theme));

        // Ranking & Index maintenance.
        var actionsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actionsPanel.Children.Add(SettingsUiKit.PillButton(L.T("Reload Applications", "重新扫描应用"), () =>
        {
            _ = core.Index.RefreshAsync();
            pane.ShowToast(L.T("Refreshing application catalog…", "正在重新扫描应用程序…"), false);
        }, theme));
        actionsPanel.Children.Add(SettingsUiKit.PillButton(L.T("Reset Learned Ranking", "重置学习排序"), () =>
        {
            core.Ranking.ResetAll();
            core.Index.InvalidateCustomization();
            pane.ShowToast(L.T("Learned ranking cleared", "已重置学习排序数据"), false);
            pane.Refresh();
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
                        val => pane.Mutate(next => next.SearchSensitivity = val, null),
                        theme,
                        width: 245),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Suggestions", "显示智能建议"),
                        L.T("Show frequently and recently used items when the search box is empty.", "搜索框为空时展示高频和近期使用建议。"),
                        s.ShowSuggestions,
                        val => pane.Mutate(next => next.ShowSuggestions = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Include File Results in Root Search", "在主搜索中混排文件结果"),
                        L.T("Blend top Everything file hits once your query has 3+ characters.", "输入 3 个及以上字符时自动混排 Everything 文件命中项。"),
                        s.FileResultsInLauncher,
                        val => pane.Mutate(next => next.FileResultsInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Include Windows Settings", "包含 Windows 系统设置"),
                        L.T("Index 55 curated ms-settings and Control Panel panes in root search.", "在主搜索中索引 55 项常用 Windows 系统设置与控制面板项。"),
                        s.ShowWindowsSettings,
                        val => pane.Mutate(next => next.ShowWindowsSettings = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Inline Calculator", "主搜索内联计算器"),
                        L.T("Evaluate math, units, currency, dates, and colors directly at the top.", "在搜索顶部实时计算数学、单位、汇率、日期与颜色。"),
                        s.ShowCalculatorInLauncher,
                        val => pane.Mutate(next => next.ShowCalculatorInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Quicklinks in Launcher", "在主搜索中显示快捷链接"),
                        L.T("Surface saved quicklinks alongside apps and commands.", "将已保存的快捷链接与应用、命令一起检索。"),
                        s.ShowQuicklinksInLauncher,
                        val => pane.Mutate(next => next.ShowQuicklinksInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Snippets in Launcher", "在主搜索中显示文本片段"),
                        L.T("Allow searching snippets directly from root search.", "允许在主搜索中直接检索文本片段。"),
                        s.ShowSnippetsInLauncher,
                        val => pane.Mutate(next => next.ShowSnippetsInLauncher = val, null),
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

    /// <summary>
    /// Standalone Built-in Commands page: lists only general commands not owned by a dedicated feature tab.
    /// Feature-owned commands live inside their own feature pages (Clipboard, Emoji, Snippets, etc.).
    /// </summary>
    public static IReadOnlyList<Control> BuildStandaloneCommands(SettingsPaneContext pane)
    {
        var theme = pane.Theme;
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
        controls.AddRange(pane.Commands.BuildLauncherTable(
            CommandCatalog.UnownedBuiltInEntries(),
            L.T("Filter general built-in commands…", "筛选通用内置命令…"),
            L.T("No built-in commands match this filter.", "没有匹配的通用内置命令。"),
            showAppIcons: false));
        return controls;
    }
}
