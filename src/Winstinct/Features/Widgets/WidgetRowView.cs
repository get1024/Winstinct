using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Winstinct.Core.Calendar;
using Winstinct.Core.Notes;
using Winstinct.Core.Widgets;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;

namespace Winstinct.Features.Widgets;

/// <summary>
/// Compact fixed-height (64 DIP, matching Tinycast <c>Theme.Size.widgetRowHeight</c>) 12-track horizontal
/// Liquid Glass Dashboard Widget Row rendered on Winstinct's root search screen and inside Manage Widgets.
/// </summary>
public sealed class WidgetRowView : Border
{
    public const double RowHeight = PaletteTheme.Size.WidgetRowHeight;

    private readonly AppCore _core;
    private readonly SystemTelemetryService _telemetry;
    private readonly IPaletteHost _host;
    private readonly Grid _trackGrid;
    private PaletteTheme _theme;
    private int _refreshPending;
    private bool _needsAttachRefresh;

    public WidgetRowView(AppCore core, SystemTelemetryService telemetry, IPaletteHost host, PaletteTheme theme)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _theme = theme ?? PaletteTheme.Dark;

        Height = RowHeight;
        Margin = new Thickness(0);
        Background = Brushes.Transparent;

        _trackGrid = new Grid { ColumnSpacing = PaletteTheme.Spacing.Md };
        for (var i = 0; i < WidgetLayoutEngine.TotalColumns; i++)
        {
            _trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        Child = _trackGrid;

        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;

        Refresh();
    }

    public void ApplyTheme(PaletteTheme theme)
    {
        _theme = theme;
        Refresh();
    }

    public void Refresh()
    {
        _trackGrid.Children.Clear();
        var slots = _core.WidgetLayouts.Slots;
        if (slots.Count == 0) slots = WidgetLayoutStore.DefaultSlots();

        var snap = _telemetry.TakeSnapshot();
        var col = 0;
        foreach (var slot in slots)
        {
            if (col >= WidgetLayoutEngine.TotalColumns) break;
            var span = Math.Clamp(slot.SpanColumns, WidgetLayoutEngine.MinSpanColumns, WidgetLayoutEngine.TotalColumns - col);
            var card = BuildCard(slot, span, snap);
            Grid.SetColumn(card, col);
            Grid.SetColumnSpan(card, span);
            _trackGrid.Children.Add(card);
            col += span;
        }
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _telemetry.Updated += OnTelemetryUpdated;
        if (_needsAttachRefresh)
        {
            _needsAttachRefresh = false;
            Refresh();
        }
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _telemetry.Updated -= OnTelemetryUpdated;
        _needsAttachRefresh = true;
    }

    private void OnTelemetryUpdated()
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _refreshPending, 0);
            if (VisualRoot is not null)
            {
                Refresh();
            }
        }, DispatcherPriority.Background);
    }

    private Border BuildCard(WidgetSlot slot, int spanColumns, TelemetrySnapshot snap)
    {
        Action openWidgetSettings = () => _host.OpenSettings("calendar-widgets");
        var (body, onClick) = slot.Kind switch
        {
            WidgetKind.Cpu => (BuildCpuBody(slot, snap), openWidgetSettings),
            WidgetKind.Memory => (BuildMemoryBody(slot, snap), openWidgetSettings),
            WidgetKind.Network => (BuildNetworkBody(slot, snap), openWidgetSettings),
            WidgetKind.WorldClocks => (BuildWorldClocksBody(slot), openWidgetSettings),
            WidgetKind.Weather => (BuildWeatherBody(slot, snap), openWidgetSettings),
            WidgetKind.Agenda => BuildAgendaBody(slot),
            WidgetKind.NowPlaying => (BuildNowPlayingBody(slot, snap), null),
            WidgetKind.Notes => BuildNotesBody(slot),
            WidgetKind.AIUsage => (BuildAIUsageBody(slot), (Action?)(() => _host.OpenSettings("ai-mcp"))),
            WidgetKind.AIChatSessions => (BuildAIChatSessionsBody(slot), (Action?)LaunchAIChat),
            WidgetKind.FlightTracker => (BuildFlightTrackerBody(slot), openWidgetSettings),
            WidgetKind.Extension => (BuildExtensionBody(slot), (Action?)(() => InvokeCommand(CommandId.SearchExtensions))),
            _ => (BuildFallbackBody(slot), null),
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Row),
            Background = _theme.EmojiCell,
            BorderThickness = default,
            Padding = new Thickness(PaletteTheme.Spacing.Lg, PaletteTheme.Spacing.Sm),
            ClipToBounds = true,
            Child = body,
        };

        if (onClick is not null)
        {
            card.Cursor = new Cursor(StandardCursorType.Hand);
            card.PointerEntered += (_, _) => card.Background = _theme.ControlSurface;
            card.PointerExited += (_, _) => card.Background = _theme.EmojiCell;
            card.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
                if (IsInsideNestedButton(e.Source as Visual, card)) return;
                e.Handled = true;
                onClick();
            };
        }

        return card;
    }

    private static bool IsInsideNestedButton(Visual? source, Visual stopAt)
    {
        for (var cur = source; cur is not null && !ReferenceEquals(cur, stopAt); cur = cur.GetVisualParent())
        {
            if (cur is Button) return true;
        }
        return false;
    }

    // ==================== Individual Widget Views ====================

    private Control BuildCpuBody(WidgetSlot slot, TelemetrySnapshot snap) =>
        BuildSparklineBody(
            WidgetKind.Cpu,
            IconTint.Mint,
            slot.TitleOverride ?? "CPU",
            $"{Math.Round(snap.CpuPercent):0}%",
            snap.CpuNormalized);

    private Control BuildMemoryBody(WidgetSlot slot, TelemetrySnapshot snap) =>
        BuildSparklineBody(
            WidgetKind.Memory,
            IconTint.Purple,
            slot.TitleOverride ?? L.T("Memory", "内存"),
            snap.MemoryTotalGb > 0
                ? $"{snap.MemoryUsedGb:0.0}/{snap.MemoryTotalGb:0}G"
                : $"{Math.Round(snap.MemoryPercent):0}%",
            snap.MemoryNormalized);

    private Control BuildNetworkBody(WidgetSlot slot, TelemetrySnapshot snap) =>
        BuildSparklineBody(
            WidgetKind.Network,
            IconTint.Blue,
            slot.TitleOverride ?? L.T("Network", "网络"),
            $"↓{FormatRate(snap.NetworkDownKBps)} ↑{FormatRate(snap.NetworkUpKBps)}",
            snap.NetworkNormalized);

    private Control BuildSparklineBody(WidgetKind kind, IconTint tint, string title, string readout, IReadOnlyList<double> samples)
    {
        var accent = ResolveTintBrush(tint);
        var header = BuildHeader(kind, title, readout, accent);
        return StackHeaderAndFill(header, new SparklineControl(samples, accent, _theme.TintedSurface(tint), _theme.Separator));
    }

    private IBrush ResolveTintBrush(IconTint tint)
    {
        var (top, bottom) = PaletteTheme.TileFill(tint);
        return new SolidColorBrush(_theme.IsDark ? top : bottom);
    }

    private Control BuildWorldClocksBody(WidgetSlot slot)
    {
        var title = slot.TitleOverride ?? L.T("World Clocks", "世界时钟");
        var zones = _core.Settings.Widgets.WorldClockZones;
        if (zones.Count == 0) zones = ["America/New_York", "Europe/London", "Asia/Tokyo"];

        var maxZones = 2;
        var nowUtc = DateTimeOffset.UtcNow;
        var header = BuildHeader(WidgetKind.WorldClocks, title, nowUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture));

        var list = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        foreach (var zone in zones.Take(maxZones))
        {
            var label = ShortZoneLabel(zone);
            var formatted = WorldClockFormatter.FormatClock(new WorldClockItem(label, zone), nowUtc);
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = formatted.Label,
                FontSize = 10.5,
                Foreground = _theme.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var timeBlock = new TextBlock
            {
                Text = formatted.FormattedTime,
                FontFamily = PaletteTheme.MonoFont,
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = _theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(timeBlock, 1);
            row.Children.Add(timeBlock);
            list.Children.Add(row);
        }

        return StackHeaderAndFill(header, list);
    }

    private Control BuildWeatherBody(WidgetSlot slot, TelemetrySnapshot snap)
    {
        var weather = snap.Weather;
        var city = weather?.CityName ?? snap.WeatherCity;
        var glyph = WeatherGlyph(weather?.SymbolCode);
        var header = BuildHeader(glyph, slot.TitleOverride ?? city, weather is not null ? $"{weather.RelativeHumidityPercent:0}% RH" : null);

        if (weather is not null)
        {
            var mainLine = new Grid
            {
                ColumnSpacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            mainLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var tempText = new TextBlock
            {
                Text = $"{weather.TemperatureCelsius:0.0}°C",
                FontSize = 16.5,
                FontWeight = FontWeight.Bold,
                Foreground = _theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(tempText, 0);
            mainLine.Children.Add(tempText);

            var descText = new TextBlock
            {
                Text = MetNorwayParser.DescribeSymbol(weather.SymbolCode),
                FontSize = 11,
                Foreground = _theme.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(descText, 1);
            mainLine.Children.Add(descText);

            return StackHeaderAndFill(header, mainLine);
        }

        var emptyBody = BuildTwoLineBody(
            L.T("Weather Ready", "天气待同步"),
            L.T($"{city} · Offline / waiting", $"{city} · 离线或加载中"));
        return StackHeaderAndFill(header, emptyBody);
    }

    private (Control Body, Action? OnClick) BuildAgendaBody(WidgetSlot slot)
    {
        var title = slot.TitleOverride ?? L.T("Agenda", "日程");
        var nowUtc = DateTimeOffset.UtcNow;
        var events = _core.Calendar.GetEvents();
        var joinable = CalendarScheduleEngine.GetJoinableMeeting(events, nowUtc, _core.Settings.Calendar.JoinWindowMinutes);
        var nextEvent = joinable ?? events.FirstOrDefault(e => !e.IsCancelled && e.EndUtc > nowUtc);

        var headerRight = nextEvent is not null
            ? nextEvent.StartUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)
            : null;
        var header = BuildHeader(WidgetKind.Agenda, title, headerRight);

        if (nextEvent is null)
        {
            var empty = BuildTwoLineBody(
                L.T("All Clear", "暂无即将到来的日程"),
                L.T("Click to open My Schedule", "点击查看或新建日程"));
            return (StackHeaderAndFill(header, empty), () => InvokeCommand(CommandId.MySchedule));
        }

        var row = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var sub = nextEvent.MeetingLink is { } link
            ? $"{link.DisplayName} · {FormatRelativeMeetingTime(nextEvent, nowUtc)}"
            : $"{nextEvent.CalendarName} · {FormatRelativeMeetingTime(nextEvent, nowUtc)}";
        row.Children.Add(BuildTwoLineBody(nextEvent.Title, sub));

        if (joinable is not null && joinable.MeetingLink is { } joinLink)
        {
            var joinBtn = new Button
            {
                Content = L.T("Join", "入会"),
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = _theme.Success,
                Background = _theme.SuccessSurface,
                BorderBrush = _theme.SuccessBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
                Height = 24,
                MinHeight = 24,
                Padding = new Thickness(10, 0),
                Focusable = false,
                VerticalAlignment = VerticalAlignment.Center,
            };
            joinBtn.Classes.Add("glass-pill");
            joinBtn.Click += (_, _) =>
            {
                AppLauncher.Open(joinLink.NativeLaunchUri ?? joinLink.Url);
                _core.ShowHud?.Invoke("\uE714", L.T($"Joining {joinable.Title}", $"正在加入 {joinable.Title}"), joinLink.DisplayName);
                _host.Dismiss();
            };
            Grid.SetColumn(joinBtn, 1);
            row.Children.Add(joinBtn);
        }

        return (StackHeaderAndFill(header, row), () => InvokeCommand(CommandId.MySchedule));
    }

    private Control BuildNowPlayingBody(WidgetSlot slot, TelemetrySnapshot snap)
    {
        var np = snap.NowPlaying;
        var header = BuildHeader(
            WidgetKind.NowPlaying,
            slot.TitleOverride ?? L.T("Now Playing", "正在播放"),
            np.HasSession ? (np.IsPlaying ? L.T("Playing", "播放中") : L.T("Paused", "已暂停")) : null);

        var row = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(BuildTwoLineBody(
            np.HasSession && !string.IsNullOrWhiteSpace(np.Title) ? np.Title : L.T("No Media Active", "当前无媒体播放"),
            np.HasSession && !string.IsNullOrWhiteSpace(np.Artist) ? np.Artist : L.T("Windows Media Controls", "系统媒体控制")));

        var toggleBtn = PreviewUi.CreateBarButton(
            new TextBlock
            {
                Text = np.IsPlaying ? "\uE769" : "\uE768",
                FontFamily = PaletteTheme.GlyphFont,
                FontSize = 12,
                Foreground = _theme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            onClick: () => _ = _telemetry.TogglePlayPauseAsync(),
            compact: true,
            tooltip: np.IsPlaying ? L.T("Pause", "暂停") : L.T("Play", "播放"));
        toggleBtn.Width = PaletteTheme.Size.BarButtonHeight;
        toggleBtn.Padding = new Thickness(0);
        toggleBtn.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(toggleBtn, 1);
        row.Children.Add(toggleBtn);

        return StackHeaderAndFill(header, row);
    }

    private (Control Body, Action? OnClick) BuildNotesBody(WidgetSlot slot)
    {
        var notes = _core.Notes.LoadAll();
        var latest = notes.Count > 0 ? notes[0] : null;
        var header = BuildHeader(WidgetKind.Notes, slot.TitleOverride ?? L.T("Notes", "悬浮便签"), $"{notes.Count}");

        Control body;
        if (latest is not null)
        {
            var preview = NoteMarkdown.DerivePreview(latest.Content, 80);
            body = BuildTwoLineBody(
                NoteMarkdown.DeriveTitle(latest.Content),
                string.IsNullOrWhiteSpace(preview) ? L.T("Open in Floating Notes", "点击打开悬浮便签") : preview);
        }
        else
        {
            body = BuildTwoLineBody(
                L.T("Quick Scratchpad", "快速记录灵感"),
                L.T("Click to open Floating Notes", "点击打开 Markdown 悬浮便签"));
        }

        return (StackHeaderAndFill(header, body), () =>
        {
            if (_core.OpenNoteWindow is { } open)
            {
                open(latest?.Id);
                _host.Dismiss();
            }
            else
            {
                InvokeCommand(CommandId.ShowNotes);
            }
        });
    }

    private Control BuildAIUsageBody(WidgetSlot slot)
    {
        var monthStart = new DateTimeOffset(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var usage = _core.AIChats.GetUsageSummary(monthStart);
        var threshold = Math.Max(1, _core.Settings.AI.MonthlyTokenAlertThreshold);
        var ratio = Math.Clamp((double)usage.TotalTokens / threshold, 0.0, 1.0);

        var header = BuildHeader(WidgetKind.AIUsage, slot.TitleOverride ?? L.T("AI Usage", "AI 用量"), $"${usage.TotalEstimatedCostUsd:0.00}");
        var body = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(new TextBlock
        {
            Text = L.T($"{FormatCompactNumber(usage.TotalTokens)} tokens · {usage.TotalRequests} reqs", $"{FormatCompactNumber(usage.TotalTokens)} tokens · {usage.TotalRequests} 次"),
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = _theme.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var fillRatio = ratio > 0 ? Math.Clamp(ratio, 0.03, 1.0) : 0.0;
        var trackGrid = new Grid();
        trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fillRatio, GridUnitType.Star) });
        trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - fillRatio), GridUnitType.Star) });

        if (fillRatio > 0)
        {
            var fillBar = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = PaletteTheme.Brand,
            };
            Grid.SetColumn(fillBar, 0);
            trackGrid.Children.Add(fillBar);
        }

        var barTrack = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = _theme.ControlSurface,
            ClipToBounds = true,
            Child = trackGrid,
        };
        body.Children.Add(barTrack);

        return StackHeaderAndFill(header, body);
    }

    private Control BuildAIChatSessionsBody(WidgetSlot slot)
    {
        var sessions = _core.AIChats.ListSessions(limit: 5);
        var header = BuildHeader(WidgetKind.AIChatSessions, slot.TitleOverride ?? L.T("AI Chat", "AI 对话"), $"{sessions.Count}");
        var body = BuildTwoLineBody(
            sessions.Count > 0 ? sessions[0].Title : L.T("Start a New Chat", "发起新 AI 对话"),
            sessions.Count > 0
                ? L.T($"{sessions[0].Model} · Click to resume", $"{sessions[0].Model} · 点击继续对话")
                : L.T($"Model: {_core.Settings.AI.DefaultModel}", $"默认模型：{_core.Settings.AI.DefaultModel}"));

        return StackHeaderAndFill(header, body);
    }

    private Control BuildFlightTrackerBody(WidgetSlot slot)
    {
        var raw = _core.Settings.Widgets.FlightNumber;
        var hasFlight = FlightQueryParser.TryParseFlightNumber(raw, out var airline, out var num);
        var code = hasFlight ? FlightQueryParser.FormatCanonical(airline, num) : "";

        var header = BuildHeader(WidgetKind.FlightTracker, slot.TitleOverride ?? L.T("Flight", "航班动态"), hasFlight ? L.T("Tracked", "已跟踪") : null);
        Control body;
        if (hasFlight)
        {
            var pillRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = PaletteTheme.Spacing.Sm,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var codePill = PreviewUi.MakePill(
                code,
                _theme,
                fontSize: 12,
                cornerRadius: PaletteTheme.Radius.KeyCap,
                foreground: _theme.TextPrimary,
                background: _theme.TintedSurface(IconTint.Cyan),
                borderBrush: _theme.TintedBorder(IconTint.Cyan),
                monospace: true);
            pillRow.Children.Add(codePill);
            pillRow.Children.Add(new TextBlock
            {
                Text = L.T("Change in Settings", "在设置中修改"),
                FontSize = 10.5,
                Foreground = _theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            body = pillRow;
        }
        else
        {
            body = BuildTwoLineBody(
                L.T("No Flight Set", "未设置航班"),
                L.T("Set e.g. UA857 in Settings", "在设置中输入如 CA1234"));
        }

        return StackHeaderAndFill(header, body);
    }

    private Control BuildExtensionBody(WidgetSlot slot)
    {
        var all = _core.Extensions.Extensions;
        var enabledCount = all.Count(e => e.IsEnabled);
        var header = BuildHeader(WidgetKind.Extension, slot.TitleOverride ?? L.T("Extensions", "扩展插件"), $"{enabledCount}/{all.Count}");

        var first = all.FirstOrDefault(e => e.IsEnabled);
        var body = BuildTwoLineBody(
            first is not null ? first.Manifest.Name : L.T("Winstinct Extensions", "Winstinct 扩展生态"),
            first is not null
                ? L.T($"{first.Manifest.Commands.Count} command(s) · Click to browse", $"{first.Manifest.Commands.Count} 条命令 · 点击浏览")
                : L.T("Click to browse or create sample", "点击浏览或创建示例扩展"));

        return StackHeaderAndFill(header, body);
    }

    private Control BuildFallbackBody(WidgetSlot slot)
    {
        var header = BuildHeader("\uE80A", slot.TitleOverride ?? WidgetCatalog.GetDefaultTitle(slot.Kind), null);
        return StackHeaderAndFill(header, new TextBlock
        {
            Text = slot.Kind.ToString(),
            FontSize = 11.5,
            Foreground = _theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
    }

    // ==================== Layout & Formatting Helpers ====================

    private Grid BuildHeader(WidgetKind kind, string title, string? trailing, IBrush? trailingBrush = null) =>
        BuildHeader(WidgetsFeature.KindGlyph(kind), title, trailing, trailingBrush);

    private Grid BuildHeader(string glyph, string title, string? trailing, IBrush? trailingBrush = null)
    {
        var grid = new Grid { ColumnSpacing = 5 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = PaletteTheme.GlyphFont,
            FontSize = 11.5,
            Foreground = trailingBrush ?? _theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = _theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(titleBlock, 1);
        grid.Children.Add(titleBlock);

        if (!string.IsNullOrWhiteSpace(trailing))
        {
            var rightBlock = new TextBlock
            {
                Text = trailing,
                FontFamily = PaletteTheme.MonoFont,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = trailingBrush ?? _theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(rightBlock, 2);
            grid.Children.Add(rightBlock);
        }

        return grid;
    }

    private StackPanel BuildTwoLineBody(string title, string subtitle, double titleFontSize = 12, double spacing = 1) => new()
    {
        Spacing = spacing,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new TextBlock
            {
                Text = title,
                FontSize = titleFontSize,
                FontWeight = FontWeight.Medium,
                Foreground = _theme.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            },
            new TextBlock
            {
                Text = subtitle,
                FontSize = 10.5,
                Foreground = _theme.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            },
        },
    };

    private static Grid StackHeaderAndFill(Control header, Control content)
    {
        var grid = new Grid { RowSpacing = 3 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(header);
        Grid.SetRow(content, 1);
        grid.Children.Add(content);
        return grid;
    }

    private void LaunchAIChat()
    {
        if (_core.OpenAIChatWindow is { } open)
        {
            open(null);
            _host.Dismiss();
            return;
        }
        InvokeCommand(CommandId.AIChat);
    }

    private void InvokeCommand(CommandId command)
    {
        _core.CommandHandler?.Invoke(command, _host, "");
    }

    private static string ShortZoneLabel(string tzId)
    {
        var trimmed = tzId.Trim();
        var slash = trimmed.LastIndexOf('/');
        var name = slash >= 0 && slash + 1 < trimmed.Length ? trimmed[(slash + 1)..] : trimmed;
        return name.Replace('_', ' ');
    }

    private static string FormatRate(double kbps)
    {
        if (kbps >= 1024.0) return $"{kbps / 1024.0:0.0}M";
        if (kbps >= 10.0) return $"{kbps:0}K";
        return $"{kbps:0.0}K";
    }

    private static string FormatCompactNumber(long value)
    {
        if (value >= 1_000_000) return $"{value / 1_000_000.0:0.0}M";
        if (value >= 1_000) return $"{value / 1_000.0:0.0}K";
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static string FormatRelativeMeetingTime(CalendarEvent ev, DateTimeOffset nowUtc)
    {
        if (ev.StartUtc <= nowUtc && ev.EndUtc > nowUtc) return L.T("In progress", "进行中");
        var delta = ev.StartUtc - nowUtc;
        if (delta.TotalMinutes < 1) return L.T("Now", "即将开始");
        if (delta.TotalMinutes < 60) return L.T($"in {(int)Math.Ceiling(delta.TotalMinutes)}m", $"{(int)Math.Ceiling(delta.TotalMinutes)} 分钟后");
        if (delta.TotalHours < 24) return L.T($"in {(int)Math.Round(delta.TotalHours)}h", $"{(int)Math.Round(delta.TotalHours)} 小时后");
        return ev.StartUtc.ToLocalTime().ToString("MMM d HH:mm", CultureInfo.InvariantCulture);
    }

    private static string WeatherGlyph(string? symbolCode)
    {
        var code = symbolCode?.ToLowerInvariant() ?? "";
        if (code.Contains("thunder")) return "\uE945";
        if (code.Contains("snow") || code.Contains("sleet")) return "\uE9CA";
        if (code.Contains("rain") || code.Contains("cloud") || code.Contains("fog")) return "\uE753";
        return "\uE706";
    }

    /// <summary>
    /// Resolution-independent vector sparkline rendered via Avalonia <see cref="DrawingContext"/>
    /// with crisp antialiased stroke, theme-tinted translucent area fill, and live endpoint indicator.
    /// </summary>
    private sealed class SparklineControl(
        IReadOnlyList<double> normalizedSamples,
        IBrush accentBrush,
        IBrush areaBrush,
        IBrush axisBrush) : Control
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 4 || h <= 4) return;

            var padTop = 2.0;
            var padBottom = 2.0;
            var usableH = Math.Max(2.0, h - padTop - padBottom);

            // Subtle neutral baseline matching Tinycast WidgetGraph.
            var gridPen = new Pen(axisBrush, 1.0);
            context.DrawLine(gridPen, new Point(0, h - padBottom), new Point(w, h - padBottom));

            if (normalizedSamples.Count == 0) return;

            var count = normalizedSamples.Count;
            var points = new List<Point>(Math.Max(2, count));
            if (count == 1)
            {
                var y = padTop + usableH * (1.0 - Math.Clamp(normalizedSamples[0], 0.0, 1.0));
                points.Add(new Point(0, y));
                points.Add(new Point(w, y));
            }
            else
            {
                for (var i = 0; i < count; i++)
                {
                    var x = w * i / (count - 1);
                    var y = padTop + usableH * (1.0 - Math.Clamp(normalizedSamples[i], 0.0, 1.0));
                    points.Add(new Point(x, y));
                }
            }

            // Filled translucent area under curve.
            var area = new StreamGeometry();
            using (var g = area.Open())
            {
                g.BeginFigure(new Point(points[0].X, h - padBottom), isFilled: true);
                for (var i = 0; i < points.Count; i++) g.LineTo(points[i]);
                g.LineTo(new Point(points[^1].X, h - padBottom));
                g.EndFigure(isClosed: true);
            }
            context.DrawGeometry(areaBrush, null, area);

            // Crisp top stroke.
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(points[0], isFilled: false);
                for (var i = 1; i < points.Count; i++) g.LineTo(points[i]);
                g.EndFigure(isClosed: false);
            }

            var strokePen = new Pen(accentBrush, 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            context.DrawGeometry(null, strokePen, line);

            // Live sample endpoint dot.
            var tip = points[^1];
            context.DrawEllipse(accentBrush, null, tip, 2.0, 2.0);
        }
    }
}
