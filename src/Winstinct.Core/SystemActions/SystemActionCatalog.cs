using Winstinct.Core.Launcher;
using Winstinct.Core.Search;

namespace Winstinct.Core.SystemActions;

/// <summary>Grouping categories for Winstinct's 32 built-in Windows system actions.</summary>
public enum SystemActionCategory
{
    Power,
    Media,
    Audio,
    Shell,
}

/// <summary>All 32 supported Windows system actions across Power, Media, Audio, and Shell.</summary>
public enum SystemActionId
{
    // Power (7)
    LockScreen,
    Sleep,
    SleepDisplays,
    Restart,
    ShutDown,
    LogOut,
    StartScreenSaver,

    // Media (3)
    PlayPause,
    NextTrack,
    PreviousTrack,

    // Audio (9)
    ToggleMute,
    ToggleMicMute,
    VolumeUp,
    VolumeDown,
    Volume0,
    Volume25,
    Volume50,
    Volume75,
    Volume100,

    // Shell (13)
    ShowDesktop,
    ToggleDarkMode,
    ToggleTaskbarAutoHide,
    ToggleFocusAssist,
    OpenRecycleBin,
    EmptyRecycleBin,
    EjectRemovableDrives,
    ToggleHiddenFiles,
    HideOtherWindows,
    RestoreAllWindows,
    QuitAllApps,
    DismissNotifications,
    ToggleBluetooth,
}

/// <summary>Metadata and precomputed bilingual search profile for one Windows system action.</summary>
public sealed record SystemActionInfo(
    SystemActionId Id,
    string Slug,
    string Name,
    string ChineseName,
    SystemActionCategory Category,
    string Glyph,
    bool RequiresConfirmation,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> ChineseKeywords,
    SearchProfile Profile)
{
    /// <summary>Canonical Winstinct launcher entry identifier.</summary>
    public string EntryId => $"sysaction:{Slug}";
}

/// <summary>
/// Authoritative catalog of all 32 Windows System Actions with bilingual English/Chinese metadata,
/// confirmation flags for destructive operations, and ranked fuzzy/Pinyin search via <see cref="LauncherOrder"/>.
/// </summary>
public static class SystemActionCatalog
{
    private static readonly Lazy<IReadOnlyList<SystemActionInfo>> AllLazy = new(BuildCatalog);

    private static readonly Lazy<Dictionary<SystemActionId, SystemActionInfo>> ByIdLazy =
        new(() => AllLazy.Value.ToDictionary(a => a.Id));

    private static readonly Lazy<Dictionary<string, SystemActionInfo>> BySlugLazy =
        new(() => AllLazy.Value.ToDictionary(a => a.Slug, StringComparer.OrdinalIgnoreCase));

    /// <summary>All 32 Windows system actions in canonical order.</summary>
    public static IReadOnlyList<SystemActionInfo> All => AllLazy.Value;

    /// <summary>Returns the catalog descriptor for <paramref name="id"/>.</summary>
    public static SystemActionInfo Get(SystemActionId id) =>
        ByIdLazy.Value.TryGetValue(id, out var info)
            ? info
            : throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown system action id.");

    /// <summary>Finds a system action by its enum id, or <see langword="null"/> if undefined.</summary>
    public static SystemActionInfo? Find(SystemActionId id) =>
        ByIdLazy.Value.TryGetValue(id, out var info) ? info : null;

    /// <summary>Finds a system action by kebab-case slug (also accepts an optional <c>sysaction:</c> prefix or enum name).</summary>
    public static SystemActionInfo? FindBySlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        var key = slug.Trim();
        if (key.StartsWith("sysaction:", StringComparison.OrdinalIgnoreCase))
        {
            key = key["sysaction:".Length..].Trim();
        }
        if (BySlugLazy.Value.TryGetValue(key, out var bySlug)) return bySlug;
        if (Enum.TryParse<SystemActionId>(key, ignoreCase: true, out var id) && ByIdLazy.Value.TryGetValue(id, out var byEnum))
        {
            return byEnum;
        }
        return null;
    }

    /// <summary>Returns all system actions belonging to <paramref name="category"/>.</summary>
    public static IReadOnlyList<SystemActionInfo> ByCategory(SystemActionCategory category) =>
        All.Where(a => a.Category == category).ToList();

    /// <summary>Returns the fixed normalized volume target for preset volume actions (<c>Volume0</c> through <c>Volume100</c>).</summary>
    public static bool TryGetPresetVolume(SystemActionId id, out double level)
    {
        switch (id)
        {
            case SystemActionId.Volume0:
                level = 0.0;
                return true;
            case SystemActionId.Volume25:
                level = 0.25;
                return true;
            case SystemActionId.Volume50:
                level = 0.50;
                return true;
            case SystemActionId.Volume75:
                level = 0.75;
                return true;
            case SystemActionId.Volume100:
                level = 1.0;
                return true;
            default:
                level = 0.0;
                return false;
        }
    }

    /// <summary>Searches system actions across English names, Chinese names, slugs, keywords, and Pinyin via <see cref="LauncherOrder.Ranked"/>.</summary>
    public static IReadOnlyList<SystemActionInfo> Search(
        string? query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 32)
    {
        if (limit <= 0) return [];
        var parsed = new LauncherOrder.Query(query ?? string.Empty);
        if (parsed.IsEmpty) return All.Take(limit).ToList();

        return LauncherOrder.Ranked(
            All,
            parsed,
            sensitivity,
            limit,
            a => a.Profile,
            a => new LauncherOrder.Signals(null, LauncherUsage.Unused, 1, a.Name));
    }

    private static SystemActionInfo Action(
        SystemActionId id,
        string slug,
        string name,
        string chineseName,
        SystemActionCategory category,
        string glyph,
        bool requiresConfirmation,
        string enKeywords,
        string zhKeywords)
    {
        var keywords = enKeywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var chineseKeywords = zhKeywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var allKeywords = new List<string>(2 + keywords.Length + chineseKeywords.Length)
        {
            chineseName,
            slug,
        };
        allKeywords.AddRange(keywords);
        allKeywords.AddRange(chineseKeywords);

        var profile = EntryNaming.Profile(new EntryNaming.Sources(name)
        {
            AlternateTitles = [chineseName],
            Subtitle = chineseName,
            Keywords = allKeywords,
        });

        return new SystemActionInfo(
            id,
            slug,
            name,
            chineseName,
            category,
            glyph,
            requiresConfirmation,
            keywords,
            chineseKeywords,
            profile);
    }

    private static IReadOnlyList<SystemActionInfo> BuildCatalog() =>
    [
        // ==================== Power (7) ====================
        Action(
            SystemActionId.LockScreen,
            "lock-screen",
            "Lock Screen",
            "锁定屏幕",
            SystemActionCategory.Power,
            "\uE72E",
            requiresConfirmation: false,
            "lock,lock pc,lock workstation,screen lock,security",
            "锁屏,锁定电脑,锁定计算机"),
        Action(
            SystemActionId.Sleep,
            "sleep",
            "Sleep",
            "睡眠",
            SystemActionCategory.Power,
            "\uE708",
            requiresConfirmation: false,
            "suspend,standby,sleep pc,power",
            "待机,休眠,进入睡眠"),
        Action(
            SystemActionId.SleepDisplays,
            "sleep-displays",
            "Sleep Displays",
            "关闭显示器",
            SystemActionCategory.Power,
            "\uE7F4",
            requiresConfirmation: false,
            "turn off screen,monitor off,display off,black screen,power",
            "熄屏,关屏,关闭屏幕,显示器休眠"),
        Action(
            SystemActionId.Restart,
            "restart",
            "Restart",
            "重新启动",
            SystemActionCategory.Power,
            "\uE777",
            requiresConfirmation: true,
            "reboot,restart pc,power,reset",
            "重启,重启电脑,重新开机"),
        Action(
            SystemActionId.ShutDown,
            "shut-down",
            "Shut Down",
            "关机",
            SystemActionCategory.Power,
            "\uE7E8",
            requiresConfirmation: true,
            "shutdown,power off,turn off pc,halt",
            "关闭电脑,电源关闭,停止运行"),
        Action(
            SystemActionId.LogOut,
            "log-out",
            "Log Out",
            "注销",
            SystemActionCategory.Power,
            "\uF3B1",
            requiresConfirmation: true,
            "sign out,logout,logoff,switch user,account",
            "退出登录,注销账户,切换用户"),
        Action(
            SystemActionId.StartScreenSaver,
            "start-screen-saver",
            "Start Screen Saver",
            "启动屏幕保护",
            SystemActionCategory.Power,
            "\uE706",
            requiresConfirmation: false,
            "screensaver,screen saver,idle,display",
            "屏保,屏幕保护程序"),

        // ==================== Media (3) ====================
        Action(
            SystemActionId.PlayPause,
            "play-pause",
            "Play / Pause",
            "播放 / 暂停",
            SystemActionCategory.Media,
            "\uE768",
            requiresConfirmation: false,
            "play,pause,resume,music,media,toggle playback,audio",
            "播放,暂停,音乐,媒体控制"),
        Action(
            SystemActionId.NextTrack,
            "next-track",
            "Next Track",
            "下一曲",
            SystemActionCategory.Media,
            "\uE893",
            requiresConfirmation: false,
            "next,skip,forward,music,song,media",
            "下一首,切歌,跳过,音乐"),
        Action(
            SystemActionId.PreviousTrack,
            "previous-track",
            "Previous Track",
            "上一曲",
            SystemActionCategory.Media,
            "\uE892",
            requiresConfirmation: false,
            "previous,prev,back,rewind,music,song,media",
            "上一首,返回上一曲,音乐"),

        // ==================== Audio (9) ====================
        Action(
            SystemActionId.ToggleMute,
            "toggle-mute",
            "Toggle Mute",
            "静音切换",
            SystemActionCategory.Audio,
            "\uE74F",
            requiresConfirmation: false,
            "mute,unmute,silence,sound off,audio,speaker",
            "静音,取消静音,关闭声音,扬声器静音"),
        Action(
            SystemActionId.ToggleMicMute,
            "toggle-mic-mute",
            "Toggle Microphone Mute",
            "麦克风静音切换",
            SystemActionCategory.Audio,
            "\uE720",
            requiresConfirmation: false,
            "mic,microphone,mute mic,unmute mic,input,voice,meeting",
            "话筒静音,闭麦,开麦,麦克风开关"),
        Action(
            SystemActionId.VolumeUp,
            "volume-up",
            "Volume Up",
            "增大音量",
            SystemActionCategory.Audio,
            "\uE995",
            requiresConfirmation: false,
            "louder,increase volume,raise volume,sound up,audio",
            "调大音量,音量加,提高音量,声音变大"),
        Action(
            SystemActionId.VolumeDown,
            "volume-down",
            "Volume Down",
            "降低音量",
            SystemActionCategory.Audio,
            "\uE993",
            requiresConfirmation: false,
            "quieter,decrease volume,lower volume,sound down,audio",
            "调小音量,音量减,减小音量,声音变小"),
        Action(
            SystemActionId.Volume0,
            "volume-0",
            "Set Volume to 0%",
            "音量设为 0%",
            SystemActionCategory.Audio,
            "\uE74F",
            requiresConfirmation: false,
            "volume 0,zero volume,mute,silent,audio,0%",
            "零音量,静音,音量归零"),
        Action(
            SystemActionId.Volume25,
            "volume-25",
            "Set Volume to 25%",
            "音量设为 25%",
            SystemActionCategory.Audio,
            "\uE993",
            requiresConfirmation: false,
            "volume 25,quarter volume,low volume,audio,25%",
            "低音量,音量四分之一"),
        Action(
            SystemActionId.Volume50,
            "volume-50",
            "Set Volume to 50%",
            "音量设为 50%",
            SystemActionCategory.Audio,
            "\uE994",
            requiresConfirmation: false,
            "volume 50,half volume,medium volume,audio,50%",
            "中等音量,一半音量"),
        Action(
            SystemActionId.Volume75,
            "volume-75",
            "Set Volume to 75%",
            "音量设为 75%",
            SystemActionCategory.Audio,
            "\uE994",
            requiresConfirmation: false,
            "volume 75,high volume,audio,75%",
            "较高音量,音量四分之三"),
        Action(
            SystemActionId.Volume100,
            "volume-100",
            "Set Volume to 100%",
            "音量设为 100%",
            SystemActionCategory.Audio,
            "\uE995",
            requiresConfirmation: false,
            "volume 100,max volume,full volume,loudest,audio,100%",
            "最大音量,满音量,音量最大"),

        // ==================== Shell (13) ====================
        Action(
            SystemActionId.ShowDesktop,
            "show-desktop",
            "Show Desktop",
            "显示桌面",
            SystemActionCategory.Shell,
            "\uE8A7",
            requiresConfirmation: false,
            "desktop,minimize all,hide windows,peek",
            "返回桌面,最小化所有窗口,桌面"),
        Action(
            SystemActionId.ToggleDarkMode,
            "toggle-dark-mode",
            "Toggle Dark Mode",
            "切换深色模式",
            SystemActionCategory.Shell,
            "\uE793",
            requiresConfirmation: false,
            "dark mode,light mode,theme,appearance,night mode,switch theme",
            "暗黑模式,浅色模式,夜间模式,切换主题"),
        Action(
            SystemActionId.ToggleTaskbarAutoHide,
            "toggle-taskbar-auto-hide",
            "Toggle Taskbar Auto-Hide",
            "切换任务栏自动隐藏",
            SystemActionCategory.Shell,
            "\uE75B",
            requiresConfirmation: false,
            "taskbar,auto hide,hide taskbar,show taskbar,dock",
            "隐藏任务栏,显示任务栏,任务栏"),
        Action(
            SystemActionId.ToggleFocusAssist,
            "toggle-focus-assist",
            "Toggle Focus Assist",
            "切换专注助手",
            SystemActionCategory.Shell,
            "\uE708",
            requiresConfirmation: false,
            "focus assist,do not disturb,dnd,quiet hours,silence notifications",
            "勿扰模式,免打扰,专注模式"),
        Action(
            SystemActionId.OpenRecycleBin,
            "open-recycle-bin",
            "Open Recycle Bin",
            "打开回收站",
            SystemActionCategory.Shell,
            "\uE74D",
            requiresConfirmation: false,
            "recycle bin,trash,deleted files,bin",
            "回收站,废纸篓,查看已删除文件"),
        Action(
            SystemActionId.EmptyRecycleBin,
            "empty-recycle-bin",
            "Empty Recycle Bin",
            "清空回收站",
            SystemActionCategory.Shell,
            "\uE74D",
            requiresConfirmation: true,
            "empty trash,clear recycle bin,purge deleted files,cleanup",
            "清理回收站,彻底删除,清空废纸篓"),
        Action(
            SystemActionId.EjectRemovableDrives,
            "eject-removable-drives",
            "Eject Removable Drives",
            "弹出可移动磁盘",
            SystemActionCategory.Shell,
            "\uF847",
            requiresConfirmation: false,
            "eject,usb,safely remove,unmount,flash drive,external disk",
            "安全弹出,拔出U盘,卸载移动硬盘,弹出磁盘"),
        Action(
            SystemActionId.ToggleHiddenFiles,
            "toggle-hidden-files",
            "Toggle Hidden Files",
            "显示/隐藏隐藏文件",
            SystemActionCategory.Shell,
            "\uE890",
            requiresConfirmation: false,
            "hidden files,dotfiles,explorer,show hidden,hide files",
            "隐藏文件,显示隐藏项目,资源管理器"),
        Action(
            SystemActionId.HideOtherWindows,
            "hide-other-windows",
            "Hide Other Windows",
            "隐藏其他窗口",
            SystemActionCategory.Shell,
            "\uE737",
            requiresConfirmation: false,
            "hide others,focus window,minimize others,clean workspace",
            "最小化其他窗口,专注当前窗口"),
        Action(
            SystemActionId.RestoreAllWindows,
            "restore-all-windows",
            "Restore All Windows",
            "还原所有窗口",
            SystemActionCategory.Shell,
            "\uE923",
            requiresConfirmation: false,
            "unhide windows,restore minimized,show all windows",
            "恢复所有窗口,显示全部窗口"),
        Action(
            SystemActionId.QuitAllApps,
            "quit-all-apps",
            "Quit All Apps",
            "退出所有应用",
            SystemActionCategory.Shell,
            "\uE8BB",
            requiresConfirmation: true,
            "close all apps,exit all,kill all windows,close everything",
            "关闭所有应用,全部退出,关闭全部程序"),
        Action(
            SystemActionId.DismissNotifications,
            "dismiss-notifications",
            "Dismiss Notifications",
            "清除所有通知",
            SystemActionCategory.Shell,
            "\uEA8F",
            requiresConfirmation: false,
            "clear notifications,dismiss toasts,action center,alerts",
            "清空通知,关闭提醒,通知中心"),
        Action(
            SystemActionId.ToggleBluetooth,
            "toggle-bluetooth",
            "Toggle Bluetooth",
            "切换蓝牙",
            SystemActionCategory.Shell,
            "\uE702",
            requiresConfirmation: false,
            "bluetooth,wireless,radio,bluetooth on,bluetooth off",
            "蓝牙开关,开启蓝牙,关闭蓝牙"),
    ];
}
