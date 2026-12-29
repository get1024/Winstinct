using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.Widgets;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Widgets;

/// <summary>
/// Interactive Liquid Glass 12-track visual dashboard slot editor (`Manage Widgets`):
/// live preview of the widget row, add up to 4 cards across all 12 kinds, remove, move left/right,
/// resize column spans (`3/4/6/8/12`), Undo, and Reset Defaults.
/// </summary>
public sealed class ManageWidgetsScreen : IPaletteScreen
{
    private static readonly int[] SpanChoices = [3, 4, 6, 8, 12];

    private readonly AppCore _core;
    private readonly SystemTelemetryService _telemetry;
    private readonly IPaletteHost _host;
    private readonly ScrollViewer _root;
    private readonly StackPanel _contentStack;
    private PaletteTheme _theme;

    public string Placeholder => L.T("Manage 12-Track Widgets", "管理 12 栏仪表盘小组件");
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.T("Done", "完成");
    public event Action? RowsChanged { add { } remove { } }

    public ManageWidgetsScreen(AppCore core, SystemTelemetryService telemetry, IPaletteHost host)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _theme = host.CurrentTheme;

        _contentStack = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(14, 10, 14, 14),
        };
        _root = new ScrollViewer
        {
            Focusable = false,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _contentStack,
        };
        EdgeDissolve.AttachToScrollViewer(_root, topBand: 28, bottomBand: 28);

        Rebuild();
    }

    public void Update(string query) => Rebuild();
    public string PrimaryTitle(Row row) => CustomPrimaryTitle;
    public void Activate(Row row) => ActivateCustomPrimary();
    public void ActivateCustomPrimary() => _host.PopScreen();
    public IReadOnlyList<MenuItem> Actions(Row row) => [];
    public void Deactivate() { }

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new(L.T("Undo Last Change", "撤销上次修改"), "\uE7A7", PerformUndo)
        {
            Shortcut = new Chord(Windows.System.VirtualKey.Z, Control: true),
        },
        new(L.T("Reset to Defaults", "恢复默认布局"), "\uE777", PerformReset),
        new(L.T("Widget Settings", "小组件设置"), "\uE713", () => _host.OpenSettings("calendar-widgets")),
    ];

    public void OnThemeChanged(PaletteTheme theme)
    {
        _theme = theme;
        Rebuild();
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z)
        {
            PerformUndo();
            e.Handled = true;
            return true;
        }
        return false;
    }

    private void PerformUndo()
    {
        if (_core.WidgetLayouts.Undo())
        {
            _host.ShowNotice(L.T("Reverted widget layout", "已撤销小组件布局更改"));
            Rebuild();
        }
    }

    private void PerformReset()
    {
        _core.WidgetLayouts.ResetToDefaults();
        _host.ShowNotice(L.T("Widget layout reset to defaults", "已恢复默认小组件布局"));
        Rebuild();
    }

    private void Rebuild()
    {
        _contentStack.Children.Clear();
        var theme = _theme;
        var slots = _core.WidgetLayouts.Slots;

        // 1. Header bar with slot counter + Undo / Reset / Settings buttons.
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headLeft = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        headLeft.Children.Add(new TextBlock
        {
            Text = L.T("12-Track Liquid Glass Dashboard", "12 栏液态玻璃仪表盘小组件"),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
        });
        var totalSpan = slots.Sum(s => s.SpanColumns);
        headLeft.Children.Add(new TextBlock
        {
            Text = L.T(
                $"{slots.Count} / {WidgetLayoutEngine.MaxSlots} active cards · Total span: {totalSpan} / 12 columns",
                $"当前 {slots.Count} / {WidgetLayoutEngine.MaxSlots} 张卡片 · 总栏宽 {totalSpan} / 12 栏"),
            FontSize = 12,
            Foreground = theme.TextSecondary,
        });
        header.Children.Add(headLeft);

        var headButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = PaletteTheme.Spacing.Sm, VerticalAlignment = VerticalAlignment.Center };
        var undoBtn = CreateActionBarButton(L.T("Undo", "撤销"), PerformUndo, theme);
        undoBtn.IsEnabled = _core.WidgetLayouts.CanUndo;
        headButtons.Children.Add(undoBtn);
        headButtons.Children.Add(CreateActionBarButton(L.T("Reset Defaults", "恢复默认"), PerformReset, theme));
        headButtons.Children.Add(CreateTintedPillButton(L.T("Settings", "设置"), () => _host.OpenSettings("calendar-widgets"), theme, destructive: false));
        Grid.SetColumn(headButtons, 1);
        header.Children.Add(headButtons);
        _contentStack.Children.Add(header);

        // 2. Live 12-track row preview embedded directly.
        var liveRow = new WidgetRowView(_core, _telemetry, _host, theme)
        {
            Margin = new Thickness(0),
        };
        var previewFrame = PreviewUi.CreateGlassCard(liveRow, padding: new Thickness(PaletteTheme.Spacing.Md));
        _contentStack.Children.Add(previewFrame);

        // 3. Active slots editor card (Move Left / Right, Resize 3/4/6/8/12, Remove).
        var slotRows = new StackPanel { Spacing = 0 };
        var maxSpan = WidgetLayoutEngine.TotalColumns - WidgetLayoutEngine.MinSpanColumns * (slots.Count - 1);

        for (var i = 0; i < slots.Count; i++)
        {
            if (i > 0)
            {
                slotRows.Children.Add(new Rectangle
                {
                    Height = 1,
                    Fill = theme.Separator,
                    Margin = new Thickness(12, 0),
                });
            }

            var index = i;
            var slot = slots[i];
            var row = new Grid { Margin = new Thickness(12, 8), ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(SubWindowChrome.CreateIconBadge(WidgetsFeature.KindGlyph(slot.Kind), WidgetsFeature.KindTint(slot.Kind), 24));

            var titleStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = slot.TitleOverride ?? LocalizedTitle(slot.Kind),
                FontSize = 13,
                FontWeight = FontWeight.Medium,
                Foreground = theme.TextPrimary,
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = L.T($"Span: {slot.SpanColumns} / 12 columns", $"栏宽：{slot.SpanColumns} / 12 栏"),
                FontSize = 11,
                Foreground = theme.TextTertiary,
            });
            Grid.SetColumn(titleStack, 1);
            row.Children.Add(titleStack);

            // Span size buttons (3 / 4 / 6 / 8 / 12)
            var spanPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = PaletteTheme.Spacing.Xs, VerticalAlignment = VerticalAlignment.Center };
            foreach (var spanOpt in SpanChoices)
            {
                var capturedSpan = spanOpt;
                var feasible = capturedSpan <= maxSpan && (slots.Count > 1 || capturedSpan == 12);
                var active = slot.SpanColumns == capturedSpan;
                var btn = CreateActionBarButton(
                    $"{capturedSpan}",
                    () =>
                    {
                        _core.WidgetLayouts.ResizeSlot(slot.Id, capturedSpan);
                        Rebuild();
                    },
                    theme,
                    selected: active,
                    compact: true);
                btn.MinWidth = 28;
                btn.IsEnabled = feasible;
                spanPanel.Children.Add(btn);
            }
            Grid.SetColumn(spanPanel, 2);
            row.Children.Add(spanPanel);

            // Reorder & remove buttons
            var actionsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = PaletteTheme.Spacing.Xs, VerticalAlignment = VerticalAlignment.Center };
            var leftBtn = CreateActionBarButton(
                "←",
                () =>
                {
                    _core.WidgetLayouts.MoveSlot(slot.Id, index - 1);
                    Rebuild();
                },
                theme,
                compact: true);
            leftBtn.Width = 28;
            leftBtn.IsEnabled = index > 0;

            var rightBtn = CreateActionBarButton(
                "→",
                () =>
                {
                    _core.WidgetLayouts.MoveSlot(slot.Id, index + 1);
                    Rebuild();
                },
                theme,
                compact: true);
            rightBtn.Width = 28;
            rightBtn.IsEnabled = index < slots.Count - 1;

            var rmBtn = CreateTintedPillButton(
                "×",
                () =>
                {
                    try
                    {
                        _core.WidgetLayouts.RemoveSlot(slot.Id);
                        Rebuild();
                    }
                    catch (InvalidOperationException ex)
                    {
                        _host.ShowNotice(ex.Message, isError: true);
                    }
                },
                theme,
                destructive: true);
            rmBtn.Width = 28;
            rmBtn.Padding = new Thickness(0);
            rmBtn.IsEnabled = slots.Count > 1;

            actionsPanel.Children.Add(leftBtn);
            actionsPanel.Children.Add(rightBtn);
            actionsPanel.Children.Add(rmBtn);
            Grid.SetColumn(actionsPanel, 3);
            row.Children.Add(actionsPanel);

            slotRows.Children.Add(row);
        }

        _contentStack.Children.Add(PreviewUi.CreateGlassCard(slotRows));

        // 4. Add Widget Catalog section (all built-in kinds + Extension).
        var canAdd = slots.Count < WidgetLayoutEngine.MaxSlots;
        _contentStack.Children.Add(new TextBlock
        {
            Text = canAdd
                ? L.T("Add a Widget Card", "添加小组件卡片")
                : L.T("Add a Widget Card (Maximum 4 reached — remove one above first)", "添加小组件卡片（已达上限 4 张，请先移除一张）"),
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(2, 2, 2, -4),
        });

        var catalogWrap = new WrapPanel { Margin = new Thickness(10, 10, 4, 4) };
        foreach (var info in WidgetCatalog.All)
        {
            var captured = info;
            var chipContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
            chipContent.Children.Add(SubWindowChrome.CreateIconBadge(WidgetsFeature.KindGlyph(captured.Kind), WidgetsFeature.KindTint(captured.Kind), 20));
            chipContent.Children.Add(new TextBlock
            {
                Text = LocalizedTitle(captured.Kind),
                FontSize = 12,
                FontWeight = FontWeight.Medium,
                Foreground = theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var addBtn = new Button
            {
                Content = chipContent,
                MinHeight = 30,
                Padding = new Thickness(9, 4),
                Margin = new Thickness(0, 0, 6, 6),
                CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
                Focusable = false,
                IsEnabled = canAdd,
            };
            addBtn.Classes.Add("glass-pill");
            ToolTip.SetTip(addBtn, captured.Description);
            addBtn.Click += (_, _) =>
            {
                try
                {
                    var id = $"{captured.Kind.ToString().ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..6]}";
                    _core.WidgetLayouts.AddSlot(new WidgetSlot(id, captured.Kind, captured.RecommendedSpanColumns));
                    var displayTitle = LocalizedTitle(captured.Kind);
                    _host.ShowNotice(L.T($"Added {displayTitle}", $"已添加 {displayTitle}"));
                    Rebuild();
                }
                catch (Exception ex)
                {
                    _host.ShowNotice(ex.Message, isError: true);
                }
            };
            catalogWrap.Children.Add(addBtn);
        }

        _contentStack.Children.Add(PreviewUi.CreateGlassCard(catalogWrap));
    }

    private static Button CreateActionBarButton(
        string label,
        Action onClick,
        PaletteTheme theme,
        bool selected = false,
        bool compact = false)
    {
        var text = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = selected ? FontWeight.SemiBold : FontWeight.Medium,
            Foreground = selected ? theme.TextPrimary : theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return PreviewUi.CreateBarButton(text, onClick, rounded: true, compact: compact, selected: selected);
    }

    private static Button CreateTintedPillButton(string label, Action onClick, PaletteTheme theme, bool destructive)
    {
        var button = new Button
        {
            Content = label,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            Height = PaletteTheme.Size.BarButtonHeight,
            MinHeight = PaletteTheme.Size.BarButtonHeight,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            Foreground = destructive ? theme.Destructive : theme.Accent,
            Background = destructive ? theme.DangerSurface : theme.TintedSurface(IconTint.Blue),
            BorderBrush = destructive ? theme.DangerBorder : theme.TintedBorder(IconTint.Blue),
            BorderThickness = new Thickness(1),
            Focusable = false,
        };
        button.Classes.Add("glass-pill");
        button.Click += (_, _) => onClick();
        return button;
    }

    private static string LocalizedTitle(WidgetKind kind) => kind switch
    {
        WidgetKind.Cpu => "CPU",
        WidgetKind.Memory => L.T("Memory", "内存"),
        WidgetKind.Network => L.T("Network", "网络"),
        WidgetKind.WorldClocks => L.T("World Clocks", "世界时钟"),
        WidgetKind.Weather => L.T("Weather", "天气"),
        WidgetKind.Agenda => L.T("Agenda", "日程"),
        WidgetKind.NowPlaying => L.T("Now Playing", "正在播放"),
        WidgetKind.Notes => L.T("Notes", "速记"),
        WidgetKind.AIUsage => L.T("AI Usage", "AI 用量"),
        WidgetKind.AIChatSessions => L.T("AI Chats", "AI 对话"),
        WidgetKind.FlightTracker => L.T("Flight Tracker", "航班追踪"),
        WidgetKind.Extension => L.T("Extension", "扩展"),
        _ => WidgetCatalog.GetDefaultTitle(kind),
    };
}
