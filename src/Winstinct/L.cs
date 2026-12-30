using System.Globalization;

namespace Winstinct;

/// <summary>User-facing strings in English and Simplified Chinese, following the configured or OS display language.</summary>
public static class L
{
    private static bool _chinese = IsSystemChinese();

    public static bool IsChinese => _chinese;

    private static bool IsSystemChinese() =>
        CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    public static void SetLanguage(string? language)
    {
        _chinese = string.IsNullOrWhiteSpace(language) || language.Equals("system", StringComparison.OrdinalIgnoreCase)
            ? IsSystemChinese()
            : language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }

    public static string T(string en, string zh) => _chinese ? zh : en;

    public static string SearchPlaceholder => T("Search for apps and commands…", "搜索应用和命令…");
    public static string SearchFilesPlaceholder => T("Search files…", "搜索文件…");
    public static string SearchActionsPlaceholder => T("Search for actions…", "搜索操作…");
    public static string SearchClipboardPlaceholder => T("Search clipboard history…", "搜索剪贴板历史…");
    public static string SearchSnippetsPlaceholder => T("Search snippets…", "搜索文本片段…");
    public static string SearchQuicklinksPlaceholder => T("Search quicklinks…", "搜索快捷链接…");
    public static string SearchEmojiPlaceholder => T("Search emoji & symbols…", "搜索表情和符号…");
    public static string SearchCalculatorHistoryPlaceholder => T("Search calculator history…", "搜索计算历史…");
    public static string SwitchWindowsPlaceholder => T("Switch open windows…", "切换已打开窗口…");
    public static string SearchMenuItemsPlaceholder => T("Search active app menus…", "搜索当前应用菜单…");
    public static string SearchNotesPlaceholder => T("Search quick notes…", "搜索便签…");
    public static string DefineWordPlaceholder => T("Type a word to define…", "输入单词查询释义与同义词…");
    public static string SearchCustomCommandsPlaceholder => T("Search custom commands…", "搜索自定义命令…");
    public static string SearchUninstallPlaceholder => T("Search installed applications to uninstall…", "搜索要卸载的应用程序…");
    public static string SearchAutomationsPlaceholder => T("Search Windows automations & tasks…", "搜索 Windows 自动化与计划任务…");
    public static string AskAIPlaceholder => T("Ask Quick AI anything…", "向 Quick AI 提问…");
    public static string SearchQuickActionsPlaceholder => T("Search AI Quick Actions…", "搜索 AI 划词快捷操作…");
    public static string SearchSchedulePlaceholder => T("Search meetings & schedule…", "搜索日程与会议…");
    public static string SearchExtensionsPlaceholder => T("Search installed extensions…", "搜索已安装插件扩展…");

    public static string Favorites => T("Favorites", "收藏");
    public static string Suggestions => T("Suggestions", "建议");
    public static string Results => T("Results", "结果");
    public static string Applications => T("Applications", "应用");
    public static string Commands => T("Commands", "命令");
    public static string Files => T("Files", "文件");
    public static string Recent => T("Recent", "最近");
    public static string Pinned => T("Pinned", "已固定");
    public static string UseWith(string query) => T($"Use “{query}” with…", $"用“{query}”…");

    public static string Application => T("Application", "应用");
    public static string Command => T("Command", "命令");
    public static string WindowsSetting => T("Windows Setting", "系统设置");
    public static string WindowCommand => T("Window", "窗口");
    public static string SystemAction => T("System", "系统");
    public static string CustomCommand => T("Script", "脚本");
    public static string Quicklink => T("Quicklink", "快捷链接");
    public static string Snippet => T("Snippet", "片段");
    public static string File => T("File", "文件");
    public static string Folder => T("Folder", "文件夹");
    public static string Actions => T("Actions", "操作");

    public static string NoAppsFound => T("No apps found", "未找到应用");
    public static string NoFilesFound => T("No files found", "未找到文件");
    public static string TypeToSearchFiles => T("Type to search files and folders", "输入以搜索文件和文件夹");
    public static string EverythingNotRunning => T("Everything is not running", "Everything 未运行");
    public static string EverythingIndexing => T("Everything is still building its index…", "Everything 正在建立索引…");
    public static string EverythingFailed => T("Everything could not be reached", "无法连接 Everything");
    public static string StartEverything => T("Start Everything", "启动 Everything");
    public static string DownloadEverything => T("Download Everything", "下载 Everything");

    // Native File Search & NTFS Service
    public static string EngineNtfsService => T("Native NTFS MFT/USN Service", "原生 NTFS MFT/USN 全盘服务");
    public static string EngineUserSpace => T("Built-in Fast User-Space Index", "内置免提权快速文件索引");
    public static string EngineEverything => T("voidtools Everything IPC", "voidtools Everything IPC");
    public static string EngineNone => T("Inactive", "未激活");
    public static string FileSearchDisabled => T("File search is disabled in Settings", "文件搜索已在设置中关闭");
    public static string FileSearchUnavailable => T("File search index is currently unavailable", "文件搜索索引当前不可用");
    public static string FileIndexingRefreshing => T("Refreshing file index…", "正在刷新文件索引…");
    public static string FileIndexingInProgress(long count) => count > 0
        ? T($"Indexing files… ({count:N0} items)", $"正在索引文件…（已索引 {count:N0} 项）")
        : T("Building built-in file index…", "正在构建内置文件索引…");
    public static string FileIndexingCount(long count) =>
        T($"{count:N0} items indexed", $"已索引 {count:N0} 项");
    public static string RebuildIndex => T("Rebuild Index", "重建索引");
    public static string EnableFullDiskSearch => T("Enable Full-Disk NTFS", "开启全盘 NTFS 索引");
    public static string DisableFullDiskSearch => T("Disable Full-Disk NTFS", "停用全盘 NTFS 索引");
    public static string KeepZeroUacIndex => T("Zero-UAC Fast Index Active", "免提权快速索引已激活");
    public static string UpgradeNtfsBannerTitle => T("Fast User Index", "快速用户索引");
    public static string UpgradeNtfsBannerSubtitle => T("Upgrade to Full-Disk NTFS for whole-PC search", "升级至全盘 NTFS 服务以极速检索全盘");
    public static string UpgradeNtfsAction => T("Enable", "开启");
    public static string OpenFileSearchSettings => T("Open File Search Settings", "打开文件搜索设置");
    public static string NtfsServiceStopped => T("Full-Disk NTFS service is stopped", "全盘 NTFS 索引服务未运行");
    public static string NtfsServiceNotInstalled => T("Full-Disk NTFS service is not installed", "尚未安装全盘 NTFS 索引服务");
    public static string NtfsServiceBinaryNotFound => T("Winstinct.IndexService.exe was not found next to the app", "未找到 Winstinct.IndexService.exe 服务组件");
    public static string NtfsServiceEnabledNotice => T("Full-Disk NTFS Service enabled", "已启用全盘 NTFS 索引服务");
    public static string NtfsServiceDisabledNotice => T("Full-Disk NTFS Service removed — using Zero-UAC index", "已移除全盘 NTFS 服务，已回退至免提权快速索引");
    public static string NtfsServiceUacCancelled => T("Administrator confirmation cancelled", "已取消管理员授权确认");
    public static string NtfsServiceInstallFailed => T("Could not configure Full-Disk NTFS Service", "配置全盘 NTFS 索引服务失败");

    // Commands
    public static string SearchFiles => T("Search Files", "搜索文件");
    public static string OpenInEverything => T("Open in Everything", "在 Everything 中打开");
    public static string OpenInBrowser => T("Open in Browser", "在浏览器中打开");
    public static string ReloadApplications => T("Reload Applications", "重新载入应用");
    public static string WinstinctSettings => T("Winstinct Settings", "Winstinct 设置");
    public static string QuitWinstinct => T("Quit Winstinct", "退出 Winstinct");
    public static string ShowWinstinct => T("Show Winstinct", "显示 Winstinct");
    public static string ClipboardHistory => T("Clipboard History", "剪贴板历史");
    public static string PasteSequentially => T("Paste Sequentially", "顺序粘贴");
    public static string SearchSnippets => T("Search Snippets", "搜索文本片段");
    public static string CreateSnippet => T("Create Snippet", "新建文本片段");
    public static string SearchQuicklinks => T("Search Quicklinks", "搜索快捷链接");
    public static string CreateQuicklink => T("Create Quicklink", "新建快捷链接");
    public static string SearchEmoji => T("Search Emoji & Symbols", "表情与符号");
    public static string CalculatorHistory => T("Calculator History", "计算器历史");
    public static string SwitchWindows => T("Switch Windows", "切换窗口");
    public static string SwitchWindowsBackwards => T("Switch Windows Backwards", "反向切换窗口");
    public static string WindowLayouts => T("Window Layouts", "窗口布局");
    public static string WindowRooms => T("Window Rooms", "工作空间（Rooms）");
    public static string SearchMenuItems => T("Search App Menus", "搜索应用菜单");
    public static string ShowNotes => T("Show Floating Notes", "显示悬浮便签");
    public static string CreateNote => T("Create Quick Note", "新建便签");
    public static string SearchNotes => T("Search Notes", "搜索便签");
    public static string DefineWord => T("Define Word", "词典查词");
    public static string SearchCustomCommands => T("Custom Commands", "自定义命令");
    public static string CreateCustomCommand => T("Create Custom Command", "新建自定义命令");
    public static string RunShellCommand => T("Run Shell Command", "运行终端命令");
    public static string UninstallApplications => T("Uninstall Applications", "应用卸载器");
    public static string UninstallApplication => T("Uninstall Application", "卸载应用");
    public static string WindowsAutomations => T("Windows Automations", "Windows 自动化");
    public static string ExportBackup => T("Export Backup", "导出配置备份");
    public static string ImportBackup => T("Import Backup", "导入配置备份");
    public static string ImportRaycast => T("Import from Raycast (.rayconfig)", "导入 Raycast 配置");
    public static string WelcomeGuide => T("Welcome Guide", "新手引导");
    public static string CheckForUpdates => T("Check for Updates", "检查更新");
    public static string UpdateAction => T("Update", "更新");
    public static string UpdateDownloading => T("Downloading…", "正在下载…");
    public static string UpdateVerifying => T("Verifying…", "正在校验…");
    public static string UpdateReady => T("Update ready", "更新就绪");
    public static string UpdateRestart => T("Restart", "重启");
    public static string UpdateFailed => T("Update failed", "更新失败");
    public static string UpdateDetails => T("Details", "详情");
    public static string UpdateLater => T("Later", "稍后");
    public static string UpdateClose => T("Close", "关闭");
    public static string RestartToUpdate => T("Restart to Update", "重启以更新");
    public static string CopyDeeplink => T("Copy Deeplink", "复制深层链接");
    public static string QuickAI => T("Quick AI", "快捷 AI");
    public static string AIChat => T("AI Chat", "AI 对话");
    public static string QuickActions => T("AI Quick Actions", "AI 快捷操作");
    public static string FixGrammar => T("Fix Grammar", "修正语法");
    public static string RewriteText => T("Rewrite", "改写润色");
    public static string TranslateText => T("Translate", "AI 翻译");
    public static string SummarizeText => T("Summarize", "总结摘要");
    public static string McpServers => T("MCP Servers", "MCP 工具服务");
    public static string MySchedule => T("My Schedule", "我的日程");
    public static string JoinNextMeeting => T("Join Next Meeting", "一键加入下一场会议");
    public static string CreateEvent => T("Create Calendar Event", "新建日程事件");
    public static string OpenCamera => T("Open Camera", "打开悬浮相机");
    public static string ManageWidgets => T("Manage Widgets", "管理桌面小组件");
    public static string StartDictation => T("Start Local Dictation", "本地语音听写");
    public static string SearchExtensions => T("Extensions", "插件扩展");
    public static string SyncNow => T("Cloud Sync Now", "立即云同步");
    public static string SupportWinstinct => T("Support Winstinct", "支持 Winstinct");

    // Actions
    public static string OpenApplication => T("Open Application", "打开应用");
    public static string OpenSetting => T("Open Setting", "打开设置");
    public static string OpenQuicklink => T("Open Quicklink", "打开链接");
    public static string RunCommand => T("Run Command", "运行命令");
    public static string RunAsAdministrator => T("Run as Administrator", "以管理员身份运行");
    public static string OpenFileLocation => T("Open File Location", "打开文件所在位置");
    public static string OpenFile => T("Open File", "打开文件");
    public static string OpenFolder => T("Open Folder", "打开文件夹");
    public static string ShowInExplorer => T("Show in Explorer", "在资源管理器中显示");
    public static string OpenWith => T("Open With…", "打开方式…");
    public static string Properties => T("Properties", "属性");
    public static string Copy => T("Copy", "复制");
    public static string Copied => T("Copied to clipboard", "已复制到剪贴板");
    public static string Paste => T("Paste", "粘贴");
    public static string PastePlainText => T("Paste as Plain Text", "粘贴为纯文本");
    public static string Pin => T("Pin", "固定");
    public static string Unpin => T("Unpin", "取消固定");
    public static string Edit => T("Edit", "编辑");
    public static string Duplicate => T("Duplicate", "复制副本");
    public static string Delete => T("Delete", "删除");
    public static string Save => T("Save", "保存");
    public static string Cancel => T("Cancel", "取消");
    public static string CopyPath => T("Copy Path", "复制路径");
    public static string CopyName => T("Copy Name", "复制名称");
    public static string CopyFile => T("Copy File", "复制文件");
    public static string AddToFavorites => T("Add to Favorites", "添加到收藏");
    public static string RemoveFromFavorites => T("Remove from Favorites", "从收藏中移除");
    public static string MoveFavoriteUp => T("Move Favorite Up", "上移收藏");
    public static string MoveFavoriteDown => T("Move Favorite Down", "下移收藏");
    public static string ResetRanking => T("Reset Ranking", "重置排序");
    public static string MoveToRecycleBin => T("Move to Recycle Bin", "移到回收站");
    public static string NoResults => T("No Results", "无结果");

    // Filter
    public static string FilterAll => T("All Types", "所有类型");
    public static string FilterFolders => T("Folders", "文件夹");
    public static string FilterDocuments => T("Documents", "文档");
    public static string FilterImages => T("Images", "图片");
    public static string FilterAudio => T("Audio", "音频");
    public static string FilterVideos => T("Videos", "视频");
    public static string FilterArchives => T("Archives", "压缩包");

    // Preview
    public static string Name => T("Name", "名称");
    public static string Where => T("Where", "位置");
    public static string Type => T("Type", "类型");
    public static string Size => T("Size", "大小");
    public static string Modified => T("Modified", "修改时间");
    public static string Information => T("Information", "信息");

    public static string HotkeyTaken(string chord) =>
        T($"Winstinct couldn't register {chord}. Another app may be using it; change it in Winstinct Settings.",
          $"Winstinct 无法注册 {chord}，可能已被其他程序占用；请在 Winstinct 设置中修改。");
}
