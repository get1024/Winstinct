using Avalonia.Threading;
using Winstinct.Core.MenuSearch;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.MenuSearch;

/// <summary>
/// Palette screen for searching and invoking menu bar commands of the previously active Windows application.
/// Displays breadcrumb paths (for example, <c>File → Export → PDF</c>) and keyboard shortcuts in trailing text,
/// with graceful notices for excluded apps or modern borderless apps without a classic Win32 menu bar.
/// </summary>
public sealed class MenuSearchScreen : IPaletteScreen
{
    private const int SearchResultLimit = 100;

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly IntPtr _targetHwnd;

    private string _query = string.Empty;
    private int _crawlGeneration;
    private bool _isCrawling;
    private MenuCrawlResult? _crawlResult;

    public string Placeholder => L.SearchMenuItemsPlaceholder;
    public bool IsRoot { get; init; }
    public string? EmptyMessage => L.T("No matching menu items", "未找到匹配的菜单项");
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged;

    public MenuSearchScreen(AppCore core, IPaletteHost host, IntPtr targetHwnd)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        _core = core;
        _host = host;
        _targetHwnd = targetHwnd;

        StartCrawl();
    }

    public void Update(string query)
    {
        _query = query ?? string.Empty;
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: MenuItemRecord } => L.RunCommand,
        MessageRow { ActionTitle: { } title } => title,
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: MenuItemRecord item }:
                InvokeItem(item);
                break;
            case MessageRow { Perform: { } perform }:
                perform();
                break;
        }
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        if (row is MessageRow { Perform: { } perform, ActionTitle: { } title })
        {
            return
            [
                new MenuItem(title, "\uE72C", perform) { Shortcut = new Chord(VirtualKey.Enter) },
            ];
        }

        if (row is not CustomRow { Tag: MenuItemRecord item })
        {
            return [];
        }

        return
        [
            new MenuItem(L.RunCommand, "\uE768", () => InvokeItem(item))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new MenuItem(L.T("Copy Menu Path", "复制菜单路径"), "\uE8C8", () => CopyMenuPath(item))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            },
            new MenuItem(L.T("Refresh Menus", "刷新菜单列表"), "\uE72C", StartCrawl)
            {
                Shortcut = new Chord(VirtualKey.R, Control: true),
                StartsSection = true,
            },
        ];
    }

    public void Deactivate()
    {
        Interlocked.Increment(ref _crawlGeneration);
    }

    private void StartCrawl()
    {
        if (!_core.Settings.MenuSearch.Enabled)
        {
            _isCrawling = false;
            _crawlResult = null;
            Rows = BuildRows(_query);
            RowsChanged?.Invoke();
            return;
        }

        var generation = Interlocked.Increment(ref _crawlGeneration);
        _isCrawling = true;
        var excludedSnapshot = _core.Settings.MenuSearch.ExcludedApps.ToArray();

        _ = Task.Run(() =>
        {
            MenuCrawlResult result;
            try
            {
                result = Win32MenuCrawler.CrawlWithMetadata(_targetHwnd, excludedSnapshot, includeDisabled: false);
            }
            catch (Exception ex)
            {
                Log.Write($"menu-search crawl failed: {ex.Message}");
                result = new MenuCrawlResult(
                    _targetHwnd,
                    AppName: string.Empty,
                    WindowTitle: string.Empty,
                    ProcessName: string.Empty,
                    HasTargetWindow: _targetHwnd != IntPtr.Zero,
                    IsExcluded: false,
                    HasMenuBar: false,
                    TimedOut: false,
                    Items: []);
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (generation != Volatile.Read(ref _crawlGeneration)) return;
                _isCrawling = false;
                _crawlResult = result;
                Rows = BuildRows(_query);
                RowsChanged?.Invoke();
            });
        });
    }

    private List<Row> BuildRows(string query)
    {
        if (!_core.Settings.MenuSearch.Enabled)
        {
            return
            [
                new MessageRow(
                    L.T("Menu Search is disabled in Winstinct Settings.", "应用菜单搜索已在 Winstinct 设置中禁用。"),
                    L.WinstinctSettings,
                    () => _host.OpenSettings("system-actions")),
            ];
        }

        if (_crawlResult is null)
        {
            return _isCrawling
                ? [new MessageRow(L.T("Scanning active application menus…", "正在扫描当前应用菜单…"), null, null)]
                : [];
        }

        var crawl = _crawlResult;
        if (!crawl.HasTargetWindow)
        {
            return
            [
                new MessageRow(
                    L.T("No active application window was detected. Focus an app window and open Menu Search again.",
                        "未检测到活动的应用窗口。请先切换到目标应用窗口，再打开应用菜单搜索。"),
                    null,
                    null),
            ];
        }

        if (crawl.IsExcluded)
        {
            return
            [
                new MessageRow(
                    L.T($"Menu Search is excluded for {crawl.AppName} for privacy and stability.",
                        $"出于隐私与稳定性考虑，已排除对 {crawl.AppName} 的菜单搜索。"),
                    L.WinstinctSettings,
                    () => _host.OpenSettings("system-actions")),
            ];
        }

        if (!crawl.HasMenuBar || crawl.Items.Count == 0)
        {
            return
            [
                new MessageRow(
                    L.T($"{crawl.AppName} does not expose a classic Win32 menu bar (common in modern borderless, UWP, or web-based apps).",
                        $"{crawl.AppName} 未提供传统 Win32 菜单栏（现代无边框、UWP 或 Web 内核应用常见此情况）。"),
                    L.T("Retry Scan", "重新扫描"),
                    StartCrawl),
            ];
        }

        var matches = MenuSearchEngine.Search(
            crawl.Items,
            query,
            _core.Settings.SearchSensitivity,
            limit: SearchResultLimit,
            includeDisabled: false);

        if (matches.Count == 0)
        {
            return [];
        }

        var headerText = string.IsNullOrWhiteSpace(query)
            ? L.T($"{crawl.AppName} · {crawl.Items.Count} Menu Items", $"{crawl.AppName} · {crawl.Items.Count} 个菜单项")
            : L.T($"{crawl.AppName} · {matches.Count} Results", $"{crawl.AppName} · {matches.Count} 条结果");

        var rows = new List<Row>(matches.Count + 1)
        {
            new HeaderRow(headerText, IsFirst: true),
        };

        for (var i = 0; i < matches.Count; i++)
        {
            var item = matches[i];
            var breadcrumb = item.FullPath;
            var subtitle = string.Equals(breadcrumb, item.Title, StringComparison.Ordinal) ? null : breadcrumb;

            rows.Add(new CustomRow(
                Id: $"{item.Id}#{i}",
                Title: item.Title,
                Subtitle: subtitle,
                Trailing: item.Shortcut,
                Glyph: "\uE700",
                Tint: IconTint.Blue,
                Tag: item));
        }

        return rows;
    }

    private void InvokeItem(MenuItemRecord item)
    {
        var hwnd = _crawlResult?.TargetHwnd ?? _targetHwnd;
        _host.Dismiss();

        if (!Win32MenuCrawler.InvokeMenuItem(hwnd, item))
        {
            if (_core.ShowHud is { } showHud)
            {
                showHud("\uE783", item.Title, L.T("Could not invoke menu item", "无法执行该菜单项"));
            }
        }
    }

    private void CopyMenuPath(MenuItemRecord item)
    {
        try
        {
            FileEffects.CopyText(item.FullPath);
            _host.ShowNotice(L.Copied);
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }
}
