using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Spotright.Core.Files;
using Spotright.Native;
using Spotright.Services;
using Spotright.UI;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace Spotright.Palette;

/// <summary>
/// The command palette: a borderless, always-on-top window that is the only owner of its frame.
/// It toggles between the compact bar and the full launcher by resizing, anchored at the top edge
/// resolved once per summon, and dismisses itself when it loses activation.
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
    private readonly BlurBackdrop _backdrop = new();
    private readonly RowFactory _factory;
    private readonly EdgeDissolve _dissolve;
    private readonly Stack<Frame> _stack = new();
    private readonly DispatcherQueueTimer _popToRootTimer;
    private readonly DispatcherQueueTimer _noticeTimer;
    private readonly LauncherScreen _launcher;

    private IPaletteScreen _screen;
    private IReadOnlyList<Row> _rows = [];
    private List<int> _selectable = [];
    private int _selection = -1;
    private bool _isVisible;
    private bool _isShuttingDown;
    private bool _suppressDeactivateDismiss;
    private bool _forceExpanded;
    private bool _composing;
    private bool _compositionJustEnded;
    private bool _suppressTextChanged;
    private (PointInt32 TopLeft, double Scale, uint Dpi)? _anchor;
    private int _appliedHeight;
    private string? _hotKeyProblem;
    private Theme _theme = Theme.Dark;
    private DateTime _settingsStamp;

    // Menu state: one menu at a time.
    private MenuKind? _openMenu;
    private IReadOnlyList<MenuItem> _menuItems = [];
    private List<MenuItem> _menuVisible = [];
    private int _menuSelection;

    public PaletteWindow(AppCore core)
    {
        _core = core;
        InitializeComponent();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _launcher = new LauncherScreen(core, this);
        _screen = _launcher;

        ConfigureWindow();

        _factory = new RowFactory
        {
            Theme = () => _theme,
            Icons = core.Icons,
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
        _dissolve = new EdgeDissolve(ListScroller, List);

        _popToRootTimer = DispatcherQueue.CreateTimer();
        _popToRootTimer.IsRepeating = false;
        _popToRootTimer.Tick += (_, _) => PopToRoot();
        _noticeTimer = DispatcherQueue.CreateTimer();
        _noticeTimer.IsRepeating = false;
        _noticeTimer.Interval = TimeSpan.FromSeconds(2.2);
        _noticeTimer.Tick += (_, _) => NoticePill.Visibility = Visibility.Collapsed;

        WireEvents();

        _subclass = WindowProc;
        Win32.SetWindowSubclass(_hwnd, _subclass, 1, 0);
        _hotKeys = new HotKeyService(_hwnd);
        RegisterHotKey();
        _tray = new TrayIcon(_hwnd, "Spotright");
        _settingsStamp = SettingsStamp();

        core.Index.Changed += () =>
        {
            if (_screen == _launcher) Refresh(keepSelection: true);
        };
        SetScreen(_launcher, "");
        ApplyTheme();
    }

    // MARK: - Window

    private void ConfigureWindow()
    {
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Spotright.ico"));
        var round = Win32.DWMWCP_ROUND;
        Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        SystemBackdrop = _backdrop;
        Activated += (_, e) =>
        {
            Log.Write($"activation {e.WindowActivationState} visible={_isVisible}");
            // Dismiss on focus loss, as the palette does on resign-key.
            if (e.WindowActivationState == WindowActivationState.Deactivated && _isVisible && !_suppressDeactivateDismiss)
            {
                Dismiss();
            }
        };
        Closed += (_, e) =>
        {
            Log.Write("window closed");
            // Closing (Alt+F4) only hides; quitting goes through the app menu or the tray.
            e.Handled = true;
            Dismiss();
        };
        AppWindow.Closing += (_, e) =>
        {
            if (_isShuttingDown) return;
            e.Cancel = true;
            Dismiss();
        };
    }

    private void WireEvents()
    {
        Root.ActualThemeChanged += (_, _) => ApplyTheme();
        Root.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown), true);
        SearchBox.Loaded += (_, _) =>
        {
            if (_isVisible && _openMenu is null) FocusSearch(selectAll: true);
        };
        SearchBox.TextChanged += (_, _) => OnQueryChanged();
        SearchBox.TextCompositionStarted += (_, _) =>
        {
            _composing = true;
            UpdatePrompt();
        };
        SearchBox.TextCompositionEnded += (_, _) =>
        {
            _composing = false;
            _compositionJustEnded = true;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _compositionJustEnded = false);
            UpdatePrompt();
        };
        BackButton.Click += (_, _) =>
        {
            if (!Pop()) Dismiss();
            FocusSearch();
        };
        PrimaryButton.Click += (_, _) => ActivateSelection();
        ActionsButton.Click += (_, _) => ToggleMenu(MenuKind.Actions);
        MenuButton.Click += (_, _) => ToggleMenu(MenuKind.App);
        FilterButton.Click += (_, _) => ToggleMenu(MenuKind.Filter);
        MenuCatcher.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            CloseMenu();
        };
        MenuSearch.TextChanged += (_, _) => ApplyMenuFilter();
        MenuSearch.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnMenuKeyDown), true);
        ListScroller.ViewChanged += (_, _) => _dissolve.Refresh();
    }

    /// <summary>The palette's frame belongs to this window alone; SwiftUI-style content never sizes it.</summary>
    private void ResolveAnchor()
    {
        Win32.GetCursorPos(out var cursor);
        var display = _core.Settings.FollowCursor
            ? DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest)
            : DisplayArea.Primary;
        var work = display.WorkArea;
        var monitor = Win32.MonitorFromPoint(new Win32.POINT { X = work.X + work.Width / 2, Y = work.Y + work.Height / 2 }, 2);
        var resolvedDpi = Win32.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi : 96u;
        var scale = resolvedDpi / 96.0;
        var width = (int)Math.Round(Theme.Size.PanelWidth * scale);
        var height = (int)Math.Round(Theme.Size.PanelHeight * scale);
        var left = work.X + (work.Width - width) / 2;
        var top = work.Y + (int)((work.Height - height) / 2 - work.Height * Theme.Size.PanelRaiseFraction);
        _anchor = (new PointInt32(left, Math.Max(work.Y, top)), scale, resolvedDpi);
        _appliedHeight = 0;
    }

    private bool IsExpanded =>
        _core.Settings.WindowMode == WindowMode.Expanded || _forceExpanded || _stack.Count > 0
        || _screen != _launcher || SearchBox.Text.Length > 0 || _openMenu is not null;

    /// <summary>Only the height changes, so the top edge never drifts on the compact↔expanded swap.</summary>
    private void ApplyFrame()
    {
        if (_anchor is not { } anchor) return;
        var expanded = IsExpanded;
        var height = (int)Math.Round((expanded ? Theme.Size.PanelHeight : Theme.Size.HeaderHeight) * anchor.Scale);
        if (height == _appliedHeight) return;
        _appliedHeight = height;
        var width = (int)Math.Round(Theme.Size.PanelWidth * anchor.Scale);
        // Compensate for Win32's invisible resize frame on left, right and bottom so the DWM border sits at the anchor.
        var borderPx = Math.Max(1, (int)Math.Round(anchor.Scale));
        var margin = Math.Max(0, Win32.GetSystemMetricsForDpi(Win32.SM_CXFRAME, anchor.Dpi)
            + Win32.GetSystemMetricsForDpi(Win32.SM_CXPADDEDBORDER, anchor.Dpi) - borderPx);
        Log.Write($"frame {anchor.TopLeft.X},{anchor.TopLeft.Y} {width}x{height} scale={anchor.Scale} margin={margin}");
        AppWindow.MoveAndResize(new RectInt32(anchor.TopLeft.X - margin, anchor.TopLeft.Y, width + margin * 2, height + margin));
        ListScroller.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        Footer.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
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
        if (!_isVisible) ResolveAnchor();
        if (SearchBox.Text.Length == 0) _forceExpanded = false;
        ApplyFrame();
        _isVisible = true;
        AppWindow.Show(true);
        Activate();
        Win32.SetForegroundWindow(_hwnd);
        FocusSearch(selectAll: true);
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
        CloseMenu(restoreFocus: false);
        AppWindow.Hide();
        _anchor = null;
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
    }

    private IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint data)
    {
        switch (message)
        {
            case Win32.WM_GETMINMAXINFO:
                var info = System.Runtime.InteropServices.Marshal.PtrToStructure<Win32.MINMAXINFO>(lParam);
                info.ptMinTrackSize.Y = 32;
                System.Runtime.InteropServices.Marshal.StructureToPtr(info, lParam, false);
                return IntPtr.Zero;
            case Win32.WM_HOTKEY when HotKeyService.IsPaletteHotKey(wParam):
                Toggle();
                return IntPtr.Zero;
            case Win32.WM_TRAY:
                var trayEvent = (int)(lParam.ToInt64() & 0xFFFF);
                if (trayEvent == Win32.WM_LBUTTONUP) Toggle(forceShow: true);
                else if (trayEvent is Win32.WM_CONTEXTMENU or Win32.WM_RBUTTONUP) ShowTrayMenu();
                return IntPtr.Zero;
        }
        if (message == TrayIcon.TaskbarCreated) _tray.Add();
        return Win32.DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void ShowTrayMenu()
    {
        var choice = _tray.ShowMenu(
        [
            (1, L.ShowSpotright + "\t" + _core.Settings.Hotkey),
            (2, L.SearchFiles),
            (0, null),
            (3, L.SpotrightSettings),
            (4, L.ReloadApplications),
            (0, null),
            (5, L.QuitSpotright),
        ]);
        switch (choice)
        {
            case 1: Toggle(forceShow: true); break;
            case 2:
                Present();
                OpenFileSearch("");
                break;
            case 3: _core.OpenSettingsFile(); break;
            case 4: _ = _core.Index.RefreshAsync(); break;
            case 5: _core.Quit(); break;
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
        var fresh = SettingsStore.Load();
        var settings = _core.Settings;
        var hotkeyChanged = fresh.Hotkey != settings.Hotkey;
        settings.Hotkey = fresh.Hotkey;
        settings.WindowMode = fresh.WindowMode;
        settings.SearchSensitivity = fresh.SearchSensitivity;
        settings.FileResultsInLauncher = fresh.FileResultsInLauncher;
        settings.ShowSuggestions = fresh.ShowSuggestions;
        settings.FollowCursor = fresh.FollowCursor;
        settings.PopToRootSeconds = fresh.PopToRootSeconds;
        if (settings.LaunchAtLogin != fresh.LaunchAtLogin)
        {
            settings.LaunchAtLogin = fresh.LaunchAtLogin;
            LoginItem.Apply(settings.LaunchAtLogin);
        }
        if (hotkeyChanged) RegisterHotKey();
        Refresh(keepSelection: true);
    }

    // MARK: - Screens and navigation

    public void OpenFileSearch(string query)
    {
        var screen = new FileSearchScreen(_core, this) { IsRoot = !_isVisible };
        if (_isVisible) Push(screen, query);
        else SetScreen(screen, query);
    }

    private void Push(IPaletteScreen screen, string query)
    {
        _stack.Push(new Frame(_screen, SearchBox.Text, SelectedRow?.Id));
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
        SearchBox.SelectionStart = query.Length;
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
        _screen.Update(SearchBox.Text);
        Render(null);
        ApplyFrame();
    }

    private void OnRowsChanged() => Render(SelectedRow?.Id ?? null, preserveScroll: true);

    public void Rerender() => Refresh(keepSelection: true);

    private void Refresh(bool keepSelection)
    {
        var selected = keepSelection ? SelectedRow?.Id : null;
        _screen.Update(SearchBox.Text);
        Render(selected, preserveScroll: keepSelection);
    }

    private void UpdateChrome()
    {
        var isFiles = _screen is FileSearchScreen;
        var isRootLauncher = _screen == _launcher;
        SearchGlyph.Visibility = isRootLauncher ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = isRootLauncher ? Visibility.Collapsed : Visibility.Visible;
        FilterButton.Visibility = isFiles ? Visibility.Visible : Visibility.Collapsed;
        TabHintLabel.Text = isRootLauncher ? L.SearchFiles : L.Applications;
        TabHint.Visibility = isFiles ? Visibility.Collapsed : Visibility.Visible;
        if (_screen is FileSearchScreen files) FilterLabel.Text = FilterTitle(files.Filter);
        ListScroller.Width = isFiles ? Theme.Size.ListColumnWidth : double.NaN;
        ListScroller.HorizontalAlignment = isFiles ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        PreviewPane.Visibility = isFiles ? Visibility.Visible : Visibility.Collapsed;
        _factory.ClickSelects = isFiles;
        UpdatePrompt();
    }

    private void UpdatePrompt()
    {
        Prompt.Text = _screen.Placeholder;
        Prompt.Visibility = SearchBox.Text.Length == 0 && !_composing ? Visibility.Visible : Visibility.Collapsed;
    }

    // MARK: - Rows and selection

    private Row? SelectedRow => _selection >= 0 && _selection < _rows.Count ? _rows[_selection] : null;

    /// <summary>The flat selection walks visible order exactly; headers never take an index.</summary>
    private void Render(string? selectId, bool preserveScroll = false)
    {
        _rows = _screen.Rows;
        _selectable = Enumerable.Range(0, _rows.Count).Where(i => _rows[i].IsSelectable).ToList();
        var index = selectId is null ? -1 : FindRow(selectId);
        _selection = index >= 0 ? index : (_selectable.Count > 0 ? _selectable[0] : -1);
        List.ItemsSource = _rows.ToList();

        var showsEmpty = _rows.Count == 0 && (_screen is not FileSearchScreen screen || screen.HasOutcome);
        EmptyText.Text = _screen is FileSearchScreen ? L.NoFilesFound : L.NoAppsFound;
        EmptyText.Visibility = showsEmpty && SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        UpdateFooter();
        UpdatePreview();
        if (!preserveScroll || index < 0) ScrollToSelection(snapToOrigin: true);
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
        SetSelection(_selectable[next], scroll: true);
    }

    private void SetSelection(int index, bool scroll)
    {
        if (index == _selection) return;
        var previous = _selection;
        _selection = index;
        if (previous >= 0 && List.TryGetElement(previous) is SelectableView old) old.SetSelected(false);
        if (List.TryGetElement(index) is SelectableView current) current.SetSelected(true);
        UpdateFooter();
        UpdatePreview();
        if (scroll) ScrollToSelection(snapToOrigin: _selectable.Count > 0 && index == _selectable[0]);
    }

    /// <summary>Keeps the selected row clear of the floating bars; the first row snaps to the origin.</summary>
    private void ScrollToSelection(bool snapToOrigin)
    {
        if (_selection < 0 || snapToOrigin && _selectable.Count > 0 && _selection == _selectable[0])
        {
            ListScroller.ChangeView(null, 0, null, true);
            return;
        }
        var element = List.GetOrCreateElement(_selection);
        element.UpdateLayout();
        if (element is not FrameworkElement view) return;
        var top = view.TransformToVisual(List).TransformPoint(default).Y + List.Margin.Top;
        var viewTop = ListScroller.VerticalOffset + Theme.Size.HeaderHeight;
        var viewBottom = ListScroller.VerticalOffset + ListScroller.ViewportHeight - Theme.Size.BottomBarHeight - 4;
        if (top < viewTop) ListScroller.ChangeView(null, top - Theme.Size.HeaderHeight, null, true);
        else if (top + view.ActualHeight > viewBottom)
        {
            ListScroller.ChangeView(null, top + view.ActualHeight - ListScroller.ViewportHeight + Theme.Size.BottomBarHeight + 4, null, true);
        }
    }

    private void ActivateSelection()
    {
        if (SelectedRow is { } row) _screen.Activate(row);
    }

    // MARK: - Keyboard: it belongs to the search field

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_openMenu is not null) return;
        // The IME pages, commits and cancels its candidates with these keys.
        if (_composing || _compositionJustEnded) return;
        var control = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var alt = IsDown(VirtualKey.Menu);
        var key = e.Key;

        if (!control && !alt)
        {
            switch (key)
            {
                case VirtualKey.Down:
                    e.Handled = true;
                    if (!IsExpanded)
                    {
                        _forceExpanded = true;
                        ApplyFrame();
                    }
                    else Move(1);
                    return;
                case VirtualKey.Up:
                    e.Handled = true;
                    Move(-1);
                    return;
                case VirtualKey.PageDown:
                    e.Handled = true;
                    Move(8);
                    return;
                case VirtualKey.PageUp:
                    e.Handled = true;
                    Move(-8);
                    return;
                case VirtualKey.Enter when !shift:
                    e.Handled = true;
                    ActivateSelection();
                    return;
                case VirtualKey.Escape:
                    e.Handled = true;
                    Escape();
                    return;
                case VirtualKey.Tab:
                    e.Handled = true;
                    TabHop();
                    return;
                case VirtualKey.Back when SearchBox.Text.Length == 0:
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
                case VirtualKey.K:
                    e.Handled = true;
                    ToggleMenu(MenuKind.Actions);
                    return;
                case VirtualKey.P when _screen is FileSearchScreen:
                    e.Handled = true;
                    ToggleMenu(MenuKind.Filter);
                    return;
                case VirtualKey.Escape:
                    e.Handled = true;
                    PopToRoot();
                    return;
                case >= VirtualKey.Number1 and <= VirtualKey.Number9 when _screen == _launcher && SearchBox.Text.Length == 0:
                    e.Handled = true;
                    ActivateSlot(((int)key - (int)VirtualKey.Number0).ToString());
                    return;
                case VirtualKey.Number0 or VirtualKey.Decimal:
                    return;
            }
        }

        // A chord aimed at the selected row answers through that row's own Actions menu.
        if ((control || alt) && SelectedRow is { } row)
        {
            var chord = new Chord(key, control, shift, alt);
            if (_screen.Actions(row).FirstOrDefault(item => item.Shortcut == chord) is { } match)
            {
                e.Handled = true;
                match.Perform();
            }
        }
    }

    /// <summary>Escape clears a query before it leaves the screen; at the root it collapses, then hides.</summary>
    private void Escape()
    {
        if (SearchBox.Text.Length > 0)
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

    /// <summary>Tab hops between root search and Search Files, carrying the query, as a ring step.</summary>
    private void TabHop()
    {
        var query = SearchBox.Text;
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
        var row = SelectedRow;
        var title = row is null ? "" : _screen.PrimaryTitle(row);
        PrimaryButton.Visibility = title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PrimaryLabel.Text = title;
        ActionsButton.Visibility = row is not null && _screen.Actions(row).Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ActionCapsule.Visibility = PrimaryButton.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowNotice(string text, bool isError = false)
    {
        NoticeText.Text = text;
        NoticeGlyph.Glyph = isError ? "\uE783" : "\uE73E";
        NoticeGlyph.Foreground = isError ? _theme.Destructive : _theme.TextSecondary;
        NoticePill.Visibility = Visibility.Visible;
        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(isError ? 4 : 2.2);
        _noticeTimer.Start();
        if (isError && !IsExpanded)
        {
            _forceExpanded = true;
            ApplyFrame();
        }
    }

    // MARK: - Preview

    private string? _previewPath;

    private async void UpdatePreview()
    {
        if (_screen is not FileSearchScreen) return;
        if (SelectedRow is not FileRow { File: var file })
        {
            _previewPath = null;
            PreviewScroller.Visibility = Visibility.Collapsed;
            return;
        }
        PreviewScroller.Visibility = Visibility.Visible;
        if (_previewPath == file.Path) return;
        _previewPath = file.Path;
        PreviewInfoTitle.Text = L.Information;
        PreviewInfo.Children.Clear();
        AddInfo(L.Name, file.Name);
        AddInfo(L.Where, file.ParentPath);
        AddInfo(L.Type, FileTypeNames.Describe(file.Path, file.IsFolder));
        if (!file.IsFolder && file.Size is { } size) AddInfo(L.Size, FormatSize(size));
        if (file.Modified is { } modified) AddInfo(L.Modified, modified.LocalDateTime.ToString("g"));
        PreviewImage.Visibility = Visibility.Visible;
        PreviewTextScroller.Visibility = Visibility.Collapsed;
        PreviewImage.Source = _core.Icons.Cached(file.Path, 256);
        if (!file.IsFolder)
        {
            var head = await TextPreview.ReadHeadAsync(file.Path);
            if (_previewPath != file.Path) return;
            if (head is not null)
            {
                PreviewText.Text = head;
                PreviewImage.Visibility = Visibility.Collapsed;
                PreviewTextScroller.Visibility = Visibility.Visible;
                return;
            }
        }
        var image = await _core.Icons.GetAsync(file.Path, 256, transient: true, thumbnail: !file.IsFolder);
        if (_previewPath == file.Path) PreviewImage.Source = image;
    }

    private void AddInfo(string label, string value)
    {
        var row = new Grid { Padding = new Thickness(0, 7, 0, 7), ColumnSpacing = 12, BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = _theme.Separator };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = _theme.TextSecondary });
        var text = new TextBlock
        {
            Text = value,
            FontSize = 13,
            Foreground = _theme.TextPrimary,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
        };
        ToolTipService.SetToolTip(text, value);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        PreviewInfo.Children.Add(row);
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
            MenuKind.Actions => SelectedRow is { } row ? _screen.Actions(row) : [],
            MenuKind.App => AppMenu(),
            _ => FilterMenuItems(),
        };
        if (items.Count == 0) return;
        _openMenu = kind;
        _menuItems = items;
        if (!IsExpanded) _forceExpanded = true;
        ApplyFrame();

        var footer = kind != MenuKind.Filter;
        MenuPanel.HorizontalAlignment = kind == MenuKind.App ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        MenuPanel.VerticalAlignment = footer ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        MenuPanel.Margin = footer
            ? new Thickness(Theme.Spacing.Md, 0, Theme.Spacing.Md, Theme.Size.BottomBarHeight)
            : new Thickness(0, Theme.Size.HeaderHeight - 6, Theme.Spacing.Md * 2, 0);
        MenuPanel.Width = kind == MenuKind.Filter ? 220 : Theme.Size.MenuWidth;
        var searchable = kind == MenuKind.Actions;
        MenuSearch.Visibility = MenuSearchPrompt.Visibility = MenuSearchSeparator.Visibility =
            searchable ? Visibility.Visible : Visibility.Collapsed;
        MenuSearch.Text = "";
        MenuSearchPrompt.Text = L.SearchActionsPlaceholder;
        _menuSelection = kind == MenuKind.Filter && _screen is FileSearchScreen files ? (int)files.Filter : 0;
        ApplyMenuFilter();
        MenuLayer.Visibility = Visibility.Visible;
        // The menu owns text input while it is open; the palette field stays mounted beneath it.
        MenuSearch.Focus(FocusState.Programmatic);
    }

    private void CloseMenu(bool restoreFocus = true)
    {
        if (_openMenu is null) return;
        _openMenu = null;
        MenuLayer.Visibility = Visibility.Collapsed;
        ApplyFrame();
        if (restoreFocus) FocusSearch();
    }

    private IReadOnlyList<MenuItem> AppMenu() =>
    [
        new(L.SpotrightSettings, "\uE713", () => { _core.OpenSettingsFile(); Dismiss(); }),
        new(L.ReloadApplications, "\uE72C", () => { _ = _core.Index.RefreshAsync(); ShowNotice(L.ReloadApplications); }),
        new(L.SearchFiles, "\uE721", () => OpenFileSearch(SearchBox.Text)) { StartsSection = true },
        new(L.QuitSpotright, "\uE7E8", _core.Quit) { StartsSection = true, IsDestructive = true },
    ];

    private IReadOnlyList<MenuItem> FilterMenuItems() =>
        Enum.GetValues<FileSearchFilter>().Select(filter => new MenuItem(FilterTitle(filter), FilterGlyph(filter), () =>
        {
            if (_screen is not FileSearchScreen files) return;
            files.Filter = filter;
            FilterLabel.Text = FilterTitle(filter);
            files.Update(SearchBox.Text);
        })).ToList();

    private static string FilterTitle(FileSearchFilter filter) => filter switch
    {
        FileSearchFilter.Folders => L.FilterFolders,
        FileSearchFilter.Documents => L.FilterDocuments,
        FileSearchFilter.Images => L.FilterImages,
        FileSearchFilter.Audio => L.FilterAudio,
        FileSearchFilter.Videos => L.FilterVideos,
        FileSearchFilter.Archives => L.FilterArchives,
        _ => L.FilterAll,
    };

    private static string FilterGlyph(FileSearchFilter filter) => filter switch
    {
        FileSearchFilter.Folders => "\uE8B7",
        FileSearchFilter.Documents => "\uE8A5",
        FileSearchFilter.Images => "\uEB9F",
        FileSearchFilter.Audio => "\uE8D6",
        FileSearchFilter.Videos => "\uE714",
        FileSearchFilter.Archives => "\uE7B8",
        _ => "\uE8FD",
    };

    private void ApplyMenuFilter()
    {
        if (_openMenu is null) return;
        var query = Spotright.Core.Search.SearchNormalization.Fold(MenuSearch.Text.Trim());
        MenuSearchPrompt.Visibility = MenuSearch.Visibility == Visibility.Visible && MenuSearch.Text.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
        _menuVisible = _menuItems.Where(item => query.Length == 0
            || Spotright.Core.Search.SearchNormalization.Fold(item.Title).Contains(query, StringComparison.Ordinal)).ToList();
        if (query.Length > 0) _menuSelection = 0;
        _menuSelection = Math.Clamp(_menuSelection, 0, Math.Max(0, _menuVisible.Count - 1));
        RenderMenu();
    }

    private void RenderMenu()
    {
        MenuRows.Children.Clear();
        if (_menuVisible.Count == 0)
        {
            MenuRows.Children.Add(new TextBlock
            {
                Text = L.NoResults,
                FontSize = 14,
                Foreground = _theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 8),
            });
            return;
        }
        for (var i = 0; i < _menuVisible.Count; i++)
        {
            var item = _menuVisible[i];
            if (item.StartsSection && i > 0 && MenuSearch.Text.Length == 0)
            {
                MenuRows.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
                {
                    Height = 1,
                    Fill = _theme.Separator,
                    Margin = new Thickness(Theme.Spacing.Md, Theme.Spacing.Xs, Theme.Spacing.Md, Theme.Spacing.Xs),
                });
            }
            MenuRows.Children.Add(MenuRowView(item, i));
        }
    }

    private Grid MenuRowView(MenuItem item, int index)
    {
        var selected = index == _menuSelection;
        var foreground = item.IsDestructive ? _theme.Destructive : _theme.TextPrimary;
        var row = new Grid
        {
            Height = Theme.Size.MenuRowHeight,
            Padding = new Thickness(Theme.Spacing.Md, 0, Theme.Spacing.Md, 0),
            CornerRadius = new CornerRadius(Theme.Radius.MenuRow),
            Background = selected ? _theme.MenuHover : Theme.Transparent,
            ColumnSpacing = Theme.Spacing.Lg,
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new FontIcon
        {
            Glyph = item.Glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
            FontSize = 14,
            Foreground = item.IsDestructive ? _theme.Destructive : _theme.MenuSymbol,
        });
        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = 14,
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
        row.PointerMoved += (_, _) =>
        {
            if (_menuSelection == index) return;
            _menuSelection = index;
            RenderMenu();
        };
        row.Tapped += (_, e) =>
        {
            e.Handled = true;
            PerformMenuItem(item);
        };
        return row;
    }

    /// <summary>Every row closes the menu behind it, so no row runs against a rebuilt menu.</summary>
    private void PerformMenuItem(MenuItem item)
    {
        CloseMenu();
        item.Perform();
    }

    private void OnMenuKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_openMenu is null) return;
        var control = IsDown(VirtualKey.Control);
        switch (e.Key)
        {
            case VirtualKey.Down:
                e.Handled = true;
                if (_menuVisible.Count > 0) _menuSelection = Math.Min(_menuSelection + 1, _menuVisible.Count - 1);
                RenderMenu();
                break;
            case VirtualKey.Up:
                e.Handled = true;
                _menuSelection = Math.Max(_menuSelection - 1, 0);
                RenderMenu();
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                if (_menuSelection < _menuVisible.Count) PerformMenuItem(_menuVisible[_menuSelection]);
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                // Escape clears a menu search before it closes the menu.
                if (MenuSearch.Text.Length > 0) MenuSearch.Text = "";
                else CloseMenu();
                break;
            case VirtualKey.K when control:
                e.Handled = true;
                CloseMenu();
                break;
            case VirtualKey.Tab:
                e.Handled = true;
                break;
        }
    }

    // MARK: - Appearance

    private void FocusSearch(bool selectAll = false)
    {
        if (!SearchBox.IsLoaded || !SearchBox.Focus(FocusState.Programmatic))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                SearchBox.Focus(FocusState.Programmatic);
                if (selectAll) SearchBox.SelectAll();
            });
            return;
        }
        if (selectAll) SearchBox.SelectAll();
    }

    /// <summary>Dark is the design; Light inverts the ink. Nothing about geometry or motion changes.</summary>
    private void ApplyTheme()
    {
        _theme = Theme.For(Root.ActualTheme);
        _backdrop.SetTheme(_theme.IsDark);
        // The system hairline, toned to the surface: COLORREF is 0x00BBGGRR.
        var border = _theme.IsDark ? 0x003C3C3C : 0x00C8C8C8;
        Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref border, sizeof(int));
        Root.Background = new SolidColorBrush(_theme.PanelScrim);
        SearchBox.Foreground = _theme.TextPrimary;
        SearchBox.Resources["TextControlForegroundFocused"] = _theme.TextPrimary;
        SearchBox.Resources["TextControlForegroundPointerOver"] = _theme.TextPrimary;
        Prompt.Foreground = _theme.TextTertiary;
        SearchGlyph.Foreground = _theme.TextSecondary;
        BackGlyph.Foreground = _theme.TextSecondary;
        EmptyText.Foreground = _theme.TextSecondary;
        TabHintLabel.Foreground = _theme.TextSecondary;
        TabHintCap.BorderBrush = _theme.Border;
        TabHintCapText.Foreground = _theme.TextSecondary;
        FilterButton.Background = _theme.ControlSurface;
        FilterLabel.Foreground = _theme.TextPrimary;
        FilterChevron.Foreground = _theme.TextSecondary;

        MenuButton.Background = _theme.Glass;
        MenuButton.BorderBrush = _theme.CardStroke;
        MenuBarTop.Fill = _theme.TextSecondary;
        MenuBarBottom.Fill = _theme.TextSecondary;
        ActionCapsule.Background = _theme.Glass;
        ActionCapsule.BorderBrush = _theme.CardStroke;
        PrimaryLabel.Foreground = _theme.TextPrimary;
        ActionsLabel.Foreground = _theme.TextSecondary;
        ActionsLabel.Text = L.Actions;
        SetCaps(PrimaryCaps, ["↵"]);
        SetCaps(ActionsCaps, ["Ctrl", "K"]);
        NoticePill.Background = _theme.Glass;
        NoticeText.Foreground = _theme.TextPrimary;

        MenuPanel.Background = _theme.Glass;
        MenuPanel.BorderBrush = _theme.CardStroke;
        MenuSearch.Foreground = _theme.TextPrimary;
        MenuSearchPrompt.Foreground = _theme.TextTertiary;
        MenuSearchSeparator.Fill = _theme.Separator;

        PreviewSeparator.Fill = _theme.Separator;
        PreviewStage.Background = _theme.CardFill;
        PreviewText.Foreground = _theme.TextPrimary;
        PreviewInfoTitle.Foreground = _theme.TextSecondary;

        Render(SelectedRow?.Id, preserveScroll: true);
        _previewPath = null;
        UpdatePreview();
    }

    private void SetCaps(StackPanel host, IReadOnlyList<string> caps)
    {
        host.Children.Clear();
        var chips = new KeyCaps { Filled = true };
        chips.Bind(caps, _theme);
        host.Children.Add(chips);
    }
}
