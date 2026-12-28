using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.Settings;

/// <summary>Grouping categories mirroring Windows 10/11 Settings and classic System Tools.</summary>
public enum WindowsSettingsCategory
{
    System,
    BluetoothAndDevices,
    NetworkAndInternet,
    Personalization,
    Apps,
    Accounts,
    TimeAndLanguage,
    Gaming,
    Accessibility,
    PrivacyAndSecurity,
    WindowsUpdate,
    SystemTools,
}

/// <summary>One built-in Windows Settings (<c>ms-settings:*</c>) or classic Control Panel / System Tool entry.</summary>
public sealed record WindowsSettingsEntry(
    string Id,
    string Name,
    string ChineseName,
    string Target,
    string? Arguments,
    WindowsSettingsCategory Category,
    string IconGlyph,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> ChineseKeywords)
{
    /// <summary>Canonical launcher entry identifier.</summary>
    public string EntryId => $"winsetting:{Id}";
}

/// <summary>
/// Curated bilingual catalog of ~52 essential Windows 10/11 <c>ms-settings:*</c> panes and Control Panel tools.
/// </summary>
public static class WindowsSettingsCatalog
{
    private static readonly Lazy<IReadOnlyList<WindowsSettingsEntry>> EntriesLazy = new(BuildCatalog);
    private static readonly Lazy<Dictionary<string, WindowsSettingsEntry>> ByIdLazy =
        new(() => EntriesLazy.Value.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase));
    private static readonly Lazy<Dictionary<string, SearchProfile>> ProfilesLazy =
        new(() => EntriesLazy.Value.ToDictionary(e => e.Id, BuildProfile, StringComparer.OrdinalIgnoreCase));

    /// <summary>All curated Windows Settings and classic Control Panel entries.</summary>
    public static IReadOnlyList<WindowsSettingsEntry> All => EntriesLazy.Value;

    public static WindowsSettingsEntry? Find(string id) =>
        !string.IsNullOrWhiteSpace(id) && ByIdLazy.Value.TryGetValue(id.Trim(), out var entry) ? entry : null;

    public static IReadOnlyList<WindowsSettingsEntry> ByCategory(WindowsSettingsCategory category) =>
        All.Where(e => e.Category == category).ToList();

    /// <summary>Builds a <see cref="SearchProfile"/> covering English name, Chinese name, and bilingual keywords.</summary>
    public static SearchProfile ProfileFor(WindowsSettingsEntry entry) =>
        ProfilesLazy.Value.TryGetValue(entry.Id, out var profile) ? profile : BuildProfile(entry);

    /// <summary>Searches Windows Settings entries in English, Simplified Chinese, or Pinyin via <see cref="Spotright.Core.Search"/>.</summary>
    public static IReadOnlyList<WindowsSettingsEntry> Search(
        string? query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 25)
    {
        var parsed = new LauncherOrder.Query(query ?? string.Empty);
        if (parsed.IsEmpty) return All.Take(limit).ToList();

        return LauncherOrder.Ranked(
            All,
            parsed,
            sensitivity,
            limit,
            ProfileFor,
            e => new LauncherOrder.Signals(null, LauncherUsage.Unused, 1, e.Name));
    }

    private static SearchProfile BuildProfile(WindowsSettingsEntry e)
    {
        // Title is English name; Chinese name is included in both AlternateTitles (direct Han match)
        // and Keywords (so ScriptRomanization indexes its Pinyin reading too!).
        var alternates = new List<string> { e.ChineseName };
        var keywords = new List<string> { e.ChineseName };
        keywords.AddRange(e.Keywords);
        keywords.AddRange(e.ChineseKeywords);

        return EntryNaming.Profile(new EntryNaming.Sources(e.Name)
        {
            AlternateTitles = alternates,
            Subtitle = e.ChineseName,
            Keywords = keywords,
        });
    }

    private static WindowsSettingsEntry S(
        string id,
        string name,
        string zhName,
        string target,
        WindowsSettingsCategory category,
        string glyph,
        string enKw,
        string zhKw,
        string? args = null) =>
        new(
            id,
            name,
            zhName,
            target,
            args,
            category,
            glyph,
            enKw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            zhKw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static IReadOnlyList<WindowsSettingsEntry> BuildCatalog() =>
    [
        // ==================== System ====================
        S("display", "Display", "显示", "ms-settings:display", WindowsSettingsCategory.System, "\uE7F4",
            "screen,monitor,resolution,scaling,dpi,refresh rate,hdr,brightness", "屏幕,显示器,分辨率,缩放,刷新率,亮度"),
        S("night-light", "Night Light", "夜间模式", "ms-settings:nightlight", WindowsSettingsCategory.System, "\uE708",
            "blue light,warm,eye care,sunset,color temperature", "护眼模式,蓝光,色温,夜览"),
        S("sound", "Sound", "声音", "ms-settings:sound", WindowsSettingsCategory.System, "\uE767",
            "audio,volume,speaker,microphone,headphones,output,input", "音频,音量,扬声器,麦克风,耳机"),
        S("volume-mixer", "Volume Mixer", "音量合成器", "ms-settings:apps-volume", WindowsSettingsCategory.System, "\uE9E9",
            "app volume,sound mixer,audio devices", "应用音量,混音器,声音设备"),
        S("notifications", "Notifications", "通知", "ms-settings:notifications", WindowsSettingsCategory.System, "\uEA8F",
            "alerts,banners,do not disturb,dnd,toast", "提醒,勿扰模式,消息通知"),
        S("focus", "Focus & Do Not Disturb", "专注", "ms-settings:quiethours", WindowsSettingsCategory.System, "\uE708",
            "focus assist,quiet hours,dnd,pomodoro", "专注助手,勿扰,免打扰"),
        S("power-battery", "Power & Battery", "电源和电池", "ms-settings:powersleep", WindowsSettingsCategory.System, "\uE83F",
            "sleep,battery,energy,power plan,screen timeout,hibernate", "电池,睡眠,待机,省电,电源计划"),
        S("storage", "Storage", "存储", "ms-settings:storagesense", WindowsSettingsCategory.System, "\uEDA2",
            "disk,drive,space,cleanup,temporary files,ssd", "磁盘空间,清理,临时文件,硬盘"),
        S("multitasking", "Multitasking", "多任务处理", "ms-settings:multitasking", WindowsSettingsCategory.System, "\uE7C4",
            "snap windows,virtual desktops,alt tab,split screen", "贴靠窗口,虚拟桌面,分屏"),
        S("clipboard-settings", "Windows Clipboard Settings", "剪贴板设置", "ms-settings:clipboard", WindowsSettingsCategory.System, "\uE77F",
            "clipboard history,sync clipboard,copy paste", "系统剪贴板,剪贴板历史,同步"),
        S("remote-desktop", "Remote Desktop", "远程桌面", "ms-settings:remotedesktop", WindowsSettingsCategory.System, "\uE8AF",
            "rdp,remote access,connect", "远程连接,RDP"),
        S("about", "About Your PC", "系统信息", "ms-settings:about", WindowsSettingsCategory.System, "\uE946",
            "about,specs,cpu,ram,windows version,pc name,system info", "关于本机,电脑配置,系统版本,规格"),

        // ==================== Bluetooth & Devices ====================
        S("bluetooth", "Bluetooth & Devices", "蓝牙和其他设备", "ms-settings:bluetooth", WindowsSettingsCategory.BluetoothAndDevices, "\uE702",
            "bluetooth,pair,devices,wireless,airpods,headphones,controller", "蓝牙,配对,耳机,外设"),
        S("printers", "Printers & Scanners", "打印机和扫描仪", "ms-settings:printers", WindowsSettingsCategory.BluetoothAndDevices, "\uE749",
            "printer,scanner,print queue", "打印,扫描"),
        S("mouse", "Mouse", "鼠标", "ms-settings:mousetouchpad", WindowsSettingsCategory.BluetoothAndDevices, "\uE962",
            "mouse,pointer speed,scroll,cursor,sensitivity", "鼠标速度,滚轮,指针"),
        S("touchpad", "Touchpad", "触控板", "ms-settings:devices-touchpad", WindowsSettingsCategory.BluetoothAndDevices, "\uEFA5",
            "trackpad,gestures,tap,scroll", "触摸板,手势"),
        S("keyboard", "Typing & Keyboard", "键盘与输入", "ms-settings:typing", WindowsSettingsCategory.BluetoothAndDevices, "\uE765",
            "keyboard,typing,autocorrect,spellcheck,touch keyboard", "键盘,打字,拼写检查,输入"),
        S("usb", "USB Devices", "USB 设置", "ms-settings:usb", WindowsSettingsCategory.BluetoothAndDevices, "\uE88E",
            "usb,dongle,port,thunderbolt", "USB设备,接口"),

        // ==================== Network & Internet ====================
        S("network", "Network & Internet", "网络和 Internet", "ms-settings:network-status", WindowsSettingsCategory.NetworkAndInternet, "\uE774",
            "network,internet,connection,status,adapter", "网络状态,联网,网络连接"),
        S("wifi", "Wi-Fi", "WLAN / Wi-Fi", "ms-settings:network-wifi", WindowsSettingsCategory.NetworkAndInternet, "\uE701",
            "wifi,wireless,wlan,hotspot,ssid", "无线网络,WiFi,连网"),
        S("ethernet", "Ethernet", "以太网", "ms-settings:network-ethernet", WindowsSettingsCategory.NetworkAndInternet, "\uE839",
            "lan,wired,ip,dns,cable", "有线网络,宽带,IP地址,DNS"),
        S("vpn", "VPN", "VPN", "ms-settings:network-vpn", WindowsSettingsCategory.NetworkAndInternet, "\uE705",
            "vpn,virtual private network,tunnel", "虚拟专用网络"),
        S("proxy", "Proxy", "代理设置", "ms-settings:network-proxy", WindowsSettingsCategory.NetworkAndInternet, "\uE968",
            "proxy,http proxy,pac,socks,network", "网络代理,系统代理,端口"),
        S("airplane-mode", "Airplane Mode", "飞行模式", "ms-settings:network-airplanemode", WindowsSettingsCategory.NetworkAndInternet, "\uE709",
            "flight mode,offline,radio", "离线模式,关闭无线"),
        S("mobile-hotspot", "Mobile Hotspot", "移动热点", "ms-settings:network-mobilehotspot", WindowsSettingsCategory.NetworkAndInternet, "\uE704",
            "hotspot,tethering,share internet", "共享网络,个人热点"),

        // ==================== Personalization ====================
        S("personalization", "Personalization", "个性化", "ms-settings:personalization", WindowsSettingsCategory.Personalization, "\uE771",
            "appearance,customize,desktop,look", "外观,桌面定制"),
        S("background", "Background & Wallpaper", "背景与壁纸", "ms-settings:personalization-background", WindowsSettingsCategory.Personalization, "\uEB9F",
            "wallpaper,desktop background,slideshow,spotlight", "桌面壁纸,背景图片"),
        S("colors-dark-mode", "Colors & Dark Mode", "颜色与深色模式", "ms-settings:colors", WindowsSettingsCategory.Personalization, "\uE790",
            "dark mode,light mode,accent color,transparency,theme", "暗黑模式,深色模式,浅色模式,主题色,透明效果"),
        S("themes", "Themes", "主题", "ms-settings:themes", WindowsSettingsCategory.Personalization, "\uE771",
            "theme,desktop icons,cursors,sounds", "桌面主题,系统主题"),
        S("lock-screen", "Lock Screen", "锁屏界面", "ms-settings:lockscreen", WindowsSettingsCategory.Personalization, "\uEE3F",
            "lockscreen,screen saver,spotlight", "锁屏壁纸,屏幕保护"),
        S("taskbar", "Taskbar", "任务栏", "ms-settings:taskbar", WindowsSettingsCategory.Personalization, "\uE75B",
            "taskbar,auto hide,system tray,alignment,widgets", "系统托盘,隐藏任务栏,任务栏居中"),
        S("start-menu", "Start Menu", "开始菜单", "ms-settings:personalization-start", WindowsSettingsCategory.Personalization, "\uE8A9",
            "start,pinned apps,recommendations", "开始屏幕,固定应用"),
        S("fonts", "Fonts", "字体", "ms-settings:fonts", WindowsSettingsCategory.Personalization, "\uE8D2",
            "typeface,install font,ttf,otf", "安装字体,系统字体"),

        // ==================== Apps ====================
        S("installed-apps", "Installed Apps", "已安装的应用", "ms-settings:appsfeatures", WindowsSettingsCategory.Apps, "\uE71D",
            "apps,uninstall,programs,features,software,remove", "应用和功能,卸载软件,程序管理"),
        S("default-apps", "Default Apps", "默认应用", "ms-settings:defaultapps", WindowsSettingsCategory.Apps, "\uE737",
            "default browser,file associations,open with,extensions", "默认浏览器,打开方式,文件关联"),
        S("startup-apps", "Startup Apps", "启动应用", "ms-settings:startupapps", WindowsSettingsCategory.Apps, "\uE7E8",
            "startup,autostart,boot,login items", "开机自启,开机启动项,自启动"),
        S("optional-features", "Optional Features", "可选功能", "ms-settings:optionalfeatures", WindowsSettingsCategory.Apps, "\uE74C",
            "features,openssh,wsl,components", "Windows功能,组件"),

        // ==================== Accounts ====================
        S("accounts", "Accounts", "账户", "ms-settings:yourinfo", WindowsSettingsCategory.Accounts, "\uE77B",
            "user,profile,microsoft account,avatar", "用户账户,个人信息,微软账户"),
        S("signin-options", "Sign-in Options", "登录选项", "ms-settings:signinoptions", WindowsSettingsCategory.Accounts, "\uE8D7",
            "password,pin,windows hello,fingerprint,face,passkey", "密码,指纹,人脸识别,锁屏密码"),

        // ==================== Time & Language ====================
        S("date-time", "Date & Time", "日期和时间", "ms-settings:dateandtime", WindowsSettingsCategory.TimeAndLanguage, "\uE823",
            "time,clock,timezone,ntp,sync clock,calendar", "时间,时区,同步时间,时钟"),
        S("language-region", "Language & Region", "语言和区域", "ms-settings:regionlanguage", WindowsSettingsCategory.TimeAndLanguage, "\uF2B7",
            "language,ime,input method,keyboard layout,locale,chinese,english", "输入法,系统语言,键盘布局,地区"),

        // ==================== Gaming & Accessibility ====================
        S("game-mode", "Game Mode", "游戏模式", "ms-settings:gaming-gamemode", WindowsSettingsCategory.Gaming, "\uE7FC",
            "gaming,fps,xbox,performance", "游戏优化,帧率"),
        S("accessibility", "Accessibility", "辅助功能", "ms-settings:easeofaccess", WindowsSettingsCategory.Accessibility, "\uE776",
            "ease of access,magnifier,narrator,captions,high contrast,text size", "轻松使用,放大镜,高对比度,字幕"),

        // ==================== Privacy, Security & Updates ====================
        S("privacy", "Privacy & Security", "隐私和安全性", "ms-settings:privacy", WindowsSettingsCategory.PrivacyAndSecurity, "\uE72E",
            "privacy,permissions,camera,microphone,location,telemetry", "权限管理,隐私设置,定位,相机,麦克风"),
        S("windows-security", "Windows Security", "Windows 安全中心", "ms-settings:windowsdefender", WindowsSettingsCategory.PrivacyAndSecurity, "\uEA18",
            "defender,antivirus,firewall,virus,malware,protection", "杀毒,防火墙,病毒防护,安全"),
        S("windows-update", "Windows Update", "Windows 更新", "ms-settings:windowsupdate", WindowsSettingsCategory.WindowsUpdate, "\uE895",
            "update,patches,upgrade,check for updates", "系统更新,检查更新,补丁"),
        S("developers", "For Developers", "开发者选项", "ms-settings:developers", WindowsSettingsCategory.PrivacyAndSecurity, "\uE943",
            "developer mode,sudo,terminal,end task,powershell", "开发人员模式,开发者设置,终端"),

        // ==================== Classic Control Panel & System Tools ====================
        S("task-manager", "Task Manager", "任务管理器", "taskmgr.exe", WindowsSettingsCategory.SystemTools, "\uE9D9",
            "processes,cpu,memory,ram,gpu,kill,performance,taskmgr", "进程,性能监控,结束任务,内存,CPU"),
        S("device-manager", "Device Manager", "设备管理器", "devmgmt.msc", WindowsSettingsCategory.SystemTools, "\uE950",
            "drivers,hardware,devices,gpu,usb,audio,devmgmt", "驱动,硬件管理,显卡,设备"),
        S("environment-variables", "Environment Variables", "环境变量", "rundll32.exe", WindowsSettingsCategory.SystemTools, "\uE756",
            "path,env,system variables,user variables,sysdm", "PATH,系统变量,用户变量,环境配置",
            args: "sysdm.cpl,EditEnvironmentVariables"),
        S("control-panel", "Control Panel", "控制面板", "control.exe", WindowsSettingsCategory.SystemTools, "\uE713",
            "control panel,classic settings,admin", "传统控制面板,系统控制"),
        S("programs-features", "Programs and Features", "程序和功能", "appwiz.cpl", WindowsSettingsCategory.SystemTools, "\uE74C",
            "uninstall,classic apps,appwiz,remove software", "经典卸载程序,软件卸载"),
        S("disk-management", "Disk Management", "磁盘管理", "diskmgmt.msc", WindowsSettingsCategory.SystemTools, "\uEDA2",
            "partitions,format,drive letter,volumes,diskmgmt", "硬盘分区,格式化,卷管理"),
        S("services", "Windows Services", "Windows 服务", "services.msc", WindowsSettingsCategory.SystemTools, "\uE90F",
            "services,daemon,background,start,stop,restart", "系统服务,后台服务"),
        S("registry-editor", "Registry Editor", "注册表编辑器", "regedit.exe", WindowsSettingsCategory.SystemTools, "\uE8F1",
            "regedit,registry,hkey,keys", "注册表"),
    ];
}
