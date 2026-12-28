using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Winstinct.Core.SystemActions;
using Winstinct.Native;
using Winstinct.Palette;
using Winstinct.Services;
using Windows.Devices.Radios;
using Windows.UI.Notifications.Management;

namespace Winstinct.Features.SystemActions;

/// <summary>
/// Executes all 32 built-in Windows <see cref="SystemActionId"/> actions (Power, Media, Audio, Shell),
/// enforces destructive-action confirmation via <see cref="SystemActionConfirmScreen"/>, and delivers
/// visual feedback through <see cref="AppCore.ShowVolumeHud"/>, <see cref="AppCore.ShowHud"/>, or palette notices.
/// </summary>
public static class SystemActionExecutor
{
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MAPVK_VK_TO_VSC = 0;

    private const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
    private const ushort VK_MEDIA_PREV_TRACK = 0xB1;
    private const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_RWIN = 0x5C;
    private const ushort VK_D = 0x44;
    private const ushort VK_N = 0x4E;
    private const ushort VK_A = 0x41;
    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_RSHIFT = 0xA1;
    private const ushort VK_LCONTROL = 0xA2;
    private const ushort VK_RCONTROL = 0xA3;
    private const ushort VK_LMENU = 0xA4;
    private const ushort VK_RMENU = 0xA5;

    private const uint WM_CLOSE = 0x0010;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const uint SC_SCREENSAVE = 0xF140;
    private const uint SC_MONITORPOWER = 0xF170;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    private const uint ABM_GETSTATE = 0x00000004;
    private const uint ABM_SETSTATE = 0x0000000A;
    private const uint ABS_AUTOHIDE = 0x00000001;

    private const uint SHERB_NOCONFIRMATION = 0x00000001;
    private const uint SHERB_NOPROGRESSUI = 0x00000002;
    private const uint SHERB_NOSOUND = 0x00000004;
    private const int HRESULT_E_UNEXPECTED = unchecked((int)0x8000FFFF);

    private const uint SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_FLUSH = 0x1000;

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FSCTL_LOCK_VOLUME = 0x00090018;
    private const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
    private const uint IOCTL_STORAGE_MEDIA_REMOVAL = 0x002D4804;
    private const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_NOACTIVATE = 0x08000000;
    private const uint GW_OWNER = 4;
    private const uint GA_ROOTOWNER = 3;
    private const int DWMWA_CLOAKED = 14;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;

    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TaskListThumbnailWnd",
        "MultitaskingViewFrame",
        "DV2ControlHost",
        "MsgrIMEWindowClass",
        "SysShadow",
        "Button",
    };

    private static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "SearchHost",
        "SearchApp",
        "TextInputHost",
        "LockApp",
        "SystemSettingsBroker",
        "dwm",
        "csrss",
        "winlogon",
        "sihost",
        "ctfmon",
        "Taskmgr",
    };

    /// <summary>Executes the requested <see cref="SystemActionId"/> with optional confirmation prompt.</summary>
    public static void Execute(
        AppCore core,
        SystemActionId id,
        IPaletteHost? host = null,
        bool skipConfirmation = false)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (!core.Settings.SystemActions.Enabled)
        {
            ReportError(core, host, L.T("System Actions are disabled in Settings.", "系统操作已在设置中禁用。"));
            return;
        }

        var info = SystemActionCatalog.Get(id);

        if (!skipConfirmation && info.RequiresConfirmation && core.Settings.SystemActions.ConfirmDestructive)
        {
            PresentConfirmation(core, host, info);
            return;
        }

        try
        {
            ExecuteConfirmed(core, host, info);
        }
        catch (Exception ex)
        {
            Log.Write($"sysaction {info.Slug} failed: {ex.Message}");
            ReportError(core, host, ex.Message);
        }
    }

    private static void PresentConfirmation(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        var targetHost = host ?? core.Palette;
        if (targetHost is null)
        {
            ExecuteConfirmed(core, host, info);
            return;
        }

        void PushConfirm()
        {
            var summonedForConfirm = host is null && core.Palette is not null;
            if (summonedForConfirm)
            {
                core.Palette!.Toggle(forceShow: true);
            }

            var confirm = new SystemActionConfirmScreen(
                targetHost,
                info,
                () => Execute(core, info.Id, targetHost, skipConfirmation: true),
                dismissOnCancel: summonedForConfirm);
            targetHost.PushScreen(confirm);
        }

        if (Dispatcher.UIThread.CheckAccess()) PushConfirm();
        else Dispatcher.UIThread.Post(PushConfirm);
    }

    private static void ExecuteConfirmed(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        switch (info.Id)
        {
            // ==================== Power (7) ====================
            case SystemActionId.LockScreen:
                DismissIfHosted(host);
                if (!LockWorkStation())
                {
                    ReportError(core, host, L.T("Unable to lock workstation.", "无法锁定屏幕。"));
                }
                break;

            case SystemActionId.Sleep:
                DismissIfHosted(host);
                if (!SetSuspendState(bHibernate: false, bForce: false, bWakeupEventsDisabled: false))
                {
                    ReportError(core, host, L.T("Unable to put PC to sleep.", "无法使电脑进入睡眠状态。"));
                }
                break;

            case SystemActionId.SleepDisplays:
                DismissIfHosted(host);
                _ = Task.Run(async () =>
                {
                    // Brief settle delay so releasing Enter does not immediately wake the display back up.
                    await Task.Delay(250).ConfigureAwait(false);
                    _ = Win32.PostMessage(HWND_BROADCAST, WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)2);
                });
                break;

            case SystemActionId.Restart:
                DismissIfHosted(host);
                ReportHud(core, host, info.Glyph, DisplayName(info), L.T("Restarting Windows…", "正在重新启动 Windows…"));
                StartHiddenProcess("shutdown.exe", "/r /t 0");
                break;

            case SystemActionId.ShutDown:
                DismissIfHosted(host);
                ReportHud(core, host, info.Glyph, DisplayName(info), L.T("Shutting down Windows…", "正在关闭 Windows…"));
                StartHiddenProcess("shutdown.exe", "/s /t 0");
                break;

            case SystemActionId.LogOut:
                DismissIfHosted(host);
                if (!ExitWindowsEx(0, 0))
                {
                    ReportError(core, host, L.T("Unable to log out of Windows.", "无法注销当前 Windows 会话。"));
                }
                break;

            case SystemActionId.StartScreenSaver:
                DismissIfHosted(host);
                _ = Task.Run(async () =>
                {
                    await Task.Delay(200).ConfigureAwait(false);
                    _ = Win32.PostMessage(HWND_BROADCAST, WM_SYSCOMMAND, (IntPtr)SC_SCREENSAVE, IntPtr.Zero);
                });
                break;

            // ==================== Media (3) ====================
            case SystemActionId.PlayPause:
                DismissIfHudAvailable(core, host);
                SendMediaKey(VK_MEDIA_PLAY_PAUSE);
                ReportHud(core, host, info.Glyph, DisplayName(info), null);
                break;

            case SystemActionId.NextTrack:
                DismissIfHudAvailable(core, host);
                SendMediaKey(VK_MEDIA_NEXT_TRACK);
                ReportHud(core, host, info.Glyph, DisplayName(info), null);
                break;

            case SystemActionId.PreviousTrack:
                DismissIfHudAvailable(core, host);
                SendMediaKey(VK_MEDIA_PREV_TRACK);
                ReportHud(core, host, info.Glyph, DisplayName(info), null);
                break;

            // ==================== Audio (9) ====================
            case SystemActionId.VolumeUp:
                ExecuteVolumeStep(core, host, info, stepUp: true);
                break;

            case SystemActionId.VolumeDown:
                ExecuteVolumeStep(core, host, info, stepUp: false);
                break;

            case SystemActionId.Volume0:
            case SystemActionId.Volume25:
            case SystemActionId.Volume50:
            case SystemActionId.Volume75:
            case SystemActionId.Volume100:
                if (SystemActionCatalog.TryGetPresetVolume(info.Id, out var presetLevel))
                {
                    ExecutePresetVolume(core, host, info, presetLevel);
                }
                break;

            case SystemActionId.ToggleMute:
                if (!CoreAudioInterop.TryToggleMasterMute(out var muteLevel, out var isMuted))
                {
                    ReportNoAudioDevice(core, host, isMic: false);
                    return;
                }
                DismissIfHudAvailable(core, host);
                ReportVolumeHud(core, host, muteLevel, isMuted, isMic: false, DisplayName(info));
                break;

            case SystemActionId.ToggleMicMute:
                if (!CoreAudioInterop.TryToggleMicMute(out var micLevel, out var micMuted))
                {
                    ReportNoAudioDevice(core, host, isMic: true);
                    return;
                }
                DismissIfHudAvailable(core, host);
                ReportVolumeHud(core, host, micLevel, micMuted, isMic: true, DisplayName(info));
                break;

            // ==================== Shell (13) ====================
            case SystemActionId.ShowDesktop:
                DismissIfHosted(host);
                _ = Task.Run(async () =>
                {
                    await Task.Delay(60).ConfigureAwait(false);
                    SendWinChord(VK_D);
                });
                ReportHud(core, host, info.Glyph, DisplayName(info), null);
                break;

            case SystemActionId.ToggleDarkMode:
                ExecuteToggleDarkMode(core, host, info);
                break;

            case SystemActionId.ToggleTaskbarAutoHide:
                ExecuteToggleTaskbarAutoHide(core, host, info);
                break;

            case SystemActionId.ToggleFocusAssist:
                DismissIfHosted(host);
                AppLauncher.Open("ms-settings:quiethours");
                ReportHud(core, host, info.Glyph, DisplayName(info), L.T("Opened Focus Settings", "已打开专注助手设置"));
                break;

            case SystemActionId.OpenRecycleBin:
                DismissIfHosted(host);
                AppLauncher.Open("explorer.exe", "shell:RecycleBinFolder");
                break;

            case SystemActionId.EmptyRecycleBin:
                DismissIfHudAvailable(core, host);
                _ = Task.Run(() => ExecuteEmptyRecycleBin(core, host, info));
                break;

            case SystemActionId.EjectRemovableDrives:
                DismissIfHudAvailable(core, host);
                _ = Task.Run(() => ExecuteEjectRemovableDrives(core, host, info));
                break;

            case SystemActionId.ToggleHiddenFiles:
                ExecuteToggleHiddenFiles(core, host, info);
                break;

            case SystemActionId.HideOtherWindows:
                ExecuteHideOtherWindows(core, host, info);
                break;

            case SystemActionId.RestoreAllWindows:
                ExecuteRestoreAllWindows(core, host, info);
                break;

            case SystemActionId.QuitAllApps:
                ExecuteQuitAllApps(core, host, info);
                break;

            case SystemActionId.DismissNotifications:
                DismissIfHosted(host);
                _ = DismissNotificationsAsync(core, host, info);
                break;

            case SystemActionId.ToggleBluetooth:
                DismissIfHudAvailable(core, host);
                _ = ToggleBluetoothAsync(core, host, info);
                break;
        }
    }

    // MARK: - Audio Implementations

    private static void ExecuteVolumeStep(AppCore core, IPaletteHost? host, SystemActionInfo info, bool stepUp)
    {
        if (!CoreAudioInterop.TryGetMasterVolume(out var current, out _))
        {
            ReportNoAudioDevice(core, host, isMic: false);
            return;
        }

        var next = stepUp ? VolumeLevel.StepUp(current) : VolumeLevel.StepDown(current);
        if (!CoreAudioInterop.TrySetMasterVolume(next))
        {
            ReportNoAudioDevice(core, host, isMic: false);
            return;
        }

        var readOk = CoreAudioInterop.TryGetMasterVolume(out var actualLevel, out var actualMuted);
        DismissIfHudAvailable(core, host);
        ReportVolumeHud(
            core,
            host,
            readOk ? actualLevel : next,
            readOk ? actualMuted : next <= 0.0,
            isMic: false,
            DisplayName(info));
    }

    private static void ExecutePresetVolume(AppCore core, IPaletteHost? host, SystemActionInfo info, double target)
    {
        if (!CoreAudioInterop.TrySetMasterVolume(target))
        {
            ReportNoAudioDevice(core, host, isMic: false);
            return;
        }

        var readOk = CoreAudioInterop.TryGetMasterVolume(out var actualLevel, out var actualMuted);
        DismissIfHudAvailable(core, host);
        ReportVolumeHud(
            core,
            host,
            readOk ? actualLevel : target,
            readOk ? actualMuted : target <= 0.0,
            isMic: false,
            DisplayName(info));
    }

    private static void ReportNoAudioDevice(AppCore core, IPaletteHost? host, bool isMic)
    {
        var msg = isMic
            ? L.T("No active microphone device found.", "未检测到可用的麦克风设备。")
            : L.T("No active audio output device found.", "未检测到可用的音频输出设备。");
        ReportError(core, host, msg);
    }

    // MARK: - Shell Implementations

    private static void ExecuteToggleDarkMode(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        const string personalizePath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        using var key = Registry.CurrentUser.CreateSubKey(personalizePath);
        if (key is null)
        {
            ReportError(core, host, L.T("Unable to update Windows theme settings.", "无法更新 Windows 主题设置。"));
            return;
        }

        var currentLight = key.GetValue("AppsUseLightTheme") is int existing ? existing : 1;
        var nextLight = currentLight == 0 ? 1 : 0;
        key.SetValue("AppsUseLightTheme", nextLight, RegistryValueKind.DWord);
        key.SetValue("SystemUsesLightTheme", nextLight, RegistryValueKind.DWord);

        _ = Task.Run(() =>
        {
            _ = SendMessageTimeout(
                HWND_BROADCAST,
                Win32.WM_SETTINGCHANGE,
                UIntPtr.Zero,
                "ImmersiveColorSet",
                SMTO_ABORTIFHUNG,
                2000,
                out _);
        });

        DismissIfHudAvailable(core, host);
        var isDark = nextLight == 0;
        ReportHud(
            core,
            host,
            isDark ? "\uE708" : "\uE706",
            DisplayName(info),
            isDark ? L.T("Dark Mode", "深色模式") : L.T("Light Mode", "浅色模式"));
    }

    private static void ExecuteToggleTaskbarAutoHide(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        var abd = new APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<APPBARDATA>(),
            hWnd = FindWindow("Shell_TrayWnd", null),
        };

        var currentState = (uint)SHAppBarMessage(ABM_GETSTATE, ref abd);
        var enableAutoHide = (currentState & ABS_AUTOHIDE) == 0;
        var nextState = enableAutoHide ? (currentState | ABS_AUTOHIDE) : (currentState & ~ABS_AUTOHIDE);
        abd.lParam = (IntPtr)nextState;
        _ = SHAppBarMessage(ABM_SETSTATE, ref abd);

        DismissIfHudAvailable(core, host);
        ReportHud(
            core,
            host,
            info.Glyph,
            DisplayName(info),
            enableAutoHide ? L.T("Auto-Hide Enabled", "已开启自动隐藏") : L.T("Auto-Hide Disabled", "已关闭自动隐藏"));
    }

    private static void ExecuteEmptyRecycleBin(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        try
        {
            var hr = SHEmptyRecycleBin(
                IntPtr.Zero,
                null,
                SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);

            if (hr == 0)
            {
                ReportHud(core, host, info.Glyph, DisplayName(info), L.T("Recycle Bin emptied", "回收站已清空"));
            }
            else if (hr == HRESULT_E_UNEXPECTED)
            {
                ReportHud(core, host, info.Glyph, DisplayName(info), L.T("Recycle Bin is already empty", "回收站已经是空的"));
            }
            else
            {
                Log.Write($"sysaction empty-recycle-bin failed hr=0x{hr:X8}");
                ReportError(core, host, L.T("Could not empty Recycle Bin.", "清空回收站失败。"));
            }
        }
        catch (Exception ex)
        {
            Log.Write($"sysaction empty-recycle-bin exception: {ex.Message}");
            ReportError(core, host, ex.Message);
        }
    }

    private static void ExecuteEjectRemovableDrives(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        try
        {
            var removable = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Removable)
                .ToList();

            if (removable.Count == 0)
            {
                ReportHud(core, host, info.Glyph, DisplayName(info), L.T("No removable drives found", "未检测到可移动磁盘"));
                return;
            }

            var ejected = new List<string>();
            var failed = new List<string>();

            foreach (var drive in removable)
            {
                var letter = drive.Name.TrimEnd('\\');
                if (TryEjectDriveVolume(letter))
                {
                    ejected.Add(letter);
                }
                else
                {
                    failed.Add(letter);
                }
            }

            if (ejected.Count > 0 && failed.Count == 0)
            {
                var joined = string.Join(", ", ejected);
                ReportHud(core, host, info.Glyph, DisplayName(info), L.T($"Ejected {joined}", $"已安全弹出 {joined}"));
            }
            else if (ejected.Count > 0)
            {
                var okList = string.Join(", ", ejected);
                var busyList = string.Join(", ", failed);
                ReportHud(
                    core,
                    host,
                    info.Glyph,
                    DisplayName(info),
                    L.T($"Ejected {okList} ({busyList} busy)", $"已弹出 {okList}（{busyList} 正在使用）"));
            }
            else
            {
                var busyList = string.Join(", ", failed);
                ReportError(
                    core,
                    host,
                    L.T($"Could not eject {busyList}. Close files using the drive first.", $"无法弹出 {busyList}，请先关闭占用该磁盘的文件。"));
            }
        }
        catch (Exception ex)
        {
            Log.Write($"sysaction eject-removable-drives failed: {ex.Message}");
            ReportError(core, host, ex.Message);
        }
    }

    private static bool TryEjectDriveVolume(string driveLetterWithColon)
    {
        var devicePath = @"\\.\" + driveLetterWithColon;
        using var handle = OpenVolumeHandle(devicePath);
        if (handle.IsInvalid) return false;

        // Best-effort lock and dismount so pending buffers flush cleanly before ejecting media.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (DeviceIoControl(handle, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            {
                break;
            }
            Thread.Sleep(80);
        }

        _ = DeviceIoControl(handle, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

        byte preventRemoval = 0;
        _ = DeviceIoControl(
            handle,
            IOCTL_STORAGE_MEDIA_REMOVAL,
            ref preventRemoval,
            sizeof(byte),
            IntPtr.Zero,
            0,
            out _,
            IntPtr.Zero);

        return DeviceIoControl(handle, IOCTL_STORAGE_EJECT_MEDIA, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    private static SafeFileHandle OpenVolumeHandle(string devicePath)
    {
        var handle = CreateFile(
            devicePath,
            GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (!handle.IsInvalid) return handle;
        handle.Dispose();

        return CreateFile(
            devicePath,
            GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);
    }

    private static void ExecuteToggleHiddenFiles(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        const string explorerAdvancedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        using var key = Registry.CurrentUser.CreateSubKey(explorerAdvancedPath);
        if (key is null)
        {
            ReportError(core, host, L.T("Unable to update Explorer hidden files setting.", "无法更新资源管理器隐藏文件设置。"));
            return;
        }

        var current = key.GetValue("Hidden") is int val ? val : 2;
        var showHidden = current != 1;
        key.SetValue("Hidden", showHidden ? 1 : 2, RegistryValueKind.DWord);

        SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_FLUSH, IntPtr.Zero, IntPtr.Zero);
        _ = Task.Run(() =>
        {
            _ = SendMessageTimeout(
                HWND_BROADCAST,
                Win32.WM_SETTINGCHANGE,
                UIntPtr.Zero,
                "ShellState",
                SMTO_ABORTIFHUNG,
                1000,
                out _);
        });

        DismissIfHudAvailable(core, host);
        ReportHud(
            core,
            host,
            info.Glyph,
            DisplayName(info),
            showHidden ? L.T("Showing Hidden Files", "已显示隐藏文件") : L.T("Hiding Hidden Files", "已隐藏隐藏文件"));
    }

    private static void ExecuteHideOtherWindows(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        var keepHwnd = core.Palette?.PreviousForegroundHwnd ?? IntPtr.Zero;
        var keepRoot = keepHwnd != IntPtr.Zero ? GetAncestor(keepHwnd, GA_ROOTOWNER) : IntPtr.Zero;
        var selfPid = Environment.ProcessId;

        DismissIfHosted(host);

        var minimized = 0;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == keepHwnd || (keepRoot != IntPtr.Zero && hwnd == keepRoot)) return true;
            if (!IsManageableAppWindow(hwnd, selfPid, requireMinimized: false, skipMinimized: true)) return true;
            if (keepRoot != IntPtr.Zero && GetAncestor(hwnd, GA_ROOTOWNER) == keepRoot) return true;

            if (ShowWindowAsync(hwnd, SW_MINIMIZE))
            {
                minimized++;
            }
            return true;
        }, IntPtr.Zero);

        if (keepHwnd != IntPtr.Zero && IsWindow(keepHwnd))
        {
            _ = Win32.SetForegroundWindow(keepHwnd);
        }

        ReportHud(
            core,
            host,
            info.Glyph,
            DisplayName(info),
            minimized > 0
                ? L.T($"Minimized {minimized} window{(minimized == 1 ? "" : "s")}", $"已最小化 {minimized} 个窗口")
                : L.T("No other windows to hide", "没有其他可隐藏的窗口"));
    }

    private static void ExecuteRestoreAllWindows(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        var selfPid = Environment.ProcessId;
        DismissIfHosted(host);

        var restored = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsManageableAppWindow(hwnd, selfPid, requireMinimized: true, skipMinimized: false)) return true;

            if (ShowWindowAsync(hwnd, SW_RESTORE))
            {
                restored++;
            }
            return true;
        }, IntPtr.Zero);

        ReportHud(
            core,
            host,
            info.Glyph,
            DisplayName(info),
            restored > 0
                ? L.T($"Restored {restored} window{(restored == 1 ? "" : "s")}", $"已还原 {restored} 个窗口")
                : L.T("No minimized windows", "没有已最小化的窗口"));
    }

    private static void ExecuteQuitAllApps(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        var selfPid = Environment.ProcessId;
        DismissIfHosted(host);

        var closed = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsManageableAppWindow(hwnd, selfPid, requireMinimized: false, skipMinimized: false)) return true;
            if (IsProtectedSystemWindow(hwnd)) return true;

            if (Win32.PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
            {
                closed++;
            }
            return true;
        }, IntPtr.Zero);

        ReportHud(
            core,
            host,
            info.Glyph,
            DisplayName(info),
            closed > 0
                ? L.T($"Requested close for {closed} window{(closed == 1 ? "" : "s")}", $"已向 {closed} 个应用窗口发送关闭请求")
                : L.T("No open application windows", "没有正在运行的应用窗口"));
    }

    private static async Task DismissNotificationsAsync(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        try
        {
            var listener = UserNotificationListener.Current;
            var status = listener.GetAccessStatus();
            if (status == UserNotificationListenerAccessStatus.Unspecified)
            {
                status = await listener.RequestAccessAsync();
            }

            if (status == UserNotificationListenerAccessStatus.Allowed)
            {
                listener.ClearNotifications();
                ReportHud(core, host, info.Glyph, DisplayName(info), L.T("Notifications cleared", "已清除所有通知"));
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"sysaction dismiss-notifications WinRT unavailable, using Action Center fallback: {ex.Message}");
        }

        // Unpackaged desktop fallback: open Windows Notification / Action Center so user can clear alerts in one click.
        await Task.Delay(60).ConfigureAwait(false);
        var isWindows11OrLater = Environment.OSVersion.Version.Build >= 22000;
        SendWinChord(isWindows11OrLater ? VK_N : VK_A);
        ReportHud(core, host, info.Glyph, DisplayName(info), L.T("Opened Notification Center", "已打开通知中心"));
    }

    private static async Task ToggleBluetoothAsync(AppCore core, IPaletteHost? host, SystemActionInfo info)
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access == RadioAccessStatus.Allowed)
            {
                var radios = await Radio.GetRadiosAsync();
                var bluetooth = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                if (bluetooth is not null)
                {
                    var target = bluetooth.State == RadioState.On ? RadioState.Off : RadioState.On;
                    var result = await bluetooth.SetStateAsync(target);
                    if (result == RadioAccessStatus.Allowed)
                    {
                        ReportHud(
                            core,
                            host,
                            info.Glyph,
                            DisplayName(info),
                            target == RadioState.On ? L.T("Bluetooth On", "蓝牙已开启") : L.T("Bluetooth Off", "蓝牙已关闭"));
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"sysaction toggle-bluetooth WinRT unavailable: {ex.Message}");
        }

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                AppLauncher.Open("ms-settings:bluetooth");
            }
            catch (Exception ex)
            {
                Log.Write($"sysaction toggle-bluetooth fallback failed: {ex.Message}");
            }
        });
        ReportHud(core, host, info.Glyph, DisplayName(info), L.T("Opened Bluetooth Settings", "已打开蓝牙设置"));
    }

    // MARK: - Window Inspection Helpers

    private static bool IsManageableAppWindow(IntPtr hwnd, int selfPid, bool requireMinimized, bool skipMinimized)
    {
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;

        var isMinimized = IsIconic(hwnd);
        if (requireMinimized && !isMinimized) return false;
        if (skipMinimized && isMinimized) return false;

        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || (int)pid == selfPid) return false;

        if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return false;

        var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return false;

        if (DwmGetWindowAttributeInt(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return false;
        }

        if (GetWindowTextLength(hwnd) <= 0) return false;

        var className = ReadClassName(hwnd);
        if (className.Length == 0 || ShellWindowClasses.Contains(className)) return false;

        return true;
    }

    private static bool IsProtectedSystemWindow(IntPtr hwnd)
    {
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return true;

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            var name = proc.ProcessName;
            if (ProtectedSystemProcesses.Contains(name)) return true;

            // Allow closing File Explorer windows (CabinetWClass) while never closing Explorer shell hosts.
            if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            {
                var cls = ReadClassName(hwnd);
                return !cls.Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            return true;
        }

        return false;
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        var buffer = new char[128];
        var len = GetClassName(hwnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : string.Empty;
    }

    // MARK: - Keyboard Synthesis Helpers

    private static void SendMediaKey(ushort vk)
    {
        var inputs = new[]
        {
            KeyInput(vk, keyUp: false, extended: true),
            KeyInput(vk, keyUp: true, extended: true),
        };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void SendWinChord(ushort vk)
    {
        var inputs = new List<INPUT>(12);

        // Release stray modifiers so Win+D / Win+N triggers cleanly even from a chord trigger.
        ReleaseIfHeld(inputs, VK_LSHIFT, extended: false);
        ReleaseIfHeld(inputs, VK_RSHIFT, extended: false);
        ReleaseIfHeld(inputs, VK_LCONTROL, extended: false);
        ReleaseIfHeld(inputs, VK_RCONTROL, extended: true);
        ReleaseIfHeld(inputs, VK_LMENU, extended: false);
        ReleaseIfHeld(inputs, VK_RMENU, extended: true);
        ReleaseIfHeld(inputs, VK_RWIN, extended: true);

        inputs.Add(KeyInput(VK_LWIN, keyUp: false, extended: true));
        inputs.Add(KeyInput(vk, keyUp: false, extended: false));
        inputs.Add(KeyInput(vk, keyUp: true, extended: false));
        inputs.Add(KeyInput(VK_LWIN, keyUp: true, extended: true));

        var batch = inputs.ToArray();
        _ = SendInput((uint)batch.Length, batch, Marshal.SizeOf<INPUT>());
    }

    private static void ReleaseIfHeld(List<INPUT> inputs, ushort vk, bool extended)
    {
        if ((GetAsyncKeyState(vk) & 0x8000) != 0)
        {
            inputs.Add(KeyInput(vk, keyUp: true, extended));
        }
    }

    private static INPUT KeyInput(ushort vk, bool keyUp, bool extended)
    {
        var flags = 0u;
        if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= KEYEVENTF_KEYUP;

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC),
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = 0,
                },
            },
        };
    }

    // MARK: - Process & Feedback Helpers

    private static void StartHiddenProcess(string fileName, string arguments)
    {
        Process.Start(new ProcessStartInfo(fileName, arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
    }

    private static string DisplayName(SystemActionInfo info) => L.IsChinese ? info.ChineseName : info.Name;

    private static void DismissIfHosted(IPaletteHost? host)
    {
        if (host is null) return;
        if (Dispatcher.UIThread.CheckAccess()) host.Dismiss();
        else Dispatcher.UIThread.Post(host.Dismiss);
    }

    private static void DismissIfHudAvailable(AppCore core, IPaletteHost? host)
    {
        // Status & volume feedback now lives inside the Palette footer NoticePill rather than an
        // external floating island, so keep the palette open when invoked from inside the launcher.
        _ = core;
        _ = host;
    }

    private static void ReportHud(AppCore core, IPaletteHost? host, string glyph, string title, string? subtitle)
    {
        if (!core.Settings.SystemActions.ShowHud) return;
        if (host is not null)
        {
            Dispatcher.UIThread.Post(() => host.ShowStatusNotice(glyph, title, subtitle));
        }
        else if (core.ShowHud is { } showHud)
        {
            Dispatcher.UIThread.Post(() => showHud(glyph, title, subtitle));
        }
    }

    private static void ReportVolumeHud(
        AppCore core,
        IPaletteHost? host,
        double level,
        bool muted,
        bool isMic,
        string fallbackTitle)
    {
        if (!core.Settings.SystemActions.ShowHud) return;
        var clamped = VolumeLevel.Clamp(level);
        if (host is not null)
        {
            Dispatcher.UIThread.Post(() => host.ShowVolumeNotice(clamped, muted, isMic));
            return;
        }
        if (core.ShowVolumeHud is { } showVolumeHud)
        {
            Dispatcher.UIThread.Post(() => showVolumeHud(clamped, muted, isMic));
            return;
        }

        var subtitle = isMic
            ? (muted ? L.T("Microphone Muted", "麦克风已静音") : L.T("Microphone Active", "麦克风已开启"))
            : (muted ? L.T("Muted", "已静音") : $"{VolumeLevel.ToPercent(clamped)}%");

        var glyph = isMic
            ? (muted ? "\uF781" : "\uE720")
            : (muted ? "\uE74F" : "\uE767");

        ReportHud(core, host, glyph, fallbackTitle, subtitle);
    }

    private static void ReportError(AppCore core, IPaletteHost? host, string message)
    {
        if (host is not null)
        {
            Dispatcher.UIThread.Post(() => host.ShowNotice(message, isError: true));
        }
        else if (core.Settings.SystemActions.ShowHud && core.ShowHud is { } showHud)
        {
            Dispatcher.UIThread.Post(() => showHud("\uE783", L.SystemAction, message));
        }
    }

    // MARK: - Win32 Interop Declarations

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public Win32.RECT rc;
        public IntPtr lParam;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool bHibernate,
        [MarshalAs(UnmanagedType.U1)] bool bForce,
        [MarshalAs(UnmanagedType.U1)] bool bWakeupEventsDisabled);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("shell32.dll")]
    private static extern nuint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref byte lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeInt(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
}
