using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.Calendar;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.UI;
using Windows.System;
using PaletteMenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Calendar;

/// <summary>
/// Clean Liquid Glass <see cref="IPaletteScreen"/> form (<see cref="ShowSearchBox"/> = <see langword="false"/>)
/// for creating a local Spotright calendar event (<see cref="EventDraft"/>) saved via
/// <see cref="LocalCalendarStore.CreateEvent"/>.
/// </summary>
public sealed class CreateEventScreen : IPaletteScreen
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly int[] DurationPresets = [15, 30, 45, 60, 90];

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly Action<CalendarEvent>? _onCreated;

    private readonly ScrollViewer _body;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerHint;
    private readonly TextBlock _titleLabel;
    private readonly TextBox _titleBox;
    private readonly TextBlock _dateLabel;
    private readonly TextBox _dateBox;
    private readonly TextBlock _timeLabel;
    private readonly TextBox _timeBox;
    private readonly TextBlock _durationLabel;
    private readonly TextBox _durationBox;
    private readonly List<Button> _quickChips = [];
    private readonly TextBlock _meetingUrlLabel;
    private readonly TextBox _meetingUrlBox;
    private readonly Border _detectedProviderPill;
    private readonly TextBlock _detectedProviderText;
    private readonly TextBlock _locationLabel;
    private readonly TextBox _locationBox;
    private readonly TextBlock _notesLabel;
    private readonly TextBox _notesBox;
    private readonly TextBlock _errorText;
    private readonly Button _cancelButton;
    private readonly Button _saveButton;

    private PaletteTheme _theme;

    public string Placeholder => string.Empty;
    public bool IsRoot { get; init; }
    public bool ShowSearchBox => false;
    public bool UsesSplitPane => false;
    public IReadOnlyList<Row> Rows => [];
    public Control? CustomBody => _body;
    public string? CustomPrimaryTitle => L.Save;

    public event Action? RowsChanged { add { } remove { } }

    public CreateEventScreen(
        AppCore core,
        IPaletteHost host,
        Action<CalendarEvent>? onCreated = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        _core = core;
        _host = host;
        _onCreated = onCreated;
        _theme = host.CurrentTheme;

        var defaultStart = ComputeNextSlot(DateTime.Now);

        var root = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(18, 4, 18, 10),
        };

        // Header
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _headerTitle = new TextBlock
        {
            Text = L.CreateEvent,
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _headerHint = new TextBlock
        {
            Text = L.T("Ctrl+S to save · Esc to cancel", "Ctrl+S 保存 · Esc 取消"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_headerHint, 1);
        header.Children.Add(_headerTitle);
        header.Children.Add(_headerHint);
        root.Children.Add(header);

        // Title field
        var titleStack = new StackPanel { Spacing = 4 };
        _titleLabel = CreateFieldLabel(L.T("Event Title", "事件标题"));
        _titleBox = CreateInputBox(
            string.Empty,
            L.T("e.g. Weekly Product Sync", "例如：每周产品同步会"));
        _titleBox.TextChanged += (_, _) => ClearError();
        titleStack.Children.Add(_titleLabel);
        titleStack.Children.Add(_titleBox);
        root.Children.Add(titleStack);

        // Date + Time + Duration row
        var scheduleGrid = new Grid { ColumnSpacing = 10 };
        scheduleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        scheduleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        scheduleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });

        var dateStack = new StackPanel { Spacing = 4 };
        _dateLabel = CreateFieldLabel(L.T("Date (YYYY-MM-DD)", "日期 (YYYY-MM-DD)"));
        _dateBox = CreateInputBox(defaultStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "2026-12-28", monospace: true);
        _dateBox.TextChanged += (_, _) => ClearError();
        _titleBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                _dateBox.Focus();
            }
        };
        dateStack.Children.Add(_dateLabel);
        dateStack.Children.Add(_dateBox);
        scheduleGrid.Children.Add(dateStack);

        var timeStack = new StackPanel { Spacing = 4 };
        _timeLabel = CreateFieldLabel(L.T("Start Time (HH:mm)", "开始时间 (HH:mm)"));
        _timeBox = CreateInputBox(defaultStart.ToString("HH:mm", CultureInfo.InvariantCulture), "14:30", monospace: true);
        _timeBox.TextChanged += (_, _) => ClearError();
        timeStack.Children.Add(_timeLabel);
        timeStack.Children.Add(_timeBox);
        Grid.SetColumn(timeStack, 1);
        scheduleGrid.Children.Add(timeStack);

        var durStack = new StackPanel { Spacing = 4 };
        _durationLabel = CreateFieldLabel(L.T("Duration (min)", "时长 (分钟)"));
        _durationBox = CreateInputBox("30", "30", monospace: true);
        _durationBox.TextChanged += (_, _) => ClearError();
        durStack.Children.Add(_durationLabel);
        durStack.Children.Add(_durationBox);
        Grid.SetColumn(durStack, 2);
        scheduleGrid.Children.Add(durStack);

        root.Children.Add(scheduleGrid);

        // Quick preset chips (start time + duration)
        var presetsWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        presetsWrap.Children.Add(CreateQuickChip(L.T("Now", "现在"), () => ApplyStartTime(DateTime.Now)));
        presetsWrap.Children.Add(CreateQuickChip(L.T("+30m", "30分钟后"), () => ApplyStartTime(DateTime.Now.AddMinutes(30))));
        presetsWrap.Children.Add(CreateQuickChip(L.T("Tomorrow 09:00", "明天 09:00"), () =>
        {
            var tmr = DateTime.Today.AddDays(1).AddHours(9);
            ApplyStartTime(tmr);
        }));

        foreach (var minutes in DurationPresets)
        {
            var captured = minutes;
            presetsWrap.Children.Add(CreateQuickChip(
                L.T($"{captured}m", $"{captured}分钟"),
                () => _durationBox.Text = captured.ToString(CultureInfo.InvariantCulture)));
        }
        root.Children.Add(presetsWrap);

        // Meeting URL + Location side by side
        var linkLocGrid = new Grid { ColumnSpacing = 10 };
        linkLocGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        linkLocGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

        var urlStack = new StackPanel { Spacing = 4 };
        var urlHeader = new Grid();
        urlHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _meetingUrlLabel = CreateFieldLabel(L.T("Meeting URL", "会议链接"));
        urlHeader.Children.Add(_meetingUrlLabel);

        _detectedProviderText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _detectedProviderPill = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1),
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _detectedProviderText,
        };
        Grid.SetColumn(_detectedProviderPill, 1);
        urlHeader.Children.Add(_detectedProviderPill);

        _meetingUrlBox = CreateInputBox(
            string.Empty,
            L.T("https://meet.google.com/… or Zoom / Teams link", "https://meet.google.com/… 或飞书 / 腾讯会议 / Zoom 链接"));
        _meetingUrlBox.TextChanged += (_, _) =>
        {
            ClearError();
            UpdateDetectedProviderBadge();
        };
        urlStack.Children.Add(urlHeader);
        urlStack.Children.Add(_meetingUrlBox);
        linkLocGrid.Children.Add(urlStack);

        var locStack = new StackPanel { Spacing = 4 };
        _locationLabel = CreateFieldLabel(L.T("Location", "地点"));
        _locationBox = CreateInputBox(
            string.Empty,
            L.T("e.g. Room 4B / Remote", "例如：4B 会议室 / 线上"));
        _locationBox.TextChanged += (_, _) =>
        {
            ClearError();
            UpdateDetectedProviderBadge();
        };
        locStack.Children.Add(_locationLabel);
        locStack.Children.Add(_locationBox);
        Grid.SetColumn(locStack, 1);
        linkLocGrid.Children.Add(locStack);
        root.Children.Add(linkLocGrid);

        // Notes
        var notesStack = new StackPanel { Spacing = 4 };
        _notesLabel = CreateFieldLabel(L.T("Notes", "备注"));
        _notesBox = new TextBox
        {
            PlaceholderText = L.T("Agenda, talking points, or dial-in info…", "会议议程、讨论要点或入会说明…"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            MinHeight = 68,
            MaxHeight = 86,
            Padding = new Thickness(10, 7),
            VerticalContentAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderThickness = new Thickness(1),
        };
        _notesBox.TextChanged += (_, _) =>
        {
            ClearError();
            UpdateDetectedProviderBadge();
        };
        notesStack.Children.Add(_notesLabel);
        notesStack.Children.Add(_notesBox);
        root.Children.Add(notesStack);

        // Footer: Validation error + Cancel / Save
        var footer = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _errorText = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
        footer.Children.Add(_errorText);

        _cancelButton = new Button
        {
            Content = L.Cancel,
            Padding = new Thickness(14, 6),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        _cancelButton.Click += (_, _) => Cancel();
        Grid.SetColumn(_cancelButton, 1);
        footer.Children.Add(_cancelButton);

        _saveButton = new Button
        {
            Content = L.T("Create Event", "创建日程"),
            Padding = new Thickness(18, 6),
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        _saveButton.Click += (_, _) => Save();
        Grid.SetColumn(_saveButton, 2);
        footer.Children.Add(_saveButton);

        root.Children.Add(footer);

        _body = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = root,
        };

        ApplyTheme(_theme);
    }

    public void Update(string query)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _titleBox.Focus();
            _titleBox.CaretIndex = _titleBox.Text?.Length ?? 0;
        }, DispatcherPriority.Input);
    }

    public string PrimaryTitle(Row row) => string.Empty;
    public void Activate(Row row) { }
    public IReadOnlyList<PaletteMenuItem> Actions(Row row) => [];
    public void Deactivate() { }

    public void ActivateCustomPrimary() => Save();

    public IReadOnlyList<PaletteMenuItem>? CustomActions() =>
    [
        new(L.Save, "\uE74E", Save)
        {
            Shortcut = new Chord(VirtualKey.S, Control: true),
        },
        new(L.Cancel, "\uE711", Cancel),
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.S or Key.Enter)
        {
            Save();
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme)
    {
        _theme = theme;
        ApplyTheme(theme);
    }

    private void Save()
    {
        var title = (_titleBox.Text ?? string.Empty).Trim();
        if (title.Length == 0)
        {
            ShowError(L.T("Event title is required.", "请输入事件标题。"));
            _titleBox.Focus();
            return;
        }

        if (!TryParseDate(_dateBox.Text, out var date))
        {
            ShowError(L.T("Enter a valid date (YYYY-MM-DD).", "请输入有效日期（YYYY-MM-DD）。"));
            _dateBox.Focus();
            return;
        }

        if (!TryParseTime(_timeBox.Text, out var time))
        {
            ShowError(L.T("Enter a valid start time (HH:mm).", "请输入有效开始时间（HH:mm）。"));
            _timeBox.Focus();
            return;
        }

        var durationRaw = (_durationBox.Text ?? string.Empty).Trim();
        if (!int.TryParse(durationRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var durationMinutes)
            || durationMinutes < 1
            || durationMinutes > 24 * 60)
        {
            ShowError(L.T("Duration must be between 1 and 1440 minutes.", "时长必须在 1 到 1440 分钟之间。"));
            _durationBox.Focus();
            return;
        }

        var localStart = date.ToDateTime(time, DateTimeKind.Local);
        var startOffset = new DateTimeOffset(localStart);
        var endOffset = startOffset.AddMinutes(durationMinutes);

        var meetingUrl = (_meetingUrlBox.Text ?? string.Empty).Trim();
        var location = (_locationBox.Text ?? string.Empty).Trim();
        var notes = (_notesBox.Text ?? string.Empty).Trim();

        var draft = new EventDraft(
            Title: title,
            StartUtc: startOffset.ToUniversalTime(),
            EndUtc: endOffset.ToUniversalTime(),
            Location: location.Length == 0 ? null : location,
            Notes: notes.Length == 0 ? null : notes,
            MeetingUrl: meetingUrl.Length == 0 ? null : meetingUrl,
            CalendarName: L.T("Local", "本地日程"),
            ColorHex: "#3B82F6");

        try
        {
            var created = _core.Calendar.CreateEvent(draft);
            CalendarFeature.GetSyncService(_core)?.NotifyEventsChanged();
            _onCreated?.Invoke(created);
            _host.ShowNotice(L.T($"Created “{created.Title}”", $"已创建“{created.Title}”"));
            if (!_host.PopScreen())
            {
                _host.Dismiss();
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void Cancel()
    {
        if (!_host.PopScreen())
        {
            _host.Dismiss();
        }
    }

    private void ApplyStartTime(DateTime localTime)
    {
        _dateBox.Text = localTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _timeBox.Text = localTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        ClearError();
    }

    private void UpdateDetectedProviderBadge()
    {
        var match = MeetingLinkExtractor.Extract(_meetingUrlBox.Text, _locationBox.Text, _notesBox.Text);
        if (match is null)
        {
            _detectedProviderPill.IsVisible = false;
            return;
        }

        var tint = ScheduleScreen.ProviderTint(match.Provider);
        var (top, _) = PaletteTheme.TileFill(tint);
        _detectedProviderPill.Background = new SolidColorBrush(Color.FromArgb(_theme.IsDark ? (byte)46 : (byte)32, top.R, top.G, top.B));
        _detectedProviderPill.BorderBrush = new SolidColorBrush(Color.FromArgb(115, top.R, top.G, top.B));
        _detectedProviderText.Text = $"● {match.DisplayName}";
        _detectedProviderText.Foreground = _theme.TextPrimary;
        _detectedProviderPill.IsVisible = true;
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

    private void ApplyTheme(PaletteTheme theme)
    {
        _headerTitle.Foreground = theme.TextPrimary;
        _headerHint.Foreground = theme.TextTertiary;
        _titleLabel.Foreground = theme.TextSecondary;
        _dateLabel.Foreground = theme.TextSecondary;
        _timeLabel.Foreground = theme.TextSecondary;
        _durationLabel.Foreground = theme.TextSecondary;
        _meetingUrlLabel.Foreground = theme.TextSecondary;
        _locationLabel.Foreground = theme.TextSecondary;
        _notesLabel.Foreground = theme.TextSecondary;
        _errorText.Foreground = theme.Destructive;

        StyleTextBox(_titleBox, theme);
        StyleTextBox(_dateBox, theme);
        StyleTextBox(_timeBox, theme);
        StyleTextBox(_durationBox, theme);
        StyleTextBox(_meetingUrlBox, theme);
        StyleTextBox(_locationBox, theme);
        StyleTextBox(_notesBox, theme);

        foreach (var chip in _quickChips)
        {
            chip.Background = theme.KeyCapFill;
            chip.BorderBrush = theme.KeyCapStroke;
            if (chip.Content is TextBlock tb) tb.Foreground = theme.TextPrimary;
        }

        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;
        _cancelButton.Foreground = theme.TextPrimary;

        var (top, bottom) = PaletteTheme.TileFill(IconTint.Blue);
        _saveButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };

        UpdateDetectedProviderBadge();
    }

    private Button CreateQuickChip(string label, Action onClick)
    {
        var chip = new Button
        {
            Content = new TextBlock
            {
                Text = label,
                FontSize = 11.5,
            },
            Focusable = false,
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 0, 6, 2),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        chip.Click += (_, _) => onClick();
        _quickChips.Add(chip);
        return chip;
    }

    private static TextBlock CreateFieldLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
    };

    private static TextBox CreateInputBox(string initial, string placeholder, bool monospace = false) => new()
    {
        Text = initial,
        PlaceholderText = placeholder,
        FontFamily = monospace ? MonoFont : FontFamily.Default,
        FontSize = monospace ? 13 : 13.5,
        Padding = new Thickness(10, 6),
        CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
        BorderThickness = new Thickness(1),
    };

    private static void StyleTextBox(TextBox box, PaletteTheme theme)
    {
        box.Background = theme.ControlSurface;
        box.BorderBrush = theme.CardStroke;
        box.Foreground = theme.TextPrimary;
        box.CaretBrush = theme.TextPrimary;
        box.PlaceholderForeground = theme.TextTertiary;
    }

    private static DateTime ComputeNextSlot(DateTime now)
    {
        var minute = now.Minute;
        var nextHalf = minute < 30 ? 30 : 60;
        return new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Local)
            .AddMinutes(nextHalf);
    }

    private static bool TryParseDate(string? raw, out DateOnly date)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        string[] formats = ["yyyy-MM-dd", "yyyy/MM/dd", "yyyy.MM.dd", "M/d/yyyy"];
        return DateOnly.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            || DateOnly.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.None, out date);
    }

    private static bool TryParseTime(string? raw, out TimeOnly time)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        string[] formats = ["HH:mm", "H:mm", "HH:mm:ss", "h:mm tt", "hh:mm tt"];
        return TimeOnly.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time)
            || TimeOnly.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.None, out time);
    }
}
