using System.Diagnostics;
using System.Runtime.InteropServices;
using Winstinct.Core.MenuSearch;
using Winstinct.Native;
using Winstinct.Services;

namespace Winstinct.Features.MenuSearch;

/// <summary>Outcome of crawling a target window's classic Win32 menu bar.</summary>
public sealed record MenuCrawlResult(
    IntPtr TargetHwnd,
    string AppName,
    string WindowTitle,
    string ProcessName,
    bool HasTargetWindow,
    bool IsExcluded,
    bool HasMenuBar,
    bool TimedOut,
    IReadOnlyList<MenuItemRecord> Items);

/// <summary>
/// Safely crawls a target window's classic Win32 menu hierarchy (<c>GetMenu</c>, <c>GetMenuItemCount</c>,
/// <c>GetMenuString</c>, <c>GetMenuState</c>, <c>GetSubMenu</c>) with cycle protection, a max depth of 6,
/// and an 800ms time budget, then normalizes and deduplicates items through <see cref="MenuSearchEngine"/>.
/// </summary>
public static class Win32MenuCrawler
{
    public const int MaxDepth = 6;
    public const int TimeBudgetMs = 800;
    private const int MaxItemsPerMenu = 256;
    private const int MaxTotalNodes = 2500;

    private const uint MF_GRAYED = 0x00000001;
    private const uint MF_DISABLED = 0x00000002;
    private const uint MF_POPUP = 0x00000010;
    private const uint MF_BYPOSITION = 0x00000400;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint GA_ROOT = 2;
    private const int GWL_STYLE = -16;
    private const long WS_CHILD = 0x40000000;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int SW_RESTORE = 9;

    /// <summary>Crawls <paramref name="targetHwnd"/>'s Win32 menu bar and returns deduplicated menu items.</summary>
    public static IReadOnlyList<MenuItemRecord> Crawl(IntPtr targetHwnd, bool includeDisabled = false) =>
        CrawlWithMetadata(targetHwnd, excludedApps: null, includeDisabled).Items;

    /// <summary>
    /// Crawls <paramref name="targetHwnd"/>'s Win32 menu bar and returns rich diagnostic metadata
    /// alongside flattened, deduplicated <see cref="MenuItemRecord"/> items.
    /// </summary>
    public static MenuCrawlResult CrawlWithMetadata(
        IntPtr targetHwnd,
        IEnumerable<string>? excludedApps = null,
        bool includeDisabled = false)
    {
        var resolvedHwnd = ResolveTopLevelWindow(targetHwnd);
        if (resolvedHwnd == IntPtr.Zero)
        {
            return new MenuCrawlResult(
                IntPtr.Zero,
                AppName: string.Empty,
                WindowTitle: string.Empty,
                ProcessName: string.Empty,
                HasTargetWindow: false,
                IsExcluded: false,
                HasMenuBar: false,
                TimedOut: false,
                Items: []);
        }

        var windowTitle = ReadWindowTitle(resolvedHwnd);
        var processName = ResolveProcessName(resolvedHwnd);
        var appName = !string.IsNullOrWhiteSpace(processName)
            ? processName
            : (!string.IsNullOrWhiteSpace(windowTitle) ? windowTitle : L.T("Active App", "当前应用"));

        var combinedExclusions = BuildExclusionList(excludedApps);
        if (MenuSearchEngine.IsAppExcluded(processName, combinedExclusions))
        {
            return new MenuCrawlResult(
                resolvedHwnd,
                appName,
                windowTitle,
                processName,
                HasTargetWindow: true,
                IsExcluded: true,
                HasMenuBar: false,
                TimedOut: false,
                Items: []);
        }

        // Guard against child windows where GetMenu returns a control ID instead of an HMENU.
        var style = GetWindowLongPtr(resolvedHwnd, GWL_STYLE).ToInt64();
        if ((style & WS_CHILD) != 0)
        {
            return new MenuCrawlResult(
                resolvedHwnd,
                appName,
                windowTitle,
                processName,
                HasTargetWindow: true,
                IsExcluded: false,
                HasMenuBar: false,
                TimedOut: false,
                Items: []);
        }

        var rootMenu = GetMenu(resolvedHwnd);
        if (rootMenu == IntPtr.Zero)
        {
            return new MenuCrawlResult(
                resolvedHwnd,
                appName,
                windowTitle,
                processName,
                HasTargetWindow: true,
                IsExcluded: false,
                HasMenuBar: false,
                TimedOut: false,
                Items: []);
        }

        var budget = Stopwatch.StartNew();
        var visited = new HashSet<IntPtr> { rootMenu };
        var buffer = new char[512];
        var state = new CrawlState(budget, visited, buffer);

        var roots = CrawlMenuLevel(rootMenu, depth: 0, state);
        var flattened = MenuSearchEngine.Flatten(roots, includeDisabled);
        var deduplicated = MenuSearchEngine.Deduplicate(flattened);

        return new MenuCrawlResult(
            resolvedHwnd,
            appName,
            windowTitle,
            processName,
            HasTargetWindow: true,
            IsExcluded: false,
            HasMenuBar: true,
            TimedOut: state.TimedOut,
            Items: deduplicated);
    }

    /// <summary>
    /// Restores focus to <paramref name="targetHwnd"/> and posts <c>WM_COMMAND</c> for <paramref name="item"/>.
    /// </summary>
    public static bool InvokeMenuItem(IntPtr targetHwnd, MenuItemRecord item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var resolvedHwnd = ResolveTopLevelWindow(targetHwnd);
        if (resolvedHwnd == IntPtr.Zero || !item.IsEnabled)
        {
            return false;
        }

        if (!TryExtractCommandId(item.RuntimeToken, out var menuItemId) || menuItemId == 0)
        {
            return false;
        }

        try
        {
            if (IsIconic(resolvedHwnd))
            {
                _ = Win32.ShowWindow(resolvedHwnd, SW_RESTORE);
            }

            _ = Win32.AllowSetForegroundWindow(-1);
            _ = Win32.SetForegroundWindow(resolvedHwnd);
            return Win32.PostMessage(resolvedHwnd, Win32.WM_COMMAND, (IntPtr)(nuint)menuItemId, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Log.Write($"menu-search InvokeMenuItem failed: {ex.Message}");
            return false;
        }
    }

    private static List<MenuTreeNode> CrawlMenuLevel(IntPtr hMenu, int depth, CrawlState state)
    {
        var nodes = new List<MenuTreeNode>();
        if (hMenu == IntPtr.Zero || depth >= MaxDepth || state.ShouldStop())
        {
            return nodes;
        }

        var count = GetMenuItemCount(hMenu);
        if (count <= 0) return nodes;

        var cappedCount = Math.Min(count, MaxItemsPerMenu);
        for (var i = 0; i < cappedCount; i++)
        {
            if (state.ShouldStop()) break;

            var menuState = GetMenuState(hMenu, (uint)i, MF_BYPOSITION);
            if (menuState == uint.MaxValue) continue;

            var subMenu = GetSubMenu(hMenu, i);
            var isPopup = subMenu != IntPtr.Zero || (menuState & MF_POPUP) != 0;

            // For popup items, GetMenuState stores the submenu item count in the high byte,
            // so only test MF_SEPARATOR (0x0800) on non-popup items.
            if (!isPopup && (menuState & MF_SEPARATOR) != 0)
            {
                continue;
            }

            var len = GetMenuString(hMenu, (uint)i, state.StringBuffer, state.StringBuffer.Length, MF_BYPOSITION);
            if (len <= 0) continue;

            var rawTitle = new string(state.StringBuffer, 0, len);
            if (string.IsNullOrWhiteSpace(rawTitle)) continue;

            var isEnabled = (menuState & (MF_GRAYED | MF_DISABLED)) == 0;
            state.VisitedNodes++;

            if (subMenu != IntPtr.Zero)
            {
                if (depth + 1 >= MaxDepth) continue;
                if (!state.ActiveHandles.Add(subMenu)) continue;

                List<MenuTreeNode> children;
                try
                {
                    children = CrawlMenuLevel(subMenu, depth + 1, state);
                }
                finally
                {
                    state.ActiveHandles.Remove(subMenu);
                }

                if (children.Count > 0)
                {
                    nodes.Add(new MenuTreeNode(
                        Title: rawTitle,
                        Shortcut: null,
                        IsEnabled: isEnabled,
                        IsSeparator: false,
                        RuntimeToken: null,
                        Children: children));
                }
            }
            else if (!isPopup)
            {
                var cmdId = GetMenuItemID(hMenu, i);
                if (cmdId == 0 || cmdId == uint.MaxValue) continue;

                nodes.Add(new MenuTreeNode(
                    Title: rawTitle,
                    Shortcut: null,
                    IsEnabled: isEnabled,
                    IsSeparator: false,
                    RuntimeToken: cmdId,
                    Children: null));
            }
        }

        return nodes;
    }

    private static IEnumerable<string> BuildExclusionList(IEnumerable<string>? userExcluded)
    {
        if (userExcluded is null) return MenuSearchEngine.DefaultExcludedApps;
        return MenuSearchEngine.DefaultExcludedApps.Concat(userExcluded);
    }

    private static IntPtr ResolveTopLevelWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return IntPtr.Zero;
        var root = GetAncestor(hwnd, GA_ROOT);
        return root != IntPtr.Zero && IsWindow(root) ? root : hwnd;
    }

    private static bool TryExtractCommandId(object? token, out uint commandId)
    {
        switch (token)
        {
            case uint u:
                commandId = u;
                return true;
            case int i when i > 0:
                commandId = (uint)i;
                return true;
            case ushort us:
                commandId = us;
                return true;
            case nint ni when ni > 0 && ni <= uint.MaxValue:
                commandId = (uint)ni;
                return true;
            case nuint nui when nui > 0 && nui <= uint.MaxValue:
                commandId = (uint)nui;
                return true;
            default:
                commandId = 0;
                return false;
        }
    }

    private static string ReadWindowTitle(IntPtr hwnd)
    {
        var len = GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var buffer = new char[Math.Min(len + 1, 512)];
        var read = GetWindowText(hwnd, buffer, buffer.Length);
        return read > 0 ? new string(buffer, 0, read).Trim() : string.Empty;
    }

    private static string ResolveProcessName(IntPtr hwnd)
    {
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return string.Empty;

        var hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, bInheritHandle: false, pid);
        if (hProcess != IntPtr.Zero)
        {
            try
            {
                var pathBuffer = new char[1024];
                var size = (uint)pathBuffer.Length;
                if (QueryFullProcessImageName(hProcess, 0, pathBuffer, ref size) && size > 0)
                {
                    var fullPath = new string(pathBuffer, 0, (int)size);
                    return Path.GetFileNameWithoutExtension(fullPath);
                }
            }
            finally
            {
                _ = CloseHandle(hProcess);
            }
        }

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private sealed class CrawlState(Stopwatch stopwatch, HashSet<IntPtr> activeHandles, char[] stringBuffer)
    {
        public Stopwatch Stopwatch { get; } = stopwatch;
        public HashSet<IntPtr> ActiveHandles { get; } = activeHandles;
        public char[] StringBuffer { get; } = stringBuffer;
        public int VisitedNodes { get; set; }
        public bool TimedOut { get; private set; }

        public bool ShouldStop()
        {
            if (VisitedNodes >= MaxTotalNodes)
            {
                TimedOut = true;
                return true;
            }
            if (Stopwatch.ElapsedMilliseconds >= TimeBudgetMs)
            {
                TimedOut = true;
                return true;
            }
            return false;
        }
    }

    // MARK: - Win32 Interop

    [DllImport("user32.dll")]
    private static extern IntPtr GetMenu(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetMenuItemCount(IntPtr hMenu);

    [DllImport("user32.dll", EntryPoint = "GetMenuStringW", CharSet = CharSet.Unicode)]
    private static extern int GetMenuString(
        IntPtr hMenu,
        uint uIDItem,
        [Out] char[] lpString,
        int cchMax,
        uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetMenuState(IntPtr hMenu, uint uId, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSubMenu(IntPtr hMenu, int nPos);

    [DllImport("user32.dll")]
    private static extern uint GetMenuItemID(IntPtr hMenu, int nPos);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
