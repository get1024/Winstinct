using Avalonia.Controls;
using Avalonia.Layout;
using Winstinct.Core.Calendar;
using Winstinct.Core.Dictation;
using Winstinct.Core.Widgets;
using Winstinct.Launcher;
using Winstinct.Services;

namespace Winstinct.Features.Settings;

internal static class CalendarWidgetsPane
{
    public static IReadOnlyList<Control> BuildCalendarWidgets(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var cal = core.Settings.Calendar;
        var wid = core.Settings.Widgets;
        var dict = core.Settings.Dictation;
        var ext = core.Settings.Extensions;
        var theme = pane.Theme;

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
            pane.Mutate(next => next.Calendar.JoinWindowMinutes = mins, null);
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
            pane.LaunchPaletteCommand(CommandId.MySchedule), theme, accent: true));
        calLaunchButtons.Children.Add(SettingsUiKit.PillButton(L.T("Open Camera", "打开相机预览"), () =>
        {
            if (core.OpenCameraWindow is { } openCam) openCam();
            else pane.LaunchPaletteCommand(CommandId.OpenCamera);
        }, theme));

        // ---- Widgets controls ----
        var cityControls = SettingsUiKit.InlineTextAction(
            wid.WeatherCity,
            "Shanghai",
            155,
            12.5,
            L.T("Apply", "应用"),
            city =>
            {
                if (string.IsNullOrWhiteSpace(city)) return;
                pane.Mutate(next =>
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

        var flightControls = SettingsUiKit.InlineTextAction(
            wid.FlightNumber,
            L.T("e.g. UA857 / CA1234", "如 CA1234 / UA857"),
            155,
            12.5,
            L.T("Apply", "应用"),
            raw =>
            {
                var code = raw.ToUpperInvariant();
                pane.Mutate(next => next.Widgets.FlightNumber = code,
                    string.IsNullOrEmpty(code)
                        ? L.T("Tracked flight cleared", "已清除航班跟踪")
                        : L.T($"Tracking flight {code}", $"已设置跟踪航班 {code}"));
            },
            theme);

        // World Clock timezone chips
        var tzChips = pane.BuildRemovableChips(
            wid.WorldClockZones,
            capturedTz => pane.Mutate(next => next.Widgets.WorldClockZones.RemoveAll(z => string.Equals(z, capturedTz, StringComparison.OrdinalIgnoreCase)), null),
            theme);
        var addTzPanel = SettingsUiKit.InlineTextAction(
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
                    pane.ShowToast(L.T($"Unrecognized timezone “{tz}”", $"无法识别时区「{tz}」"), true);
                    return;
                }
                pane.Mutate(next => next.Widgets.WorldClockZones.Add(tz), L.T($"Added timezone {tz}", $"已添加时区 {tz}"));
                pane.Refresh();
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
            else pane.LaunchPaletteCommand(CommandId.StartDictation);
        }, theme, accent: true);

        // ---- Extensions controls ----
        var devFolderControls = pane.BuildFolderPathControls(
            ext.DevModeFolder,
            L.T("Optional local extension dev folder…", "可选的本地开发扩展目录…"),
            225,
            L.T("Open Extensions Folder", "打开扩展目录"),
            AppPaths.ExtensionsDir,
            path => pane.Mutate(next => next.Extensions.DevModeFolder = path, L.T("Extension dev folder updated", "扩展开发目录已更新")),
            theme);

        var extRows = new List<Control>
        {
            SettingsUiKit.ToggleRow(
                L.T("Enable Extensions", "启用扩展插件"),
                L.T("Allow running out-of-process JSON-RPC extensions with explicit per-capability permission gates.", "允许运行基于独立进程 JSON-RPC 沙盒的扩展，并按能力实施权限隔离。"),
                ext.Enabled,
                val => pane.Mutate(next => next.Extensions.Enabled = val, null),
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
                pane.ShowToast(L.T($"Scanned: {core.Extensions.Extensions.Count} extension(s)", $"扫描完成：发现 {core.Extensions.Extensions.Count} 个扩展"), false);
                pane.Refresh();
            }, theme));
            emptyExtBtns.Children.Add(SettingsUiKit.PillButton(L.T("Browse Extensions", "浏览扩展"), () =>
                pane.LaunchPaletteCommand(CommandId.SearchExtensions), theme, accent: true));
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
                        val => pane.Mutate(next => next.Calendar.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Calendar Commands in Launcher", "在主搜索中显示日历命令"),
                        L.T("Surface calendar and meeting actions directly in root search.", "在主搜索中索引日程与会议快捷命令。"),
                        cal.ShowInLauncher,
                        val => pane.Mutate(next => next.Calendar.ShowInLauncher = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Agenda Lookahead Span", "日程预览跨度"),
                        L.T("Default day range shown in My Schedule.", "打开「我的日程」时默认展示的天数范围。"),
                        spanOptions,
                        cal.Span,
                        val => pane.Mutate(next => next.Calendar.Span = val, null),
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
                        val => pane.Mutate(next => next.Calendar.AutoJoinEnabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Confirm Before Auto-Joining", "自动入会前弹窗确认"),
                        L.T("Show a confirmation notice rather than opening meeting apps silently.", "先弹出提示确认，而非静默拉起会议客户端。"),
                        cal.AutoJoinConfirm,
                        val => pane.Mutate(next => next.Calendar.AutoJoinConfirm = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Known Conferencing Services Only", "仅限已知会议平台"),
                        L.T("Ignore unrecognized generic URLs when auto-joining meetings.", "自动入会时忽略未知的普通链接，仅响应可信会议服务。"),
                        cal.KnownServicesOnly,
                        val => pane.Mutate(next => next.Calendar.KnownServicesOnly = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Pre-Meeting Camera Preview", "入会前打开相机镜子预览"),
                        L.T("Open Winstinct's mirrored camera preview window right before launching a video meeting.", "加入视频会议前自动打开悬浮镜像相机预览。"),
                        cal.PreMeetingCameraPreview,
                        val => pane.Mutate(next => next.Calendar.PreMeetingCameraPreview = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Schedule & Camera Tools", "日程与相机快捷入口"),
                        L.T($"{calEventCount} local event(s) · {calFeedCount} .ics feed(s)",
                            $"{calEventCount} 条本地日程 · {calFeedCount} 个 .ics 订阅源"),
                        calLaunchButtons,
                        theme),
                ],
                theme),

            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.Widgets.Enabled = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show Widget Row in Root Search", "在主搜索顶部显示小组件栏"),
                        L.T("Display your 12-track widget strip whenever the search box is empty.", "当搜索框为空时在主面板顶部呈现 12 栏小组件。"),
                        wid.ShowInRoot,
                        val => pane.Mutate(next => next.Widgets.ShowInRoot = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Show in Compact Mode", "紧凑模式下保持显示"),
                        L.T("Keep the widget row visible even when compact mode is active.", "在紧凑窗口模式下也保留展示小组件。"),
                        wid.ShowInCompact,
                        val => pane.Mutate(next => next.Widgets.ShowInCompact = val, null),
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
                            pane.LaunchPaletteCommand(CommandId.ManageWidgets), theme, accent: true),
                        theme),
                ],
                theme),

            pane.Commands.BuildFeatureCommandsSection(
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
                        val => pane.Mutate(next => next.Dictation.Enabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Trigger Mode", "触发模式"),
                        L.T("Choose toggle start/stop or hold-to-talk dictation.", "选择开关式或按住说话式录音交互。"),
                        triggerOptions,
                        dict.TriggerMode,
                        val => pane.Mutate(next => next.Dictation.TriggerMode = val, null),
                        theme,
                        width: 240),
                    SettingsUiKit.ComboRow(
                        L.T("Speech Engine / Model", "语音引擎与模型"),
                        L.T("Select built-in Windows Speech or an offline ONNX speech model.", "选择系统内置语音识别或本地离线 ONNX 模型。"),
                        modelOptions,
                        dict.ModelId,
                        val => pane.Mutate(next => next.Dictation.ModelId = val, null),
                        theme,
                        width: 245),
                    SettingsUiKit.ComboRow(
                        L.T("Recognition Language", "识别语言"),
                        L.T("Spoken language hint passed to the recognizer.", "传递给语音识别引擎的语言偏好。"),
                        dictationLangOptions,
                        dict.Language,
                        val => pane.Mutate(next => next.Dictation.Language = val, null),
                        theme,
                        width: 205),
                    SettingsUiKit.ComboRow(
                        L.T("Transcript Destination", "转写结果输出方式"),
                        L.T("How finalized dictated text is inserted once recording finishes.", "听写结束后如何输出转写文本。"),
                        destOptions,
                        dict.Destination,
                        val => pane.Mutate(next => next.Dictation.Destination = val, null),
                        theme,
                        width: 230),
                    SettingsUiKit.ToggleRow(
                        L.T("Duck System Audio While Dictating", "录音时自动降低系统音量"),
                        L.T("Temporarily lowers system volume to 20% and restores automatically (with crash-safe ledger).", "录音期间自动将音量降至 20%，结束后自动恢复并具备崩溃恢复保护。"),
                        dict.DuckAudio,
                        val => pane.Mutate(next => next.Dictation.DuckAudio = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Contextual Capitalization", "智能大小写格式化"),
                        L.T("Automatically capitalize sentences and preserve acronyms.", "自动处理英文句首大写并保留专业缩写格式。"),
                        dict.AdaptCapitalization,
                        val => pane.Mutate(next => next.Dictation.AdaptCapitalization = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Play Start / Stop Sounds", "播放开始与结束提示音"),
                        L.T("Play subtle audio cues when dictation starts and stops.", "在开始和结束录音时播放轻柔系统提示音。"),
                        dict.PlaySounds,
                        val => pane.Mutate(next => next.Dictation.PlaySounds = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Voice Input Check", "听写测试"),
                        L.T("Summon the 21-band Liquid Glass Dictation HUD immediately.", "立即唤起 21 频段液态玻璃听写 HUD 进行测试。"),
                        testDictationBtn,
                        theme),
                ],
                theme),

            pane.Commands.BuildFeatureCommandsSection(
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

            pane.Commands.BuildFeatureCommandsSection(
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
}
