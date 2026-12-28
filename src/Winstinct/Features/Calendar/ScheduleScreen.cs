using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Winstinct.Core.Calendar;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using PaletteMenuItem = Winstinct.Palette.MenuItem;
using Path = System.IO.Path;

namespace Winstinct.Features.Calendar;

/// <summary>
/// Split-pane Winstinct My Schedule screen (<see cref="UsesSplitPane"/> = <see langword="true"/>,
/// <see cref="ClickSelects"/> = <see langword="true"/>) grouping local and subscribed <c>.ics</c>
/// events by day with <c>Ctrl+P</c> span switching, live meeting provider badges, rich event
/// details preview, and full <c>Ctrl+K</c> Actions menu.
/// </summary>
public sealed class ScheduleScreen : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly CalendarSyncService? _syncService;

    private CalendarSpan _span;
    private string _query = string.Empty;
    private bool _subscribed;

    public string Placeholder => L.SearchSchedulePlaceholder;
    public bool IsRoot { get; init; }
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No matching meetings or events", "未找到匹配的日程或会议");
    public string? FilterButtonTitle => SpanTitle(_span);
    public int ActiveFilterIndex => (int)_span;
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public event Action? RowsChanged;

    public ScheduleScreen(AppCore core, IPaletteHost host, CalendarSyncService? syncService = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        _core = core;
        _host = host;
        _syncService = syncService ?? CalendarFeature.GetSyncService(core);
        _span = core.Settings.Calendar.Span;
    }

    public IReadOnlyList<PaletteMenuItem> FilterMenuItems() =>
        Enum.GetValues<CalendarSpan>().Select(span => new PaletteMenuItem(SpanTitle(span), SpanGlyph(span), () =>
        {
            _span = span;
            Update(_query);
            _host.Rerender();
        })).ToList();

    public void Update(string query)
    {
        EnsureSubscribed();
        _query = query ?? string.Empty;
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: CalendarEvent ev } => ev.MeetingLink is not null
            ? L.T("Join Meeting", "加入会议")
            : L.T("Copy Details", "复制详情"),
        MessageRow { ActionTitle: { } title } => title,
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        try
        {
            switch (row)
            {
                case CustomRow { Tag: CalendarEvent ev }:
                    if (ev.MeetingLink is not null)
                    {
                        JoinEvent(ev);
                    }
                    else
                    {
                        CopyEventDetails(ev);
                    }
                    break;
                case MessageRow { Perform: { } perform }:
                    perform();
                    break;
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    public IReadOnlyList<PaletteMenuItem> Actions(Row row)
    {
        var items = new List<PaletteMenuItem>();

        if (row is CustomRow { Tag: CalendarEvent ev })
        {
            if (ev.MeetingLink is { } link)
            {
                items.Add(new PaletteMenuItem(
                    L.T($"Join {link.DisplayName}", $"加入 {link.DisplayName}"),
                    "\uE717",
                    () => Guard(() => JoinEvent(ev)))
                {
                    Shortcut = new Chord(VirtualKey.Enter),
                });
                items.Add(new PaletteMenuItem(
                    L.T("Copy Meeting Link", "复制会议链接"),
                    "\uE8C8",
                    () => Guard(() => CopyMeetingLink(ev)))
                {
                    Shortcut = new Chord(VirtualKey.C, Control: true),
                });
            }
            else
            {
                items.Add(new PaletteMenuItem(
                    L.T("Copy Event Details", "复制日程详情"),
                    "\uE8C8",
                    () => Guard(() => CopyEventDetails(ev)))
                {
                    Shortcut = new Chord(VirtualKey.C, Control: true),
                });
            }

            items.Add(new PaletteMenuItem(L.CreateEvent, "\uE710", OpenCreateEvent)
            {
                Shortcut = new Chord(VirtualKey.N, Control: true),
                StartsSection = true,
            });
            items.Add(new PaletteMenuItem(L.T("Add .ics Feed", "添加 .ics 日历订阅"), "\uE71B", OpenAddFeedScreen));
            items.Add(new PaletteMenuItem(L.T("Refresh Feeds", "刷新日历订阅"), "\uE72C", RefreshFeeds)
            {
                Shortcut = new Chord(VirtualKey.R, Control: true),
            });

            if (IsLocalEvent(ev))
            {
                items.Add(new PaletteMenuItem(
                    L.T("Delete Local Event", "删除本地日程"),
                    "\uE74D",
                    () => Guard(() => DeleteLocalEvent(ev)))
                {
                    Shortcut = new Chord(VirtualKey.Delete, Control: true),
                    IsDestructive = true,
                    StartsSection = true,
                });
            }

            return items;
        }

        items.Add(new PaletteMenuItem(L.CreateEvent, "\uE710", OpenCreateEvent)
        {
            Shortcut = new Chord(VirtualKey.N, Control: true),
        });
        items.Add(new PaletteMenuItem(L.T("Add .ics Feed", "添加 .ics 日历订阅"), "\uE71B", OpenAddFeedScreen));
        items.Add(new PaletteMenuItem(L.T("Refresh Feeds", "刷新日历订阅"), "\uE72C", RefreshFeeds)
        {
            Shortcut = new Chord(VirtualKey.R, Control: true),
        });
        return items;
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control)
        {
            if (e.Key == Key.N)
            {
                OpenCreateEvent();
                return true;
            }
            if (e.Key == Key.R)
            {
                RefreshFeeds();
                return true;
            }
        }
        return false;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is not CustomRow { Tag: CalendarEvent ev })
        {
            return BuildEmptyPreview(theme);
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var isLive = !ev.IsCancelled && !ev.IsAllDay && ev.StartUtc <= nowUtc && ev.EndUtc > nowUtc;
        var joinWindow = Math.Clamp(_core.Settings.Calendar.JoinWindowMinutes, 1, 30);
        var isStartingSoon = !ev.IsCancelled && !ev.IsAllDay && ev.StartUtc > nowUtc && ev.StartUtc <= nowUtc.AddMinutes(joinWindow);
        var isLocal = IsLocalEvent(ev);

        var stack = new StackPanel { Spacing = 12 };

        // 1. Header: Calendar dot + status pills + Title
        var headerBlock = new StackPanel { Spacing = 7 };

        var badgeWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        badgeWrap.Children.Add(CreateCalendarPill(ev.CalendarName, ev.ColorHex, theme));
        if (ev.IsCancelled)
        {
            badgeWrap.Children.Add(CreateBadgePill(L.T("Cancelled", "已取消"), theme, IconTint.Red));
        }
        else if (isLive)
        {
            badgeWrap.Children.Add(CreateBadgePill(L.T("● Live Now", "● 进行中"), theme, IconTint.Green));
        }
        else if (isStartingSoon)
        {
            var mins = Math.Max(1, (int)Math.Ceiling((ev.StartUtc - nowUtc).TotalMinutes));
            badgeWrap.Children.Add(CreateBadgePill(
                L.T($"Starting in {mins}m", $"{mins} 分钟后开始"),
                theme,
                IconTint.Orange));
        }
        if (isLocal)
        {
            badgeWrap.Children.Add(CreateBadgePill(L.T("Local", "本地"), theme, accentTint: null));
        }
        headerBlock.Children.Add(badgeWrap);

        headerBlock.Children.Add(new TextBlock
        {
            Text = ev.Title,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
            TextDecorations = ev.IsCancelled ? TextDecorations.Strikethrough : null,
        });
        stack.Children.Add(headerBlock);

        // 2. Date / Time / Duration Card
        stack.Children.Add(BuildTimeCard(ev, theme));

        // 3. Meeting Provider Card + Clickable Join Button
        if (ev.MeetingLink is { } link)
        {
            stack.Children.Add(BuildMeetingCard(ev, link, theme));
        }

        // 4. Location
        if (!string.IsNullOrWhiteSpace(ev.Location))
        {
            stack.Children.Add(BuildLocationCard(ev.Location, theme));
        }

        // 5. Attendees
        if (ev.Attendees.Count > 0)
        {
            stack.Children.Add(BuildAttendeesSection(ev.Attendees, theme));
        }

        // 6. Notes
        if (!string.IsNullOrWhiteSpace(ev.Notes))
        {
            stack.Children.Add(BuildNotesSection(ev.Notes, theme));
        }

        // 7. Information block
        var infoSection = new StackPanel { Spacing = 0 };
        infoSection.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 0, 0, 4),
        });
        infoSection.Children.Add(CreateInfoRow(L.T("Calendar", "日历"), ev.CalendarName, theme));
        infoSection.Children.Add(CreateInfoRow(
            L.T("Source", "来源"),
            isLocal ? L.T("Winstinct Local Calendar", "Winstinct 本地日程") : L.T("Subscribed .ics Feed", ".ics 日历订阅"),
            theme));
        stack.Children.Add(infoSection);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = stack,
        };
    }

    public void Deactivate()
    {
        if (_subscribed)
        {
            _subscribed = false;
            if (_syncService is not null)
            {
                _syncService.EventsChanged -= OnEventsChanged;
            }
            _core.SettingsChanged -= OnSettingsChanged;
        }
    }

    private void EnsureSubscribed()
    {
        if (_subscribed) return;
        _subscribed = true;
        if (_syncService is not null)
        {
            _syncService.EventsChanged += OnEventsChanged;
        }
        _core.SettingsChanged += OnSettingsChanged;
    }

    private void OnEventsChanged()
    {
        if (!_subscribed) return;
        Rows = BuildRows(_query);
        RowsChanged?.Invoke();
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (!diff.Affects(SettingsSection.Calendar)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_subscribed) return;
            Rows = BuildRows(_query);
            RowsChanged?.Invoke();
        });
    }

    private List<Row> BuildRows(string query)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var allEvents = LoadSpanEvents(nowUtc);
        var trimmed = query.Trim();
        var filtered = trimmed.Length == 0
            ? allEvents
            : CalendarScheduleEngine.SearchEvents(allEvents, trimmed);

        var groups = CalendarScheduleEngine.GroupByDay(
            filtered,
            TimeZoneInfo.Local,
            _span,
            nowUtc,
            includeCancelled: false,
            includeEmptyDays: false);

        var rows = new List<Row>();
        if (groups.Count == 0)
        {
            if (trimmed.Length == 0)
            {
                rows.Add(new MessageRow(
                    L.T(
                        $"No events scheduled for {SpanTitle(_span)}. Create one or add an .ics feed.",
                        $"{SpanTitle(_span)}暂无日程安排。新建事件或添加 .ics 订阅即可查看。"),
                    L.CreateEvent,
                    OpenCreateEvent));
                return rows;
            }

            if (filtered.Count > 0)
            {
                rows.Add(new HeaderRow(L.Results, IsFirst: true));
                foreach (var ev in filtered)
                {
                    rows.Add(CreateEventRow(ev, DateOnly.FromDateTime(ev.StartUtc.ToLocalTime().DateTime)));
                }
            }

            return rows;
        }

        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, TimeZoneInfo.Local).DateTime);
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            rows.Add(new HeaderRow(FormatDayHeader(group.Date, localToday), IsFirst: i == 0));
            foreach (var ev in group.Events)
            {
                rows.Add(CreateEventRow(ev, group.Date));
            }
        }

        return rows;
    }

    private IReadOnlyList<CalendarEvent> LoadSpanEvents(DateTimeOffset nowUtc)
    {
        if (_syncService is not null)
        {
            return _syncService.GetEventsForSpan(_span, nowUtc);
        }

        var days = _span switch
        {
            CalendarSpan.Today => 1,
            CalendarSpan.TwoDays => 2,
            CalendarSpan.SevenDays => 7,
            _ => 2,
        };
        return _core.Calendar.GetCombinedLocalEvents(nowUtc.AddDays(-1), nowUtc.AddDays(days + 1), TimeZoneInfo.Local);
    }

    private static CustomRow CreateEventRow(CalendarEvent ev, DateOnly groupDate)
    {
        var hasLink = ev.MeetingLink is not null;
        var timeRange = FormatShortTimeRange(ev);
        var providerPill = ev.MeetingLink is { } link ? FormatProviderShortLabel(link) : null;

        // Keep row title bounded cleanly for the 290px split-pane list so time + provider pill never clip.
        var title = TruncateWidth(ev.Title, hasLink ? 15 : 19);
        var trailing = providerPill is not null ? $"● {providerPill}" : ev.CalendarName;
        var glyph = hasLink ? "\uE717" : "\uE787";
        var tint = hasLink ? ProviderTint(ev.MeetingLink!.Provider) : IconTint.Blue;

        return new CustomRow(
            Id: $"cal:{groupDate:yyyyMMdd}:{ev.Id}",
            Title: title,
            Subtitle: timeRange,
            Trailing: trailing,
            Glyph: glyph,
            Tint: tint,
            Tag: ev);
    }

    private void JoinEvent(CalendarEvent ev)
    {
        if (CalendarSyncService.JoinMeeting(_core, ev))
        {
            _host.Dismiss();
        }
        else
        {
            _host.ShowNotice(L.T("This event has no joinable meeting link", "此日程没有可加入的会议链接"), isError: true);
        }
    }

    private void CopyMeetingLink(CalendarEvent ev)
    {
        if (ev.MeetingLink is not { } link)
        {
            _host.ShowNotice(L.T("No meeting link on this event", "此日程不包含会议链接"), isError: true);
            return;
        }

        FileEffects.CopyText(link.Url);
        _host.ShowNotice(L.T($"Copied {link.DisplayName} link", $"已复制 {link.DisplayName} 会议链接"));
    }

    private void CopyEventDetails(CalendarEvent ev)
    {
        var sb = new StringBuilder();
        sb.AppendLine(ev.Title);
        sb.AppendLine(FormatFullDateTime(ev));
        if (ev.MeetingLink is { } link) sb.AppendLine(link.Url);
        if (!string.IsNullOrWhiteSpace(ev.Location)) sb.AppendLine(ev.Location);
        FileEffects.CopyText(sb.ToString().Trim());
        _host.ShowNotice(L.Copied);
    }

    private void OpenCreateEvent()
    {
        var screen = new CreateEventScreen(_core, _host, _ =>
        {
            Rows = BuildRows(_query);
            RowsChanged?.Invoke();
        });
        _host.PushScreen(screen);
    }

    private void OpenAddFeedScreen()
    {
        var screen = new AddCalendarFeedScreen(_core, _host, _syncService, () =>
        {
            Rows = BuildRows(_query);
            RowsChanged?.Invoke();
        });
        _host.PushScreen(screen);
    }

    private void RefreshFeeds()
    {
        if (_syncService is null)
        {
            Rows = BuildRows(_query);
            _host.Rerender();
            _host.ShowNotice(L.T("Schedule refreshed", "日程已刷新"));
            return;
        }

        _host.ShowNotice(L.T("Refreshing calendar feeds…", "正在刷新日历订阅…"));
        _ = RefreshFeedsAsync();
    }

    private async Task RefreshFeedsAsync()
    {
        try
        {
            var refreshed = await _syncService!.RefreshRemoteFeedsAsync(force: true);
            Dispatcher.UIThread.Post(() =>
            {
                if (!_subscribed) return;
                Rows = BuildRows(_query);
                RowsChanged?.Invoke();
                var totalFeeds = _core.Calendar.GetFeeds().Count(f => f.IsEnabled);
                _host.ShowNotice(refreshed > 0
                    ? L.T($"Refreshed {refreshed} remote feed(s)", $"已刷新 {refreshed} 个远程日历订阅")
                    : totalFeeds > 0
                        ? L.T("Calendar feeds up to date", "日历订阅已是最新")
                        : L.T("Schedule refreshed", "日程已刷新"));
            });
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() => _host.ShowNotice(ex.Message, isError: true));
        }
    }

    private void DeleteLocalEvent(CalendarEvent ev)
    {
        if (_core.Calendar.DeleteEvent(ev.Id))
        {
            _syncService?.NotifyEventsChanged();
            Rows = BuildRows(_query);
            _host.ShowNotice(L.T($"Deleted “{ev.Title}”", $"已删除“{ev.Title}”"));
            _host.Rerender();
        }
        else
        {
            _host.ShowNotice(L.T("Only local events can be deleted here", "此处仅支持删除本地创建的日程"), isError: true);
        }
    }

    private bool IsLocalEvent(CalendarEvent ev) =>
        _syncService?.IsLocalEvent(ev.Id) ?? (_core.Calendar.GetEventById(ev.Id) is not null);

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { _host.ShowNotice(ex.Message, isError: true); }
    }

    private Control BuildEmptyPreview(PaletteTheme theme)
    {
        var feedsCount = _core.Calendar.GetFeeds().Count(f => f.IsEnabled);
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 10,
            Margin = new Thickness(24),
        };
        panel.Children.Add(new TextBlock
        {
            Text = "\uE787",
            FontFamily = GlyphFont,
            FontSize = 30,
            Foreground = theme.TextTertiary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = L.T("Select an event to preview", "选择一个日程查看详情"),
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = feedsCount > 0
                ? L.T(
                    $"{feedsCount} active .ics feed(s) · Ctrl+P to switch range · Ctrl+N for new event",
                    $"已订阅 {feedsCount} 个 .ics 日历 · Ctrl+P 切换范围 · Ctrl+N 新建日程")
                : L.T(
                    "Ctrl+P to switch range · Ctrl+N to create event · Ctrl+K to add .ics feed",
                    "Ctrl+P 切换范围 · Ctrl+N 新建日程 · Ctrl+K 添加 .ics 订阅"),
            FontSize = 11.5,
            Foreground = theme.TextTertiary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });

        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        };
        actionsRow.Children.Add(CreateActionPillButton(L.CreateEvent, "\uE710", theme, OpenCreateEvent, accentTint: IconTint.Blue));
        actionsRow.Children.Add(CreateActionPillButton(L.T("Add .ics Feed", "添加 .ics 订阅"), "\uE71B", theme, OpenAddFeedScreen, accentTint: null));
        panel.Children.Add(actionsRow);

        return panel;
    }

    private static Border BuildTimeCard(CalendarEvent ev, PaletteTheme theme)
    {
        var localStart = ev.StartUtc.ToLocalTime();
        var localEnd = ev.EndUtc.ToLocalTime();

        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 3 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var clockWell = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "\uE823",
                FontFamily = GlyphFont,
                FontSize = 13.5,
                Foreground = theme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        grid.Children.Add(clockWell);

        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var dateLine = L.IsChinese
            ? localStart.ToString("yyyy年M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"))
            : localStart.ToString("dddd, MMM d, yyyy", CultureInfo.InvariantCulture);
        textStack.Children.Add(new TextBlock
        {
            Text = dateLine,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
        });

        var timeLine = ev.IsAllDay
            ? L.T("All Day", "全天事件")
            : $"{localStart:HH:mm} – {localEnd:HH:mm}";
        textStack.Children.Add(new TextBlock
        {
            Text = timeLine,
            FontSize = 12,
            Foreground = theme.TextSecondary,
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        var durationLabel = FormatDuration(ev);
        if (!string.IsNullOrEmpty(durationLabel))
        {
            var durBadge = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = theme.ControlSurface,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = durationLabel,
                    FontSize = 11.5,
                    FontWeight = FontWeight.Medium,
                    Foreground = theme.TextSecondary,
                },
            };
            Grid.SetColumn(durBadge, 2);
            grid.Children.Add(durBadge);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = grid,
        };
    }

    private Border BuildMeetingCard(CalendarEvent ev, MeetingLinkMatch link, PaletteTheme theme)
    {
        var tint = ProviderTint(link.Provider);
        var (top, bottom) = PaletteTheme.TileFill(tint);

        var body = new StackPanel { Spacing = 8 };

        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badgeStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        badgeStack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)54 : (byte)38, top.R, top.G, top.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)130 : (byte)105, top.R, top.G, top.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE717",
                        FontFamily = GlyphFont,
                        FontSize = 11.5,
                        Foreground = new SolidColorBrush(theme.IsDark ? top : bottom),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = link.DisplayName,
                        FontSize = 12,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = theme.TextPrimary,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        });

        if (!string.IsNullOrWhiteSpace(link.NativeLaunchUri))
        {
            badgeStack.Children.Add(new TextBlock
            {
                Text = L.T("Native App", "客户端直连"),
                FontSize = 11,
                Foreground = theme.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        topRow.Children.Add(badgeStack);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var copyBtn = new Button
        {
            Content = new TextBlock
            {
                Text = "\uE8C8",
                FontFamily = GlyphFont,
                FontSize = 12,
                Foreground = theme.TextPrimary,
            },
            Padding = new Thickness(8, 5),
            CornerRadius = new CornerRadius(8),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
        };
        ToolTip.SetTip(copyBtn, L.T("Copy Meeting Link (Ctrl+C)", "复制会议链接 (Ctrl+C)"));
        copyBtn.Click += (_, _) => Guard(() => CopyMeetingLink(ev));

        var joinBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE717",
                        FontFamily = GlyphFont,
                        FontSize = 11.5,
                        Foreground = Brushes.White,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = L.T("Join Meeting", "加入会议"),
                        FontSize = 12,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brushes.White,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
            Padding = new Thickness(11, 5),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            },
        };
        joinBtn.Click += (_, _) => Guard(() => JoinEvent(ev));

        buttons.Children.Add(copyBtn);
        buttons.Children.Add(joinBtn);
        Grid.SetColumn(buttons, 1);
        topRow.Children.Add(buttons);
        body.Children.Add(topRow);

        var urlBlock = new SelectableTextBlock
        {
            Text = link.Url,
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = theme.TextSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(urlBlock, link.Url);
        body.Children.Add(urlBlock);

        return new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)96 : (byte)84, top.R, top.G, top.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = body,
        };
    }

    private static Border BuildLocationCard(string location, PaletteTheme theme)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = "\uE707",
            FontFamily = GlyphFont,
            FontSize = 13,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
        });

        var locText = new SelectableTextBlock
        {
            Text = location,
            FontSize = 12.5,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetColumn(locText, 1);
        grid.Children.Add(locText);

        return new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9),
            Child = grid,
        };
    }

    private static StackPanel BuildAttendeesSection(IReadOnlyList<string> attendees, PaletteTheme theme)
    {
        var section = new StackPanel { Spacing = 6 };
        section.Children.Add(new TextBlock
        {
            Text = L.T($"Attendees ({attendees.Count})", $"参会人 ({attendees.Count})"),
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        const int maxVisible = 16;
        var count = Math.Min(attendees.Count, maxVisible);
        for (var i = 0; i < count; i++)
        {
            wrap.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = theme.ControlSurface,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                Child = new TextBlock
                {
                    Text = attendees[i],
                    FontSize = 11.5,
                    Foreground = theme.TextPrimary,
                },
            });
        }

        if (attendees.Count > maxVisible)
        {
            wrap.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = theme.ControlSurface,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                Child = new TextBlock
                {
                    Text = L.T($"+{attendees.Count - maxVisible} more", $"另有 {attendees.Count - maxVisible} 人"),
                    FontSize = 11.5,
                    Foreground = theme.TextSecondary,
                },
            });
        }

        section.Children.Add(wrap);
        return section;
    }

    private static StackPanel BuildNotesSection(string notes, PaletteTheme theme)
    {
        var display = notes.Contains('<', StringComparison.Ordinal) || notes.Contains('&', StringComparison.Ordinal)
            ? MeetingLinkExtractor.StripHtml(notes)
            : notes.Trim();

        if (display.Length > 2500)
        {
            display = display[..2500].TrimEnd() + "…";
        }

        var section = new StackPanel { Spacing = 5 };
        section.Children.Add(new TextBlock
        {
            Text = L.T("Notes", "备注"),
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });

        section.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9),
            Child = new SelectableTextBlock
            {
                Text = display,
                FontSize = 12.5,
                LineHeight = 18.5,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            },
        });
        return section;
    }

    private static Border CreateCalendarPill(string calendarName, string colorHex, PaletteTheme theme)
    {
        var dotColor = ParseColorHex(colorHex);
        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 0, 6, 4),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Ellipse
                    {
                        Width = 7,
                        Height = 7,
                        Fill = new SolidColorBrush(dotColor),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = calendarName,
                        FontSize = 11.5,
                        FontWeight = FontWeight.Medium,
                        Foreground = theme.TextPrimary,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        };
    }

    private static Border CreateBadgePill(string text, PaletteTheme theme, IconTint? accentTint)
    {
        IBrush bg = theme.ControlSurface;
        IBrush border = theme.CardStroke;
        IBrush fg = theme.TextSecondary;

        if (accentTint is { } tint)
        {
            var (top, _) = PaletteTheme.TileFill(tint);
            bg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)46 : (byte)32, top.R, top.G, top.B));
            border = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)115 : (byte)96, top.R, top.G, top.B));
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
                FontWeight = FontWeight.Medium,
                Foreground = fg,
            },
        };
    }

    private static Button CreateActionPillButton(string label, string glyph, PaletteTheme theme, Action onClick, IconTint? accentTint)
    {
        IBrush bg = theme.ControlSurface;
        IBrush border = theme.CardStroke;
        IBrush fg = theme.TextPrimary;

        if (accentTint is { } tint)
        {
            var (top, bottom) = PaletteTheme.TileFill(tint);
            bg = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            };
            border = Brushes.Transparent;
            fg = Brushes.White;
        }

        var btn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = GlyphFont, FontSize = 11.5, Foreground = fg, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeight.Medium, Foreground = fg, VerticalAlignment = VerticalAlignment.Center },
                },
            },
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 5),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
        };
        btn.Click += (_, _) => onClick();
        return btn;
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
        ToolTip.SetTip(valueBlock, value);
        Grid.SetColumn(valueBlock, 1);
        grid.Children.Add(valueBlock);

        return new Border
        {
            Padding = new Thickness(0, 6, 0, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = theme.Separator,
            Child = grid,
        };
    }

    internal static IconTint ProviderTint(MeetingProvider provider) => provider switch
    {
        MeetingProvider.Zoom => IconTint.Blue,
        MeetingProvider.MicrosoftTeams => IconTint.Indigo,
        MeetingProvider.GoogleMeet => IconTint.Green,
        MeetingProvider.Webex => IconTint.Teal,
        MeetingProvider.SlackHuddle => IconTint.Purple,
        MeetingProvider.Discord => IconTint.Indigo,
        MeetingProvider.FaceTime => IconTint.Green,
        MeetingProvider.Whereby => IconTint.Pink,
        MeetingProvider.Jitsi => IconTint.Cyan,
        MeetingProvider.TencentMeeting => IconTint.Blue,
        MeetingProvider.Feishu => IconTint.Cyan,
        MeetingProvider.DingTalk => IconTint.Blue,
        _ => IconTint.Mint,
    };

    private static string FormatProviderShortLabel(MeetingLinkMatch link) => link.Provider switch
    {
        MeetingProvider.Zoom => "Zoom",
        MeetingProvider.MicrosoftTeams => "Teams",
        MeetingProvider.GoogleMeet => "Meet",
        MeetingProvider.Webex => "Webex",
        MeetingProvider.SlackHuddle => "Slack",
        MeetingProvider.Discord => "Discord",
        MeetingProvider.FaceTime => "FaceTime",
        MeetingProvider.Whereby => "Whereby",
        MeetingProvider.Jitsi => "Jitsi",
        MeetingProvider.TencentMeeting => L.T("Tencent", "腾讯会议"),
        MeetingProvider.Feishu => link.DisplayName,
        MeetingProvider.DingTalk => L.T("DingTalk", "钉钉"),
        _ => link.DisplayName,
    };

    private static string SpanTitle(CalendarSpan span) => span switch
    {
        CalendarSpan.Today => L.T("Today", "今天"),
        CalendarSpan.TwoDays => L.T("Next 2 Days", "未来 2 天"),
        CalendarSpan.SevenDays => L.T("Next 7 Days", "未来 7 天"),
        _ => L.T("Next 2 Days", "未来 2 天"),
    };

    private static string SpanGlyph(CalendarSpan span) => span switch
    {
        CalendarSpan.Today => "\uE787",
        CalendarSpan.TwoDays => "\uE8BF",
        CalendarSpan.SevenDays => "\uE8F5",
        _ => "\uE787",
    };

    private static string FormatDayHeader(DateOnly date, DateOnly today)
    {
        if (date == today)
        {
            return L.IsChinese
                ? $"今天 · {date.ToString("M月d日 ddd", CultureInfo.GetCultureInfo("zh-CN"))}"
                : $"Today · {date.ToString("ddd, MMM d", CultureInfo.InvariantCulture)}";
        }
        if (date == today.AddDays(1))
        {
            return L.IsChinese
                ? $"明天 · {date.ToString("M月d日 ddd", CultureInfo.GetCultureInfo("zh-CN"))}"
                : $"Tomorrow · {date.ToString("ddd, MMM d", CultureInfo.InvariantCulture)}";
        }
        return L.IsChinese
            ? date.ToString("M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"))
            : date.ToString("dddd, MMM d", CultureInfo.InvariantCulture);
    }

    private static string FormatShortTimeRange(CalendarEvent ev)
    {
        if (ev.IsAllDay) return L.T("All Day", "全天");
        var start = ev.StartUtc.ToLocalTime();
        var end = ev.EndUtc.ToLocalTime();
        return end > start ? $"{start:HH:mm}–{end:HH:mm}" : $"{start:HH:mm}";
    }

    private static string FormatFullDateTime(CalendarEvent ev)
    {
        var start = ev.StartUtc.ToLocalTime();
        var end = ev.EndUtc.ToLocalTime();
        return ev.IsAllDay
            ? $"{start:yyyy-MM-dd} ({L.T("All Day", "全天")})"
            : $"{start:yyyy-MM-dd HH:mm} – {end:HH:mm}";
    }

    private static string FormatDuration(CalendarEvent ev)
    {
        if (ev.IsAllDay) return L.T("All Day", "全天");
        var span = ev.EndUtc - ev.StartUtc;
        if (span <= TimeSpan.Zero) return string.Empty;
        var totalMinutes = (int)Math.Round(span.TotalMinutes);
        if (totalMinutes < 60) return L.T($"{totalMinutes}m", $"{totalMinutes} 分钟");
        var hours = totalMinutes / 60;
        var mins = totalMinutes % 60;
        return mins == 0
            ? L.T($"{hours}h", $"{hours} 小时")
            : L.T($"{hours}h {mins}m", $"{hours} 小时 {mins} 分");
    }

    private static Color ParseColorHex(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex.Trim(), out var parsed))
        {
            return parsed;
        }
        return Color.FromRgb(0x3B, 0x82, 0xF6);
    }

    private static string TruncateWidth(string raw, int maxUnits)
    {
        if (string.IsNullOrWhiteSpace(raw)) return L.T("Untitled Event", "未命名日程");
        var sb = new StringBuilder(raw.Length);
        var units = 0;
        var truncated = false;
        foreach (var ch in raw.Trim())
        {
            var w = ch > 0x2E7F ? 2 : 1;
            if (units + w > maxUnits)
            {
                truncated = true;
                break;
            }
            sb.Append(ch);
            units += w;
        }
        var text = sb.ToString().TrimEnd();
        return truncated ? text + "…" : text;
    }
}

/// <summary>
/// Clean Liquid Glass in-palette screen for subscribing to remote (<c>https://</c> / <c>webcal://</c>)
/// or local <c>.ics</c> calendar feeds and managing existing subscriptions.
/// </summary>
internal sealed class AddCalendarFeedScreen : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly string[] ColorPalette = ["#3B82F6", "#10B981", "#F59E0B", "#EC4899", "#8B5CF6", "#06B6D4"];

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly CalendarSyncService? _syncService;
    private readonly Action? _onUpdated;

    private readonly ScrollViewer _body;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerHint;
    private readonly TextBlock _nameLabel;
    private readonly TextBox _nameBox;
    private readonly TextBlock _sourceLabel;
    private readonly TextBox _sourceBox;
    private readonly Button _browseButton;
    private readonly TextBlock _colorLabel;
    private readonly List<(Button Btn, string Hex)> _colorButtons = [];
    private readonly TextBlock _feedsHeader;
    private readonly StackPanel _feedsList;
    private readonly TextBlock _errorText;
    private readonly Button _cancelButton;
    private readonly Button _addButton;

    private string _selectedColor = ColorPalette[0];
    private PaletteTheme _theme;

    public string Placeholder => string.Empty;
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public bool UsesSplitPane => false;
    public IReadOnlyList<Row> Rows => [];
    public Control? CustomBody => _body;
    public string? CustomPrimaryTitle => L.T("Add Feed", "添加订阅");

    public event Action? RowsChanged { add { } remove { } }

    public AddCalendarFeedScreen(
        AppCore core,
        IPaletteHost host,
        CalendarSyncService? syncService,
        Action? onUpdated)
    {
        _core = core;
        _host = host;
        _syncService = syncService;
        _onUpdated = onUpdated;
        _theme = host.CurrentTheme;

        var root = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(18, 4, 18, 10),
        };

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _headerTitle = new TextBlock
        {
            Text = L.T("Calendar .ics Feeds", ".ics 日历订阅"),
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _headerHint = new TextBlock
        {
            Text = L.T("Supports https://, webcal://, or local .ics files", "支持 https://、webcal:// 或本地 .ics 文件"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_headerHint, 1);
        header.Children.Add(_headerTitle);
        header.Children.Add(_headerHint);
        root.Children.Add(header);

        // Name + Color
        var topRow = new Grid { ColumnSpacing = 12 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameStack = new StackPanel { Spacing = 4 };
        _nameLabel = new TextBlock { Text = L.T("Calendar Name", "日历名称"), FontSize = 12, FontWeight = FontWeight.SemiBold };
        _nameBox = new TextBox
        {
            PlaceholderText = L.T("e.g. Work Calendar", "例如：工作日历"),
            FontSize = 13.5,
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
        };
        _nameBox.TextChanged += (_, _) => ClearError();
        nameStack.Children.Add(_nameLabel);
        nameStack.Children.Add(_nameBox);
        topRow.Children.Add(nameStack);

        var colorStack = new StackPanel { Spacing = 4 };
        _colorLabel = new TextBlock { Text = L.T("Color", "颜色"), FontSize = 12, FontWeight = FontWeight.SemiBold };
        var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Height = 32 };
        foreach (var hex in ColorPalette)
        {
            var capturedHex = hex;
            var btn = new Button
            {
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.Parse(capturedHex)),
                BorderThickness = new Thickness(2),
                Cursor = new Cursor(StandardCursorType.Hand),
                Focusable = false,
            };
            btn.Click += (_, _) =>
            {
                _selectedColor = capturedHex;
                UpdateColorSelection();
            };
            _colorButtons.Add((btn, capturedHex));
            colorRow.Children.Add(btn);
        }
        colorStack.Children.Add(_colorLabel);
        colorStack.Children.Add(colorRow);
        Grid.SetColumn(colorStack, 1);
        topRow.Children.Add(colorStack);
        root.Children.Add(topRow);

        // Source URL or file path + Browse button
        var sourceStack = new StackPanel { Spacing = 4 };
        _sourceLabel = new TextBlock { Text = L.T(".ics Feed URL or Local File Path", ".ics 订阅地址或本地文件路径"), FontSize = 12, FontWeight = FontWeight.SemiBold };
        var sourceRow = new Grid { ColumnSpacing = 8 };
        sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _sourceBox = new TextBox
        {
            PlaceholderText = L.T("https://calendar.example.com/feed.ics or C:\\path\\calendar.ics", "https://…/feed.ics 或本地 .ics 文件路径"),
            FontFamily = MonoFont,
            FontSize = 12.5,
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
        };
        _sourceBox.TextChanged += (_, _) => ClearError();
        sourceRow.Children.Add(_sourceBox);

        _browseButton = new Button
        {
            Content = L.T("Browse…", "浏览…"),
            Padding = new Thickness(12, 6),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
        };
        _browseButton.Click += (_, _) => _ = BrowseLocalIcsAsync();
        Grid.SetColumn(_browseButton, 1);
        sourceRow.Children.Add(_browseButton);

        sourceStack.Children.Add(_sourceLabel);
        sourceStack.Children.Add(sourceRow);
        root.Children.Add(sourceStack);

        // Existing feeds list
        var feedsSection = new StackPanel { Spacing = 6 };
        _feedsHeader = new TextBlock
        {
            Text = L.T("Subscribed Feeds", "已订阅的日历"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _feedsList = new StackPanel { Spacing = 5 };
        feedsSection.Children.Add(_feedsHeader);
        feedsSection.Children.Add(_feedsList);
        root.Children.Add(feedsSection);

        // Footer
        var footer = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _errorText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        footer.Children.Add(_errorText);

        _cancelButton = new Button
        {
            Content = L.T("Back", "返回"),
            Padding = new Thickness(14, 6),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        _cancelButton.Click += (_, _) => GoBack();
        Grid.SetColumn(_cancelButton, 1);
        footer.Children.Add(_cancelButton);

        _addButton = new Button
        {
            Content = L.T("Add Feed", "添加订阅"),
            Padding = new Thickness(18, 6),
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        _addButton.Click += (_, _) => AddFeed();
        Grid.SetColumn(_addButton, 2);
        footer.Children.Add(_addButton);
        root.Children.Add(footer);

        _body = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = root,
        };

        RebuildFeedsList();
        ApplyTheme(_theme);
    }

    public void Update(string query)
    {
        Dispatcher.UIThread.Post(() => _nameBox.Focus(), DispatcherPriority.Input);
    }

    public string PrimaryTitle(Row row) => string.Empty;
    public void Activate(Row row) { }
    public IReadOnlyList<PaletteMenuItem> Actions(Row row) => [];
    public void Deactivate() { }
    public void ActivateCustomPrimary() => AddFeed();

    public IReadOnlyList<PaletteMenuItem>? CustomActions() =>
    [
        new(L.T("Add Feed", "添加订阅"), "\uE710", AddFeed) { Shortcut = new Chord(VirtualKey.S, Control: true) },
        new(L.Cancel, "\uE711", GoBack),
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.S or Key.Enter)
        {
            AddFeed();
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme)
    {
        _theme = theme;
        RebuildFeedsList();
        ApplyTheme(theme);
    }

    private async Task BrowseLocalIcsAsync()
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(_body);
            if (topLevel?.StorageProvider is not { } storage) return;

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("Select .ics Calendar File", "选择 .ics 日历文件"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("iCalendar (*.ics)") { Patterns = ["*.ics"] },
                    FilePickerFileTypes.All,
                ],
            });

            if (files.Count == 0) return;
            var path = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;

            _sourceBox.Text = path;
            if (string.IsNullOrWhiteSpace(_nameBox.Text))
            {
                _nameBox.Text = Path.GetFileNameWithoutExtension(path);
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void AddFeed()
    {
        var source = (_sourceBox.Text ?? string.Empty).Trim().Trim('"');
        if (source.Length == 0)
        {
            ShowError(L.T("Enter an .ics URL or local file path.", "请输入 .ics 订阅链接或本地文件路径。"));
            _sourceBox.Focus();
            return;
        }

        var isRemote = source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || source.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || source.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase);

        if (!isRemote && !File.Exists(source))
        {
            ShowError(L.T("Local .ics file not found.", "未找到该本地 .ics 文件。"));
            _sourceBox.Focus();
            return;
        }

        var name = (_nameBox.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            name = isRemote
                ? (Uri.TryCreate(source.Replace("webcal://", "https://", StringComparison.OrdinalIgnoreCase), UriKind.Absolute, out var uri) ? uri.Host : "Calendar")
                : Path.GetFileNameWithoutExtension(source);
        }

        try
        {
            var added = _core.Calendar.AddFeed(name, source, _selectedColor);
            _nameBox.Text = string.Empty;
            _sourceBox.Text = string.Empty;
            RebuildFeedsList();
            _onUpdated?.Invoke();
            _syncService?.NotifyEventsChanged();

            if (added.IsRemoteUrl && _syncService is not null)
            {
                _ = _syncService.RefreshRemoteFeedsAsync(force: true);
            }

            _host.ShowNotice(L.T($"Subscribed to “{added.Name}”", $"已订阅“{added.Name}”"));
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void RebuildFeedsList()
    {
        _feedsList.Children.Clear();
        var feeds = _core.Calendar.GetFeeds();
        if (feeds.Count == 0)
        {
            _feedsList.Children.Add(new TextBlock
            {
                Text = L.T("No .ics feeds subscribed yet.", "暂未订阅任何 .ics 日历。"),
                FontSize = 12,
                Foreground = _theme.TextTertiary,
            });
            return;
        }

        foreach (var feed in feeds)
        {
            var captured = feed;
            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            rowGrid.Children.Add(new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = new SolidColorBrush(Color.TryParse(captured.ColorHex, out var c) ? c : Color.FromRgb(0x3B, 0x82, 0xF6)),
                VerticalAlignment = VerticalAlignment.Center,
            });

            var infoStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            infoStack.Children.Add(new TextBlock
            {
                Text = captured.Name,
                FontSize = 12.5,
                FontWeight = FontWeight.Medium,
                Foreground = _theme.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            infoStack.Children.Add(new TextBlock
            {
                Text = captured.Source,
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = _theme.TextTertiary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(infoStack, 1);
            rowGrid.Children.Add(infoStack);

            var removeBtn = new Button
            {
                Content = new TextBlock
                {
                    Text = "\uE74D",
                    FontFamily = GlyphFont,
                    FontSize = 12,
                    Foreground = _theme.Destructive,
                },
                Padding = new Thickness(7, 4),
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = new Cursor(StandardCursorType.Hand),
                Focusable = false,
            };
            ToolTip.SetTip(removeBtn, L.T("Remove Feed", "移除订阅"));
            removeBtn.Click += (_, _) =>
            {
                if (_core.Calendar.RemoveFeed(captured.Id))
                {
                    RebuildFeedsList();
                    _onUpdated?.Invoke();
                    _syncService?.NotifyEventsChanged();
                    _host.ShowNotice(L.T($"Removed “{captured.Name}”", $"已移除“{captured.Name}”"));
                }
            };
            Grid.SetColumn(removeBtn, 2);
            rowGrid.Children.Add(removeBtn);

            _feedsList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = _theme.CardFill,
                BorderBrush = _theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 6),
                Child = rowGrid,
            });
        }
    }

    private void GoBack()
    {
        if (!_host.PopScreen())
        {
            _host.Dismiss();
        }
    }

    private void ShowError(string message)
    {
        _errorText.Text = message;
        _errorText.IsVisible = true;
    }

    private void ClearError()
    {
        if (_errorText.IsVisible)
        {
            _errorText.IsVisible = false;
            _errorText.Text = string.Empty;
        }
    }

    private void UpdateColorSelection()
    {
        foreach (var (btn, hex) in _colorButtons)
        {
            var isSelected = string.Equals(hex, _selectedColor, StringComparison.OrdinalIgnoreCase);
            btn.BorderBrush = isSelected ? _theme.TextPrimary : Brushes.Transparent;
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _headerTitle.Foreground = theme.TextPrimary;
        _headerHint.Foreground = theme.TextTertiary;
        _nameLabel.Foreground = theme.TextSecondary;
        _colorLabel.Foreground = theme.TextSecondary;
        _sourceLabel.Foreground = theme.TextSecondary;
        _feedsHeader.Foreground = theme.TextSecondary;
        _errorText.Foreground = theme.Destructive;

        StyleTextBox(_nameBox, theme);
        StyleTextBox(_sourceBox, theme);

        _browseButton.Background = theme.ControlSurface;
        _browseButton.BorderBrush = theme.CardStroke;
        _browseButton.Foreground = theme.TextPrimary;

        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;
        _cancelButton.Foreground = theme.TextPrimary;

        var (top, bottom) = PaletteTheme.TileFill(IconTint.Blue);
        _addButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };

        UpdateColorSelection();
    }

    private static void StyleTextBox(TextBox box, PaletteTheme theme)
    {
        box.Background = theme.ControlSurface;
        box.BorderBrush = theme.CardStroke;
        box.Foreground = theme.TextPrimary;
        box.CaretBrush = theme.TextPrimary;
        box.PlaceholderForeground = theme.TextTertiary;
    }
}
