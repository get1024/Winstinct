using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.Settings;
using Winstinct.Core.WindowManagement;
using Winstinct.Launcher;
using Winstinct.Services;

namespace Winstinct.Features.Settings;

internal static class WindowsPanes
{
    public static IReadOnlyList<Control> BuildWindowManagement(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var wm = core.Settings.WindowManagement;
        var theme = pane.Theme;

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
            pane.Mutate(next => next.WindowManagement.GapPx = clamped, null);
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
                pane.Mutate(next => next.WindowManagement.GapPx = capturedPx, null);
                pane.Refresh();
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
            var btn = SettingsUiKit.PillButton($"{capturedTitle} ({count})", () => ApplyWindowShortcutPreset(pane, capturedPreset), theme, accent: isActive);
            btn.Margin = new Thickness(0, 0, 8, 6);
            presetsWrap.Children.Add(btn);
        }

        var clearPresetBtn = SettingsUiKit.PillButton(L.T("Clear All", "清空预设"), () =>
        {
            ClearWindowCommandShortcuts(core);
            pane.Mutate(next =>
            {
                next.WindowManagement.ActivePreset = "";
                RemoveWindowCommandHotkeys(next);
            }, L.T("Window management shortcuts cleared", "已清空窗口管理快捷键"));
            core.Index.InvalidateCustomization();
            pane.Refresh();
        }, theme, destructive: true);
        clearPresetBtn.Margin = new Thickness(0, 0, 0, 6);
        presetsWrap.Children.Add(clearPresetBtn);

        // Layouts & Rooms overview row.
        var layoutButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        layoutButtons.Children.Add(SettingsUiKit.PillButton(L.T("Manage Layouts", "管理布局"), () =>
            pane.LaunchPaletteCommand(CommandId.WindowLayouts), theme));
        layoutButtons.Children.Add(SettingsUiKit.PillButton(L.T("Manage Rooms", "管理工作空间"), () =>
            pane.LaunchPaletteCommand(CommandId.WindowRooms), theme));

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
                        val => pane.Mutate(next => next.WindowManagement.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Window Commands in Launcher", "在主搜索中显示窗口命令"),
                        L.T("Index all 39 window snapping and moving commands in root search.", "在主搜索中索引全部 39 项窗口分屏与移动命令。"),
                        wm.ShowInLauncher,
                        val => pane.Mutate(next => next.WindowManagement.ShowInLauncher = val, null),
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
                        val => pane.Mutate(next => next.WindowManagement.Cycling = val, null),
                        theme,
                        width: 245),
                    SettingsUiKit.ToggleRow(
                        L.T("Wrap Across Displays", "跨显示器循环折返"),
                        L.T("Wrap from the last display back to the first when moving windows across monitors.", "在多显示器间移动窗口到达末尾屏幕时自动循环回到首屏。"),
                        wm.WrapDisplays,
                        val => pane.Mutate(next => next.WindowManagement.WrapDisplays = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Keep Aspect Ratio on Display Move", "跨屏移动时保持宽高比"),
                        L.T("Preserve proportional window dimensions when moving between monitors of different sizes.", "在不同分辨率显示器之间移动窗口时保持原有比例。"),
                        wm.KeepAspectRatio,
                        val => pane.Mutate(next => next.WindowManagement.KeepAspectRatio = val, null),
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

            pane.Commands.BuildFeatureCommandsSection(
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

        controls.AddRange(pane.Commands.BuildLauncherTable(
            core.Index.WindowCommands,
            L.T("Filter window commands (e.g. Left Half, Quarter, Display)…", "筛选窗口命令（如左半屏、三分之一、显示器）…"),
            L.T("No window commands match this filter.", "没有匹配的窗口命令。"),
            showAppIcons: false));

        return controls;
    }

    private static void ApplyWindowShortcutPreset(SettingsPaneContext pane, WindowShortcutPreset preset)
    {
        var core = pane.Core;
        var bindings = WindowShortcutPresets.GetPresetByEntryId(preset);
        ClearWindowCommandShortcuts(core);
        foreach (var (entryId, chord) in bindings)
        {
            core.Customization.SetHotkey(entryId, chord);
        }

        pane.Mutate(next =>
        {
            RemoveWindowCommandHotkeys(next);
            foreach (var (entryId, chord) in bindings)
            {
                next.CommandHotkeys[entryId] = chord;
            }
            next.WindowManagement.ActivePreset = preset.ToString();
        }, L.T($"Applied {preset} preset ({bindings.Count} shortcuts)", $"已应用 {preset} 预设（{bindings.Count} 条快捷键）"));

        core.Index.InvalidateCustomization();
        pane.Refresh();
    }

    private static void ClearWindowCommandShortcuts(AppCore core)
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

    public static IReadOnlyList<Control> BuildSystemActions(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var sa = core.Settings.SystemActions;
        var ms = core.Settings.MenuSearch;
        var theme = pane.Theme;

        var previewHudBtn = SettingsUiKit.PillButton(L.T("Preview Status Pill", "预览底部状态胶囊"), () =>
        {
            if (!core.Settings.SystemActions.ShowHud)
            {
                pane.ShowToast(L.T("Enable Footer Status Pill first to preview", "请先启用底部状态胶囊再预览"), false);
                return;
            }
            core.Palette?.Toggle(forceShow: true);
            core.Palette?.ShowVolumeNotice(0.68, isMuted: false, isMic: false);
        }, theme);

        // Menu Search excluded apps chips.
        var menuChips = pane.BuildRemovableChips(
            ms.ExcludedApps,
            captured => pane.Mutate(next => next.MenuSearch.ExcludedApps.RemoveAll(a => string.Equals(a, captured, StringComparison.OrdinalIgnoreCase)), null),
            theme);

        var addMenuExcludePanel = SettingsUiKit.InlineTextAction(
            "",
            L.T("Process name (e.g. Taskmgr)", "进程名（如 Taskmgr）"),
            200,
            12.5,
            L.T("Exclude", "排除"),
            name =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                pane.Mutate(next => next.MenuSearch.ExcludedApps.Add(name), L.T($"Excluded {name} from Menu Search", $"已从菜单搜索排除 {name}"));
                pane.Refresh();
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
                        val => pane.Mutate(next => next.SystemActions.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show System Actions in Launcher", "在主搜索中显示系统操作"),
                        L.T("Index all 32 power, audio, media, and shell commands in root search.", "在主搜索中索引全部 32 项电源、音量、媒体与系统命令。"),
                        sa.ShowInLauncher,
                        val => pane.Mutate(next =>
                        {
                            next.SystemActions.ShowInLauncher = val;
                            next.ShowSystemActions = val;
                        }, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Footer Status Pill", "在底部栏显示状态提示胶囊"),
                        L.T("Display inline Liquid Glass feedback inside the palette footer when adjusting volume, mute, or system toggles.", "调节音量、静音或触发系统开关时，在启动器底部液态玻璃胶囊内即时显示状态，不再弹出外部悬浮窗。"),
                        sa.ShowHud,
                        val => pane.Mutate(next => next.SystemActions.ShowHud = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Confirm Destructive Actions", "危险操作前提示确认"),
                        L.T("Require confirmation before Restart, Shut Down, Log Out, Empty Recycle Bin, or Quit All Apps.", "执行重启、关机、注销、清空回收站或退出全部应用前弹出确认界面。"),
                        sa.ConfirmDestructive,
                        val => pane.Mutate(next => next.SystemActions.ConfirmDestructive = val, null),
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
                        val => pane.Mutate(next => next.MenuSearch.Enabled = val, null),
                        theme),
                    menuChips,
                    SettingsUiKit.Row(L.T("Add Excluded Process", "添加排除进程"), null, addMenuExcludePanel, theme),
                ],
                theme),

            pane.Commands.BuildFeatureCommandsSection(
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

        controls.AddRange(pane.Commands.BuildLauncherTable(
            core.Index.SystemActions,
            L.T("Filter system actions (e.g. Volume, Sleep, Bluetooth, Dark Mode)…", "筛选系统操作（如音量、休眠、蓝牙、深色模式）…"),
            L.T("No system actions match this filter.", "没有匹配的系统操作。"),
            showAppIcons: false));

        return controls;
    }

    public static IReadOnlyList<Control> BuildCustomCommands(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var cc = core.Settings.CustomCommands;
        var theme = pane.Theme;

        var autoControls = pane.BuildFolderPathControls(
            cc.AutomationsFolderPath,
            AppPaths.AutomationsDir,
            230,
            L.T("Open Folder", "打开目录"),
            core.AutomationsDirectory,
            custom => pane.Mutate(next => next.CustomCommands.AutomationsFolderPath = custom, L.T("Automations folder updated", "自动化脚本目录已更新")),
            theme);

        var commandActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (core.CustomCommands.All.Count == 0)
        {
            commandActions.Children.Add(SettingsUiKit.PillButton(L.T("Seed Starter Examples", "添加示例命令"), () =>
            {
                var added = core.CustomCommands.SeedExamplesIfEmpty().Count;
                core.Index.InvalidateCustomization();
                pane.ShowToast(added > 0
                    ? L.T($"Added {added} starter commands", $"已添加 {added} 条示例命令")
                    : L.T("Custom commands already populated", "自定义命令列表已有内容"), false);
                pane.Refresh();
            }, theme));
        }
        commandActions.Children.Add(SettingsUiKit.PillButton(L.T("Create Custom Command", "新建自定义命令"), () =>
            pane.LaunchPaletteCommand(CommandId.CreateCustomCommand), theme, accent: true));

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
            commandRows.Add(SettingsUiKit.EmptyNote(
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
                        pane.ShowToast(L.T($"Deleted “{captured.Name}”", $"已删除「{captured.Name}」"), false);
                        pane.Refresh();
                    }
                }, theme, destructive: true);
                delBtn.Padding = new Thickness(9, 4);

                trailing.Children.Add(pane.Commands.BuildItemShortcutRecorder($"customcmd:{captured.Id}", captured.Name, theme));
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
            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.CustomCommands.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Custom Commands in Launcher", "在主搜索中显示自定义命令"),
                        L.T("Surface enabled custom commands and their aliases in root search.", "在主搜索中直接匹配已启用的自定义命令及其别名。"),
                        cc.ShowInLauncher,
                        val => pane.Mutate(next => next.CustomCommands.ShowInLauncher = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show “Run in Shell” Fallback", "显示「在终端运行」回退命令"),
                        L.T("Allow running an ad-hoc shell command directly from the fallback section.", "允许从搜索底部回退区直接运行临时终端命令。"),
                        cc.ShowShellFallback,
                        val => pane.Mutate(next => next.CustomCommands.ShowShellFallback = val, null),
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
}
