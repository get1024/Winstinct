using Avalonia.Threading;
using Spotright.Core.Search;
using Spotright.Core.WindowManagement;
using Spotright.Launcher;
using Spotright.Palette;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.WindowManagement;

/// <summary>
/// Palette screen for <c>CommandId.SwitchWindows</c> and <c>CommandId.SwitchWindowsBackwards</c>.
/// Ranks open windows via <see cref="WindowSwitchOrder.FilterAndOrder"/>, renders native app icons
/// through <see cref="CustomRow.ImagePath"/>, and positions the initial MRU target (previous window
/// for forward switching, or last window for backwards switching) at selection index 0 so pressing
/// Enter switches immediately.
/// </summary>
public sealed class WindowSwitcherScreen : IPaletteScreen
{
    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly bool _backwards;

    private IReadOnlyList<WindowInfo> _snapshot = [];
    private string _query = string.Empty;
    private bool _needsRefresh = true;
    private long _currentWindowHandle;
    private long _previousWindowHandle;

    public WindowSwitcherScreen(AppCore core, IPaletteHost host, bool backwards = false)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
        _backwards = backwards;
    }

    public string Placeholder => L.SwitchWindowsPlaceholder;
    public bool IsRoot => false;
    public string? EmptyMessage => L.T("No matching windows", "未找到匹配的窗口");
    public string? TabHintText => L.T("Refresh", "刷新");
    public Action? TabHintAction => RefreshWindows;
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged;

    public void Update(string query)
    {
        _query = query ?? string.Empty;
        if (_needsRefresh)
        {
            ReloadSnapshot();
        }
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: WindowInfo } => L.T("Switch to Window", "切换到窗口"),
        MessageRow { ActionTitle: { } title } => title,
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: WindowInfo window }:
                SwitchTo(window);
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
            return [new MenuItem(title, "\uE72C", perform) { Shortcut = new Chord(VirtualKey.Enter) }];
        }

        if (row is not CustomRow { Tag: WindowInfo window })
        {
            return [];
        }

        return
        [
            new MenuItem(L.T("Switch to Window", "切换到窗口"), "\uE7C4", () => SwitchTo(window))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new MenuItem(L.T("Minimize", "最小化"), "\uE921", () => Minimize(window))
            {
                Shortcut = new Chord(VirtualKey.M, Control: true, Shift: true),
            },
            new MenuItem(L.T("Refresh Window List", "刷新窗口列表"), "\uE72C", RefreshWindows)
            {
                Shortcut = new Chord(VirtualKey.R, Control: true),
                StartsSection = true,
            },
            new MenuItem(L.T("Close Window", "关闭窗口"), "\uE711", () => Close(window))
            {
                Shortcut = new Chord(VirtualKey.Q, Control: true, Shift: true),
                IsDestructive = true,
                StartsSection = true,
            },
        ];
    }

    public void Deactivate()
    {
        _needsRefresh = true;
    }

    private void ReloadSnapshot()
    {
        _snapshot = Win32WindowController.EnumerateWindows(excludeSpotright: true);
        _needsRefresh = false;

        var baseOrder = WindowSwitchOrder.FilterAndOrder(_snapshot, null, _core.Settings.SearchSensitivity);
        _currentWindowHandle = baseOrder.Count >= 1 ? baseOrder[0].Handle : 0;
        _previousWindowHandle = baseOrder.Count >= 2 ? baseOrder[1].Handle : 0;
    }

    private void RefreshWindows()
    {
        _needsRefresh = true;
        ReloadSnapshot();
        Rows = BuildRows(_query);
        _host.Rerender();
    }

    private List<Row> BuildRows(string query)
    {
        var trimmed = query.Trim();
        var ordered = WindowSwitchOrder.FilterAndOrder(_snapshot, trimmed, _core.Settings.SearchSensitivity);

        if (ordered.Count == 0)
        {
            if (trimmed.Length == 0)
            {
                return
                [
                    new MessageRow(
                        L.T("No open windows found", "未检测到已打开的窗口"),
                        L.T("Refresh", "刷新"),
                        RefreshWindows),
                ];
            }

            return [];
        }

        IReadOnlyList<WindowInfo> displayOrder = ordered;
        if (trimmed.Length == 0 && ordered.Count >= 2)
        {
            // Position the initial target at index 0 so pressing Enter immediately switches to
            // index 1 (previous window) for forward switching, or the last window for backwards switching.
            var rotated = new List<WindowInfo>(ordered.Count);
            if (_backwards)
            {
                for (var i = ordered.Count - 1; i >= 0; i--)
                {
                    rotated.Add(ordered[i]);
                }
            }
            else
            {
                for (var i = 1; i < ordered.Count; i++)
                {
                    rotated.Add(ordered[i]);
                }
                rotated.Add(ordered[0]);
            }
            displayOrder = rotated;
        }

        var headerTitle = trimmed.Length == 0
            ? (_backwards
                ? L.T($"Open Windows · Reverse ({displayOrder.Count})", $"已打开窗口 · 反向 ({displayOrder.Count})")
                : L.T($"Open Windows ({displayOrder.Count})", $"已打开窗口 ({displayOrder.Count})"))
            : L.Results;

        var rows = new List<Row>(displayOrder.Count + 1)
        {
            new HeaderRow(headerTitle, IsFirst: true),
        };

        foreach (var w in displayOrder)
        {
            var processLabel = FormatProcessLabel(w);
            string? trailing = null;
            if (w.IsMinimized)
            {
                trailing = L.T("Minimized", "已最小化");
            }
            else if (trimmed.Length == 0 && w.Handle == _currentWindowHandle && displayOrder.Count >= 2)
            {
                trailing = L.T("Current", "当前");
            }
            else if (trimmed.Length == 0 && !_backwards && w.Handle == _previousWindowHandle)
            {
                trailing = L.T("Previous", "上一个");
            }

            rows.Add(new CustomRow(
                Id: "win:" + w.Handle,
                Title: w.Title,
                Subtitle: processLabel,
                Trailing: trailing,
                Glyph: "\uE737",
                Tint: IconTint.Cyan,
                ImagePath: w.ExecutablePath,
                Tag: w));
        }

        return rows;
    }

    private void SwitchTo(WindowInfo window)
    {
        _host.Dismiss();
        Win32WindowController.ActivateWindow(window.Handle);
    }

    private void Minimize(WindowInfo window)
    {
        if (Win32WindowController.MinimizeWindow(window.Handle))
        {
            _host.ShowNotice(L.T($"Minimized \"{window.Title}\"", $"已最小化“{window.Title}”"));
            _needsRefresh = true;
            _host.Rerender();
        }
        else
        {
            _host.ShowNotice(L.T("Could not minimize window", "无法最小化该窗口"), isError: true);
        }
    }

    private void Close(WindowInfo window)
    {
        if (Win32WindowController.CloseWindow(window.Handle))
        {
            _host.ShowNotice(L.T($"Closing \"{window.Title}\"", $"正在关闭“{window.Title}”"));
            // Immediately remove from snapshot and perform a short follow-up sync once the app finishes closing.
            _snapshot = _snapshot.Where(w => w.Handle != window.Handle).ToList();
            Rows = BuildRows(_query);
            _host.Rerender();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (_needsRefresh) return;
                ReloadSnapshot();
                Rows = BuildRows(_query);
                RowsChanged?.Invoke();
            };
            timer.Start();
        }
        else
        {
            _host.ShowNotice(L.T("Could not close window", "无法关闭该窗口"), isError: true);
        }
    }

    private static string? FormatProcessLabel(WindowInfo window)
    {
        var clean = EntryNaming.StrippingExecutableExtension(window.ProcessName?.Trim() ?? string.Empty);
        if (clean.Length > 0) return clean;
        if (!string.IsNullOrWhiteSpace(window.ExecutablePath))
        {
            var stem = EntryNaming.StrippingExecutableExtension(Path.GetFileName(window.ExecutablePath.Trim()));
            if (stem.Length > 0) return stem;
        }
        return null;
    }
}
