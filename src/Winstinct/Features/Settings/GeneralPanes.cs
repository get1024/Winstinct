using Avalonia.Controls;
using Winstinct.Core.Settings;

namespace Winstinct.Features.Settings;

internal static class GeneralPanes
{
    public static IReadOnlyList<Control> BuildGeneral(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var s = core.Settings;
        var theme = pane.Theme;

        var mainHotkey = pane.Commands.BuildMainHotkeyRecorder(theme, chord => L.T($"Hotkey updated to {chord}", $"快捷键已更新为 {chord}"));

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
                            pane.Mutate(next => next.Language = val, L.T("Language updated", "界面语言已更新"));
                            pane.RebuildChrome();
                        },
                        theme,
                        width: 190),
                    SettingsUiKit.ToggleRow(
                        L.T("Launch at Login", "开机自动启动"),
                        L.T("Start Winstinct silently in the tray when you sign in to Windows.", "登录 Windows 时静默启动到系统托盘。"),
                        s.LaunchAtLogin,
                        val => pane.Mutate(next => next.LaunchAtLogin = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show System Tray Icon", "显示系统托盘图标"),
                        L.T("Keep a quick-access Winstinct icon in the Windows notification area.", "在 Windows 通知区域保留快捷托盘图标。"),
                        s.ShowTrayIcon,
                        val => pane.Mutate(next => next.ShowTrayIcon = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Check for Updates Automatically", "自动检查更新"),
                        L.T("Periodically check GitHub Releases for signed Winstinct updates.", "定期检查 GitHub Releases 的签名更新。"),
                        s.CheckForUpdates,
                        val => pane.Mutate(next => next.CheckForUpdates = val, null),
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
                        val => pane.Mutate(next => next.PopToRootSeconds = val, null),
                        theme,
                        width: 190),
                    SettingsUiKit.ComboRow(
                        L.T("Escape Key Behavior", "Escape 键行为"),
                        L.T("Choose whether Esc clears query / steps back or closes immediately.", "选择按 Esc 时逐级返回还是直接关闭面板。"),
                        escapeOptions,
                        s.EscapeBehavior,
                        val => pane.Mutate(next => next.EscapeBehavior = val, null),
                        theme,
                        width: 225),
                    SettingsUiKit.ToggleRow(
                        L.T("Follow Active Cursor Monitor", "跟随鼠标所在显示器"),
                        L.T("Summon Winstinct on the monitor currently under your mouse pointer.", "在当前鼠标所在的显示器居中唤起命令面板。"),
                        s.FollowCursor,
                        val => pane.Mutate(next => next.FollowCursor = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Allow Dragging Palette", "允许拖动面板"),
                        L.T("Drag the empty header space to reposition the floating palette.", "拖动顶部搜索栏空白区域以移动命令面板位置。"),
                        s.Draggable,
                        val => pane.Mutate(next => next.Draggable = val, null),
                        theme),
                ],
                theme),
        ];
    }

    public static IReadOnlyList<Control> BuildAppearance(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var s = core.Settings;
        var theme = pane.Theme;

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

        void SetIntensity(LiquidGlassIntensity value)
        {
            if (core.Settings.LiquidGlassIntensity == value) return;
            pane.Mutate(next => next.LiquidGlassIntensity = value, null);
            pane.RebuildChrome();
        }

        var previewHost = SettingsGlassPreview.Create(s.LiquidGlassIntensity, theme, SetIntensity);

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
                            pane.Mutate(next => next.ThemeMode = val, null);
                            pane.RebuildChrome();
                        },
                        theme,
                        width: 195),
                    SettingsUiKit.ComboRow(
                        L.T("Liquid Glass Intensity", "液态玻璃强度"),
                        L.T("Controls Snell edge refraction, chromatic dispersion, and translucent depth.", "控制边缘折射、微弱色散与背景通透层次。"),
                        glassOptions,
                        s.LiquidGlassIntensity,
                        SetIntensity,
                        theme,
                        width: 245),
                    SettingsUiKit.ComboRow(
                        L.T("Window Mode", "默认窗口模式"),
                        L.T("Start as a minimal floating search capsule or full results list.", "选择唤起时显示紧凑搜索胶囊还是完整列表。"),
                        modeOptions,
                        s.WindowMode,
                        val => pane.Mutate(next => next.WindowMode = val, null),
                        theme,
                        width: 230),
                    SettingsUiKit.ComboRow(
                        L.T("Interface Size", "界面尺寸"),
                        L.T("Adjust overall typography and row scale for high-DPI monitors.", "针对高分屏调整字号与行高比例。"),
                        sizeOptions,
                        s.InterfaceSize,
                        val => pane.Mutate(next => next.InterfaceSize = val, null),
                        theme,
                        width: 195),
                    SettingsUiKit.ToggleRow(
                        L.T("Smooth Animations", "启用平滑动效"),
                        L.T("Enable fluid transitions when opening menus or switching screens.", "在展开菜单和切换页面时启用流畅过渡效果。"),
                        s.AnimationsEnabled,
                        val => pane.Mutate(next => next.AnimationsEnabled = val, null),
                        theme),
                ],
                theme),
        ];
    }

    public static IReadOnlyList<Control> BuildHotKeys(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var s = core.Settings;
        var theme = pane.Theme;

        var mainRecorder = pane.Commands.BuildMainHotkeyRecorder(theme, chord => L.T($"Launcher hotkey set to {chord}", $"主快捷键已设为 {chord}"));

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
            boundRows.Add(SettingsUiKit.EmptyNote(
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
                var rec = pane.Commands.BuildItemShortcutRecorder(
                    entryId,
                    label,
                    theme,
                    width: null,
                    initialChord: chord,
                    clearedToast: L.T("Shortcut cleared", "快捷键已清除"),
                    afterChange: pane.Refresh);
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
                        val => pane.Mutate(next => next.HyperKeyEnabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Trigger Key", "触发按键"),
                        L.T("Physical key remapped while held with another key.", "与其他按键同时按下时映射为 Hyper 的物理键。"),
                        hyperSources,
                        s.HyperKeySource,
                        val => pane.Mutate(next => next.HyperKeySource = val, null),
                        theme,
                        width: 175),
                    SettingsUiKit.ToggleRow(
                        L.T("Include Shift (Ctrl+Alt+Win+Shift)", "包含 Shift（四键组合）"),
                        L.T("Add Shift to the synthesized Hyper modifier chord.", "在合成的 Hyper 组合中同时附加 Shift。"),
                        s.HyperKeyIncludeShift,
                        val => pane.Mutate(next => next.HyperKeyIncludeShift = val, null),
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
}
