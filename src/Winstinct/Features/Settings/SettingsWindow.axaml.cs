using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Winstinct.Core.Settings;
using Winstinct.UI;

namespace Winstinct.Features.Settings;

/// <summary>
/// Winstinct's native Avalonia 12 Settings window: 24 sidebar tabs across 4 sections, live fuzzy
/// + Pinyin settings search, Back/Forward history navigation, and full Dark/Light theme support.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private static readonly SettingsGroup[] Groups =
    [
        SettingsGroup.General,
        SettingsGroup.Launcher,
        SettingsGroup.Features,
        SettingsGroup.System,
    ];

    private readonly AppCore _core;
    private readonly SettingsPaneContext _panes;
    private readonly List<string> _history = [];
    private readonly DispatcherTimer _toastTimer;

    private int _historyIndex = -1;
    private string _activeTabId = "general";
    private PaletteTheme _theme = PaletteTheme.Dark;
    private bool _syncingTheme;
    private bool _toastIsError;

    public bool IsOpen { get; private set; } = true;

    /// <summary>Root visual captured by <see cref="SettingsFeature.RenderPreviewPngAsync"/>.</summary>
    internal Control CaptureRoot => WindowRoot;

    public SettingsWindow(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        InitializeComponent();
        SubWindowChrome.ConfigureTranslucentWindow(this, titleBarHeight: 34);

        SettingsUiKit.ApplyWindowIcon(this);
        if (SettingsUiKit.AppLogoBitmap is { } logo) SidebarLogo.Source = logo;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBanner.IsVisible = false;
        };

        _panes = new SettingsPaneContext(
            core,
            () => _theme,
            MutateSettings,
            ShowToast,
            RenderActivePane,
            RebuildAll);

        WireEvents();
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        SelectTab("general", recordHistory: true);
        ApplyChromeTheme();
    }

    private void WireEvents()
    {
        Closed += (_, _) =>
        {
            IsOpen = false;
            _toastTimer.Stop();
            _core.SettingsChanged -= OnCoreSettingsChanged;
            _core.Index.Changed -= OnIndexChanged;
        };

        ActualThemeVariantChanged += (_, _) =>
        {
            if (_syncingTheme) return;
            _theme = ResolveTheme();
            ApplyChromeTheme();
            RenderSidebar();
            RenderActivePane();
        };

        _core.SettingsChanged += OnCoreSettingsChanged;
        _core.Index.Changed += OnIndexChanged;

        BackNavButton.Click += (_, _) => NavigateBack();
        ForwardNavButton.Click += (_, _) => NavigateForward();

        void DragWindow(object? _, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is Grid or TextBlock or StackPanel or Image)
            {
                BeginMoveDrag(e);
            }
        }
        SidebarTopBar.PointerPressed += DragWindow;
        RightTitleDragBar.PointerPressed += DragWindow;
        HeaderBar.PointerPressed += DragWindow;

        SidebarSearchBox.TextChanged += (_, _) =>
        {
            var hasText = !string.IsNullOrEmpty(SidebarSearchBox.Text);
            SidebarSearchPrompt.IsVisible = !hasText;
            SidebarSearchClear.IsVisible = hasText;
            RenderSidebar();
        };

        SidebarSearchClear.Click += (_, _) =>
        {
            SidebarSearchBox.Text = "";
            SidebarSearchBox.Focus();
        };

        AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnCoreSettingsChanged(SettingsDiff diff)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen) return;
            if (diff.Affects(SettingsSection.Appearance))
            {
                SyncRequestedThemeFromSettings();
            }
            if (diff.Affects(SettingsSection.General) || diff.Affects(SettingsSection.Appearance))
            {
                _theme = ResolveTheme();
                ApplyChromeTheme();
                RenderSidebar();
                if (diff.Affects(SettingsSection.Appearance) && _activeTabId == "appearance")
                {
                    RenderActivePane();
                }
            }
        });
    }

    private void OnIndexChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen) return;
            if (_activeTabId is "applications" or "windows-settings" or "commands" or "launcher-overview"
                or "window-management" or "system-actions" or "custom-commands")
            {
                RenderActivePane();
            }
        });
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        if (mods == KeyModifiers.Alt && e.Key == Key.Left)
        {
            NavigateBack();
            e.Handled = true;
            return;
        }
        if (mods == KeyModifiers.Alt && e.Key == Key.Right)
        {
            NavigateForward();
            e.Handled = true;
            return;
        }
        if (mods == KeyModifiers.Control && e.Key == Key.F)
        {
            SidebarSearchBox.Focus();
            SidebarSearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && SidebarSearchBox.IsFocused && !string.IsNullOrEmpty(SidebarSearchBox.Text))
        {
            SidebarSearchBox.Text = "";
            e.Handled = true;
        }
    }

    public void SelectTab(string tabId, bool recordHistory = true)
    {
        var tab = SettingsCatalog.FindById(tabId);
        if (recordHistory)
        {
            if (_historyIndex < 0 || !string.Equals(_history[_historyIndex], tab.Id, StringComparison.OrdinalIgnoreCase))
            {
                if (_historyIndex + 1 < _history.Count)
                {
                    _history.RemoveRange(_historyIndex + 1, _history.Count - (_historyIndex + 1));
                }
                _history.Add(tab.Id);
                _historyIndex = _history.Count - 1;
            }
        }
        else if (_history.Count == 0)
        {
            _history.Add(tab.Id);
            _historyIndex = 0;
        }

        _activeTabId = tab.Id;
        UpdateNavButtons();
        RenderSidebar();
        RenderActivePane();
        ContentScroller.Offset = new Vector(0, 0);
    }

    internal void ForceThemeRefresh(bool isDark)
    {
        _syncingTheme = true;
        try
        {
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        }
        finally
        {
            _syncingTheme = false;
        }
        _theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;
        ApplyChromeTheme();
        RenderSidebar();
        RenderActivePane();
    }

    private void NavigateBack()
    {
        if (_historyIndex <= 0) return;
        _historyIndex--;
        SelectTab(_history[_historyIndex], recordHistory: false);
    }

    private void NavigateForward()
    {
        if (_historyIndex + 1 >= _history.Count) return;
        _historyIndex++;
        SelectTab(_history[_historyIndex], recordHistory: false);
    }

    private void UpdateNavButtons()
    {
        BackNavButton.IsEnabled = _historyIndex > 0;
        ForwardNavButton.IsEnabled = _historyIndex >= 0 && _historyIndex + 1 < _history.Count;
    }

    private void MutateSettings(Action<WinstinctSettings> edit, string? toastMessage)
    {
        var copy = _core.Settings.Clone();
        edit(copy);
        _core.ApplySettings(copy, save: true);
        if (!string.IsNullOrWhiteSpace(toastMessage))
        {
            ShowToast(toastMessage, isError: false);
        }
    }

    private void RebuildAll()
    {
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        ApplyChromeTheme();
        RenderSidebar();
        RenderActivePane();
    }

    private void SyncRequestedThemeFromSettings()
    {
        _syncingTheme = true;
        try
        {
            RequestedThemeVariant = SettingsUiKit.ToThemeVariant(_core.Settings.ThemeMode);
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    private PaletteTheme ResolveTheme() => SettingsUiKit.ResolveWindowTheme(this);

    private void ApplyChromeTheme()
    {
        var theme = _theme;
        Title = L.WinstinctSettings;
        WindowRoot.Background = SettingsUiKit.WindowCanvas(theme, _core.Settings.LiquidGlassIntensity);
        SidebarHost.Background = SettingsUiKit.SidebarCanvas(theme);
        GlassOverlay.IsDark = theme.IsDark;
        SidebarDivider.Fill = theme.Separator;
        HeaderDivider.Fill = theme.Separator;

        SidebarTitle.Foreground = theme.TextPrimary;
        BackNavGlyph.Foreground = theme.TextSecondary;
        ForwardNavGlyph.Foreground = theme.TextSecondary;

        SidebarSearchGlyph.Foreground = theme.TextSecondary;
        SidebarSearchPrompt.Text = L.T("Search settings…", "搜索设置…");
        SidebarSearchPrompt.Foreground = theme.TextTertiary;
        SidebarSearchBox.Foreground = theme.TextPrimary;
        SidebarSearchBox.CaretBrush = theme.TextPrimary;
        SidebarSearchClear.Foreground = theme.TextSecondary;
        SidebarSearchClearGlyph.Foreground = theme.TextSecondary;

        HeaderTitle.Foreground = theme.TextPrimary;
        HeaderSubtitle.Foreground = theme.TextSecondary;

        ToastBanner.IsDark = theme.IsDark;
        ToastGlyph.Foreground = _toastIsError ? theme.Destructive : theme.Success;
        ToastText.Foreground = _toastIsError ? theme.Destructive : theme.TextPrimary;
    }

    private void RenderSidebar()
    {
        SidebarList.Children.Clear();
        var theme = _theme;
        var matches = SettingsCatalog.Filter(SidebarSearchBox.Text);

        if (matches.Count == 0)
        {
            SidebarList.Children.Add(new TextBlock
            {
                Text = L.NoResults,
                FontSize = 12.5,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20),
            });
            return;
        }

        Border? activeBorder = null;
        void AddTabRow(SettingsTabItem tab)
        {
            var rowBorder = BuildSidebarRow(tab, theme);
            if (string.Equals(tab.Id, _activeTabId, StringComparison.OrdinalIgnoreCase)) activeBorder = rowBorder;
            SidebarList.Children.Add(rowBorder);
        }

        if (!string.IsNullOrWhiteSpace(SidebarSearchBox.Text))
        {
            foreach (var tab in matches) AddTabRow(tab);
        }
        else
        {
            var isFirst = true;
            foreach (var group in Groups)
            {
                var groupTabs = matches.Where(t => t.Group == group).ToList();
                if (groupTabs.Count == 0) continue;

                SidebarList.Children.Add(new TextBlock
                {
                    Text = SettingsCatalog.GroupTitle(group),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = theme.TextTertiary,
                    Margin = new Thickness(10, isFirst ? 2 : 12, 10, 4),
                });
                isFirst = false;

                foreach (var tab in groupTabs) AddTabRow(tab);
            }
        }

        if (activeBorder is { } activeRow)
        {
            Dispatcher.UIThread.Post(() => activeRow.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    private Border BuildSidebarRow(SettingsTabItem tab, PaletteTheme theme)
    {
        var active = string.Equals(tab.Id, _activeTabId, StringComparison.OrdinalIgnoreCase);

        var row = new Grid { ColumnSpacing = 9 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        row.Children.Add(SettingsUiKit.CreateIconBadge(tab.Glyph, tab.Tint, size: 22));

        var title = new TextBlock
        {
            Text = tab.Title,
            FontSize = 13,
            FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = active ? theme.TextPrimary : theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(title, 1);
        row.Children.Add(title);

        var border = new Border
        {
            Height = 34,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Row),
            Background = active ? theme.Selection : PaletteTheme.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = row,
        };

        border.PointerEntered += (_, _) =>
        {
            if (!active) border.Background = theme.RowHover;
        };
        border.PointerExited += (_, _) =>
        {
            if (!active) border.Background = PaletteTheme.Transparent;
        };
        border.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            SelectTab(tab.Id, recordHistory: true);
        };

        return border;
    }

    private void RenderActivePane()
    {
        var tab = SettingsCatalog.FindById(_activeTabId);
        HeaderIconHost.Content = SettingsUiKit.CreateIconBadge(tab.Glyph, tab.Tint, size: 34);
        HeaderTitle.Text = tab.Title;
        HeaderSubtitle.Text = tab.Subtitle;

        ContentHost.Children.Clear();
        foreach (var control in SettingsPaneBuilder.Build(tab.Id, _panes))
        {
            ContentHost.Children.Add(control);
        }
    }

    private void ShowToast(string message, bool isError)
    {
        _toastIsError = isError;
        ToastGlyph.Text = isError ? "\uEA39" : "\uE73E";
        ToastGlyph.Foreground = isError ? _theme.Destructive : _theme.Success;
        ToastText.Text = message;
        ToastText.Foreground = isError ? _theme.Destructive : _theme.TextPrimary;
        ToastBanner.IsDark = _theme.IsDark;
        ToastBanner.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(isError ? 4.5 : 3.4);
        _toastTimer.Start();
    }
}
