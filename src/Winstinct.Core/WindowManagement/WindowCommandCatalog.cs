using Winstinct.Core.Launcher;
using Winstinct.Core.Search;

namespace Winstinct.Core.WindowManagement;

/// <summary>Logical grouping for Winstinct's 39 built-in Window Management commands.</summary>
public enum WindowCommandCategory
{
    Halves,
    Quarters,
    Fourths,
    Thirds,
    Sizing,
    Moving,
    Fullscreen,
    VirtualDesktops,
}

/// <summary>All 39 built-in Winstinct Window Management commands.</summary>
public enum WindowCommandId
{
    // Halves (4)
    LeftHalf,
    RightHalf,
    TopHalf,
    BottomHalf,

    // Quarters (4)
    TopLeftQuarter,
    TopRightQuarter,
    BottomLeftQuarter,
    BottomRightQuarter,

    // Fourths (2)
    FirstFourth,
    LastFourth,

    // Thirds (5)
    FirstThird,
    CenterThird,
    LastThird,
    FirstTwoThirds,
    LastTwoThirds,

    // Sizing (11)
    Maximize,
    AlmostMaximize,
    ReasonableSize,
    MaximizeHeight,
    MaximizeWidth,
    Center,
    CenterHalf,
    CenterTwoThirds,
    MakeLarger,
    MakeSmaller,
    Restore,

    // Moving (10)
    MoveLeft,
    MoveRight,
    MoveUp,
    MoveDown,
    TopEdge,
    BottomEdge,
    LeftEdge,
    RightEdge,
    NextDisplay,
    PreviousDisplay,

    // Fullscreen (1)
    ToggleFullscreen,

    // Virtual Desktops (2)
    NextDesktop,
    PreviousDesktop,
}

/// <summary>Metadata and precomputed bilingual search profile for one Window Management command.</summary>
public sealed record WindowCommandInfo(
    WindowCommandId Id,
    string Slug,
    string Name,
    string ChineseName,
    WindowCommandCategory Category,
    string Glyph,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> ChineseKeywords,
    SearchProfile SearchProfile)
{
    /// <summary>Canonical Winstinct launcher entry identifier.</summary>
    public string EntryId => $"window:{Slug}";
}

/// <summary>Built-in keyboard chord preset styles for Winstinct Window Management.</summary>
public enum WindowShortcutPreset
{
    FancyZones,
    Rectangle,
    Magnet,
    Spectacle,
}

/// <summary>
/// Bilingual catalog of all 39 Winstinct Window Management commands with precomputed fuzzy and Pinyin search profiles.
/// </summary>
public static class WindowCommandCatalog
{
    private static readonly Lazy<IReadOnlyList<WindowCommandInfo>> AllLazy = new(BuildCatalog);
    private static readonly Lazy<Dictionary<WindowCommandId, WindowCommandInfo>> ByIdLazy =
        new(() => AllLazy.Value.ToDictionary(c => c.Id));
    private static readonly Lazy<Dictionary<string, WindowCommandInfo>> BySlugLazy =
        new(() => AllLazy.Value.ToDictionary(c => c.Slug, StringComparer.OrdinalIgnoreCase));

    /// <summary>All 39 built-in Window Management commands in canonical category order.</summary>
    public static IReadOnlyList<WindowCommandInfo> All => AllLazy.Value;

    public static WindowCommandInfo Get(WindowCommandId id) => ByIdLazy.Value[id];

    /// <summary>Looks up a command by slug (e.g. <c>left-half</c>) or canonical entry ID (<c>window:left-half</c>).</summary>
    public static WindowCommandInfo? FindBySlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        var key = slug.Trim();
        if (key.StartsWith("window:", StringComparison.OrdinalIgnoreCase))
        {
            key = key["window:".Length..];
        }
        return BySlugLazy.Value.TryGetValue(key, out var info) ? info : null;
    }

    public static IReadOnlyList<WindowCommandInfo> ByCategory(WindowCommandCategory category) =>
        All.Where(c => c.Category == category).ToList();

    /// <summary>Searches Window Management commands in English, Simplified Chinese, or Pinyin.</summary>
    public static IReadOnlyList<WindowCommandInfo> Search(
        string? query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 39)
    {
        if (limit <= 0) return [];
        var parsed = new LauncherOrder.Query(query ?? string.Empty);
        if (parsed.IsEmpty) return All.Take(limit).ToList();

        return LauncherOrder.Ranked(
            All,
            parsed,
            sensitivity,
            limit,
            c => c.SearchProfile,
            c => new LauncherOrder.Signals(null, LauncherUsage.Unused, 1, c.Name));
    }

    private static WindowCommandInfo Cmd(
        WindowCommandId id,
        string slug,
        string name,
        string zhName,
        WindowCommandCategory category,
        string glyph,
        string enKw,
        string zhKw)
    {
        var keywords = enKw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var zhKeywords = zhKw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var allKeywords = new List<string>(keywords.Length + zhKeywords.Length + 2) { zhName, slug };
        allKeywords.AddRange(keywords);
        allKeywords.AddRange(zhKeywords);

        var profile = EntryNaming.Profile(new EntryNaming.Sources(name)
        {
            AlternateTitles = [zhName],
            Subtitle = zhName,
            Keywords = allKeywords,
        });

        return new WindowCommandInfo(id, slug, name, zhName, category, glyph, keywords, zhKeywords, profile);
    }

    private static IReadOnlyList<WindowCommandInfo> BuildCatalog() =>
    [
        // ==================== Halves (4) ====================
        Cmd(WindowCommandId.LeftHalf, "left-half", "Left Half", "左半屏", WindowCommandCategory.Halves, "\uE76B",
            "window,tile,snap,split,left,half,50%", "窗口,左半,左侧分屏,左半边"),
        Cmd(WindowCommandId.RightHalf, "right-half", "Right Half", "右半屏", WindowCommandCategory.Halves, "\uE76C",
            "window,tile,snap,split,right,half,50%", "窗口,右半,右侧分屏,右半边"),
        Cmd(WindowCommandId.TopHalf, "top-half", "Top Half", "上半屏", WindowCommandCategory.Halves, "\uE70E",
            "window,tile,snap,split,top,upper,half,50%", "窗口,上半,顶部分屏,上半边"),
        Cmd(WindowCommandId.BottomHalf, "bottom-half", "Bottom Half", "下半屏", WindowCommandCategory.Halves, "\uE70D",
            "window,tile,snap,split,bottom,lower,half,50%", "窗口,下半,底部分屏,下半边"),

        // ==================== Quarters (4) ====================
        Cmd(WindowCommandId.TopLeftQuarter, "top-left-quarter", "Top Left Quarter", "左上四分之一", WindowCommandCategory.Quarters, "\uF0E2",
            "window,tile,corner,quarter,top left,northwest,1/4", "窗口,左上角,左上分屏,四分之一"),
        Cmd(WindowCommandId.TopRightQuarter, "top-right-quarter", "Top Right Quarter", "右上四分之一", WindowCommandCategory.Quarters, "\uF0E2",
            "window,tile,corner,quarter,top right,northeast,1/4", "窗口,右上角,右上分屏,四分之一"),
        Cmd(WindowCommandId.BottomLeftQuarter, "bottom-left-quarter", "Bottom Left Quarter", "左下四分之一", WindowCommandCategory.Quarters, "\uF0E2",
            "window,tile,corner,quarter,bottom left,southwest,1/4", "窗口,左下角,左下分屏,四分之一"),
        Cmd(WindowCommandId.BottomRightQuarter, "bottom-right-quarter", "Bottom Right Quarter", "右下四分之一", WindowCommandCategory.Quarters, "\uF0E2",
            "window,tile,corner,quarter,bottom right,southeast,1/4", "窗口,右下角,右下分屏,四分之一"),

        // ==================== Fourths (2) ====================
        Cmd(WindowCommandId.FirstFourth, "first-fourth", "First Fourth", "第一四分之一", WindowCommandCategory.Fourths, "\uE8A1",
            "window,tile,fourth,quarter,first,left fourth,25%", "窗口,四分之一,左侧四分之一,第一列"),
        Cmd(WindowCommandId.LastFourth, "last-fourth", "Last Fourth", "最后四分之一", WindowCommandCategory.Fourths, "\uE8A1",
            "window,tile,fourth,quarter,last,right fourth,25%", "窗口,四分之一,右侧四分之一,最后一列"),

        // ==================== Thirds (5) ====================
        Cmd(WindowCommandId.FirstThird, "first-third", "First Third", "左侧三分之一", WindowCommandCategory.Thirds, "\uE8A1",
            "window,tile,third,first,left third,33%", "窗口,三分之一,第一栏,左三分之一"),
        Cmd(WindowCommandId.CenterThird, "center-third", "Center Third", "中间三分之一", WindowCommandCategory.Thirds, "\uE8A1",
            "window,tile,third,center,middle third,33%", "窗口,三分之一,中栏,居中三分之一"),
        Cmd(WindowCommandId.LastThird, "last-third", "Last Third", "右侧三分之一", WindowCommandCategory.Thirds, "\uE8A1",
            "window,tile,third,last,right third,33%", "窗口,三分之一,最后一栏,右三分之一"),
        Cmd(WindowCommandId.FirstTwoThirds, "first-two-thirds", "First Two Thirds", "左侧三分之二", WindowCommandCategory.Thirds, "\uE8A1",
            "window,tile,two thirds,first,left two thirds,66%", "窗口,三分之二,左三分之二,前两栏"),
        Cmd(WindowCommandId.LastTwoThirds, "last-two-thirds", "Last Two Thirds", "右侧三分之二", WindowCommandCategory.Thirds, "\uE8A1",
            "window,tile,two thirds,last,right two thirds,66%", "窗口,三分之二,右三分之二,后两栏"),

        // ==================== Sizing (11) ====================
        Cmd(WindowCommandId.Maximize, "maximize", "Maximize", "最大化", WindowCommandCategory.Sizing, "\uE740",
            "window,size,full,fill,expand,max,100%", "窗口,最大化,铺满屏幕,全屏铺满"),
        Cmd(WindowCommandId.AlmostMaximize, "almost-maximize", "Almost Maximize", "接近最大化", WindowCommandCategory.Sizing, "\uE922",
            "window,size,almost,nearly,90%,large,margin", "窗口,近似最大化,留边最大化"),
        Cmd(WindowCommandId.ReasonableSize, "reasonable-size", "Reasonable Size", "适中尺寸", WindowCommandCategory.Sizing, "\uE737",
            "window,size,reasonable,comfortable,medium,default,70%", "窗口,合理大小,舒适尺寸,中等大小"),
        Cmd(WindowCommandId.MaximizeHeight, "maximize-height", "Maximize Height", "最大化高度", WindowCommandCategory.Sizing, "\uE74A",
            "window,size,height,tall,vertical,stretch", "窗口,拉伸高度,纵向铺满,最高"),
        Cmd(WindowCommandId.MaximizeWidth, "maximize-width", "Maximize Width", "最大化宽度", WindowCommandCategory.Sizing, "\uE74B",
            "window,size,width,wide,horizontal,stretch", "窗口,拉伸宽度,横向铺满,最宽"),
        Cmd(WindowCommandId.Center, "center", "Center", "居中", WindowCommandCategory.Sizing, "\uE809",
            "window,position,center,middle,align", "窗口,居中显示,移到中央"),
        Cmd(WindowCommandId.CenterHalf, "center-half", "Center Half", "居中半屏", WindowCommandCategory.Sizing, "\uE8A9",
            "window,size,center,half,middle,50%", "窗口,中央半屏,中间一半"),
        Cmd(WindowCommandId.CenterTwoThirds, "center-two-thirds", "Center Two Thirds", "居中三分之二", WindowCommandCategory.Sizing, "\uE8A1",
            "window,size,center,two thirds,middle,66%", "窗口,中央三分之二,居中宽屏"),
        Cmd(WindowCommandId.MakeLarger, "make-larger", "Make Larger", "放大窗口", WindowCommandCategory.Sizing, "\uE710",
            "window,size,grow,bigger,increase,zoom,expand", "窗口,增大,变大,扩大"),
        Cmd(WindowCommandId.MakeSmaller, "make-smaller", "Make Smaller", "缩小窗口", WindowCommandCategory.Sizing, "\uE738",
            "window,size,shrink,smaller,decrease,reduce", "窗口,减小,变小,收缩"),
        Cmd(WindowCommandId.Restore, "restore", "Restore", "恢复窗口", WindowCommandCategory.Sizing, "\uE777",
            "window,size,undo,previous,revert,reset", "窗口,还原,撤销布局,恢复大小"),

        // ==================== Moving (10) ====================
        Cmd(WindowCommandId.MoveLeft, "move-left", "Move Left", "向左移动", WindowCommandCategory.Moving, "\uE72B",
            "window,move,nudge,shift,left", "窗口,左移,微调向左"),
        Cmd(WindowCommandId.MoveRight, "move-right", "Move Right", "向右移动", WindowCommandCategory.Moving, "\uE72A",
            "window,move,nudge,shift,right", "窗口,右移,微调向右"),
        Cmd(WindowCommandId.MoveUp, "move-up", "Move Up", "向上移动", WindowCommandCategory.Moving, "\uE74A",
            "window,move,nudge,shift,up", "窗口,上移,微调向上"),
        Cmd(WindowCommandId.MoveDown, "move-down", "Move Down", "向下移动", WindowCommandCategory.Moving, "\uE74B",
            "window,move,nudge,shift,down", "窗口,下移,微调向下"),
        Cmd(WindowCommandId.TopEdge, "top-edge", "Top Edge", "贴靠顶部边缘", WindowCommandCategory.Moving, "\uE70E",
            "window,move,snap,align,edge,top", "窗口,贴顶,顶边对齐"),
        Cmd(WindowCommandId.BottomEdge, "bottom-edge", "Bottom Edge", "贴靠底部边缘", WindowCommandCategory.Moving, "\uE70D",
            "window,move,snap,align,edge,bottom", "窗口,贴底,底边对齐"),
        Cmd(WindowCommandId.LeftEdge, "left-edge", "Left Edge", "贴靠左侧边缘", WindowCommandCategory.Moving, "\uE76B",
            "window,move,snap,align,edge,left", "窗口,贴左,左边对齐"),
        Cmd(WindowCommandId.RightEdge, "right-edge", "Right Edge", "贴靠右侧边缘", WindowCommandCategory.Moving, "\uE76C",
            "window,move,snap,align,edge,right", "窗口,贴右,右边对齐"),
        Cmd(WindowCommandId.NextDisplay, "next-display", "Next Display", "移到下一个显示器", WindowCommandCategory.Moving, "\uE7F4",
            "window,move,monitor,screen,display,next,multi monitor", "窗口,下一屏幕,切换显示器,移到副屏"),
        Cmd(WindowCommandId.PreviousDisplay, "previous-display", "Previous Display", "移到上一个显示器", WindowCommandCategory.Moving, "\uE7F4",
            "window,move,monitor,screen,display,previous,prev,multi monitor", "窗口,上一屏幕,切换显示器,移回主屏"),

        // ==================== Fullscreen (1) ====================
        Cmd(WindowCommandId.ToggleFullscreen, "toggle-fullscreen", "Toggle Fullscreen", "切换全屏", WindowCommandCategory.Fullscreen, "\uE740",
            "window,fullscreen,immersive,borderless,f11", "窗口,全屏模式,退出全屏"),

        // ==================== Virtual Desktops (2) ====================
        Cmd(WindowCommandId.NextDesktop, "next-desktop", "Next Desktop", "移到下一个虚拟桌面", WindowCommandCategory.VirtualDesktops, "\uE7C4",
            "window,virtual desktop,space,workspace,next,right", "窗口,虚拟桌面,下一个桌面,右侧桌面"),
        Cmd(WindowCommandId.PreviousDesktop, "previous-desktop", "Previous Desktop", "移到上一个虚拟桌面", WindowCommandCategory.VirtualDesktops, "\uE7C4",
            "window,virtual desktop,space,workspace,previous,prev,left", "窗口,虚拟桌面,上一个桌面,左侧桌面"),
    ];
}

/// <summary>
/// Built-in hotkey chord presets for Winstinct Window Management (<c>FancyZones</c>, <c>Rectangle</c>, <c>Magnet</c>, <c>Spectacle</c>).
/// </summary>
public static class WindowShortcutPresets
{
    public static IReadOnlyDictionary<WindowCommandId, string> FancyZones { get; } =
        new Dictionary<WindowCommandId, string>
        {
            [WindowCommandId.LeftHalf] = "Ctrl+Alt+Left",
            [WindowCommandId.RightHalf] = "Ctrl+Alt+Right",
            [WindowCommandId.TopHalf] = "Ctrl+Alt+Up",
            [WindowCommandId.BottomHalf] = "Ctrl+Alt+Down",
            [WindowCommandId.TopLeftQuarter] = "Ctrl+Alt+U",
            [WindowCommandId.TopRightQuarter] = "Ctrl+Alt+I",
            [WindowCommandId.BottomLeftQuarter] = "Ctrl+Alt+J",
            [WindowCommandId.BottomRightQuarter] = "Ctrl+Alt+K",
            [WindowCommandId.FirstThird] = "Ctrl+Alt+D",
            [WindowCommandId.CenterThird] = "Ctrl+Alt+F",
            [WindowCommandId.LastThird] = "Ctrl+Alt+G",
            [WindowCommandId.FirstTwoThirds] = "Ctrl+Alt+E",
            [WindowCommandId.LastTwoThirds] = "Ctrl+Alt+T",
            [WindowCommandId.Maximize] = "Ctrl+Alt+Enter",
            [WindowCommandId.AlmostMaximize] = "Ctrl+Alt+M",
            [WindowCommandId.Center] = "Ctrl+Alt+C",
            [WindowCommandId.MakeLarger] = "Ctrl+Alt+OemPlus",
            [WindowCommandId.MakeSmaller] = "Ctrl+Alt+OemMinus",
            [WindowCommandId.Restore] = "Ctrl+Alt+Backspace",
            [WindowCommandId.NextDisplay] = "Ctrl+Alt+Shift+Right",
            [WindowCommandId.PreviousDisplay] = "Ctrl+Alt+Shift+Left",
            [WindowCommandId.ToggleFullscreen] = "Ctrl+Alt+F11",
            [WindowCommandId.NextDesktop] = "Ctrl+Alt+PageDown",
            [WindowCommandId.PreviousDesktop] = "Ctrl+Alt+PageUp",
        };

    public static IReadOnlyDictionary<WindowCommandId, string> Rectangle { get; } =
        new Dictionary<WindowCommandId, string>
        {
            [WindowCommandId.LeftHalf] = "Ctrl+Alt+Left",
            [WindowCommandId.RightHalf] = "Ctrl+Alt+Right",
            [WindowCommandId.TopHalf] = "Ctrl+Alt+Up",
            [WindowCommandId.BottomHalf] = "Ctrl+Alt+Down",
            [WindowCommandId.TopLeftQuarter] = "Ctrl+Alt+U",
            [WindowCommandId.TopRightQuarter] = "Ctrl+Alt+I",
            [WindowCommandId.BottomLeftQuarter] = "Ctrl+Alt+J",
            [WindowCommandId.BottomRightQuarter] = "Ctrl+Alt+K",
            [WindowCommandId.FirstFourth] = "Ctrl+Alt+V",
            [WindowCommandId.LastFourth] = "Ctrl+Alt+N",
            [WindowCommandId.FirstThird] = "Ctrl+Alt+D",
            [WindowCommandId.CenterThird] = "Ctrl+Alt+F",
            [WindowCommandId.LastThird] = "Ctrl+Alt+G",
            [WindowCommandId.FirstTwoThirds] = "Ctrl+Alt+E",
            [WindowCommandId.LastTwoThirds] = "Ctrl+Alt+T",
            [WindowCommandId.Maximize] = "Ctrl+Alt+Enter",
            [WindowCommandId.AlmostMaximize] = "Ctrl+Alt+A",
            [WindowCommandId.ReasonableSize] = "Ctrl+Alt+R",
            [WindowCommandId.MaximizeHeight] = "Ctrl+Alt+Shift+Up",
            [WindowCommandId.Center] = "Ctrl+Alt+C",
            [WindowCommandId.MakeLarger] = "Ctrl+Alt+OemPlus",
            [WindowCommandId.MakeSmaller] = "Ctrl+Alt+OemMinus",
            [WindowCommandId.Restore] = "Ctrl+Alt+Backspace",
            [WindowCommandId.NextDisplay] = "Ctrl+Alt+Win+Right",
            [WindowCommandId.PreviousDisplay] = "Ctrl+Alt+Win+Left",
        };

    public static IReadOnlyDictionary<WindowCommandId, string> Magnet { get; } =
        new Dictionary<WindowCommandId, string>
        {
            [WindowCommandId.LeftHalf] = "Ctrl+Alt+Left",
            [WindowCommandId.RightHalf] = "Ctrl+Alt+Right",
            [WindowCommandId.TopHalf] = "Ctrl+Alt+Up",
            [WindowCommandId.BottomHalf] = "Ctrl+Alt+Down",
            [WindowCommandId.TopLeftQuarter] = "Ctrl+Alt+U",
            [WindowCommandId.TopRightQuarter] = "Ctrl+Alt+I",
            [WindowCommandId.BottomLeftQuarter] = "Ctrl+Alt+J",
            [WindowCommandId.BottomRightQuarter] = "Ctrl+Alt+K",
            [WindowCommandId.FirstThird] = "Ctrl+Alt+D",
            [WindowCommandId.CenterThird] = "Ctrl+Alt+F",
            [WindowCommandId.LastThird] = "Ctrl+Alt+G",
            [WindowCommandId.FirstTwoThirds] = "Ctrl+Alt+E",
            [WindowCommandId.LastTwoThirds] = "Ctrl+Alt+T",
            [WindowCommandId.Maximize] = "Ctrl+Alt+Enter",
            [WindowCommandId.Center] = "Ctrl+Alt+C",
            [WindowCommandId.CenterHalf] = "Ctrl+Alt+H",
            [WindowCommandId.CenterTwoThirds] = "Ctrl+Alt+B",
            [WindowCommandId.Restore] = "Ctrl+Alt+Backspace",
            [WindowCommandId.NextDisplay] = "Ctrl+Alt+Shift+Right",
            [WindowCommandId.PreviousDisplay] = "Ctrl+Alt+Shift+Left",
        };

    public static IReadOnlyDictionary<WindowCommandId, string> Spectacle { get; } =
        new Dictionary<WindowCommandId, string>
        {
            [WindowCommandId.LeftHalf] = "Win+Alt+Left",
            [WindowCommandId.RightHalf] = "Win+Alt+Right",
            [WindowCommandId.TopHalf] = "Win+Alt+Up",
            [WindowCommandId.BottomHalf] = "Win+Alt+Down",
            [WindowCommandId.TopLeftQuarter] = "Ctrl+Win+Left",
            [WindowCommandId.TopRightQuarter] = "Ctrl+Win+Right",
            [WindowCommandId.BottomLeftQuarter] = "Ctrl+Win+Shift+Left",
            [WindowCommandId.BottomRightQuarter] = "Ctrl+Win+Shift+Right",
            [WindowCommandId.Maximize] = "Win+Alt+F",
            [WindowCommandId.Center] = "Win+Alt+C",
            [WindowCommandId.MakeLarger] = "Ctrl+Alt+Shift+Right",
            [WindowCommandId.MakeSmaller] = "Ctrl+Alt+Shift+Left",
            [WindowCommandId.Restore] = "Win+Alt+Z",
            [WindowCommandId.NextDisplay] = "Ctrl+Alt+Win+Right",
            [WindowCommandId.PreviousDisplay] = "Ctrl+Alt+Win+Left",
            [WindowCommandId.ToggleFullscreen] = "Win+Alt+Enter",
        };

    public static IReadOnlyDictionary<WindowShortcutPreset, IReadOnlyDictionary<WindowCommandId, string>> All { get; } =
        new Dictionary<WindowShortcutPreset, IReadOnlyDictionary<WindowCommandId, string>>
        {
            [WindowShortcutPreset.FancyZones] = FancyZones,
            [WindowShortcutPreset.Rectangle] = Rectangle,
            [WindowShortcutPreset.Magnet] = Magnet,
            [WindowShortcutPreset.Spectacle] = Spectacle,
        };

    public static IReadOnlyDictionary<WindowCommandId, string> GetPreset(WindowShortcutPreset preset) =>
        preset switch
        {
            WindowShortcutPreset.FancyZones => FancyZones,
            WindowShortcutPreset.Rectangle => Rectangle,
            WindowShortcutPreset.Magnet => Magnet,
            WindowShortcutPreset.Spectacle => Spectacle,
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
        };

    /// <summary>Returns a preset keyed by canonical command entry ID (<c>window:&lt;slug&gt;</c>).</summary>
    public static IReadOnlyDictionary<string, string> GetPresetByEntryId(WindowShortcutPreset preset) =>
        GetPreset(preset).ToDictionary(
            kv => WindowCommandCatalog.Get(kv.Key).EntryId,
            kv => kv.Value,
            StringComparer.OrdinalIgnoreCase);
}
