using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Winstinct.Core.Files;
using Winstinct.Core.Settings;
using Winstinct.Native;
using Winstinct.Services;
using Winstinct.UI;
using Winstinct.UI.LiquidGlass;
using Windows.System;
using Path = System.IO.Path;
using TrayIcon = Winstinct.Services.TrayIcon;

namespace Winstinct.Palette;

/// <summary>
/// The command palette: a borderless, transparent, always-on-top Liquid Glass window that owns
/// its exact 26px G2-continuous squircle frame and drop shadow. Toggles compact↔expanded anchored
/// at the top edge resolved once per summon, and dismisses when deactivated.
/// </summary>
public sealed partial class PaletteWindow : Window, IPaletteHost
{
    private enum MenuKind { Actions, App, Filter }

    private sealed record Frame(IPaletteScreen Screen, string Query, string? SelectedId);

    private readonly AppCore _core;
    private readonly IntPtr _hwnd;
    private readonly Win32.SubclassProc _subclass;
    private readonly HotKeyService _hotKeys;
    private readonly TrayIcon _tray;
    private readonly BehindWindowCapture _behindCapture = new();
    private readonly RowFactory _factory;
    private readonly EdgeDissolve _dissolve;
    private readonly Stack<Frame> _stack = new();
    private readonly DispatcherTimer _popToRootTimer;
    private readonly DispatcherTimer _noticeTimer;
    private readonly LauncherScreen _launcher;

    private IPaletteScreen _screen;
    private IReadOnlyList<Row> _rows = [];
    private List<int> _selectable = [];
    private int _selection = -1;
    private bool _isVisible;
    private bool _isShuttingDown;
    private bool _suppressDeactivateDismiss = false;
    private bool _forceExpanded;
    private bool _composing;
    private bool _compositionJustEnded;
    private bool _suppressTextChanged;
    private (PixelPoint TopLeft, double Scale, uint Dpi)? _anchor;
    private int _appliedHeight;
    private string? _hotKeyProblem;
    private PaletteTheme _theme = PaletteTheme.Dark;
    private DateTime _settingsStamp;
    private IntPtr _previousForegroundHwnd;
    private bool _noticeIsVolume;
    private bool _noticeIsError;
    private bool _noticeIsMuted;

    public IntPtr WindowHandle => _hwnd;
    public IntPtr PreviousForegroundHwnd => _previousForegroundHwnd;
    public PaletteTheme CurrentTheme => _theme;
    public bool IsShown => _isVisible;

    public string Query
    {
        get => SearchBox.Text ?? "";
        set
        {
            SearchBox.Text = value;
            SearchBox.CaretIndex = value.Length;
        }
    }

    /// <summary>Allows feature services (Clipboard monitor, MultiHotKeyService) to subscribe to Win32 messages on the palette HWND.</summary>
    public event Func<uint, IntPtr, IntPtr, bool>? NativeMessageReceived;

    // Menu state: one menu at a time.
    private MenuKind? _openMenu;
    private IReadOnlyList<MenuItem> _menuItems = [];
    private List<MenuItem> _menuVisible = [];
    private int _menuSelection;

    public PaletteWindow(AppCore core)
    {
        _core = core;
        InitializeComponent();

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) Icon = new WindowIcon(icoPath);

        _hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        _launcher = new LauncherScreen(core, this);
        _screen = _launcher;

        ConfigureWindow();
        GlassPanel.AttachCapture(_behindCapture);

        _factory = new RowFactory
        {
            Theme = () => _theme,
            Icons = core.Icons,
            RasterizationScale = CurrentScale,
            IsSelected = row => _selection >= 0 && _selection < _rows.Count && ReferenceEquals(_rows[_selection], row),
            Activate = row =>
            {
                SelectRow(row);
                _screen.Activate(row);
            },
            Select = SelectRow,
            OpenActions = _ => OpenMenu(MenuKind.Actions),
        };
        List.ItemTemplate = _factory;
        _dissolve = new EdgeDissolve(ListScroller, List, TopBannerHost);

        _popToRootTimer = new DispatcherTimer();
        _popToRootTimer.Tick += (_, _) =>
        {
            _popToRootTimer.Stop();
            PopToRoot();
        };
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            NoticePill.IsVisible = false;
        };

        WireEvents();

        _subclass = WindowProc;
        if (_hwnd != IntPtr.Zero)
        {
            Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
            _hotKeys = new HotKeyService(_hwnd);
            RegisterHotKey();
            _tray = new TrayIcon(_hwnd, "Winstinct");
        }
        else
        {
            _hotKeys = new HotKeyService(IntPtr.Zero);
            _tray = new TrayIcon(IntPtr.Zero, "Winstinct");
        }
        _settingsStamp = SettingsStamp();

        core.Index.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (_screen == _launcher) Refresh(keepSelection: true);
        });
        core.SettingsChanged += diff => Dispatcher.UIThread.Post(() => OnSettingsChanged(diff));
        ApplySettingsAppearance();
        _tray.SetVisible(core.Settings.ShowTrayIcon);
        SetScreen(_launcher, "");
        ApplyTheme();
    }

    // MARK: - Window

    private void ConfigureWindow()
    {
        // Disable OS DWM 8px rounding, NC drop shadow, and window border on our transparent HWND so
        // only the exact 26px G2 SkSL Liquid Glass squircle renders over the desktop with zero shadow band.
        if (_hwnd != IntPtr.Zero)
        {
            var noRound = Win32.DWMWCP_DONOTROUND;
            Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, sizeof(int));
            var noNc = Win32.DWMNCRP_DISABLED;
            Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_NCRENDERING_POLICY, ref noNc, sizeof(int));
            var noBorder = Win32.DWMWA_COLOR_NONE;
            Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
        }

        Deactivated += (_, _) =>
        {
            Log.Write($"deactivated visible={_isVisible}");
            if (_isVisible && !_suppressDeactivateDismiss) Dismiss();
        };
        Closing += (_, e) =>
        {
            if (_isShuttingDown) return;
            Log.Write("window closing intercepted");
            e.Cancel = true;
            Dismiss();
        };
    }

    private void WireEvents()
    {
        ActualThemeVariantChanged += (_, _) => ApplyTheme();

        // Clicking inside the transparent outer shadow gutter outside the visible glass card dismisses cleanly.
        OuterGutter.PointerPressed += (_, e) =>
        {
            var pt = e.GetPosition(PanelClip);
            var h = IsExpanded ? PaletteTheme.Size.PanelHeight : PaletteTheme.Size.HeaderHeight;
            if (pt.X < 0 || pt.Y < 0 || pt.X > PaletteTheme.Size.PanelWidth || pt.Y > h)
            {
                e.Handled = true;
                Dismiss();
            }
        };

        // Draggable header: drag empty header space to reposition the palette when enabled.
        Header.PointerPressed += (_, e) =>
        {
            if (!_core.Settings.Draggable || !e.GetCurrentPoint(Header).Properties.IsLeftButtonPressed) return;
            if (e.Source is Control c && IsInteractiveControl(c)) return;
            BeginMoveDrag(e);
        };

        AddHandler(InputElement.KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

        SearchBox.TextChanged += (_, _) => OnQueryChanged();
        BackButton.Click += (_, _) =>
        {
            if (!Pop()) Dismiss();
            FocusSearch();
        };
        PrimaryButton.Click += (_, _) => ActivateSelection();
        ActionsButton.Click += (_, _) => ToggleMenu(MenuKind.Actions);
        MenuButton.Click += (_, _) => ToggleMenu(MenuKind.App);
        FilterButton.Click += (_, _) => ToggleMenu(MenuKind.Filter);
        TabHint.Click += (_, _) =>
        {
            TabHop();
            FocusSearch();
        };
        MenuCatcher.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            CloseMenu();
        };
        MenuSearch.TextChanged += (_, _) => ApplyMenuFilter();
        MenuSearch.AddHandler(InputElement.KeyDownEvent, OnMenuKeyDown, RoutingStrategies.Tunnel);

        ListScroller.ScrollChanged += (_, _) =>
        {
            _dissolve.Refresh();
            InvalidateGlassOverlays();
        };
    }

    private void InvalidateGlassOverlays()
    {
        MenuCapsule.InvalidateVisual();
        ActionCapsule.InvalidateVisual();
        if (NoticePill.IsVisible) NoticePill.InvalidateVisual();
        if (MenuLayer.IsVisible) MenuPanel.InvalidateVisual();
    }

    /// <summary>The palette's frame belongs to this window alone; layout content never resizes it.</summary>
    private void ResolveAnchor()
    {
        Win32.GetCursorPos(out var cursor);
        var targetPoint = _core.Settings.FollowCursor ? cursor : new Win32.POINT { X = 0, Y = 0 };
        var monitor = Win32.MonitorFromPoint(targetPoint, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        Win32.GetMonitorInfo(monitor, ref info);
        var work = info.rcWork;
        var resolvedDpi = Win32.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi : 96u;
        var scale = resolvedDpi / 96.0;
        var width = (int)Math.Round(PaletteTheme.Size.PanelWidth * scale);
        var height = (int)Math.Round(PaletteTheme.Size.PanelHeight * scale);
        var left = work.Left + (work.Width - width) / 2;
        var top = work.Top + (int)((work.Height - height) / 2 - work.Height * PaletteTheme.Size.PanelRaiseFraction);
        _anchor = (new PixelPoint(left, Math.Max(work.Top, top)), scale, resolvedDpi);
        _appliedHeight = 0;
    }

    private bool IsExpanded =>
        _core.Settings.WindowMode == WindowMode.Expanded || _forceExpanded || _stack.Count > 0
        || _screen != _launcher || (SearchBox.Text?.Length ?? 0) > 0 || _openMenu is not null;

    /// <summary>Only the height changes, so the top edge never drifts on the compact↔expanded swap.</summary>
    private void ApplyFrame()
    {
        if (_anchor is not { } anchor) return;
        var expanded = IsExpanded;
        var panelDipH = expanded ? PaletteTheme.Size.PanelHeight : PaletteTheme.Size.HeaderHeight;
        var panelPxH = (int)Math.Round(panelDipH * anchor.Scale);
        if (panelPxH == _appliedHeight) return;
        _appliedHeight = panelPxH;

        var gutterDip = PaletteTheme.Size.ShadowGutter;
        var gutterPx = (int)Math.Round(gutterDip * anchor.Scale);
        var winDipW = PaletteTheme.Size.PanelWidth + gutterDip * 2;
        var winDipH = panelDipH + gutterDip * 2;
        var winPxW = (int)Math.Round(winDipW * anchor.Scale);
        var winPxH = (int)Math.Round(winDipH * anchor.Scale);
        var winX = anchor.TopLeft.X - gutterPx;
        var winY = anchor.TopLeft.Y - gutterPx;

        Log.Write($"frame {anchor.TopLeft.X},{anchor.TopLeft.Y} panel={PaletteTheme.Size.PanelWidth}x{panelDipH} win={winX},{winY} {winPxW}x{winPxH} scale={anchor.Scale}");

        Width = winDipW;
        Height = winDipH;
        Position = new PixelPoint(winX, winY);
        if (_hwnd != IntPtr.Zero)
        {
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, winX, winY, winPxW, winPxH, Win32.SWP_NOACTIVATE);
        }

        GlassPanel.PanelHeight = panelDipH;
        PanelClip.Height = panelDipH;
        var hasCustomBody = _screen.CustomBody is not null;
        ListScroller.IsVisible = expanded && !hasCustomBody;
        CustomBodyHost.IsVisible = expanded && hasCustomBody;
        TopBannerHost.IsVisible = expanded && !hasCustomBody && _screen.TopBanner is not null;
        Footer.IsVisible = expanded;
        GlassPanel.InvalidateVisual();
        InvalidateGlassOverlays();
    }

    public void Toggle(bool forceShow = false)
    {
        if (_isVisible && !forceShow) Dismiss();
        else Present();
    }

    private void Present()
    {
        Log.Write("present");
        ReloadSettingsIfChanged();
        _popToRootTimer.Stop();
        var wasVisible = _isVisible;
        if (!wasVisible)
        {
            var fg = Win32.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _hwnd) _previousForegroundHwnd = fg;
            ResolveAnchor();
            // Capture the live desktop directly behind the full expanded panel rect BEFORE showing the HWND (~1–2ms).
            if (_anchor is { } anchor)
            {
                var panelPxW = (int)Math.Round(PaletteTheme.Size.PanelWidth * anchor.Scale);
                var panelPxH = (int)Math.Round(PaletteTheme.Size.PanelHeight * anchor.Scale);
                _behindCapture.CaptureScreenRect(anchor.TopLeft.X, anchor.TopLeft.Y, panelPxW, panelPxH, anchor.Scale);
            }
        }
        if ((SearchBox.Text?.Length ?? 0) == 0) _forceExpanded = false;
        ApplyFrame();
        _isVisible = true;
        Show();
        Activate();
        if (_hwnd != IntPtr.Zero) Win32.SetForegroundWindow(_hwnd);
        FocusSearch(selectAll: true);
        GlassPanel.InvalidateVisual();
        InvalidateGlassOverlays();
        if (_hotKeyProblem is { } problem)
        {
            ShowNotice(problem, isError: true);
            _hotKeyProblem = null;
        }
    }

    public void Dismiss()
    {
        if (!_isVisible) return;
        Log.Write("dismiss");
        _isVisible = false;
        _noticeTimer.Stop();
        NoticePill.IsVisible = false;
        CloseMenu(restoreFocus: false);
        Hide();
        _anchor = null;
        _behindCapture.Clear();
        _core.Icons.PurgeTransient();
        // Pop to Root Search: an unfinished query survives a quick re-summon, then resets.
        var delay = _core.Settings.PopToRootSeconds;
        if (delay <= 0)
        {
            PopToRoot();
        }
        else
        {
            _popToRootTimer.Interval = TimeSpan.FromSeconds(delay);
            _popToRootTimer.Start();
        }
    }

    private void PopToRoot()
    {
        _stack.Clear();
        _forceExpanded = false;
        SetScreen(_launcher, "");
    }

    public void Shutdown()
    {
        _isShuttingDown = true;
        _hotKeys.Unregister();
        _tray.Dispose();
        _behindCapture.Dispose();
    }

    private IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint data)
    {
        switch (message)
        {
            case Win32.WM_GETMINMAXINFO:
                var info = Marshal.PtrToStructure<Win32.MINMAXINFO>(lParam);
                info.ptMinTrackSize.Y = 32;
                Marshal.StructureToPtr(info, lParam, false);
                return IntPtr.Zero;
            case Win32.WM_HOTKEY when HotKeyService.IsPaletteHotKey(wParam):
                Dispatcher.UIThread.Post(() => Toggle());
                return IntPtr.Zero;
            case Win32.WM_TRAY:
                var trayEvent = (int)(lParam.ToInt64() & 0xFFFF);
                if (trayEvent == Win32.WM_LBUTTONUP) Dispatcher.UIThread.Post(() => Toggle(forceShow: true));
                else if (trayEvent is Win32.WM_CONTEXTMENU or Win32.WM_RBUTTONUP) Dispatcher.UIThread.Post(ShowTrayMenu);
                return IntPtr.Zero;
            // CJK IME Day-1 Guard: track OS IME composition lifecycle directly from Win32 so arrow/Enter/Esc
            // keys are never hijacked while selecting Chinese/Japanese/Korean IME candidates.
            case Win32.WM_IME_STARTCOMPOSITION:
                _composing = true;
                Dispatcher.UIThread.Post(UpdatePrompt);
                break;
            case Win32.WM_IME_ENDCOMPOSITION:
                _composing = false;
                _compositionJustEnded = true;
                Dispatcher.UIThread.Post(() =>
                {
                    _compositionJustEnded = false;
                    UpdatePrompt();
                }, DispatcherPriority.Background);
                break;
        }
        if (NativeMessageReceived is { } nativeHandler)
        {
            foreach (Func<uint, IntPtr, IntPtr, bool> sub in nativeHandler.GetInvocationList())
            {
                if (sub(message, wParam, lParam)) return IntPtr.Zero;
            }
        }
        if (message == TrayIcon.TaskbarCreated && _core.Settings.ShowTrayIcon) _tray.Add();
        return Win32.DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void ShowTrayMenu()
    {
        var pendingUpdate = Features.Updates.UpdateService.LatestAvailable;
        var updateLabel = pendingUpdate is not null
            ? L.T($"Update to Winstinct v{pendingUpdate.Version}…", $"立即更新至 Winstinct v{pendingUpdate.Version}…")
            : L.CheckForUpdates + "…";

        var choice = _tray.ShowMenu(
        [
            (1, L.ShowWinstinct + "\t" + _core.Settings.Hotkey),
            (2, L.SearchFiles),
            (6, L.ClipboardHistory),
            (7, L.SearchEmoji),
            (0, null),
            (3, L.WinstinctSettings),
            (8, updateLabel),
            (4, L.ReloadApplications),
            (0, null),
            (5, L.QuitWinstinct),
        ]);
        switch (choice)
        {
            case 1: Toggle(forceShow: true); break;
            case 2:
                Present();
                OpenFileSearch("");
                break;
            case 3: OpenSettings(); break;
            case 4: _ = _core.Index.RefreshAsync(); break;
            case 5: _core.Quit(); break;
            case 6:
                Present();
                _core.CommandHandler?.Invoke(Winstinct.Launcher.CommandId.ClipboardHistory, this, "");
                break;
            case 7:
                Present();
                _core.CommandHandler?.Invoke(Winstinct.Launcher.CommandId.SearchEmoji, this, "");
                break;
            case 8:
                if (pendingUpdate is not null)
                {
                    Features.Updates.UpdateWindow.ShowOrFocus(_core, pendingUpdate, Features.Updates.UpdateService.GetCurrentVersion());
                }
                else
                {
                    Present();
                    _ = _core.CheckForUpdatesHandler?.Invoke(true);
                }
                break;
        }
    }

    private void RegisterHotKey()
    {
        var chord = HotKeyChord.Parse(_core.Settings.Hotkey);
        if (chord is null || !_hotKeys.Register(chord.Value)) _hotKeyProblem = L.HotkeyTaken(_core.Settings.Hotkey);
    }

    private static DateTime SettingsStamp() =>
        File.Exists(AppPaths.Settings) ? File.GetLastWriteTimeUtc(AppPaths.Settings) : default;

    /// <summary>settings.json is re-read on summon when it changed, so an edit lands without a restart.</summary>
    private void ReloadSettingsIfChanged()
    {
        var stamp = SettingsStamp();
        if (stamp == _settingsStamp) return;
        _settingsStamp = stamp;
        _core.ReloadSettingsFromDisk();
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        _settingsStamp = SettingsStamp();
        if (diff.Affects(SettingsSection.HotKeys)) RegisterHotKey();
        if (diff.Affects(SettingsSection.General)) _tray.SetVisible(_core.Settings.ShowTrayIcon);
        if (diff.Affects(SettingsSection.Appearance)) ApplySettingsAppearance();
        ApplyTheme();
        ApplyFrame();
        Refresh(keepSelection: true);
    }

    private void ApplySettingsAppearance()
    {
        RequestedThemeVariant = _core.Settings.ThemeMode switch
        {
            ThemeMode.Dark => ThemeVariant.Dark,
            ThemeMode.Light => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
        GlassPanel.RefractionScale = _core.Settings.LiquidGlassIntensity switch
        {
            LiquidGlassIntensity.Subtle => 0.55,
            LiquidGlassIntensity.Reduced => 0.12,
            _ => 1.0,
        };
    }

    private static bool IsInteractiveControl(Control control)
    {
        for (Visual? cur = control; cur is not null; cur = cur.GetVisualParent())
        {
            if (cur is TextBox or Button) return true;
        }
        return false;
    }

    // MARK: - Screens and navigation

    public void OpenFileSearch(string query)
    {
        var screen = new FileSearchScreen(_core, this) { IsRoot = !_isVisible };
        if (_isVisible) Push(screen, query);
        else SetScreen(screen, query);
    }

    public void OpenSettings(string? tabId = null)
    {
        _core.OpenSettings(tabId);
        Dismiss();
    }

    public void FocusSearchInput(bool selectAll = false) => FocusSearch(selectAll);

    public void RequestCustomBodyRefresh()
    {
        UpdateChrome();
        SyncBannerAndCustomBody();
        UpdateFooter();
        ApplyFrame();
        InvalidateGlassOverlays();
    }

    public void PushScreen(IPaletteScreen screen, string query = "")
    {
        if (_isVisible) Push(screen, query);
        else SetScreen(screen, query);
    }

    public bool PopScreen() => Pop();

    private void Push(IPaletteScreen screen, string query)
    {
        _stack.Push(new Frame(_screen, SearchBox.Text ?? "", SelectedRow?.Id));
        SetScreen(screen, query);
    }

    /// <summary>Restores the screen underneath; false when this one is the root.</summary>
    private bool Pop()
    {
        if (_stack.Count == 0) return false;
        var frame = _stack.Pop();
        SetScreen(frame.Screen, frame.Query, frame.SelectedId);
        return true;
    }

    private void SetScreen(IPaletteScreen screen, string query, string? selectId = null)
    {
        if (!ReferenceEquals(_screen, screen))
        {
            _screen.RowsChanged -= OnRowsChanged;
            _screen.Deactivate();
        }
        _screen.RowsChanged -= OnRowsChanged;
        _screen = screen;
        _screen.RowsChanged += OnRowsChanged;
        _suppressTextChanged = true;
        SearchBox.Text = query;
        SearchBox.CaretIndex = query.Length;
        _suppressTextChanged = false;
        UpdateChrome();
        _screen.Update(query);
        Render(selectId);
        ApplyFrame();
    }

    private void OnQueryChanged()
    {
        UpdatePrompt();
        if (_suppressTextChanged) return;
        _screen.Update(SearchBox.Text ?? "");
        Render(null);
        ApplyFrame();
    }

    private void OnRowsChanged() => Dispatcher.UIThread.Post(() => Render(SelectedRow?.Id ?? null, preserveScroll: true));

    public void Rerender() => Refresh(keepSelection: true);

    private void Refresh(bool keepSelection)
    {
        var selected = keepSelection ? SelectedRow?.Id : null;
        _screen.Update(SearchBox.Text ?? "");
        Render(selected, preserveScroll: keepSelection);
    }

    private void UpdateChrome()
    {
        var isFiles = _screen is FileSearchScreen;
        var isSplit = _screen.UsesSplitPane;
        var isRootLauncher = _screen == _launcher;
        SearchGlyph.IsVisible = isRootLauncher;
        BackButton.IsVisible = !isRootLauncher;
        SearchBox.IsVisible = _screen.ShowSearchBox;

        var filterTitle = _screen.FilterButtonTitle;
        FilterButton.IsVisible = !string.IsNullOrEmpty(filterTitle);
        if (!string.IsNullOrEmpty(filterTitle)) FilterLabel.Text = filterTitle;

        if (_screen.TabHintText is { } customTabHint)
        {
            TabHintLabel.Text = customTabHint;
            TabHint.IsVisible = true;
        }
        else
        {
            TabHintLabel.Text = isRootLauncher ? L.SearchFiles : L.Applications;
            TabHint.IsVisible = !isSplit && _screen.CustomBody is null && _screen.ShowSearchBox;
        }

        ListScroller.Width = isSplit ? PaletteTheme.Size.ListColumnWidth : double.NaN;
        ListScroller.HorizontalAlignment = isSplit ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        PreviewPane.IsVisible = isFiles;
        CustomPreviewPane.IsVisible = isSplit && !isFiles;
        _factory.ClickSelects = _screen.ClickSelects;
        UpdatePrompt();
    }

    private void SyncBannerAndCustomBody()
    {
        var customBody = _screen.CustomBody;
        var expanded = IsExpanded;
        if (customBody is not null)
        {
            if (!ReferenceEquals(CustomBodyHost.Content, customBody)) CustomBodyHost.Content = customBody;
            CustomBodyHost.IsVisible = expanded;
            ListScroller.IsVisible = false;
            TopBannerHost.IsVisible = false;
            TopBannerHost.Child = null;
            EmptyText.IsVisible = false;
            PreviewPane.IsVisible = false;
            CustomPreviewPane.IsVisible = false;
            return;
        }

        CustomBodyHost.IsVisible = false;
        CustomBodyHost.Content = null;
        ListScroller.IsVisible = expanded;

        var banner = _screen.TopBanner;
        if (banner is not null)
        {
            if (!ReferenceEquals(TopBannerHost.Child, banner)) TopBannerHost.Child = banner;
            TopBannerHost.IsVisible = expanded;
        }
        else
        {
            TopBannerHost.Child = null;
            TopBannerHost.IsVisible = false;
        }
        List.Margin = new Thickness(8, 0, 8, 0);
    }

    private void UpdatePrompt()
    {
        Prompt.Text = _screen.Placeholder;
        Prompt.IsVisible = _screen.ShowSearchBox && (SearchBox.Text?.Length ?? 0) == 0 && !_composing;
    }

    // MARK: - Rows and selection

    private Row? SelectedRow => _selection >= 0 && _selection < _rows.Count ? _rows[_selection] : null;

    /// <summary>The flat selection walks visible order exactly; headers never take an index.</summary>
    private void Render(string? selectId, bool preserveScroll = false)
    {
        UpdateChrome();
        SyncBannerAndCustomBody();

        _rows = _screen.Rows;
        _selectable = Enumerable.Range(0, _rows.Count).Where(i => _rows[i].IsSelectable).ToList();
        var index = selectId is null ? -1 : FindRow(selectId);
        _selection = index >= 0 ? index : (_selectable.Count > 0 ? _selectable[0] : -1);
        List.ItemsSource = _rows.ToList();

        var showsEmpty = _screen.CustomBody is null && _rows.Count == 0 && (_screen is not FileSearchScreen screen || screen.HasOutcome);
        EmptyText.Text = _screen.EmptyMessage ?? (_screen is FileSearchScreen ? L.NoFilesFound : L.NoAppsFound);
        EmptyText.IsVisible = showsEmpty && (SearchBox.Text?.Length ?? 0) > 0;

        UpdateFooter();
        UpdatePreview();
        if (!preserveScroll || index < 0) ScrollToSelection(snapToOrigin: true);
        Dispatcher.UIThread.Post(() =>
        {
            _dissolve.Refresh();
            InvalidateGlassOverlays();
        }, DispatcherPriority.Render);
    }

    private int FindRow(string id)
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            if (_rows[i].IsSelectable && _rows[i].Id == id) return i;
        }
        return -1;
    }

    private void SelectRow(Row row)
    {
        var index = -1;
        for (var i = 0; i < _rows.Count; i++)
        {
            if (ReferenceEquals(_rows[i], row)) { index = i; break; }
        }
        if (index >= 0) SetSelection(index, scroll: false);
    }

    private void Move(int delta)
    {
        if (_selectable.Count == 0) return;
        var position = _selectable.IndexOf(_selection);
        var next = Math.Clamp(position + delta, 0, _selectable.Count - 1);
        if (position < 0) next = 0;
        if (_selectable[next] == _selection && next == 0 && delta < 0 && ListScroller.Offset.Y > 0)
        {
            ListScroller.Offset = new Vector(ListScroller.Offset.X, 0);
            return;
        }
        SetSelection(_selectable[next], scroll: true);
    }

    private void SetSelection(int index, bool scroll)
    {
        if (index == _selection) return;
        var previous = _selection;
        _selection = index;
        if (previous >= 0 && TryGetRowView(previous) is { } old) old.SetSelected(false);
        if (TryGetRowView(index) is { } current) current.SetSelected(true);
        UpdateFooter();
        UpdatePreview();
        if (scroll) ScrollToSelection(snapToOrigin: _selectable.Count > 0 && index == _selectable[0]);
        InvalidateGlassOverlays();
    }

    private SelectableView? TryGetRowView(int index)
    {
        var container = List.ContainerFromIndex(index);
        if (container is SelectableView sv) return sv;
        if (container is ContentPresenter { Child: SelectableView child }) return child;
        return null;
    }

    /// <summary>Keeps the selected row clear of the floating bars; the first row snaps to the origin.</summary>
    private void ScrollToSelection(bool snapToOrigin, bool allowRetry = true)
    {
        if (_selection < 0 || (snapToOrigin && _selectable.Count > 0 && _selection == _selectable[0]))
        {
            ListScroller.Offset = new Vector(ListScroller.Offset.X, 0);
            return;
        }
        var container = List.ContainerFromIndex(_selection);
        if (container is null)
        {
            if (!allowRetry) return;
            var bannerOffset = TopBannerHost.IsVisible ? TopBannerHost.Bounds.Height + TopBannerHost.Margin.Bottom : 0;
            var estimatedTop = ListContentStack.Margin.Top + bannerOffset + _selection * 38.0;
            var estViewport = ListScroller.Viewport.Height;
            if (estViewport > 0)
            {
                var targetY = estimatedTop < ListScroller.Offset.Y + PaletteTheme.Size.HeaderHeight + 2
                    ? Math.Max(0, estimatedTop - PaletteTheme.Size.HeaderHeight - 2)
                    : Math.Max(0, estimatedTop - estViewport + PaletteTheme.Size.BottomBarHeight + 44);
                ListScroller.Offset = new Vector(ListScroller.Offset.X, targetY);
                Dispatcher.UIThread.Post(() => ScrollToSelection(snapToOrigin: false, allowRetry: false), DispatcherPriority.Render);
            }
            return;
        }
        var pos = container.TranslatePoint(default, ListContentStack);
        if (pos is null) return;
        var top = pos.Value.Y + ListContentStack.Margin.Top;
        var itemHeight = container.Bounds.Height;
        var viewportH = ListScroller.Viewport.Height;
        if (viewportH <= 0) return;

        var viewTop = ListScroller.Offset.Y + PaletteTheme.Size.HeaderHeight + 2;
        var viewBottom = ListScroller.Offset.Y + viewportH - PaletteTheme.Size.BottomBarHeight - 4;
        if (top < viewTop)
        {
            ListScroller.Offset = new Vector(ListScroller.Offset.X, Math.Max(0, top - PaletteTheme.Size.HeaderHeight - 2));
        }
        else if (top + itemHeight > viewBottom)
        {
            ListScroller.Offset = new Vector(ListScroller.Offset.X, Math.Max(0, top + itemHeight - viewportH + PaletteTheme.Size.BottomBarHeight + 4));
        }
    }

    private void ActivateSelection()
    {
        if (_screen.CustomBody is not null)
        {
            _screen.ActivateCustomPrimary();
            return;
        }
        if (SelectedRow is { } row) _screen.Activate(row);
    }

    // MARK: - Keyboard: it belongs to the search field

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_openMenu is not null)
        {
            if (!MenuSearch.IsFocused) OnMenuKeyDown(sender, e);
            return;
        }
        // The IME pages, commits and cancels its candidates with these keys.
        if (_composing || _compositionJustEnded) return;
        var mods = e.KeyModifiers;
        var control = mods.HasFlag(KeyModifiers.Control);
        var shift = mods.HasFlag(KeyModifiers.Shift);
        var alt = mods.HasFlag(KeyModifiers.Alt);
        var key = e.Key;

        // Global palette chords (Ctrl+K Actions, Ctrl+P Filter, Ctrl+Esc root).
        if (control && !alt && !shift)
        {
            switch (key)
            {
                case Key.K:
                    e.Handled = true;
                    ToggleMenu(MenuKind.Actions);
                    return;
                case Key.P when _screen.FilterMenuItems() is { Count: > 0 }:
                    e.Handled = true;
                    ToggleMenu(MenuKind.Filter);
                    return;
                case Key.Escape:
                    e.Handled = true;
                    PopToRoot();
                    return;
            }
        }

        // Let custom screens (Emoji 2D grid, inline editors) intercept keys first.
        if (_screen.HandleKeyDown(e))
        {
            e.Handled = true;
            return;
        }

        // If focus is inside a custom body's TextBox/editor (not the header SearchBox), let it type normally except Escape.
        if (_screen.CustomBody is not null && e.Source is Control src && src != SearchBox && IsTextInputControl(src))
        {
            if (key == Key.Escape && !control && !alt)
            {
                e.Handled = true;
                Escape();
            }
            return;
        }

        if (!control && !alt)
        {
            switch (key)
            {
                case Key.Down:
                    e.Handled = true;
                    if (!IsExpanded)
                    {
                        _forceExpanded = true;
                        ApplyFrame();
                    }
                    else Move(1);
                    return;
                case Key.Up:
                    e.Handled = true;
                    Move(-1);
                    return;
                case Key.PageDown:
                    e.Handled = true;
                    Move(8);
                    return;
                case Key.PageUp:
                    e.Handled = true;
                    Move(-8);
                    return;
                case Key.Enter when !shift:
                    e.Handled = true;
                    ActivateSelection();
                    return;
                case Key.Escape:
                    e.Handled = true;
                    Escape();
                    return;
                case Key.Tab:
                    e.Handled = true;
                    TabHop();
                    return;
                case Key.Back when _screen.ShowSearchBox && (SearchBox.Text?.Length ?? 0) == 0:
                    // A bare backspace takes Escape's step back, but never closes.
                    e.Handled = true;
                    Pop();
                    return;
            }
        }

        if (control && !alt && !shift)
        {
            switch (key)
            {
                case >= Key.D1 and <= Key.D9 when _screen == _launcher && (SearchBox.Text?.Length ?? 0) == 0:
                    e.Handled = true;
                    ActivateSlot(((int)key - (int)Key.D0).ToString());
                    return;
                case Key.D0 or Key.Decimal:
                    return;
            }
        }

        // A chord aimed at the selected row answers through that row's own Actions menu.
        if ((control || alt) && ToVirtualKey(key) is { } vk)
        {
            var chord = new Chord(vk, control, shift, alt);
            var actions = _screen.CustomBody is not null
                ? _screen.CustomActions() ?? []
                : SelectedRow is { } row ? _screen.Actions(row) : [];
            if (actions.FirstOrDefault(item => item.Shortcut == chord) is { } match)
            {
                e.Handled = true;
                match.Perform();
            }
        }
    }

    private static bool IsTextInputControl(Control control)
    {
        for (Visual? cur = control; cur is not null; cur = cur.GetVisualParent())
        {
            if (cur is TextBox) return true;
        }
        return false;
    }

    private static VirtualKey? ToVirtualKey(Key key) => key switch
    {
        Key.Enter => VirtualKey.Enter,
        Key.Delete => VirtualKey.Delete,
        Key.Up => VirtualKey.Up,
        Key.Down => VirtualKey.Down,
        Key.Left => VirtualKey.Left,
        Key.Right => VirtualKey.Right,
        >= Key.A and <= Key.Z => (VirtualKey)((int)VirtualKey.A + ((int)key - (int)Key.A)),
        >= Key.D0 and <= Key.D9 => (VirtualKey)((int)VirtualKey.Number0 + ((int)key - (int)Key.D0)),
        _ => null,
    };

    /// <summary>Escape clears a query before it leaves the screen, or closes immediately per Settings.EscapeBehavior.</summary>
    private void Escape()
    {
        if (_core.Settings.EscapeBehavior == EscapeBehavior.CloseAndPopToRoot)
        {
            PopToRoot();
            Dismiss();
            return;
        }
        if (_screen.ShowSearchBox && (SearchBox.Text?.Length ?? 0) > 0)
        {
            SearchBox.Text = "";
            if (_screen == _launcher) _forceExpanded = false;
            ApplyFrame();
            return;
        }
        if (Pop()) return;
        if (_forceExpanded)
        {
            _forceExpanded = false;
            ApplyFrame();
            return;
        }
        Dismiss();
    }

    /// <summary>Tab hops between root search and Search Files, carrying the query, or runs screen's TabHintAction.</summary>
    private void TabHop()
    {
        if (_screen.TabHintAction is { } customTab)
        {
            customTab();
            return;
        }
        var query = SearchBox.Text ?? "";
        if (_screen == _launcher) Push(new FileSearchScreen(_core, this), query);
        else if (!Pop()) SetScreen(_launcher, query);
    }

    private void ActivateSlot(string digit)
    {
        var row = _rows.FirstOrDefault(r => r is EntryRow { Slot: { } s } && s == digit || r is FileRow { Slot: { } f } && f == digit);
        if (row is not null) _screen.Activate(row);
    }

    // MARK: - Footer

    private void UpdateFooter()
    {
        if (_screen.CustomBody is not null)
        {
            var customTitle = _screen.CustomPrimaryTitle ?? "";
            var customActions = _screen.CustomActions();
            PrimaryButton.IsVisible = customTitle.Length > 0;
            PrimaryLabel.Text = customTitle;
            ActionsButton.IsVisible = customActions is { Count: > 0 };
            ActionCapsuleDivider.IsVisible = PrimaryButton.IsVisible && ActionsButton.IsVisible;
            ActionCapsule.IsVisible = PrimaryButton.IsVisible || ActionsButton.IsVisible;
            return;
        }

        var row = SelectedRow;
        var title = row is null ? "" : _screen.PrimaryTitle(row);
        PrimaryButton.IsVisible = title.Length > 0;
        PrimaryLabel.Text = title;
        ActionsButton.IsVisible = row is not null && _screen.Actions(row).Count > 1;
        ActionCapsuleDivider.IsVisible = PrimaryButton.IsVisible && ActionsButton.IsVisible;
        ActionCapsule.IsVisible = PrimaryButton.IsVisible || ActionsButton.IsVisible;
    }

    public void ShowNotice(string text, bool isError = false) =>
        ShowStatusNotice(isError ? "\uE783" : "\uE73E", text, subtitle: null, isError: isError);

    public void ShowStatusNotice(string glyph, string title, string? subtitle = null, bool isError = false)
    {
        var effectiveGlyph = string.IsNullOrWhiteSpace(glyph) ? (isError ? "\uE783" : "\uE73E") : glyph;
        var effectiveError = isError || effectiveGlyph is "\uE783" or "\uE7BA";

        _noticeIsVolume = false;
        _noticeIsError = effectiveError;
        _noticeIsMuted = false;

        NoticeGlyph.Text = effectiveGlyph;
        NoticeText.Text = title;
        NoticeVolumeTrack.IsVisible = false;

        var trimmedSub = subtitle?.Trim();
        var showSub = !string.IsNullOrWhiteSpace(trimmedSub)
            && !string.Equals(trimmedSub, title.Trim(), StringComparison.OrdinalIgnoreCase);
        NoticeSubtitle.Text = showSub ? trimmedSub! : "";
        NoticeSubtitle.IsVisible = showSub;

        ApplyNoticeTheme();
        PresentNoticePill(durationSeconds: effectiveError ? 4.5 : 3.2);
    }

    public void ShowVolumeNotice(double level, bool isMuted, bool isMic)
    {
        var clamped = Math.Clamp(level, 0.0, 1.0);
        var pct = (int)Math.Round(clamped * 100);
        var mutedVisual = isMuted || (!isMic && pct == 0);

        _noticeIsVolume = true;
        _noticeIsError = false;
        _noticeIsMuted = mutedVisual;

        NoticeGlyph.Text = isMic
            ? (isMuted ? "\uF781" : "\uE720")
            : mutedVisual
                ? "\uE74F"
                : pct < 34
                    ? "\uE993"
                    : pct < 67
                        ? "\uE994"
                        : "\uE995";

        NoticeText.Text = isMic ? L.T("Mic", "麦克风") : L.T("Volume", "音量");
        NoticeSubtitle.Text = isMuted
            ? L.T("Muted", "已静音")
            : isMic
                ? L.T("Active", "已开启")
                : $"{pct}%";
        NoticeSubtitle.IsVisible = true;

        var fillRatio = isMuted ? 0.0 : isMic ? 1.0 : clamped;
        NoticeVolumeFill.Width = Math.Round(52.0 * fillRatio, 1);
        NoticeVolumeTrack.IsVisible = true;

        ApplyNoticeTheme();
        PresentNoticePill(durationSeconds: 2.8);
    }

    private void ApplyNoticeTheme()
    {
        NoticeText.Foreground = _theme.TextPrimary;
        NoticeVolumeTrack.Background = _theme.IsDark
            ? new SolidColorBrush(Color.FromArgb(46, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(32, 15, 23, 42));

        if (_noticeIsVolume)
        {
            NoticeGlyph.Foreground = _noticeIsMuted ? _theme.Destructive : _theme.TextPrimary;
            NoticeSubtitle.Foreground = _noticeIsMuted ? _theme.Destructive : _theme.TextSecondary;
            NoticeVolumeFill.Background = _noticeIsMuted
                ? _theme.Destructive
                : _theme.IsDark
                    ? new SolidColorBrush(Color.FromArgb(235, 255, 255, 255))
                    : new SolidColorBrush(Color.FromArgb(235, 26, 111, 235));
        }
        else
        {
            NoticeGlyph.Foreground = _noticeIsError ? _theme.Destructive : _theme.TextSecondary;
            NoticeSubtitle.Foreground = _theme.TextTertiary;
        }
    }

    private void PresentNoticePill(double durationSeconds)
    {
        NoticePill.IsVisible = true;
        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(durationSeconds);
        _noticeTimer.Start();
        if (_isVisible && !IsExpanded)
        {
            _forceExpanded = true;
            ApplyFrame();
        }
        NoticePill.InvalidateVisual();
        Dispatcher.UIThread.Post(() =>
        {
            if (NoticePill.IsVisible) NoticePill.InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    // MARK: - Preview

    private string? _previewPath;

    private async void UpdatePreview()
    {
        if (!_screen.UsesSplitPane) return;
        if (_screen is not FileSearchScreen)
        {
            CustomPreviewHost.Content = _screen.BuildPreview(SelectedRow, _theme);
            return;
        }
        if (SelectedRow is not FileRow { File: var file })
        {
            _previewPath = null;
            PreviewScroller.IsVisible = false;
            return;
        }
        PreviewScroller.IsVisible = true;
        if (_previewPath == file.Path) return;
        _previewPath = file.Path;
        PreviewInfoTitle.Text = L.Information;
        PreviewInfo.Children.Clear();
        AddInfo(L.Name, file.Name);
        AddInfo(L.Where, file.ParentPath);
        AddInfo(L.Type, FileTypeNames.Describe(file.Path, file.IsFolder));
        if (!file.IsFolder && file.Size is { } size) AddInfo(L.Size, FormatSize(size));
        if (file.Modified is { } modified) AddInfo(L.Modified, modified.LocalDateTime.ToString("g"));
        PreviewImage.IsVisible = true;
        PreviewTextScroller.IsVisible = false;
        var scale = CurrentScale();
        var isThumbnail = !file.IsFolder;
        var previewPixels = isThumbnail
            ? Math.Clamp((int)Math.Round(256 * scale, MidpointRounding.AwayFromZero), 256, 512)
            : Math.Clamp((int)Math.Round(186 * scale, MidpointRounding.AwayFromZero), 128, 256);
        PreviewImage.Source = _core.Icons.Cached(file.Path, previewPixels, thumbnail: isThumbnail);
        if (!file.IsFolder)
        {
            var head = await TextPreview.ReadHeadAsync(file.Path);
            if (_previewPath != file.Path) return;
            if (head is not null)
            {
                PreviewText.Text = head;
                PreviewImage.IsVisible = false;
                PreviewTextScroller.IsVisible = true;
                return;
            }
        }
        var image = await _core.Icons.GetAsync(file.Path, previewPixels, transient: true, thumbnail: isThumbnail);
        if (_previewPath == file.Path) PreviewImage.Source = image;
    }

    private double CurrentScale() =>
        RenderScaling > 0
            ? RenderScaling
            : _anchor?.Scale
            ?? (_hwnd != IntPtr.Zero && Win32.GetDpiForWindow(_hwnd) is > 0 and var dpi ? dpi / 96.0 : 1.0);

    private void AddInfo(string label, string value)
    {
        var rowBorder = new Border
        {
            Padding = new Thickness(0, 7, 0, 7),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = _theme.Separator,
        };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = _theme.TextSecondary });
        var text = new SelectableTextBlock
        {
            Text = value,
            FontSize = 13,
            Foreground = _theme.TextPrimary,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(text, value);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        rowBorder.Child = row;
        PreviewInfo.Children.Add(rowBorder);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    // MARK: - Menus

    private void ToggleMenu(MenuKind kind)
    {
        if (_openMenu == kind) CloseMenu();
        else OpenMenu(kind);
    }

    private void OpenMenu(MenuKind kind)
    {
        var items = kind switch
        {
            MenuKind.Actions => _screen.CustomBody is not null
                ? _screen.CustomActions() ?? []
                : SelectedRow is { } row ? _screen.Actions(row) : [],
            MenuKind.App => AppMenu(),
            _ => _screen.FilterMenuItems() ?? [],
        };
        if (items.Count == 0) return;
        _openMenu = kind;
        _menuItems = items;
        if (!IsExpanded) _forceExpanded = true;
        ApplyFrame();

        var headerTitle = kind switch
        {
            MenuKind.App => $"Winstinct v{Features.Updates.UpdateService.GetCurrentVersion()}",
            MenuKind.Actions => GetActionsMenuHeader(),
            _ => null,
        };
        var hasHeader = !string.IsNullOrWhiteSpace(headerTitle);
        MenuHeader.Text = headerTitle ?? "";
        MenuHeader.IsVisible = hasHeader;
        MenuScroller.Margin = hasHeader ? new Thickness(6, 2, 6, 6) : new Thickness(6, 6, 6, 6);

        var footer = kind != MenuKind.Filter;
        MenuPanel.HorizontalAlignment = kind == MenuKind.App ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        MenuPanel.VerticalAlignment = footer ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        if (footer)
        {
            // Footer capsules sit 8px from left/right/bottom and are 36px tall (top at 44px from bottom),
            // so 52px bottom margin yields a crisp 8px gap above MenuCapsule / ActionCapsule.
            MenuPanel.Margin = new Thickness(PaletteTheme.Spacing.Md, 0, PaletteTheme.Spacing.Md, PaletteTheme.Size.BottomBarHeight);
            MenuPanel.Width = kind == MenuKind.App ? 276 : PaletteTheme.Size.MenuWidth;
        }
        else
        {
            var rightInset = 14.0;
            var topInset = 50.0;
            if (FilterButton.IsVisible && Root.Bounds.Width > 0
                && FilterButton.TranslatePoint(new Point(FilterButton.Bounds.Width, FilterButton.Bounds.Height), Root) is { } fb)
            {
                rightInset = Math.Max(8.0, Root.Bounds.Width - fb.X);
                topInset = Math.Max(46.0, fb.Y + 8.0);
            }
            MenuPanel.Margin = new Thickness(0, topInset, rightInset, 0);
            MenuPanel.Width = 220;
        }

        var searchable = kind == MenuKind.Actions;
        MenuSearchHost.IsVisible = MenuSearchSeparator.IsVisible = searchable;
        MenuSearch.Text = "";
        MenuSearchPrompt.Text = L.SearchActionsPlaceholder;
        MenuSearchPrompt.IsVisible = searchable;
        _menuSelection = kind == MenuKind.Filter ? _screen.ActiveFilterIndex : 0;
        ApplyMenuFilter();
        MenuLayer.IsVisible = true;
        MenuPanel.InvalidateVisual();
        if (searchable)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_openMenu == MenuKind.Actions) MenuSearch.Focus();
            }, DispatcherPriority.Input);
        }
    }

    private string? GetActionsMenuHeader()
    {
        if (_screen.CustomBody is not null) return _screen.Placeholder;
        return SelectedRow switch
        {
            EntryRow entry => entry.Entry.Name,
            FileRow file => file.File.Name,
            CustomRow custom => custom.Title,
            MessageRow msg => msg.ActionTitle ?? msg.Text,
            _ => null,
        };
    }

    private void CloseMenu(bool restoreFocus = true)
    {
        if (_openMenu is null) return;
        _openMenu = null;
        MenuLayer.IsVisible = false;
        ApplyFrame();
        if (restoreFocus) FocusSearch();
    }

    private IReadOnlyList<MenuItem> AppMenu() =>
    [
        new(L.WinstinctSettings, "\uE713", () => OpenSettings()),
        new(L.ReloadApplications, "\uE72C", () => { _ = _core.Index.RefreshAsync(); ShowNotice(L.ReloadApplications); }),
        new(L.SearchFiles, "\uE721", () => OpenFileSearch(SearchBox.Text ?? "")) { StartsSection = true },
        new(L.ClipboardHistory, "\uE77F", () => _core.CommandHandler?.Invoke(Winstinct.Launcher.CommandId.ClipboardHistory, this, "")),
        new(L.SearchSnippets, "\uE8C1", () => _core.CommandHandler?.Invoke(Winstinct.Launcher.CommandId.SearchSnippets, this, "")),
        new(L.SearchQuicklinks, "\uE71B", () => _core.CommandHandler?.Invoke(Winstinct.Launcher.CommandId.SearchQuicklinks, this, "")),
        new(L.SearchEmoji, "\uE76E", () => _core.CommandHandler?.Invoke(Winstinct.Launcher.CommandId.SearchEmoji, this, "")),
        new(L.QuitWinstinct, "\uE7E8", _core.Quit) { StartsSection = true, IsDestructive = true },
    ];

    private void ApplyMenuFilter()
    {
        if (_openMenu is null) return;
        var text = MenuSearch.Text ?? "";
        var query = Winstinct.Core.Search.SearchNormalization.Fold(text.Trim());
        MenuSearchPrompt.IsVisible = MenuSearchHost.IsVisible && text.Length == 0;
        _menuVisible = _menuItems.Where(item => query.Length == 0
            || Winstinct.Core.Search.SearchNormalization.Fold(item.Title).Contains(query, StringComparison.Ordinal)).ToList();
        if (query.Length > 0) _menuSelection = 0;
        _menuSelection = Math.Clamp(_menuSelection, 0, Math.Max(0, _menuVisible.Count - 1));
        RenderMenu();
    }

    private void RenderMenu(bool scrollSelectedIntoView = false)
    {
        MenuRows.Children.Clear();
        if (_menuVisible.Count == 0)
        {
            MenuRows.Children.Add(new TextBlock
            {
                Text = L.NoResults,
                FontSize = 13.5,
                Foreground = _theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 10),
            });
            return;
        }
        var searchEmpty = (MenuSearch.Text?.Length ?? 0) == 0;
        Border? selectedBorder = null;
        for (var i = 0; i < _menuVisible.Count; i++)
        {
            var item = _menuVisible[i];
            if (item.StartsSection && i > 0 && searchEmpty)
            {
                MenuRows.Children.Add(new Rectangle
                {
                    Height = 1,
                    Fill = _theme.Separator,
                    Margin = new Thickness(10, 6, 10, 6),
                });
            }
            var rowView = MenuRowView(item, i);
            if (i == _menuSelection) selectedBorder = rowView;
            MenuRows.Children.Add(rowView);
        }
        if (scrollSelectedIntoView && selectedBorder is not null)
        {
            var target = selectedBorder;
            Dispatcher.UIThread.Post(() => target.BringIntoView(), DispatcherPriority.Render);
        }
    }

    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private Border MenuRowView(MenuItem item, int index)
    {
        var selected = index == _menuSelection;
        var foreground = item.IsDestructive ? _theme.Destructive : _theme.TextPrimary;
        var border = new Border
        {
            Height = PaletteTheme.Size.MenuRowHeight,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.MenuRow),
            Background = selected ? _theme.MenuHover : PaletteTheme.Transparent,
            BorderBrush = selected ? _theme.MenuSelectionStroke : PaletteTheme.Transparent,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        var row = new Grid { ColumnSpacing = 9 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = item.Glyph,
            FontFamily = GlyphFont,
            FontSize = 15,
            Foreground = item.IsDestructive ? _theme.Destructive : _theme.MenuSymbol,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = 13.5,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(title, 1);
        row.Children.Add(title);
        if (item.Shortcut is { } chord)
        {
            var caps = new KeyCaps { Filled = true };
            caps.Bind(chord.Caps, _theme);
            Grid.SetColumn(caps, 2);
            row.Children.Add(caps);
        }
        else if (_openMenu == MenuKind.Filter && index == _screen.ActiveFilterIndex)
        {
            var check = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = GlyphFont,
                FontSize = 12,
                Foreground = _theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(check, 2);
            row.Children.Add(check);
        }
        border.Child = row;
        border.PointerEntered += (_, _) =>
        {
            if (_menuSelection == index) return;
            _menuSelection = index;
            RenderMenu();
        };
        border.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            PerformMenuItem(item);
        };
        return border;
    }

    /// <summary>Every row closes the menu behind it, so no row runs against a rebuilt menu.</summary>
    private void PerformMenuItem(MenuItem item)
    {
        CloseMenu();
        item.Perform();
    }

    private void OnMenuKeyDown(object? sender, KeyEventArgs e)
    {
        if (_openMenu is null) return;
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Down:
                e.Handled = true;
                if (_menuVisible.Count > 0) _menuSelection = Math.Min(_menuSelection + 1, _menuVisible.Count - 1);
                RenderMenu(scrollSelectedIntoView: true);
                break;
            case Key.Up:
                e.Handled = true;
                _menuSelection = Math.Max(_menuSelection - 1, 0);
                RenderMenu(scrollSelectedIntoView: true);
                break;
            case Key.Enter:
                e.Handled = true;
                if (_menuSelection < _menuVisible.Count) PerformMenuItem(_menuVisible[_menuSelection]);
                break;
            case Key.Escape:
                e.Handled = true;
                if ((MenuSearch.Text?.Length ?? 0) > 0) MenuSearch.Text = "";
                else CloseMenu();
                break;
            case Key.K when control:
                e.Handled = true;
                CloseMenu();
                break;
            case Key.Tab:
                e.Handled = true;
                break;
        }
    }

    // MARK: - Appearance

    private void FocusSearch(bool selectAll = false)
    {
        if (!_screen.ShowSearchBox) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_screen.ShowSearchBox) return;
            SearchBox.Focus();
            if (selectAll) SearchBox.SelectAll();
            else SearchBox.CaretIndex = SearchBox.Text?.Length ?? 0;
        }, DispatcherPriority.Input);
    }

    /// <summary>Dark is the design; Light inverts the ink & optical glass tint. Geometry stays identical.</summary>
    private void ApplyTheme()
    {
        _theme = PaletteTheme.For(ActualThemeVariant);
        var dark = _theme.IsDark;
        Root.Classes.Set("light-chrome", !dark);

        GlassPanel.IsDark = dark;

        MenuCapsule.IsDark = dark;
        MenuCapsule.TintColor = Colors.White;
        MenuCapsule.TintAlpha = dark ? 0.095 : 0.72;
        MenuCapsule.SharpMix = dark ? 0.15 : 0.12;
        MenuCapsule.RimBoost = dark ? 1.0 : 0.95;

        ActionCapsule.IsDark = dark;
        ActionCapsule.TintColor = Colors.White;
        ActionCapsule.TintAlpha = dark ? 0.095 : 0.72;
        ActionCapsule.SharpMix = dark ? 0.15 : 0.12;
        ActionCapsule.RimBoost = dark ? 1.0 : 0.95;

        NoticePill.IsDark = dark;
        NoticePill.TintColor = Colors.White;
        NoticePill.TintAlpha = dark ? 0.095 : 0.72;
        NoticePill.SharpMix = dark ? 0.15 : 0.12;
        NoticePill.RimBoost = dark ? 1.0 : 0.95;

        MenuPanel.IsDark = dark;
        MenuPanel.TintColor = dark ? Color.FromRgb(26, 31, 42) : Color.FromRgb(250, 252, 255);
        MenuPanel.TintAlpha = dark ? 0.84 : 0.90;
        MenuPanel.SharpMix = 0.04;
        MenuPanel.RimBoost = dark ? 0.92 : 0.95;

        SearchBox.Foreground = _theme.TextPrimary;
        SearchBox.CaretBrush = _theme.TextPrimary;
        Prompt.Foreground = _theme.TextTertiary;
        SearchGlyph.Foreground = _theme.TextSecondary;
        BackGlyph.Foreground = _theme.TextSecondary;
        EmptyText.Foreground = _theme.TextSecondary;
        TabHintLabel.Foreground = _theme.TextSecondary;
        TabHintCap.Background = _theme.KeyCapFill;
        TabHintCap.BorderBrush = _theme.KeyCapStroke;
        TabHintCapText.Foreground = _theme.TextSecondary;
        FilterButton.Background = _theme.ControlSurface;
        FilterButton.BorderBrush = _theme.CardStroke;
        FilterLabel.Foreground = _theme.TextPrimary;
        FilterChevron.Foreground = _theme.TextSecondary;

        MenuBarTop.Fill = _theme.MenuSymbol;
        MenuBarBottom.Fill = _theme.MenuSymbol;

        PrimaryLabel.Foreground = _theme.TextPrimary;
        ActionsLabel.Foreground = _theme.TextSecondary;
        ActionsLabel.Text = L.Actions;
        ActionCapsuleDivider.Fill = _theme.Separator;
        SetCaps(PrimaryCaps, ["↵"]);
        SetCaps(ActionsCaps, ["Ctrl", "K"]);

        ApplyNoticeTheme();

        MenuHeader.Foreground = _theme.TextSecondary;
        MenuSearch.Foreground = _theme.TextPrimary;
        MenuSearch.CaretBrush = _theme.TextPrimary;
        MenuSearchPrompt.Foreground = _theme.TextTertiary;
        MenuSearchSeparator.Fill = _theme.Separator;
        if (_openMenu is not null) RenderMenu();

        PreviewSeparator.Fill = _theme.Separator;
        CustomPreviewSeparator.Fill = _theme.Separator;
        PreviewStage.Background = _theme.CardFill;
        PreviewStage.BorderBrush = _theme.CardStroke;
        PreviewText.Foreground = _theme.TextPrimary;
        PreviewInfoTitle.Foreground = _theme.TextSecondary;

        _screen.OnThemeChanged(_theme);
        Render(SelectedRow?.Id, preserveScroll: true);
        _previewPath = null;
        UpdatePreview();
        GlassPanel.InvalidateVisual();
        InvalidateGlassOverlays();
    }

    private void SetCaps(StackPanel host, IReadOnlyList<string> caps)
    {
        host.Children.Clear();
        var chips = new KeyCaps { Filled = true };
        chips.Bind(caps, _theme);
        host.Children.Add(chips);
    }
}
