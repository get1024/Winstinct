using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Calendar;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using PaletteMenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Calendar;

/// <summary>
/// In-palette <see cref="IPaletteScreen"/> form (<see cref="ShowSearchBox"/> = <see langword="false"/>)
/// for creating a local Winstinct calendar event (<see cref="EventDraft"/>) saved via
/// <see cref="LocalCalendarStore.CreateEvent"/>.
/// </summary>
public sealed class CreateEventScreen : IPaletteScreen
{
    private static readonly int[] DurationPresets = [15, 30, 45, 60, 90];
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyy/MM/dd", "yyyy.MM.dd", "M/d/yyyy"];
    private static readonly string[] TimeFormats = ["HH:mm", "H:mm", "HH:mm:ss", "h:mm tt", "hh:mm tt"];

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly Action<CalendarEvent>? _onCreated;

    private readonly ScrollViewer _body;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerHint;
    private readonly List<TextBlock> _fieldLabels = [];
    private readonly TextBox _titleBox;
    private readonly TextBox _dateBox;
    private readonly TextBox _timeBox;
    private readonly TextBox _durationBox;
    private readonly List<Button> _quickChips = [];
    private readonly TextBox _meetingUrlBox;
    private readonly Border _detectedProviderPill;
    private readonly TextBlock _detectedProviderText;
    private readonly TextBox _locationBox;
    private readonly TextBox _notesBox;
    private readonly ContentControl _errorHost;
    private readonly Button _cancelButton;
    private readonly Button _saveButton;

    private string? _errorMessage;
    private PaletteTheme _theme;

    public string Placeholder => string.Empty;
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

        _errorHost = new ContentControl { IsVisible = false };
        root.Children.Add(_errorHost);

        // Title field
        var titleStack = new StackPanel { Spacing = 4 };
        _titleBox = CreateInputBox(
            string.Empty,
            L.T("e.g. Weekly Product Sync", "例如：每周产品同步会"));
        titleStack.Children.Add(CreateFieldLabel(L.T("Event Title", "事件标题")));
        titleStack.Children.Add(PreviewUi.CreateFormField(_titleBox));
        root.Children.Add(titleStack);

        // Date + Time + Duration row
        var scheduleGrid = new Grid { ColumnSpacing = 10 };
        scheduleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        scheduleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        scheduleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });

        var dateStack = new StackPanel { Spacing = 4 };
        _dateBox = CreateInputBox(defaultStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "2026-12-28", monospace: true);
        _titleBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                _dateBox.Focus();
            }
        };
        dateStack.Children.Add(CreateFieldLabel(L.T("Date (YYYY-MM-DD)", "日期 (YYYY-MM-DD)")));
        dateStack.Children.Add(PreviewUi.CreateFormField(_dateBox));
        scheduleGrid.Children.Add(dateStack);

        var timeStack = new StackPanel { Spacing = 4 };
        _timeBox = CreateInputBox(defaultStart.ToString("HH:mm", CultureInfo.InvariantCulture), "14:30", monospace: true);
        timeStack.Children.Add(CreateFieldLabel(L.T("Start Time (HH:mm)", "开始时间 (HH:mm)")));
        timeStack.Children.Add(PreviewUi.CreateFormField(_timeBox));
        Grid.SetColumn(timeStack, 1);
        scheduleGrid.Children.Add(timeStack);

        var durStack = new StackPanel { Spacing = 4 };
        _durationBox = CreateInputBox("30", "30", monospace: true);
        durStack.Children.Add(CreateFieldLabel(L.T("Duration (min)", "时长 (分钟)")));
        durStack.Children.Add(PreviewUi.CreateFormField(_durationBox));
        Grid.SetColumn(durStack, 2);
        scheduleGrid.Children.Add(durStack);

        root.Children.Add(scheduleGrid);

        // Quick preset chips (start time + duration)
        var presetsWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        presetsWrap.Children.Add(CreateQuickChip(L.T("Now", "现在"), () => ApplyStartTime(DateTime.Now)));
        presetsWrap.Children.Add(CreateQuickChip(L.T("+30m", "30分钟后"), () => ApplyStartTime(DateTime.Now.AddMinutes(30))));
        presetsWrap.Children.Add(CreateQuickChip(L.T("Tomorrow 09:00", "明天 09:00"), () =>
            ApplyStartTime(DateTime.Today.AddDays(1).AddHours(9))));

        foreach (var minutes in DurationPresets)
        {
            presetsWrap.Children.Add(CreateQuickChip(
                L.T($"{minutes}m", $"{minutes}分钟"),
                () => _durationBox.Text = minutes.ToString(CultureInfo.InvariantCulture)));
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

        urlHeader.Children.Add(CreateFieldLabel(L.T("Meeting URL", "会议链接")));

        _detectedProviderText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _detectedProviderPill = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.KeyCap),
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
            L.T("https://meet.google.com/… or Zoom / Teams link", "https://meet.google.com/… 或飞书 / 腾讯会议 / Zoom 链接"),
            onTextChanged: UpdateDetectedProviderBadge);
        urlStack.Children.Add(urlHeader);
        urlStack.Children.Add(PreviewUi.CreateFormField(_meetingUrlBox));
        linkLocGrid.Children.Add(urlStack);

        var locStack = new StackPanel { Spacing = 4 };
        _locationBox = CreateInputBox(
            string.Empty,
            L.T("e.g. Room 4B / Remote", "例如：4B 会议室 / 线上"),
            onTextChanged: UpdateDetectedProviderBadge);
        locStack.Children.Add(CreateFieldLabel(L.T("Location", "地点")));
        locStack.Children.Add(PreviewUi.CreateFormField(_locationBox));
        Grid.SetColumn(locStack, 1);
        linkLocGrid.Children.Add(locStack);
        root.Children.Add(linkLocGrid);

        // Notes
        var notesStack = new StackPanel { Spacing = 4 };
        _notesBox = PreviewUi.CreateFormTextBox(
            watermark: L.T("Agenda, talking points, or dial-in info…", "会议议程、讨论要点或入会说明…"),
            multiline: true,
            fontSize: 12.5);
        _notesBox.MinHeight = 68;
        _notesBox.MaxHeight = 86;
        _notesBox.TextChanged += (_, _) =>
        {
            ClearError();
            UpdateDetectedProviderBadge();
        };
        notesStack.Children.Add(CreateFieldLabel(L.T("Notes", "备注")));
        notesStack.Children.Add(PreviewUi.CreateFormField(_notesBox, padding: new Thickness(10, 8)));
        root.Children.Add(notesStack);

        // Footer: Cancel / Save
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, 0, 0),
        };

        _cancelButton = PreviewUi.CreateModalButton(L.Cancel, ModalButtonRole.Cancel, Cancel);
        _saveButton = PreviewUi.CreateModalButton(L.T("Create Event", "创建日程"), ModalButtonRole.Primary, Save);
        footer.Children.Add(_cancelButton);
        footer.Children.Add(_saveButton);

        root.Children.Add(footer);

        _body = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = root,
        };
        EdgeDissolve.AttachToScrollViewer(_body, topBand: 32, bottomBand: 28);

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
            CalendarName: L.T("Local", "本地日程"));

        try
        {
            var created = _core.Calendar.CreateEvent(draft);
            CalendarFeature.GetSyncService(_core)?.NotifyEventsChanged();
            _onCreated?.Invoke(created);
            _host.ShowNotice(L.T($"Created “{created.Title}”", $"已创建“{created.Title}”"));
            Cancel();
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
        _detectedProviderPill.Background = _theme.TintedSurface(tint);
        _detectedProviderPill.BorderBrush = _theme.TintedBorder(tint);
        _detectedProviderText.Text = $"● {match.DisplayName}";
        _detectedProviderText.Foreground = _theme.TextPrimary;
        _detectedProviderPill.IsVisible = true;
    }

    private void ShowError(string message)
    {
        _errorMessage = message;
        _errorHost.Content = PreviewUi.CreateNoticeBanner("\uEA39", message, NoticeBannerTone.Danger, _theme);
        _errorHost.IsVisible = true;
    }

    private void ClearError()
    {
        if (_errorHost.IsVisible)
        {
            _errorHost.IsVisible = false;
            _errorHost.Content = null;
            _errorMessage = null;
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _headerTitle.Foreground = theme.TextPrimary;
        _headerHint.Foreground = theme.TextTertiary;

        if (_errorHost.IsVisible && !string.IsNullOrEmpty(_errorMessage))
        {
            _errorHost.Content = PreviewUi.CreateNoticeBanner("\uEA39", _errorMessage, NoticeBannerTone.Danger, theme);
        }

        foreach (var label in _fieldLabels)
        {
            label.Foreground = theme.TextSecondary;
        }

        foreach (var chip in _quickChips)
        {
            if (chip.Content is TextBlock tb) tb.Foreground = theme.TextSecondary;
        }

        UpdateDetectedProviderBadge();
    }

    private Button CreateQuickChip(string label, Action onClick)
    {
        var chip = PreviewUi.CreateBarButton(
            new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            },
            onClick: onClick,
            rounded: true,
            compact: true);
        chip.Margin = new Thickness(0, 0, 4, 4);
        _quickChips.Add(chip);
        return chip;
    }

    private TextBlock CreateFieldLabel(string text)
    {
        var label = ScheduleScreen.CreateFieldLabel(text);
        _fieldLabels.Add(label);
        return label;
    }

    private TextBox CreateInputBox(string initial, string placeholder, bool monospace = false, Action? onTextChanged = null)
    {
        var box = PreviewUi.CreateFormTextBox(
            watermark: placeholder,
            text: initial,
            monospace: monospace,
            fontSize: monospace ? 13 : 13.5);
        box.TextChanged += (_, _) =>
        {
            ClearError();
            onTextChanged?.Invoke();
        };
        return box;
    }

    private static DateTime ComputeNextSlot(DateTime now)
    {
        var nextHalf = now.Minute < 30 ? 30 : 60;
        return new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Local)
            .AddMinutes(nextHalf);
    }

    private static bool TryParseDate(string? raw, out DateOnly date)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        return DateOnly.TryParseExact(trimmed, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            || DateOnly.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.None, out date);
    }

    private static bool TryParseTime(string? raw, out TimeOnly time)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        return TimeOnly.TryParseExact(trimmed, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time)
            || TimeOnly.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.None, out time);
    }
}
