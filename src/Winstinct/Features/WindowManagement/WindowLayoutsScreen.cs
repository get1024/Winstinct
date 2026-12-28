using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Search;
using Winstinct.Core.WindowManagement;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.WindowManagement;

/// <summary>
/// Split-pane palette screen for capturing, previewing, applying, renaming, and deleting saved
/// multi-window layouts (<see cref="WindowLayoutEntry"/>) with scaled monitor wireframe diagrams.
/// </summary>
public sealed class WindowLayoutsScreen : IPaletteScreen
{
    private sealed record CaptureActionTag;

    private static readonly IconTint[] SlotPalette =
    [
        IconTint.Blue,
        IconTint.Purple,
        IconTint.Teal,
        IconTint.Orange,
        IconTint.Green,
        IconTint.Pink,
        IconTint.Indigo,
        IconTint.Cyan,
    ];

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private string _query = string.Empty;
    private IReadOnlyList<MonitorWorkArea> _liveMonitors = [];
    private IReadOnlyList<WindowLayoutSlot> _livePreviewSlots = [];
    private bool _needsLiveRefresh = true;

    public WindowLayoutsScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
    }

    public string Placeholder => L.T("Search layouts or type a name to capture…", "搜索窗口布局或输入名称以捕获…");
    public bool UsesSplitPane => true;
    public string? EmptyMessage => L.T("No matching layouts", "未找到匹配的窗口布局");
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged { add { } remove { } }

    public void Update(string query)
    {
        _query = query ?? string.Empty;
        if (_needsLiveRefresh)
        {
            RefreshLiveSnapshot();
        }
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: CaptureActionTag } => L.T("Capture Layout", "捕获布局"),
        CustomRow { Tag: WindowLayoutEntry } => L.T("Apply Layout", "应用布局"),
        MessageRow { ActionTitle: { } title } => title,
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: CaptureActionTag }:
                TriggerCaptureFromCurrentQuery();
                break;
            case CustomRow { Tag: WindowLayoutEntry layout }:
                ApplyLayout(layout);
                break;
            case MessageRow { Perform: { } perform }:
                perform();
                break;
        }
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.N)
        {
            OpenCaptureForm();
            return true;
        }
        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.N)
        {
            QuickCaptureAutoNamed();
            return true;
        }
        return false;
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        if (row is CustomRow { Tag: CaptureActionTag })
        {
            return
            [
                new MenuItem(L.T("Capture Current Windows…", "捕获当前窗口…"), "\uE710", TriggerCaptureFromCurrentQuery)
                {
                    Shortcut = new Chord(VirtualKey.Enter),
                },
                new MenuItem(L.T("Quick Capture (Auto Name)", "快速捕获（自动命名）"), "\uE722", QuickCaptureAutoNamed)
                {
                    Shortcut = new Chord(VirtualKey.N, Control: true, Shift: true),
                },
            ];
        }

        if (row is not CustomRow { Tag: WindowLayoutEntry layout })
        {
            return
            [
                new MenuItem(L.T("Capture Current Windows", "捕获当前窗口"), "\uE710", OpenCaptureForm)
                {
                    Shortcut = new Chord(VirtualKey.N, Control: true),
                },
            ];
        }

        return
        [
            new MenuItem(L.T("Apply Layout", "应用布局"), "\uE737", () => ApplyLayout(layout))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new MenuItem(L.T("Capture Current Windows", "捕获当前窗口"), "\uE710", OpenCaptureForm)
            {
                Shortcut = new Chord(VirtualKey.N, Control: true),
                StartsSection = true,
            },
            new MenuItem(L.T("Update with Current Windows", "用当前窗口更新此布局"), "\uE72C", () => UpdateLayout(layout))
            {
                Shortcut = new Chord(VirtualKey.U, Control: true),
            },
            new MenuItem(L.T("Rename Layout", "重命名布局"), "\uE70F", () => OpenRenameForm(layout))
            {
                Shortcut = new Chord(VirtualKey.E, Control: true),
            },
            new MenuItem(L.Delete, "\uE74D", () => DeleteLayout(layout))
            {
                Shortcut = new Chord(VirtualKey.Delete, Control: true),
                IsDestructive = true,
                StartsSection = true,
            },
        ];
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is CustomRow { Tag: CaptureActionTag })
        {
            return BuildCapturePreview(theme);
        }

        if (selectedRow is CustomRow { Tag: WindowLayoutEntry layout })
        {
            return BuildLayoutPreview(layout, theme);
        }

        return WindowManagementUi.BuildEmptyPreview(
            "\uE737",
            L.T("Select a layout to preview its window wireframe", "选择一个窗口布局以预览显示器线框图"),
            theme);
    }

    public void Deactivate()
    {
        _needsLiveRefresh = true;
    }

    // ==================== Row Construction ====================

    private void RefreshLiveSnapshot()
    {
        (_liveMonitors, _livePreviewSlots) = Win32WindowController.CaptureLiveSlots(includeTitleHints: false);
        _needsLiveRefresh = false;
    }

    private List<Row> BuildRows(string query)
    {
        var trimmed = query.Trim();
        var folded = SearchNormalization.Fold(trimmed);
        var rows = new List<Row>();

        var captureTitle = trimmed.Length > 0
            ? L.T($"Capture “{trimmed}”…", $"捕获为“{trimmed}”…")
            : L.T("Capture Current Windows as Layout…", "捕获当前窗口为布局…");

        rows.Add(new HeaderRow(L.T("Capture", "捕获"), IsFirst: true));
        rows.Add(new CustomRow(
            Id: "layout-action:capture",
            Title: captureTitle,
            Subtitle: null,
            Trailing: L.T($"{_livePreviewSlots.Count} open", $"{_livePreviewSlots.Count} 个窗口"),
            Glyph: "\uE710",
            Tint: IconTint.Cyan,
            Tag: new CaptureActionTag()));

        var layouts = _core.WindowLayouts.Layouts
            .OrderByDescending(l => l.UpdatedAt)
            .Where(l => folded.Length == 0 || MatchesLayout(l, folded))
            .ToList();

        if (layouts.Count > 0)
        {
            rows.Add(new HeaderRow(
                trimmed.Length == 0 ? L.T("Saved Layouts", "已保存布局") : L.Results,
                IsFirst: false));

            foreach (var layout in layouts)
            {
                var displayCount = layout.Slots
                    .Select(s => s.DisplayId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                var trailing = displayCount > 1
                    ? L.T($"{layout.Slots.Count}w · {displayCount}d", $"{layout.Slots.Count}窗 · {displayCount}屏")
                    : L.T($"{layout.Slots.Count} win", $"{layout.Slots.Count} 窗");

                rows.Add(new CustomRow(
                    Id: "layout:" + layout.Id,
                    Title: layout.Name,
                    Subtitle: null,
                    Trailing: trailing,
                    Glyph: "\uE737",
                    Tint: IconTint.Blue,
                    Tag: layout));
            }
        }

        return rows;
    }

    private static bool MatchesLayout(WindowLayoutEntry layout, string foldedQuery)
    {
        if (SearchNormalization.Fold(layout.Name).Contains(foldedQuery, StringComparison.Ordinal)) return true;
        foreach (var slot in layout.Slots)
        {
            if (SearchNormalization.Fold(slot.AppNameOrProcess).Contains(foldedQuery, StringComparison.Ordinal)) return true;
            if (!string.IsNullOrWhiteSpace(slot.TitleContains)
                && SearchNormalization.Fold(slot.TitleContains).Contains(foldedQuery, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    // ==================== Actions ====================

    private void TriggerCaptureFromCurrentQuery()
    {
        var trimmed = _query.Trim();
        if (trimmed.Length > 0)
        {
            CaptureWithName(trimmed);
            _host.Query = string.Empty;
            return;
        }

        OpenCaptureForm();
    }

    private void QuickCaptureAutoNamed()
    {
        CaptureWithName(NextDefaultLayoutName());
    }

    private void CaptureWithName(string name) => _host.Guard(() =>
    {
        if (!_core.WindowLayouts.IsAvailable)
        {
            _host.ShowNotice(_core.WindowLayouts.LoadError ?? L.T("Layouts store is unavailable", "布局存储不可用"), isError: true);
            return;
        }

        var saved = Win32WindowController.CaptureLayout(_core, name);
        _needsLiveRefresh = true;
        _host.ShowStatusNotice("\uE737", saved.Name, L.T($"{saved.Slots.Count} windows saved", $"已保存 {saved.Slots.Count} 个窗口"));
        _host.Rerender();
    });

    private void OpenCaptureForm()
    {
        RefreshLiveSnapshot();
        var defaultName = NextDefaultLayoutName();
        _host.PushScreen(new WindowLayoutNameScreen(
            _core,
            _host,
            existing: null,
            initialName: defaultName,
            windowCount: _livePreviewSlots.Count,
            onSaved: () => _needsLiveRefresh = true));
    }

    private void OpenRenameForm(WindowLayoutEntry layout)
    {
        _host.PushScreen(new WindowLayoutNameScreen(
            _core,
            _host,
            existing: layout,
            initialName: layout.Name,
            windowCount: layout.Slots.Count,
            onSaved: () => _needsLiveRefresh = true));
    }

    private void UpdateLayout(WindowLayoutEntry layout) => _host.Guard(() =>
    {
        var updated = Win32WindowController.UpdateLayoutWithCurrentWindows(_core, layout);
        _needsLiveRefresh = true;
        _host.ShowNotice(L.T(
            $"Updated “{updated.Name}” ({updated.Slots.Count} windows)",
            $"已更新“{updated.Name}”（{updated.Slots.Count} 个窗口）"));
        _host.Rerender();
    });

    private void ApplyLayout(WindowLayoutEntry layout) => _host.Guard(() =>
    {
        _host.Dismiss();
        var positioned = Win32WindowController.ApplyLayout(_core, layout);
        var subtitle = positioned > 0
            ? L.T($"Positioned {positioned} of {layout.Slots.Count} windows", $"已排列 {positioned}/{layout.Slots.Count} 个窗口")
            : L.T("No matching open windows found", "未找到匹配的已打开窗口");
        _core.ShowHud?.Invoke("\uE737", layout.Name, subtitle);
    });

    private void DeleteLayout(WindowLayoutEntry layout) => _host.Guard(() =>
    {
        if (_core.WindowLayouts.DeleteLayout(layout.Id))
        {
            _host.ShowNotice(L.T($"Deleted “{layout.Name}”", $"已删除“{layout.Name}”"));
            _host.Rerender();
        }
    });

    private string NextDefaultLayoutName() =>
        WindowManagementUi.NextUniqueName(
            _core.WindowLayouts.Layouts.Select(l => l.Name),
            _core.WindowLayouts.Layouts.Count,
            "Workspace Layout");

    // ==================== Wireframe Preview Rendering ====================

    private Control BuildCapturePreview(PaletteTheme theme)
    {
        var stack = new StackPanel { Spacing = 12 };

        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock
        {
            Text = L.T("Capture Current Windows", "捕获当前窗口布局"),
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
        });
        header.Children.Add(new TextBlock
        {
            Text = _query.Trim().Length > 0
                ? L.T($"Press Enter to save as “{_query.Trim()}”", $"按回车保存为“{_query.Trim()}”")
                : L.T("Press Enter to name and save, or Ctrl+Shift+N for quick auto-name.",
                      "按回车命名并保存，或按 Ctrl+Shift+N 自动命名捕获。"),
            FontSize = 12,
            Foreground = theme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        stack.Children.Add(header);

        if (_livePreviewSlots.Count > 0)
        {
            stack.Children.Add(BuildMonitorsWireframe(_livePreviewSlots, _liveMonitors, theme));
            stack.Children.Add(BuildSlotMetadataList(_livePreviewSlots, _liveMonitors, theme));
        }
        else
        {
            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
                Background = theme.CardFill,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 22),
                Child = new TextBlock
                {
                    Text = L.T("No visible non-minimized windows detected right now.", "当前未检测到可见的非最小化窗口。"),
                    FontSize = 12.5,
                    Foreground = theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                },
            });
        }

        return WindowManagementUi.WrapPreviewScroll(stack);
    }

    private Control BuildLayoutPreview(WindowLayoutEntry layout, PaletteTheme theme)
    {
        var stack = new StackPanel { Spacing = 12 };

        var displayCount = Math.Max(1, layout.Slots
            .Select(s => s.DisplayId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count());

        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(new TextBlock
        {
            Text = layout.Name,
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });

        var badges = new WrapPanel { Orientation = Orientation.Horizontal };
        badges.Children.Add(WindowManagementUi.CreatePill(
            L.T($"{layout.Slots.Count} Window{(layout.Slots.Count == 1 ? "" : "s")}", $"{layout.Slots.Count} 个窗口"),
            theme,
            IconTint.Blue));
        badges.Children.Add(WindowManagementUi.CreatePill(
            L.T($"{displayCount} Display{(displayCount == 1 ? "" : "s")}", $"{displayCount} 个显示器"),
            theme,
            IconTint.Teal));
        if (_core.Settings.WindowManagement.GapPx > 0)
        {
            badges.Children.Add(WindowManagementUi.CreatePill(
                L.T($"Gap {_core.Settings.WindowManagement.GapPx}px", $"间距 {_core.Settings.WindowManagement.GapPx}px"),
                theme));
        }
        header.Children.Add(badges);
        stack.Children.Add(header);

        // Scaled miniature monitor wireframe(s).
        if (layout.Slots.Count > 0)
        {
            stack.Children.Add(BuildMonitorsWireframe(layout.Slots, _liveMonitors, theme));
            stack.Children.Add(BuildSlotMetadataList(layout.Slots, _liveMonitors, theme));
        }

        // Metadata info table.
        var info = new StackPanel { Spacing = 0 };
        info.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 2, 0, 4),
        });
        info.Children.Add(PreviewUi.MakeInfoRow(L.T("Windows", "窗口数量"), layout.Slots.Count.ToString(CultureInfo.InvariantCulture), theme));
        info.Children.Add(PreviewUi.MakeInfoRow(L.T("Displays", "显示器数量"), displayCount.ToString(CultureInfo.InvariantCulture), theme));
        if (layout.UpdatedAt != default)
        {
            info.Children.Add(PreviewUi.MakeInfoRow(
                L.Modified,
                layout.UpdatedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture),
                theme));
        }
        stack.Children.Add(info);

        return WindowManagementUi.WrapPreviewScroll(stack);
    }

    private static Control BuildMonitorsWireframe(
        IReadOnlyList<WindowLayoutSlot> slots,
        IReadOnlyList<MonitorWorkArea> liveMonitors,
        PaletteTheme theme)
    {
        var groups = slots
            .Select((slot, index) => (Slot: slot, ColorIndex: index))
            .GroupBy(x => x.Slot.DisplayId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var container = new StackPanel { Spacing = 10 };
        var multiMonitor = groups.Count > 1;
        var canvasWidth = multiMonitor ? 390.0 : 400.0;

        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            var displayId = group.Key;
            var liveMatch = liveMonitors.FirstOrDefault(m =>
                string.Equals(m.DisplayId, displayId, StringComparison.OrdinalIgnoreCase));

            var aspect = liveMatch is not null && liveMatch.WorkArea.Height > 0
                ? Math.Clamp((double)liveMatch.WorkArea.Width / liveMatch.WorkArea.Height, 0.75, 2.4)
                : 16.0 / 10.0;

            var canvasHeight = Math.Clamp(Math.Round(canvasWidth / aspect), 130.0, multiMonitor ? 170.0 : 220.0);
            var effectiveWidth = Math.Min(canvasWidth, Math.Round(canvasHeight * aspect));

            var canvas = new Canvas
            {
                Width = effectiveWidth,
                Height = canvasHeight,
                ClipToBounds = true,
            };

            // Subtle desktop grid lines inside the miniature monitor.
            var midX = Math.Round(effectiveWidth / 2);
            var midY = Math.Round(canvasHeight / 2);
            var guideBrush = new SolidColorBrush(theme.IsDark
                ? Color.FromArgb(24, 255, 255, 255)
                : Color.FromArgb(24, 0, 0, 0));

            var vGuide = new Border { Width = 1, Height = canvasHeight, Background = guideBrush };
            Canvas.SetLeft(vGuide, midX);
            Canvas.SetTop(vGuide, 0);
            canvas.Children.Add(vGuide);

            var hGuide = new Border { Width = effectiveWidth, Height = 1, Background = guideBrush };
            Canvas.SetLeft(hGuide, 0);
            Canvas.SetTop(hGuide, midY);
            canvas.Children.Add(hGuide);

            // Render each WindowLayoutSlot rectangle scaled onto the miniature monitor canvas.
            foreach (var (slot, colorIndex) in group)
            {
                var x = Math.Clamp(slot.X, 0.0, 1.0);
                var y = Math.Clamp(slot.Y, 0.0, 1.0);
                var w = Math.Clamp(slot.Width, 0.05, Math.Max(0.05, 1.0 - x));
                var h = Math.Clamp(slot.Height, 0.08, Math.Max(0.08, 1.0 - y));

                const double pad = 2.0;
                var pxLeft = x * effectiveWidth + pad;
                var pxTop = y * canvasHeight + pad;
                var pxW = Math.Max(18.0, w * effectiveWidth - pad * 2);
                var pxH = Math.Max(16.0, h * canvasHeight - pad * 2);

                var tint = SlotPalette[colorIndex % SlotPalette.Length];
                var (topColor, bottomColor) = PaletteTheme.TileFill(tint);
                var fillBrush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0, Color = Color.FromArgb(theme.IsDark ? (byte)115 : (byte)96, topColor.R, topColor.G, topColor.B) },
                        new GradientStop { Offset = 1, Color = Color.FromArgb(theme.IsDark ? (byte)75 : (byte)64, bottomColor.R, bottomColor.G, bottomColor.B) },
                    },
                };
                var borderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)220 : (byte)195, topColor.R, topColor.G, topColor.B));

                var labelStack = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Spacing = 1,
                    Margin = new Thickness(4, 2),
                };

                var appLabel = string.IsNullOrWhiteSpace(slot.AppNameOrProcess)
                    ? L.T($"Window {colorIndex + 1}", $"窗口 {colorIndex + 1}")
                    : slot.AppNameOrProcess;

                labelStack.Children.Add(new TextBlock
                {
                    Text = appLabel,
                    FontSize = pxW < 76 ? 9.5 : 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = theme.IsDark ? Brushes.White : theme.TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1,
                });

                if (pxH >= 42 && pxW >= 58)
                {
                    labelStack.Children.Add(new TextBlock
                    {
                        Text = $"{Math.Round(slot.Width * 100):0}%×{Math.Round(slot.Height * 100):0}%",
                        FontFamily = PaletteTheme.MonoFont,
                        FontSize = 9.5,
                        Foreground = theme.IsDark
                            ? new SolidColorBrush(Color.FromArgb(205, 255, 255, 255))
                            : theme.TextSecondary,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    });
                }

                var slotBox = new Border
                {
                    Width = pxW,
                    Height = pxH,
                    CornerRadius = new CornerRadius(6),
                    Background = fillBrush,
                    BorderBrush = borderBrush,
                    BorderThickness = new Thickness(1.25),
                    ClipToBounds = true,
                    Child = labelStack,
                };

                var tooltipText = string.IsNullOrWhiteSpace(slot.TitleContains)
                    ? $"{appLabel} ({Math.Round(slot.X * 100):0}%, {Math.Round(slot.Y * 100):0}% · {Math.Round(slot.Width * 100):0}%×{Math.Round(slot.Height * 100):0}%)"
                    : $"{appLabel} — {slot.TitleContains}\n{Math.Round(slot.X * 100):0}%, {Math.Round(slot.Y * 100):0}% · {Math.Round(slot.Width * 100):0}%×{Math.Round(slot.Height * 100):0}%";
                ToolTip.SetTip(slotBox, tooltipText);

                Canvas.SetLeft(slotBox, pxLeft);
                Canvas.SetTop(slotBox, pxTop);
                canvas.Children.Add(slotBox);
            }

            var monitorBezel = WindowManagementUi.WrapMonitorBezel(canvas, theme);

            var displayLabel = liveMatch is not null
                ? (liveMatch.IsPrimary
                    ? $"{liveMatch.Name} ({L.T("Primary", "主显示器")} · {liveMatch.MonitorBounds.Width}×{liveMatch.MonitorBounds.Height})"
                    : $"{liveMatch.Name} ({liveMatch.MonitorBounds.Width}×{liveMatch.MonitorBounds.Height})")
                : Win32WindowController.FormatDisplayName(displayId, g + 1);

            var monitorBlock = new StackPanel { Spacing = 5 };
            monitorBlock.Children.Add(monitorBezel);
            monitorBlock.Children.Add(new TextBlock
            {
                Text = displayLabel,
                FontSize = 11,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            container.Children.Add(monitorBlock);
        }

        return container;
    }

    private static Control BuildSlotMetadataList(
        IReadOnlyList<WindowLayoutSlot> slots,
        IReadOnlyList<MonitorWorkArea> liveMonitors,
        PaletteTheme theme)
    {
        var section = new StackPanel { Spacing = 6 };
        section.Children.Add(new TextBlock
        {
            Text = L.T("Window Slots", "窗口槽位"),
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });

        var listCard = new StackPanel { Spacing = 0 };
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var tint = SlotPalette[i % SlotPalette.Length];
            var (dotColor, _) = PaletteTheme.TileFill(tint);

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            rowGrid.Children.Add(new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(4.5),
                Background = new SolidColorBrush(dotColor),
                VerticalAlignment = VerticalAlignment.Center,
            });

            var nameText = string.IsNullOrWhiteSpace(slot.TitleContains)
                ? slot.AppNameOrProcess
                : $"{slot.AppNameOrProcess} · {slot.TitleContains}";
            var nameBlock = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(nameText) ? L.T($"Window {i + 1}", $"窗口 {i + 1}") : nameText,
                FontSize = 12,
                Foreground = theme.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(nameBlock, 1);
            rowGrid.Children.Add(nameBlock);

            var displayShort = liveMonitors.FirstOrDefault(m =>
                string.Equals(m.DisplayId, slot.DisplayId, StringComparison.OrdinalIgnoreCase))?.Name
                ?? Win32WindowController.FormatDisplayName(slot.DisplayId, 1);

            var coordsBlock = new TextBlock
            {
                Text = $"{Math.Round(slot.Width * 100):0}%×{Math.Round(slot.Height * 100):0}% · {displayShort}",
                FontFamily = PaletteTheme.MonoFont,
                FontSize = 11,
                Foreground = theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(coordsBlock, 2);
            rowGrid.Children.Add(coordsBlock);

            listCard.Children.Add(new Border
            {
                Padding = new Thickness(10, 6),
                BorderThickness = i < slots.Count - 1 ? new Thickness(0, 0, 0, 1) : default,
                BorderBrush = theme.Separator,
                Child = rowGrid,
            });
        }

        section.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Child = listCard,
        });

        return section;
    }

    // ==================== Inline Capture / Rename Form ====================

    private sealed class WindowLayoutNameScreen : IPaletteScreen
    {
        private readonly AppCore _core;
        private readonly IPaletteHost _host;
        private readonly WindowLayoutEntry? _existing;
        private readonly Action _onSaved;

        private readonly ScrollViewer _root;
        private readonly TextBlock _heading;
        private readonly TextBlock _subtitle;
        private readonly TextBlock _label;
        private readonly Border _inputFrame;
        private readonly TextBox _nameBox;
        private readonly TextBlock _errorText;
        private readonly Border _errorBanner;
        private readonly Button _cancelButton;
        private readonly Button _saveButton;
        private readonly TextBlock _cancelLabel;
        private bool _focused;

        public string Placeholder => string.Empty;
        public bool ShowSearchBox => false;
        public IReadOnlyList<Row> Rows => [];
        public Control CustomBody => _root;
        public string CustomPrimaryTitle => L.Save;
        public event Action? RowsChanged { add { } remove { } }

        public WindowLayoutNameScreen(
            AppCore core,
            IPaletteHost host,
            WindowLayoutEntry? existing,
            string initialName,
            int windowCount,
            Action onSaved)
        {
            _core = core;
            _host = host;
            _existing = existing;
            _onSaved = onSaved;

            var form = new StackPanel { Spacing = 14 };

            _heading = new TextBlock
            {
                Text = existing is null
                    ? L.T("Capture Window Layout", "捕获窗口布局")
                    : L.T("Rename Window Layout", "重命名窗口布局"),
                FontSize = 17,
                FontWeight = FontWeight.SemiBold,
            };
            _subtitle = new TextBlock
            {
                Text = existing is null
                    ? L.T($"Saves the positions of {windowCount} currently open window(s) across your displays.",
                          $"将保存当前 {windowCount} 个已打开窗口在显示器上的相对位置。")
                    : L.T("Choose a new name for this saved layout.", "为此已保存的窗口布局输入新名称。"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
            };
            form.Children.Add(new StackPanel { Spacing = 4, Children = { _heading, _subtitle } });

            _errorBanner = WindowManagementUi.CreateErrorBanner(out _errorText);
            form.Children.Add(_errorBanner);

            _label = new TextBlock
            {
                Text = L.T("Layout Name", "布局名称"),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
            };
            _nameBox = new TextBox
            {
                Text = initialName,
                FontSize = 14,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                MinHeight = 22,
                VerticalContentAlignment = VerticalAlignment.Center,
                Classes = { "palette-search" },
            };
            _nameBox.TextChanged += (_, _) => _errorBanner.IsVisible = false;

            _inputFrame = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8),
                Child = _nameBox,
            };
            form.Children.Add(new StackPanel { Spacing = 6, Children = { _label, _inputFrame } });

            form.Children.Add(WindowManagementUi.CreateFormActionButtons(
                existing is null ? L.T("Capture & Save", "捕获并保存") : L.Save,
                topMargin: 6,
                Cancel,
                Save,
                out _cancelButton,
                out _cancelLabel,
                out _saveButton));

            _root = new ScrollViewer
            {
                Focusable = false,
                Padding = new Thickness(24, 14, 24, 18),
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = form,
            };

            ApplyTheme(_host.CurrentTheme);
        }

        public void Update(string query)
        {
            if (_focused) return;
            _focused = true;
            Dispatcher.UIThread.Post(() =>
            {
                _nameBox.Focus();
                _nameBox.SelectAll();
            }, DispatcherPriority.Input);
        }

        public string PrimaryTitle(Row row) => L.Save;
        public void Activate(Row row) => Save();
        public void ActivateCustomPrimary() => Save();
        public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
        public IReadOnlyList<MenuItem> CustomActions() =>
        [
            new MenuItem(L.Save, "\uE74E", Save) { Shortcut = new Chord(VirtualKey.S, Control: true) },
            new MenuItem(L.Cancel, "\uE711", Cancel) { StartsSection = true },
        ];

        public bool HandleKeyDown(KeyEventArgs e) =>
            WindowManagementUi.HandleFormKeyDown(e, _cancelButton, Save);

        public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);
        public void Deactivate() { }

        private void Save()
        {
            var name = (_nameBox.Text ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                _errorText.Text = L.T("Please enter a layout name.", "请输入布局名称。");
                _errorBanner.IsVisible = true;
                _nameBox.Focus();
                return;
            }

            try
            {
                if (_existing is null)
                {
                    var saved = Win32WindowController.CaptureLayout(_core, name);
                    _host.ShowNotice(L.T(
                        $"Captured “{saved.Name}” ({saved.Slots.Count} windows)",
                        $"已捕获“{saved.Name}”（{saved.Slots.Count} 个窗口）"));
                }
                else
                {
                    var updated = _core.WindowLayouts.SaveLayout(_existing with { Name = name });
                    _host.ShowNotice(L.T($"Renamed to “{updated.Name}”", $"已重命名为“{updated.Name}”"));
                }

                _onSaved();
                WindowManagementUi.PopOrDismiss(_host);
            }
            catch (Exception ex)
            {
                _errorText.Text = ex.Message;
                _errorBanner.IsVisible = true;
            }
        }

        private void Cancel() => WindowManagementUi.PopOrDismiss(_host);

        private void ApplyTheme(PaletteTheme theme)
        {
            _heading.Foreground = theme.TextPrimary;
            _subtitle.Foreground = theme.TextSecondary;
            _label.Foreground = theme.TextSecondary;
            _nameBox.Foreground = theme.TextPrimary;
            _nameBox.CaretBrush = theme.TextPrimary;
            _inputFrame.Background = theme.ControlSurface;
            _inputFrame.BorderBrush = theme.CardStroke;
            WindowManagementUi.ApplyErrorBannerTheme(_errorBanner, _errorText, theme);
            WindowManagementUi.ApplyFormActionButtonsTheme(_cancelButton, _cancelLabel, _saveButton, IconTint.Blue, theme);
        }
    }
}
