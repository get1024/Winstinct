using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.Launcher;
using Spotright.Core.Search;
using Spotright.Core.WindowManagement;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.WindowManagement;

/// <summary>
/// Split-pane palette screen for Spotright Workspace Rooms: lists saved <see cref="WindowRoomEntry"/>
/// rooms, quick room creation from open apps, crash-safe parked window restoration, and live visual
/// wireframe previews of every <see cref="RoomLayoutMode"/>.
/// </summary>
public sealed class WindowRoomsScreen : IPaletteScreen
{
    private sealed record CreateRoomActionTag;
    private sealed record UnparkAllActionTag;

    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly RoomLayoutMode[] CycleOrder =
    [
        RoomLayoutMode.Auto,
        RoomLayoutMode.Focus,
        RoomLayoutMode.Columns,
        RoomLayoutMode.Grid,
        RoomLayoutMode.Stack,
        RoomLayoutMode.AsArranged,
    ];
    private static readonly IconTint[] PanePalette =
    [
        IconTint.Indigo,
        IconTint.Blue,
        IconTint.Teal,
        IconTint.Purple,
        IconTint.Cyan,
        IconTint.Green,
    ];

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private string _query = string.Empty;
    private IReadOnlyList<WindowInfo> _liveWindows = [];
    private IReadOnlyList<string> _openAppNames = [];
    private bool _needsLiveRefresh = true;

    public WindowRoomsScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
    }

    public string Placeholder => L.T("Search workspace rooms or type a name to create…", "搜索工作空间或输入名称以新建…");
    public bool IsRoot => false;
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No matching rooms", "未找到匹配的工作空间");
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
        CustomRow { Tag: UnparkAllActionTag } => L.T("Restore All Parked", "恢复全部暂存窗口"),
        CustomRow { Tag: CreateRoomActionTag } => L.T("Create Room", "创建工作空间"),
        CustomRow { Tag: WindowRoomEntry } => L.T("Switch to Room", "切换到工作空间"),
        MessageRow { ActionTitle: { } title } => title,
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: UnparkAllActionTag }:
                UnparkAll();
                break;
            case CustomRow { Tag: CreateRoomActionTag }:
                TriggerCreateFromQuery();
                break;
            case CustomRow { Tag: WindowRoomEntry room }:
                SwitchToRoom(room);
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
            OpenRoomEditor(existing: null);
            return true;
        }
        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.U && _core.RoomParking.Count > 0)
        {
            UnparkAll();
            return true;
        }
        return false;
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        if (row is CustomRow { Tag: UnparkAllActionTag })
        {
            return
            [
                new MenuItem(L.T("Restore All Parked Windows", "恢复全部暂存窗口"), "\uE777", UnparkAll)
                {
                    Shortcut = new Chord(VirtualKey.Enter),
                },
                new MenuItem(L.T("Create Room from Open Apps", "从当前应用创建工作空间"), "\uE710", () => OpenRoomEditor(null))
                {
                    Shortcut = new Chord(VirtualKey.N, Control: true),
                    StartsSection = true,
                },
            ];
        }

        if (row is CustomRow { Tag: CreateRoomActionTag })
        {
            var list = new List<MenuItem>
            {
                new(L.T("Create Room from Open Apps", "从当前应用创建工作空间"), "\uE710", TriggerCreateFromQuery)
                {
                    Shortcut = new Chord(VirtualKey.Enter),
                },
                new(L.T("Open Room Editor…", "打开工作空间编辑器…"), "\uE70F", () => OpenRoomEditor(null))
                {
                    Shortcut = new Chord(VirtualKey.N, Control: true),
                },
            };
            if (_core.RoomParking.Count > 0)
            {
                list.Add(new MenuItem(L.T("Unpark All Windows", "恢复全部暂存窗口"), "\uE777", UnparkAll)
                {
                    Shortcut = new Chord(VirtualKey.U, Control: true, Shift: true),
                    StartsSection = true,
                });
            }
            return list;
        }

        if (row is not CustomRow { Tag: WindowRoomEntry room })
        {
            return
            [
                new MenuItem(L.T("Create Room from Open Apps", "从当前应用创建工作空间"), "\uE710", () => OpenRoomEditor(null))
                {
                    Shortcut = new Chord(VirtualKey.N, Control: true),
                },
            ];
        }

        var items = new List<MenuItem>
        {
            new(L.T("Switch to Room", "切换到工作空间"), "\uE74C", () => SwitchToRoom(room))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new(L.T("Cycle Layout Mode", "切换排布模式"), "\uE8AB", () => CycleLayoutMode(room))
            {
                Shortcut = new Chord(VirtualKey.M, Control: true),
            },
            new(L.T("Tidy Current Room", "整理当前工作空间"), "\uE8A1", () => TidyRoom(room))
            {
                Shortcut = new Chord(VirtualKey.T, Control: true),
            },
            new(L.T("Edit Room…", "编辑工作空间…"), "\uE70F", () => OpenRoomEditor(room))
            {
                Shortcut = new Chord(VirtualKey.E, Control: true),
                StartsSection = true,
            },
            new(L.T("Create Room from Open Apps", "从当前应用创建工作空间"), "\uE710", () => OpenRoomEditor(null))
            {
                Shortcut = new Chord(VirtualKey.N, Control: true),
            },
        };

        if (_core.RoomParking.Count > 0)
        {
            items.Add(new MenuItem(
                L.T($"Unpark All ({_core.RoomParking.Count})", $"恢复全部暂存窗口 ({_core.RoomParking.Count})"),
                "\uE777",
                UnparkAll)
            {
                Shortcut = new Chord(VirtualKey.U, Control: true, Shift: true),
                StartsSection = true,
            });
        }
        else
        {
            items.Add(new MenuItem(L.T("Unpark All Windows", "恢复全部暂存窗口"), "\uE777", UnparkAll)
            {
                Shortcut = new Chord(VirtualKey.U, Control: true, Shift: true),
            });
        }

        items.Add(new MenuItem(L.Delete, "\uE74D", () => DeleteRoom(room))
        {
            Shortcut = new Chord(VirtualKey.Delete, Control: true),
            IsDestructive = true,
            StartsSection = true,
        });

        return items;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is CustomRow { Tag: UnparkAllActionTag })
        {
            return BuildParkedPreview(theme);
        }

        if (selectedRow is CustomRow { Tag: CreateRoomActionTag })
        {
            return BuildCreateRoomPreview(theme);
        }

        if (selectedRow is CustomRow { Tag: WindowRoomEntry room })
        {
            return BuildRoomPreview(room, theme);
        }

        return BuildEmptyPreview(theme);
    }

    public void Deactivate()
    {
        _needsLiveRefresh = true;
    }

    // ==================== Row Construction ====================

    private void RefreshLiveSnapshot()
    {
        _liveWindows = Win32WindowController.EnumerateWindows(excludeSpotright: true)
            .Where(WindowSwitchOrder.IsSwitchable)
            .ToList();

        _openAppNames = _liveWindows
            .Where(w => !w.IsMinimized)
            .Select(w => EntryNaming.StrippingExecutableExtension(w.ProcessName?.Trim() ?? string.Empty))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _needsLiveRefresh = false;
    }

    private List<Row> BuildRows(string query)
    {
        var trimmed = query.Trim();
        var folded = SearchNormalization.Fold(trimmed);
        var rows = new List<Row>();

        var parkedCount = _core.RoomParking.Count;
        if (parkedCount > 0 && (folded.Length == 0
            || "restore unpark parked".Contains(folded, StringComparison.Ordinal)
            || "恢复暂存窗口".Contains(folded, StringComparison.Ordinal)))
        {
            rows.Add(new HeaderRow(L.T("Parked Windows", "已暂存窗口"), IsFirst: rows.Count == 0));
            rows.Add(new CustomRow(
                Id: "room-action:unpark",
                Title: L.T("Restore All Parked Windows", "恢复全部暂存窗口"),
                Subtitle: null,
                Trailing: parkedCount.ToString(CultureInfo.InvariantCulture),
                Glyph: "\uE777",
                Tint: IconTint.Orange,
                Tag: new UnparkAllActionTag()));
        }

        rows.Add(new HeaderRow(L.T("Quick Create", "快速创建"), IsFirst: rows.Count == 0));
        var createTitle = trimmed.Length > 0
            ? L.T($"Create Room “{trimmed}”…", $"新建工作空间“{trimmed}”…")
            : L.T("Create Room from Open Apps", "从当前打开的应用创建工作空间");
        rows.Add(new CustomRow(
            Id: "room-action:create",
            Title: createTitle,
            Subtitle: null,
            Trailing: L.T($"{_openAppNames.Count} apps", $"{_openAppNames.Count} 应用"),
            Glyph: "\uE710",
            Tint: IconTint.Indigo,
            Tag: new CreateRoomActionTag()));

        var rooms = _core.WindowLayouts.Rooms
            .Where(r => folded.Length == 0 || MatchesRoom(r, folded))
            .ToList();

        if (rooms.Count > 0)
        {
            rows.Add(new HeaderRow(
                trimmed.Length == 0 ? L.T("Workspace Rooms", "工作空间") : L.Results,
                IsFirst: false));

            foreach (var room in rooms)
            {
                rows.Add(new CustomRow(
                    Id: "room:" + room.Id,
                    Title: room.Name,
                    Subtitle: null,
                    Trailing: FormatModeShort(room.Mode),
                    Glyph: ModeGlyph(room.Mode),
                    Tint: ModeTint(room.Mode),
                    Tag: room));
            }
        }

        return rows;
    }

    private static bool MatchesRoom(WindowRoomEntry room, string foldedQuery)
    {
        if (SearchNormalization.Fold(room.Name).Contains(foldedQuery, StringComparison.Ordinal)) return true;
        if (SearchNormalization.Fold(room.Mode.ToString()).Contains(foldedQuery, StringComparison.Ordinal)) return true;
        foreach (var filter in room.AppFilters)
        {
            if (SearchNormalization.Fold(filter).Contains(foldedQuery, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    // ==================== Actions ====================

    private void TriggerCreateFromQuery()
    {
        var trimmed = _query.Trim();
        if (trimmed.Length > 0)
        {
            try
            {
                RefreshLiveSnapshot();
                var created = _core.WindowLayouts.SaveRoom(new WindowRoomEntry(
                    Id: string.Empty,
                    Name: trimmed,
                    Mode: RoomLayoutMode.Auto,
                    AppFilters: _openAppNames.ToList()));
                _host.Query = string.Empty;
                _host.ShowNotice(L.T(
                    $"Created room “{created.Name}” ({created.AppFilters.Count} apps)",
                    $"已创建工作空间“{created.Name}”（{created.AppFilters.Count} 个应用）"));
                _host.Rerender();
            }
            catch (Exception ex)
            {
                _host.ShowNotice(ex.Message, isError: true);
            }
            return;
        }

        OpenRoomEditor(existing: null);
    }

    private void OpenRoomEditor(WindowRoomEntry? existing)
    {
        RefreshLiveSnapshot();
        var defaultName = existing?.Name ?? NextDefaultRoomName();
        _host.PushScreen(new WindowRoomEditorScreen(
            _core,
            _host,
            existing,
            defaultName,
            _openAppNames,
            onSaved: () => _needsLiveRefresh = true));
    }

    private void SwitchToRoom(WindowRoomEntry room)
    {
        try
        {
            _host.Dismiss();
            var (arranged, parked) = Win32WindowController.SwitchToRoom(_core, room);
            var subtitle = parked > 0
                ? L.T($"{arranged} arranged · {parked} parked", $"已排布 {arranged} 个 · 已暂存 {parked} 个")
                : L.T($"{arranged} window{(arranged == 1 ? "" : "s")} arranged ({FormatModeShort(room.Mode)})",
                      $"已排布 {arranged} 个窗口（{FormatModeShort(room.Mode)}）");
            _core.ShowHud?.Invoke(ModeGlyph(room.Mode), room.Name, subtitle);
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void TidyRoom(WindowRoomEntry room)
    {
        try
        {
            _host.Dismiss();
            var arranged = Win32WindowController.TidyRoom(_core, room);
            _core.ShowHud?.Invoke(
                "\uE8A1",
                L.T($"Tidied {room.Name}", $"已整理 {room.Name}"),
                L.T($"{arranged} window{(arranged == 1 ? "" : "s")} ({FormatModeShort(room.Mode)})",
                    $"{arranged} 个窗口（{FormatModeShort(room.Mode)}）"));
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void CycleLayoutMode(WindowRoomEntry room)
    {
        try
        {
            var idx = Array.IndexOf(CycleOrder, room.Mode);
            var nextMode = CycleOrder[(idx + 1 + CycleOrder.Length) % CycleOrder.Length];
            var updated = _core.WindowLayouts.SaveRoom(room with { Mode = nextMode });
            _host.ShowNotice(L.T(
                $"{updated.Name}: {FormatModeTitle(updated.Mode)}",
                $"{updated.Name}：{FormatModeTitle(updated.Mode)}"));
            _host.Rerender();
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void UnparkAll()
    {
        try
        {
            var restored = Win32WindowController.UnparkAll(_core);
            _needsLiveRefresh = true;
            var msg = restored > 0
                ? L.T($"Restored {restored} parked window{(restored == 1 ? "" : "s")}", $"已恢复 {restored} 个暂存窗口")
                : L.T("No parked windows to restore", "没有可恢复的暂存窗口");
            _host.ShowNotice(msg);
            _core.ShowHud?.Invoke("\uE777", L.T("Unparked Windows", "已恢复暂存窗口"), msg);
            _host.Rerender();
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void DeleteRoom(WindowRoomEntry room)
    {
        try
        {
            if (_core.WindowLayouts.DeleteRoom(room.Id))
            {
                _host.ShowNotice(L.T($"Deleted room “{room.Name}”", $"已删除工作空间“{room.Name}”"));
                _host.Rerender();
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private string NextDefaultRoomName()
    {
        var existing = new HashSet<string>(_core.WindowLayouts.Rooms.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        var n = _core.WindowLayouts.Rooms.Count + 1;
        while (existing.Contains($"Workspace Room {n}"))
        {
            n++;
        }
        return $"Workspace Room {n}";
    }

    // ==================== Rich Preview Diagrams ====================

    private Control BuildRoomPreview(WindowRoomEntry room, PaletteTheme theme)
    {
        var stack = new StackPanel { Spacing = 12 };

        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(new TextBlock
        {
            Text = room.Name,
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });

        var badges = new WrapPanel { Orientation = Orientation.Horizontal };
        badges.Children.Add(CreatePill(FormatModeTitle(room.Mode), theme, ModeTint(room.Mode)));
        badges.Children.Add(CreatePill(
            room.AppFilters.Count == 0
                ? L.T("All Open Apps", "所有已打开应用")
                : L.T($"{room.AppFilters.Count} App Filter{(room.AppFilters.Count == 1 ? "" : "s")}", $"{room.AppFilters.Count} 个应用规则"),
            theme));
        if (_core.RoomParking.Count > 0)
        {
            badges.Children.Add(CreatePill(
                L.T($"{_core.RoomParking.Count} Parked", $"{_core.RoomParking.Count} 个已暂存"),
                theme,
                IconTint.Orange));
        }
        header.Children.Add(badges);
        stack.Children.Add(header);

        // Visual wireframe diagram of the room's RoomLayoutMode.
        stack.Children.Add(BuildModeWireframeDiagram(room.Mode, room.AppFilters, theme));

        // App Filter chips with live running indicators.
        var filterSection = new StackPanel { Spacing = 6 };
        filterSection.Children.Add(new TextBlock
        {
            Text = L.T("App Filters", "包含的应用"),
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });

        var chipWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        if (room.AppFilters.Count == 0)
        {
            chipWrap.Children.Add(CreatePill(L.T("All open windows (no parking)", "所有已打开窗口（不暂存其他窗口）"), theme));
        }
        else
        {
            foreach (var filter in room.AppFilters)
            {
                var isRunning = _liveWindows.Any(w => Win32WindowController.MatchesRoomFilters(w, [filter]));
                chipWrap.Children.Add(CreateAppFilterChip(filter, isRunning, theme));
            }
        }
        filterSection.Children.Add(chipWrap);
        stack.Children.Add(filterSection);

        // Information table.
        var matchingLiveCount = room.AppFilters.Count == 0
            ? _liveWindows.Count(w => !w.IsMinimized)
            : _liveWindows.Count(w => Win32WindowController.MatchesRoomFilters(w, room.AppFilters));

        var info = new StackPanel { Spacing = 0 };
        info.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 2, 0, 4),
        });
        info.Children.Add(CreateInfoRow(L.T("Layout Mode", "排布模式"), FormatModeDescription(room.Mode), theme));
        info.Children.Add(CreateInfoRow(L.T("Matching Open Windows", "当前匹配窗口"), matchingLiveCount.ToString(CultureInfo.InvariantCulture), theme));
        info.Children.Add(CreateInfoRow(L.T("Parked Windows", "已暂存窗口"), _core.RoomParking.Count.ToString(CultureInfo.InvariantCulture), theme));
        info.Children.Add(CreateInfoRow(
            L.T("Shortcut Tip", "快捷键提示"),
            L.T("Ctrl+M cycle mode · Ctrl+T tidy", "Ctrl+M 切换模式 · Ctrl+T 整理"),
            theme));
        stack.Children.Add(info);

        return WrapPreviewScroll(stack);
    }

    private Control BuildCreateRoomPreview(PaletteTheme theme)
    {
        var stack = new StackPanel { Spacing = 12 };

        stack.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock
                {
                    Text = L.T("Create Room from Open Apps", "从当前打开的应用创建工作空间"),
                    FontSize = 17,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = theme.TextPrimary,
                },
                new TextBlock
                {
                    Text = _query.Trim().Length > 0
                        ? L.T($"Press Enter to create room “{_query.Trim()}” with {_openAppNames.Count} currently open app(s).",
                              $"按回车使用当前 {_openAppNames.Count} 个应用创建工作空间“{_query.Trim()}”。")
                        : L.T("Press Enter or Ctrl+N to customize room name, layout mode, and app filters.",
                              "按回车或 Ctrl+N 自定义工作空间名称、排布模式和应用列表。"),
                    FontSize = 12,
                    Foreground = theme.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        });

        stack.Children.Add(BuildModeWireframeDiagram(RoomLayoutMode.Auto, _openAppNames, theme));

        var appsSection = new StackPanel { Spacing = 6 };
        appsSection.Children.Add(new TextBlock
        {
            Text = L.T($"Detected Open Apps ({_openAppNames.Count})", $"检测到的当前应用 ({_openAppNames.Count})"),
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });

        var chips = new WrapPanel { Orientation = Orientation.Horizontal };
        if (_openAppNames.Count == 0)
        {
            chips.Children.Add(CreatePill(L.T("No non-minimized apps detected", "未检测到可见应用窗口"), theme));
        }
        else
        {
            foreach (var app in _openAppNames.Take(12))
            {
                chips.Children.Add(CreateAppFilterChip(app, isRunning: true, theme));
            }
        }
        appsSection.Children.Add(chips);
        stack.Children.Add(appsSection);

        return WrapPreviewScroll(stack);
    }

    private Control BuildParkedPreview(PaletteTheme theme)
    {
        var parked = _core.RoomParking.All;
        var stack = new StackPanel { Spacing = 12 };

        stack.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock
                {
                    Text = L.T($"Parked Windows ({parked.Count})", $"已暂存窗口 ({parked.Count})"),
                    FontSize = 17,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = theme.TextPrimary,
                },
                new TextBlock
                {
                    Text = L.T("These windows were minimized when switching rooms. Press Enter to restore all of them to their previous positions.",
                               "这些窗口在切换工作空间时被暂存最小化。按回车将全部恢复到原先位置。"),
                    FontSize = 12,
                    Foreground = theme.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        });

        var listStack = new StackPanel { Spacing = 0 };
        for (var i = 0; i < parked.Count; i++)
        {
            var rec = parked[i];
            var rowGrid = new Grid { ColumnSpacing = 10 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            rowGrid.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(rec.Title) ? rec.ProcessName : rec.Title,
                FontSize = 12.5,
                Foreground = theme.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var procBlock = new TextBlock
            {
                Text = EntryNaming.StrippingExecutableExtension(rec.ProcessName),
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(procBlock, 1);
            rowGrid.Children.Add(procBlock);

            listStack.Children.Add(new Border
            {
                Padding = new Thickness(10, 7),
                BorderThickness = i < parked.Count - 1 ? new Thickness(0, 0, 0, 1) : default,
                BorderBrush = theme.Separator,
                Child = rowGrid,
            });
        }

        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Child = listStack,
        });

        return WrapPreviewScroll(stack);
    }

    private static Control BuildModeWireframeDiagram(
        RoomLayoutMode mode,
        IReadOnlyList<string> labels,
        PaletteTheme theme)
    {
        const double canvasW = 392.0;
        const double canvasH = 196.0;
        const int virtualW = 1600;
        const int virtualH = 800;

        var virtualMonitor = new MonitorWorkArea(
            DisplayId: "PREVIEW",
            Name: "Preview",
            WorkArea: new WindowRect(0, 0, virtualW, virtualH),
            MonitorBounds: new WindowRect(0, 0, virtualW, virtualH),
            IsPrimary: true,
            ScaleFactor: 1.0);

        WindowRect[] rects;
        if (mode == RoomLayoutMode.AsArranged)
        {
            rects =
            [
                new WindowRect(70, 60, 900, 620),
                new WindowRect(580, 150, 1480, 730),
                new WindowRect(260, 260, 1120, 760),
            ];
        }
        else
        {
            var sampleCount = mode switch
            {
                RoomLayoutMode.Focus => Math.Clamp(Math.Max(labels.Count, 3), 2, 4),
                RoomLayoutMode.Columns => Math.Clamp(Math.Max(labels.Count, 3), 2, 4),
                RoomLayoutMode.Stack => Math.Clamp(Math.Max(labels.Count, 3), 2, 4),
                RoomLayoutMode.Grid => Math.Clamp(Math.Max(labels.Count, 4), 2, 6),
                _ => labels.Count > 0 ? Math.Clamp(labels.Count, 1, 6) : 3,
            };
            rects = RoomLayoutEngine.Arrange(sampleCount, virtualMonitor, mode, gapPx: 26);
        }

        var canvas = new Canvas
        {
            Width = canvasW,
            Height = canvasH,
            ClipToBounds = true,
        };

        var scaleX = canvasW / virtualW;
        var scaleY = canvasH / virtualH;

        for (var i = 0; i < rects.Length; i++)
        {
            var r = rects[i];
            var pxL = r.Left * scaleX;
            var pxT = r.Top * scaleY;
            var pxW = Math.Max(20.0, r.Width * scaleX);
            var pxH = Math.Max(18.0, r.Height * scaleY);

            var tint = PanePalette[i % PanePalette.Length];
            var (topColor, bottomColor) = PaletteTheme.TileFill(tint);

            var fillBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Color.FromArgb(theme.IsDark ? (byte)115 : (byte)96, topColor.R, topColor.G, topColor.B) },
                    new GradientStop { Offset = 1, Color = Color.FromArgb(theme.IsDark ? (byte)70 : (byte)60, bottomColor.R, bottomColor.G, bottomColor.B) },
                },
            };

            var paneTitle = i < labels.Count
                ? labels[i]
                : (mode == RoomLayoutMode.Focus && i == 0
                    ? L.T("Primary 60%", "主窗口 60%")
                    : mode == RoomLayoutMode.Focus
                        ? L.T($"Stack {i}", $"副栏 {i}")
                        : L.T($"Pane {i + 1}", $"窗格 {i + 1}"));

            var paneBody = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 2,
                Margin = new Thickness(5, 2),
            };
            paneBody.Children.Add(new TextBlock
            {
                Text = paneTitle,
                FontSize = pxW < 85 ? 10 : 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.IsDark ? Brushes.White : theme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
            if (pxH >= 48 && mode == RoomLayoutMode.Focus)
            {
                var share = i == 0 ? "60%" : "40%";
                paneBody.Children.Add(new TextBlock
                {
                    Text = share,
                    FontFamily = MonoFont,
                    FontSize = 10,
                    Foreground = theme.IsDark
                        ? new SolidColorBrush(Color.FromArgb(200, 255, 255, 255))
                        : theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }

            var pane = new Border
            {
                Width = pxW,
                Height = pxH,
                CornerRadius = new CornerRadius(7),
                Background = fillBrush,
                BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)220 : (byte)195, topColor.R, topColor.G, topColor.B)),
                BorderThickness = new Thickness(1.25),
                ClipToBounds = true,
                Child = paneBody,
            };

            Canvas.SetLeft(pane, pxL);
            Canvas.SetTop(pane, pxT);
            canvas.Children.Add(pane);
        }

        var screenStack = new StackPanel { Spacing = 0 };
        screenStack.Children.Add(canvas);
        screenStack.Children.Add(new Border
        {
            Height = 6,
            Background = theme.IsDark
                ? new SolidColorBrush(Color.FromArgb(55, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
            CornerRadius = new CornerRadius(0, 0, 4, 4),
        });

        var bezel = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 6, 6, 5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = screenStack,
        };

        return new StackPanel
        {
            Spacing = 5,
            Children =
            {
                bezel,
                new TextBlock
                {
                    Text = FormatModeDescription(mode),
                    FontSize = 11.5,
                    Foreground = theme.TextTertiary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            },
        };
    }

    private static Control BuildEmptyPreview(PaletteTheme theme) => new StackPanel
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = 8,
        Margin = new Thickness(24),
        Children =
        {
            new TextBlock
            {
                Text = "\uE74C",
                FontFamily = GlyphFont,
                FontSize = 28,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new TextBlock
            {
                Text = L.T("Select a workspace room to preview its layout mode", "选择一个工作空间以预览排布模式"),
                FontSize = 13,
                Foreground = theme.TextSecondary,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
        },
    };

    private static Border CreateAppFilterChip(string appName, bool isRunning, PaletteTheme theme)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var dotColor = isRunning
            ? PaletteTheme.TileFill(IconTint.Green).Top
            : Color.FromArgb(theme.IsDark ? (byte)95 : (byte)80, 142, 142, 147);
        row.Children.Add(new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(3.5),
            Background = new SolidColorBrush(dotColor),
            VerticalAlignment = VerticalAlignment.Center,
        });

        row.Children.Add(new TextBlock
        {
            Text = appName,
            FontSize = 11.5,
            Foreground = theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Child = row,
        };
    }

    private static Border CreatePill(string text, PaletteTheme theme, IconTint? accentTint = null)
    {
        IBrush bg = theme.ControlSurface;
        IBrush border = theme.CardStroke;
        IBrush fg = theme.TextSecondary;

        if (accentTint is { } tint)
        {
            var (top, _) = PaletteTheme.TileFill(tint);
            bg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)46 : (byte)34, top.R, top.G, top.B));
            border = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)96 : (byte)80, top.R, top.G, top.B));
            fg = theme.TextPrimary;
        }

        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 0, 6, 4),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = fg,
            },
        };
    }

    private static Border CreateInfoRow(string label, string value, PaletteTheme theme)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var valueBlock = new SelectableTextBlock
        {
            Text = value,
            FontSize = 12.5,
            Foreground = theme.TextPrimary,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(valueBlock, 1);
        grid.Children.Add(valueBlock);

        return new Border
        {
            Padding = new Thickness(0, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = theme.Separator,
            Child = grid,
        };
    }

    private static ScrollViewer WrapPreviewScroll(Control content) => new()
    {
        Focusable = false,
        Padding = new Thickness(16, 10, 16, 14),
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        Content = content,
    };

    private static string FormatModeShort(RoomLayoutMode mode) => mode switch
    {
        RoomLayoutMode.Focus => L.T("Focus", "专注"),
        RoomLayoutMode.Columns => L.T("Columns", "分栏"),
        RoomLayoutMode.Grid => L.T("Grid", "网格"),
        RoomLayoutMode.Stack => L.T("Stack", "堆叠"),
        RoomLayoutMode.AsArranged => L.T("Free", "自由"),
        _ => L.T("Auto", "自动"),
    };

    private static string FormatModeTitle(RoomLayoutMode mode) => mode switch
    {
        RoomLayoutMode.Focus => L.T("Focus (60/40)", "专注 (60/40)"),
        RoomLayoutMode.Columns => L.T("Columns", "等宽分栏"),
        RoomLayoutMode.Grid => L.T("Grid", "自适应网格"),
        RoomLayoutMode.Stack => L.T("Stack", "纵向堆叠"),
        RoomLayoutMode.AsArranged => L.T("As Arranged", "保持原位"),
        _ => L.T("Auto", "自动排布"),
    };

    private static string FormatModeDescription(RoomLayoutMode mode) => mode switch
    {
        RoomLayoutMode.Focus => L.T("Focus · 60% primary pane + stacked secondary column", "专注 · 60% 主窗口 + 右侧 40% 堆叠副栏"),
        RoomLayoutMode.Columns => L.T("Columns · Equal vertical side-by-side columns", "分栏 · 等宽并排纵列"),
        RoomLayoutMode.Grid => L.T("Grid · Balanced rows and columns", "网格 · 均衡多行多列矩阵"),
        RoomLayoutMode.Stack => L.T("Stack · Equal horizontal stacked bands", "堆叠 · 等高上下横向条带"),
        RoomLayoutMode.AsArranged => L.T("As Arranged · Preserves each window's current placement", "保持原位 · 保留各窗口当前位置与尺寸"),
        _ => L.T("Auto · Columns (2), Focus (3), or Grid (4+)", "自动 · 2 窗分栏、3 窗专注、4 窗及以上网格"),
    };

    private static string ModeGlyph(RoomLayoutMode mode) => mode switch
    {
        RoomLayoutMode.Focus => "\uE8A1",
        RoomLayoutMode.Columns => "\uE74C",
        RoomLayoutMode.Grid => "\uF0E2",
        RoomLayoutMode.Stack => "\uE8FD",
        RoomLayoutMode.AsArranged => "\uE737",
        _ => "\uE945",
    };

    private static IconTint ModeTint(RoomLayoutMode mode) => mode switch
    {
        RoomLayoutMode.Focus => IconTint.Indigo,
        RoomLayoutMode.Columns => IconTint.Blue,
        RoomLayoutMode.Grid => IconTint.Teal,
        RoomLayoutMode.Stack => IconTint.Purple,
        RoomLayoutMode.AsArranged => IconTint.Gray,
        _ => IconTint.Cyan,
    };

    // ==================== Inline Room Create / Edit Form ====================

    private sealed class WindowRoomEditorScreen : IPaletteScreen
    {
        private readonly AppCore _core;
        private readonly IPaletteHost _host;
        private readonly WindowRoomEntry? _existing;
        private readonly Action _onSaved;
        private readonly List<(RoomLayoutMode Mode, Button Button)> _modeButtons = [];
        private readonly List<Button> _appChips = [];

        private readonly ScrollViewer _root;
        private readonly TextBlock _heading;
        private readonly TextBlock _subtitle;
        private readonly List<TextBlock> _labels = [];
        private readonly List<Border> _frames = [];
        private readonly TextBox _nameBox;
        private readonly TextBox _filtersBox;
        private readonly TextBlock _errorText;
        private readonly Border _errorBanner;
        private readonly Button _cancelButton;
        private readonly Button _saveButton;
        private readonly TextBlock _cancelLabel;
        private readonly TextBlock _saveLabel;

        private RoomLayoutMode _selectedMode;
        private bool _focused;

        public string Placeholder => string.Empty;
        public bool IsRoot => false;
        public bool ShowSearchBox => false;
        public IReadOnlyList<Row> Rows => [];
        public Control CustomBody => _root;
        public string CustomPrimaryTitle => L.Save;
        public event Action? RowsChanged { add { } remove { } }

        public WindowRoomEditorScreen(
            AppCore core,
            IPaletteHost host,
            WindowRoomEntry? existing,
            string initialName,
            IReadOnlyList<string> openAppNames,
            Action onSaved)
        {
            _core = core;
            _host = host;
            _existing = existing;
            _onSaved = onSaved;
            _selectedMode = existing?.Mode ?? RoomLayoutMode.Focus;

            var form = new StackPanel { Spacing = 12 };

            _heading = new TextBlock
            {
                Text = existing is null
                    ? L.T("Create Workspace Room", "创建工作空间")
                    : L.T("Edit Workspace Room", "编辑工作空间"),
                FontSize = 17,
                FontWeight = FontWeight.SemiBold,
            };
            _subtitle = new TextBlock
            {
                Text = L.T("Choose apps to keep visible and how Spotright arranges them when entering this room.",
                           "选择进入此工作空间时保留的应用以及自动排布方式。"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            form.Children.Add(new StackPanel { Spacing = 3, Children = { _heading, _subtitle } });

            _errorText = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            _errorBanner = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7),
                IsVisible = false,
                Child = _errorText,
            };
            form.Children.Add(_errorBanner);

            _nameBox = MakeTextBox(initialName);
            _nameBox.TextChanged += (_, _) => _errorBanner.IsVisible = false;
            form.Children.Add(MakeField(L.T("Room Name", "工作空间名称"), _nameBox));

            // Layout mode selector chips.
            var modeLabel = new TextBlock
            {
                Text = L.T("Layout Mode", "排布模式"),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
            };
            _labels.Add(modeLabel);

            var modeWrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var mode in CycleOrder)
            {
                var captured = mode;
                var btn = new Button
                {
                    Height = 28,
                    Padding = new Thickness(10, 0),
                    Margin = new Thickness(0, 0, 6, 6),
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Focusable = false,
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Content = new TextBlock
                    {
                        Text = FormatModeTitle(captured),
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
                btn.Click += (_, _) =>
                {
                    _selectedMode = captured;
                    ApplyTheme(_host.CurrentTheme);
                };
                _modeButtons.Add((captured, btn));
                modeWrap.Children.Add(btn);
            }
            form.Children.Add(new StackPanel { Spacing = 6, Children = { modeLabel, modeWrap } });

            // App Filters field + quick open-app chips.
            var initialFilters = existing is not null
                ? string.Join(", ", existing.AppFilters)
                : string.Join(", ", openAppNames);
            _filtersBox = MakeTextBox(initialFilters);
            var filtersBlock = MakeField(
                L.T("App Filters (comma-separated process names or window titles)", "应用规则（逗号分隔的进程名或窗口标题）"),
                _filtersBox);
            form.Children.Add(filtersBlock);

            if (openAppNames.Count > 0)
            {
                var chipsRow = new WrapPanel { Orientation = Orientation.Horizontal };
                var hint = new TextBlock
                {
                    Text = L.T("Open apps:", "当前应用："),
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 4),
                };
                _labels.Add(hint);
                chipsRow.Children.Add(hint);

                foreach (var app in openAppNames.Take(10))
                {
                    var captured = app;
                    var chip = new Button
                    {
                        Height = 24,
                        Padding = new Thickness(8, 0),
                        Margin = new Thickness(0, 0, 5, 4),
                        CornerRadius = new CornerRadius(7),
                        BorderThickness = new Thickness(1),
                        Focusable = false,
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Content = new TextBlock
                        {
                            Text = "+ " + captured,
                            FontSize = 11.5,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    chip.Click += (_, _) => ToggleFilterApp(captured);
                    _appChips.Add(chip);
                    chipsRow.Children.Add(chip);
                }
                form.Children.Add(chipsRow);
            }

            // Action buttons.
            _cancelLabel = new TextBlock { Text = L.Cancel, FontSize = 13, FontWeight = FontWeight.SemiBold };
            _cancelButton = new Button
            {
                Height = 32,
                Padding = new Thickness(14, 0),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = _cancelLabel,
            };
            _cancelButton.Click += (_, _) => Cancel();

            _saveLabel = new TextBlock
            {
                Text = L.Save,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brushes.White,
            };
            _saveButton = new Button
            {
                Height = 32,
                Padding = new Thickness(16, 0),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = _saveLabel,
            };
            _saveButton.Click += (_, _) => Save();

            form.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8,
                Margin = new Thickness(0, 4, 0, 0),
                Children = { _cancelButton, _saveButton },
            });

            _root = new ScrollViewer
            {
                Focusable = false,
                Padding = new Thickness(22, 10, 22, 16),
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

        public bool HandleKeyDown(KeyEventArgs e)
        {
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
            var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

            if (ctrl && !alt && !shift && (e.Key == Key.S || e.Key == Key.Enter))
            {
                Save();
                return true;
            }
            if (!ctrl && !alt && !shift && e.Key == Key.Enter && !ReferenceEquals(e.Source, _cancelButton))
            {
                Save();
                return true;
            }
            return false;
        }

        public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);
        public void Deactivate() { }

        private void ToggleFilterApp(string app)
        {
            var list = ParseFilters(_filtersBox.Text).ToList();
            var idx = list.FindIndex(f => string.Equals(f, app, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) list.RemoveAt(idx);
            else list.Add(app);
            _filtersBox.Text = string.Join(", ", list);
        }

        private void Save()
        {
            var name = (_nameBox.Text ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                _errorText.Text = L.T("Please enter a room name.", "请输入工作空间名称。");
                _errorBanner.IsVisible = true;
                _nameBox.Focus();
                return;
            }

            try
            {
                var filters = ParseFilters(_filtersBox.Text);
                var entry = new WindowRoomEntry(
                    Id: _existing?.Id ?? string.Empty,
                    Name: name,
                    Mode: _selectedMode,
                    AppFilters: filters,
                    DisplayId: _existing?.DisplayId);

                var saved = _core.WindowLayouts.SaveRoom(entry);
                _host.ShowNotice(L.T($"Saved room “{saved.Name}”", $"已保存工作空间“{saved.Name}”"));
                _onSaved();
                if (!_host.PopScreen())
                {
                    _host.Dismiss();
                }
            }
            catch (Exception ex)
            {
                _errorText.Text = ex.Message;
                _errorBanner.IsVisible = true;
            }
        }

        private void Cancel()
        {
            if (!_host.PopScreen())
            {
                _host.Dismiss();
            }
        }

        private static List<string> ParseFilters(string? text) =>
            (text ?? string.Empty)
                .Split([',', ';', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        private StackPanel MakeField(string title, TextBox box)
        {
            var label = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeight.SemiBold };
            _labels.Add(label);
            var frame = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7),
                Child = box,
            };
            _frames.Add(frame);
            return new StackPanel { Spacing = 5, Children = { label, frame } };
        }

        private static TextBox MakeTextBox(string text) => new()
        {
            Text = text,
            FontSize = 13.5,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinHeight = 20,
            VerticalContentAlignment = VerticalAlignment.Center,
            Classes = { "palette-search" },
        };

        private void ApplyTheme(PaletteTheme theme)
        {
            _heading.Foreground = theme.TextPrimary;
            _subtitle.Foreground = theme.TextSecondary;
            foreach (var lbl in _labels) lbl.Foreground = theme.TextSecondary;
            foreach (var frame in _frames)
            {
                frame.Background = theme.ControlSurface;
                frame.BorderBrush = theme.CardStroke;
            }
            _nameBox.Foreground = theme.TextPrimary;
            _nameBox.CaretBrush = theme.TextPrimary;
            _filtersBox.Foreground = theme.TextPrimary;
            _filtersBox.CaretBrush = theme.TextPrimary;

            _errorText.Foreground = theme.Destructive;
            _errorBanner.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, 255, 69, 58));
            _errorBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)110 : (byte)90, 255, 69, 58));

            foreach (var (mode, btn) in _modeButtons)
            {
                var active = mode == _selectedMode;
                if (active)
                {
                    var (top, _) = PaletteTheme.TileFill(ModeTint(mode));
                    btn.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)110 : (byte)80, top.R, top.G, top.B));
                    btn.BorderBrush = new SolidColorBrush(Color.FromArgb(220, top.R, top.G, top.B));
                }
                else
                {
                    btn.Background = theme.CardFill;
                    btn.BorderBrush = theme.CardStroke;
                }
                if (btn.Content is TextBlock tb)
                {
                    tb.Foreground = theme.TextPrimary;
                    tb.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
                }
            }

            foreach (var chip in _appChips)
            {
                chip.Background = theme.CardFill;
                chip.BorderBrush = theme.CardStroke;
                if (chip.Content is TextBlock tb) tb.Foreground = theme.TextPrimary;
            }

            _cancelLabel.Foreground = theme.TextPrimary;
            _cancelButton.Background = theme.ControlSurface;
            _cancelButton.BorderBrush = theme.CardStroke;

            var (sTop, sBottom) = PaletteTheme.TileFill(IconTint.Indigo);
            _saveButton.Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop { Color = sTop, Offset = 0 },
                    new GradientStop { Color = sBottom, Offset = 1 },
                },
            };
            _saveButton.BorderBrush = theme.SelectionStroke;
        }
    }
}
