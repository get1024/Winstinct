using System.Globalization;

namespace Spotright;

/// <summary>User-facing strings in English and Simplified Chinese, picked by the Windows display language.</summary>
public static class L
{
    private static readonly bool Chinese = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    private static string T(string en, string zh) => Chinese ? zh : en;

    public static string SearchPlaceholder => T("Search for apps and commands…", "搜索应用和命令…");
    public static string SearchFilesPlaceholder => T("Search files…", "搜索文件…");
    public static string SearchActionsPlaceholder => T("Search for actions…", "搜索操作…");
    public static string Favorites => T("Favorites", "收藏");
    public static string Suggestions => T("Suggestions", "建议");
    public static string Results => T("Results", "结果");
    public static string Applications => T("Applications", "应用");
    public static string Commands => T("Commands", "命令");
    public static string Files => T("Files", "文件");
    public static string Recent => T("Recent", "最近");
    public static string UseWith(string query) => T($"Use “{query}” with…", $"用“{query}”…");
    public static string Application => T("Application", "应用");
    public static string Command => T("Command", "命令");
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

    // Commands
    public static string SearchFiles => T("Search Files", "搜索文件");
    public static string OpenInEverything => T("Open in Everything", "在 Everything 中打开");
    public static string OpenInBrowser => T("Open in Browser", "在浏览器中打开");
    public static string ReloadApplications => T("Reload Applications", "重新载入应用");
    public static string SpotrightSettings => T("Spotright Settings", "Spotright 设置");
    public static string QuitSpotright => T("Quit Spotright", "退出 Spotright");
    public static string ShowSpotright => T("Show Spotright", "显示 Spotright");

    // Actions
    public static string OpenApplication => T("Open Application", "打开应用");
    public static string RunCommand => T("Run Command", "运行命令");
    public static string RunAsAdministrator => T("Run as Administrator", "以管理员身份运行");
    public static string OpenFileLocation => T("Open File Location", "打开文件所在位置");
    public static string OpenFile => T("Open File", "打开文件");
    public static string OpenFolder => T("Open Folder", "打开文件夹");
    public static string ShowInExplorer => T("Show in Explorer", "在资源管理器中显示");
    public static string OpenWith => T("Open With…", "打开方式…");
    public static string Properties => T("Properties", "属性");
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
        T($"Spotright couldn't register {chord}. Another app may be using it; change \"hotkey\" in settings.json.",
          $"Spotright 无法注册 {chord}，可能已被其他程序占用；请在 settings.json 中修改 \"hotkey\"。");
}
