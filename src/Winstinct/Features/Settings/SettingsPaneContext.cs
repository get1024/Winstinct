using Avalonia;
using Avalonia.Controls;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;

namespace Winstinct.Features.Settings;

internal sealed class SettingsPaneContext(
    AppCore core,
    Func<PaletteTheme> getTheme,
    Action<Action<WinstinctSettings>, string?> mutateSettings,
    Action<string, bool> showToast,
    Action refreshCurrentPane,
    Action rebuildChrome)
{
    public AppCore Core { get; } = core;
    public PaletteTheme Theme => getTheme();
    public Action<Action<WinstinctSettings>, string?> Mutate { get; } = mutateSettings;
    public Action<string, bool> ShowToast { get; } = showToast;
    public Action Refresh { get; } = refreshCurrentPane;
    public Action RebuildChrome { get; } = rebuildChrome;
    public SettingsCommandControls Commands { get; } = new(core, getTheme, mutateSettings, showToast);

    public StackPanel BuildFolderPathControls(
        string? currentPath,
        string placeholder,
        double boxWidth,
        string openLabel,
        string folderToOpen,
        Action<string?> onApply,
        PaletteTheme theme)
    {
        var panel = SettingsUiKit.InlineTextAction(
            currentPath ?? "",
            placeholder,
            boxWidth,
            12,
            L.T("Apply", "应用"),
            custom =>
            {
                onApply(string.IsNullOrWhiteSpace(custom) ? null : custom);
                Refresh();
            },
            theme);
        panel.Children.Add(SettingsUiKit.PillButton(openLabel, () =>
        {
            Directory.CreateDirectory(folderToOpen);
            AppLauncher.Open(folderToOpen);
        }, theme));
        return panel;
    }

    public WrapPanel BuildRemovableChips(IEnumerable<string> items, Action<string> onRemove, PaletteTheme theme)
    {
        var chips = new WrapPanel { Margin = new Thickness(14, 8, 14, 4) };
        foreach (var item in items)
        {
            chips.Children.Add(SettingsUiKit.InlineChip(item, () =>
            {
                onRemove(item);
                Refresh();
            }, theme));
        }
        return chips;
    }

    public void LaunchPaletteCommand(CommandId command)
    {
        if (Core.Palette is null) return;
        Core.Palette.Toggle(forceShow: true);
        Core.CommandHandler?.Invoke(command, Core.Palette, "");
    }
}
