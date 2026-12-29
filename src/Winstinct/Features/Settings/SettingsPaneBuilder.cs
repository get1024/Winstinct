using Avalonia.Controls;

namespace Winstinct.Features.Settings;

/// <summary>Bind the sidebar catalog to pane factories. Construct controls only for the active tab.</summary>
internal static class SettingsPaneBuilder
{
    private static readonly Dictionary<string, Func<SettingsPaneContext, IReadOnlyList<Control>>> Routes = new(StringComparer.Ordinal)
    {
        ["general"] = GeneralPanes.BuildGeneral,
        ["appearance"] = GeneralPanes.BuildAppearance,
        ["hotkeys"] = GeneralPanes.BuildHotKeys,
        ["launcher-overview"] = LauncherPanes.BuildLauncherOverview,
        ["applications"] = pane => pane.Commands.BuildLauncherTable(
            pane.Core.Index.Applications,
            L.T("Filter applications…", "筛选应用程序…"),
            L.T("No applications match this filter.", "没有匹配的应用程序。"),
            showAppIcons: true),
        ["windows-settings"] = pane => pane.Commands.BuildLauncherTable(
            pane.Core.Index.WindowsSettings,
            L.T("Filter Windows settings…", "筛选 Windows 设置…"),
            L.T("No Windows settings match this filter.", "没有匹配的 Windows 设置项。"),
            showAppIcons: false),
        ["commands"] = LauncherPanes.BuildStandaloneCommands,
        ["clipboard"] = TextAndSearchPanes.BuildClipboard,
        ["snippets"] = TextAndSearchPanes.BuildSnippets,
        ["quicklinks"] = TextAndSearchPanes.BuildQuicklinks,
        ["calculator"] = TextAndSearchPanes.BuildCalculator,
        ["emoji"] = TextAndSearchPanes.BuildEmoji,
        ["file-search"] = TextAndSearchPanes.BuildFileSearch,
        ["window-management"] = WindowsPanes.BuildWindowManagement,
        ["system-actions"] = WindowsPanes.BuildSystemActions,
        ["floating-notes"] = TextAndSearchPanes.BuildFloatingNotes,
        ["dictionary"] = TextAndSearchPanes.BuildDictionary,
        ["custom-commands"] = WindowsPanes.BuildCustomCommands,
        ["ai-mcp"] = AiMcpPane.BuildAiMcp,
        ["calendar-widgets"] = CalendarWidgetsPane.BuildCalendarWidgets,
        ["permissions"] = SystemPanes.BuildPermissions,
        ["backup-sync"] = SystemPanes.BuildBackupSync,
        ["advanced"] = SystemPanes.BuildAdvanced,
        ["about"] = SystemPanes.BuildAbout,
    };

    internal static IEnumerable<string> TabIds => Routes.Keys;

    public static IReadOnlyList<Control> Build(string tabId, SettingsPaneContext pane) =>
        Routes.TryGetValue(tabId, out var build) ? build(pane) : GeneralPanes.BuildGeneral(pane);
}
