using Winstinct.Core.Search;
using Winstinct.Core.WindowManagement;

namespace Winstinct.Core.Tests.WindowManagement;

public class WindowSwitchOrderTests
{
    private static WindowInfo Win(
        long handle,
        string title,
        string processName = "app",
        int zOrder = 0,
        bool minimized = false,
        bool cloaked = false,
        bool tool = false,
        bool visible = true,
        string? exePath = null) =>
        new(
            Handle: handle,
            Title: title,
            ProcessName: processName,
            ExecutablePath: exePath,
            ProcessId: (int)(1000 + handle),
            IsMinimized: minimized,
            IsCloaked: cloaked,
            IsToolWindow: tool,
            IsVisible: visible,
            ZOrder: zOrder,
            Bounds: new WindowRect(0, 0, 800, 600));

    [Fact]
    public void ExcludesCloakedInvisibleToolAndEmptyTitleWindows()
    {
        var windows = new[]
        {
            Win(1, "Valid Window", "notepad", zOrder: 0),
            Win(2, "Cloaked UWP Window", "Settings", zOrder: 1, cloaked: true),
            Win(3, "Hidden Window", "background", zOrder: 2, visible: false),
            Win(4, "Floating Tool Palette", "tool", zOrder: 3, tool: true),
            Win(5, "", "shell", zOrder: 4),
            Win(6, "   ", "shell", zOrder: 5),
        };

        var result = WindowSwitchOrder.FilterAndOrder(windows, string.Empty, SearchSensitivity.Medium);
        Assert.Single(result);
        Assert.Equal(1, result[0].Handle);
    }

    [Fact]
    public void EmptyQueryPreservesMruZOrderWithMinimizedWindowsSortedLast()
    {
        var windows = new[]
        {
            Win(10, "Older Active", "code", zOrder: 5, minimized: false),
            Win(20, "Topmost Minimized", "msedge", zOrder: 0, minimized: true),
            Win(30, "Most Recent Active", "WindowsTerminal", zOrder: 1, minimized: false),
            Win(40, "Older Minimized", "notepad", zOrder: 3, minimized: true),
            Win(50, "Second Active", "explorer", zOrder: 2, minimized: false),
        };

        var ordered = WindowSwitchOrder.FilterAndOrder(windows, "   ", SearchSensitivity.Medium);
        Assert.Equal([30L, 50L, 10L, 20L, 40L], ordered.Select(w => w.Handle).ToArray());
    }

    [Fact]
    public void FilteredQueryRanksViaLauncherOrderAcrossTitleProcessExeAndChinesePinyin()
    {
        var windows = new[]
        {
            Win(1, "README.md - Winstinct", "Code.exe", zOrder: 2, exePath: @"C:\Users\Dev\VSCode\Code.exe"),
            Win(2, "Winstinct", "Winstinct.exe", zOrder: 4),
            Win(3, "微信", "WeChat.exe", zOrder: 1),
            Win(4, "PowerShell", "TerminalHost.exe", zOrder: 0, exePath: @"C:\Apps\alacritty.exe"),
            Win(5, "Notes - Visual Studio Code", "Code.exe", zOrder: 0, minimized: true),
            Win(6, "TODO.md - Winstinct", "Code.exe", zOrder: 0, minimized: true),
        };

        // Exact title wins over partial title even with higher ZOrder.
        var winstinct = WindowSwitchOrder.FilterAndOrder(windows, "winstinct", SearchSensitivity.Medium);
        Assert.Equal(2, winstinct[0].Handle);
        Assert.Contains(winstinct, w => w.Handle == 1);

        // LauncherOrder.Ranked: title+subtitle match (#5) ranks first; among equal subtitle-only matches, active (#1) beats minimized (#6).
        var code = WindowSwitchOrder.FilterAndOrder(windows, "code", SearchSensitivity.Medium);
        Assert.Equal([5L, 1L, 6L], code.Select(w => w.Handle).ToArray());

        // Executable filename keyword match ("alacritty" from alacritty.exe).
        var exeMatch = WindowSwitchOrder.FilterAndOrder(windows, "alacritty", SearchSensitivity.Medium);
        Assert.Single(exeMatch);
        Assert.Equal(4, exeMatch[0].Handle);

        // Chinese direct match and Pinyin match.
        var zh = WindowSwitchOrder.FilterAndOrder(windows, "微信", SearchSensitivity.Medium);
        Assert.Single(zh);
        Assert.Equal(3, zh[0].Handle);

        var pinyin = WindowSwitchOrder.FilterAndOrder(windows, "weixin", SearchSensitivity.Medium);
        Assert.Single(pinyin);
        Assert.Equal(3, pinyin[0].Handle);
    }

    [Fact]
    public void TieBreakingAndLimitRespectMruOrderAndSensitivity()
    {
        var windows = new[]
        {
            Win(1, "Tab A - Browser", "chrome", zOrder: 10),
            Win(2, "Tab B - Browser", "chrome", zOrder: 2),
            Win(3, "Tab C - Browser", "chrome", zOrder: 6),
            Win(4, "Tab D - Browser", "chrome", zOrder: 1, minimized: true),
        };

        // All 4 match subtitle "chrome" identically -> MRU active first, minimized last.
        var ranked = WindowSwitchOrder.FilterAndOrder(windows, "chrome", SearchSensitivity.Medium);
        Assert.Equal([2L, 3L, 1L, 4L], ranked.Select(w => w.Handle).ToArray());

        // Limit caps returned count cleanly.
        var limited = WindowSwitchOrder.FilterAndOrder(windows, "chrome", SearchSensitivity.Medium, limit: 2);
        Assert.Equal([2L, 3L], limited.Select(w => w.Handle).ToArray());

        Assert.Empty(WindowSwitchOrder.FilterAndOrder(windows, "chrome", SearchSensitivity.Medium, limit: 0));
    }
}
