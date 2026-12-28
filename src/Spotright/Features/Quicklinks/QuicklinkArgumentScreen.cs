using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.Quicklinks;
using Spotright.Palette;
using Spotright.Services;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Quicklinks;

/// <summary>
/// Liquid Glass in-palette prompt collecting dynamic placeholder arguments for a quicklink,
/// with a live resolved target preview card.
/// </summary>
public sealed class QuicklinkArgumentScreen : IPaletteScreen
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private sealed record ArgumentField(
        QuicklinkPlaceholder Placeholder,
        TextBox Input,
        TextBlock Prompt,
        Border Frame,
        TextBlock Label,
        TextBlock Badge,
        IReadOnlyList<Button> OptionButtons);

    private readonly IPaletteHost _host;
    private readonly QuicklinkEntry _entry;
    private readonly string? _clipboardSnapshot;
    private readonly List<ArgumentField> _fields = [];

    private readonly ScrollViewer _root;
    private readonly TextBlock _titleText;
    private readonly TextBlock _subtitleText;
    private readonly Border _errorBanner;
    private readonly TextBlock _errorText;
    private readonly TextBlock _previewHeading;
    private readonly Border _previewKindPill;
    private readonly TextBlock _previewKindText;
    private readonly Border _previewCard;
    private readonly SelectableTextBlock _previewUrlText;
    private readonly TextBlock _openWithHint;

    private bool _initialized;

    public string Placeholder => "";
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.OpenQuicklink;
    public event Action? RowsChanged { add { } remove { } }

    public QuicklinkArgumentScreen(AppCore core, IPaletteHost host, QuicklinkEntry entry, string? initialQuery = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        _host = host;
        _entry = entry;
        _clipboardSnapshot = QuicklinkTemplate.UsesClipboard(entry.Link)
            ? QuicklinksFeature.TryReadClipboardText()
            : null;

        var stack = new StackPanel { Spacing = 14 };

        // Header with quicklink icon tile + title.
        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 36, Height = 36, CornerRadius = new CornerRadius(10) };
        tile.Bind(QuicklinksFeature.ResolveGlyph(entry), QuicklinksFeature.ResolveTint(entry));
        headerGrid.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _titleText = new TextBlock
        {
            Text = entry.Name,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _subtitleText = new TextBlock
        {
            Text = L.T("Enter dynamic arguments and press Enter to open.", "输入动态参数，按 Enter 立即打开。"),
            FontSize = 12,
        };
        titleStack.Children.Add(_titleText);
        titleStack.Children.Add(_subtitleText);
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);
        stack.Children.Add(headerGrid);

        // Inline validation banner.
        _errorText = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        _errorBanner = new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7),
            IsVisible = false,
            Child = _errorText,
        };
        stack.Children.Add(_errorBanner);

        // One clean labeled TextBox per declared argument.
        var arguments = QuicklinkTemplate.ExtractArguments(entry.Link);
        for (var i = 0; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            var fieldPanel = new StackPanel { Spacing = 5 };

            var labelRow = new Grid();
            labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = arg.Name,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var badge = new TextBlock
            {
                Text = arg.IsRequired
                    ? L.T("Required", "必填")
                    : L.T($"Default: {arg.DefaultValue}", $"默认：{arg.DefaultValue}"),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(badge, 1);
            labelRow.Children.Add(label);
            labelRow.Children.Add(badge);
            fieldPanel.Children.Add(labelRow);

            var initialText = i == 0 && !string.IsNullOrWhiteSpace(initialQuery) ? initialQuery.Trim() : "";
            var prompt = new TextBlock
            {
                Text = arg.DefaultValue ?? L.T($"Enter {arg.Name}…", $"输入 {arg.Name}…"),
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsVisible = initialText.Length == 0,
            };

            var textBox = new TextBox
            {
                FontSize = 14,
                Text = initialText,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                MinHeight = 22,
                VerticalContentAlignment = VerticalAlignment.Center,
                Classes = { "palette-search" },
            };
            textBox.TextChanged += (_, _) =>
            {
                prompt.IsVisible = string.IsNullOrEmpty(textBox.Text);
                _errorBanner.IsVisible = false;
                UpdatePreview();
            };

            var inputGrid = new Grid();
            inputGrid.Children.Add(prompt);
            inputGrid.Children.Add(textBox);

            var frame = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8),
                Child = inputGrid,
            };
            fieldPanel.Children.Add(frame);

            var optionButtons = new List<Button>();
            if (arg.Options.Count > 0)
            {
                var optionWrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
                foreach (var opt in arg.Options)
                {
                    var capturedOpt = opt;
                    var capturedBox = textBox;
                    var optBtn = new Button
                    {
                        Height = 24,
                        Padding = new Thickness(9, 0),
                        Margin = new Thickness(0, 0, 5, 4),
                        CornerRadius = new CornerRadius(7),
                        BorderThickness = new Thickness(1),
                        Focusable = false,
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Content = new TextBlock
                        {
                            Text = capturedOpt,
                            FontSize = 11.5,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    optBtn.Click += (_, _) =>
                    {
                        capturedBox.Text = capturedOpt;
                        capturedBox.Focus();
                        capturedBox.CaretIndex = capturedOpt.Length;
                    };
                    optionButtons.Add(optBtn);
                    optionWrap.Children.Add(optBtn);
                }
                fieldPanel.Children.Add(optionWrap);
            }

            _fields.Add(new ArgumentField(arg, textBox, prompt, frame, label, badge, optionButtons));
            stack.Children.Add(fieldPanel);
        }

        // Live resolved URL preview card.
        var previewSection = new StackPanel { Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };
        var previewHeader = new Grid();
        previewHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        previewHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _previewHeading = new TextBlock
        {
            Text = L.T("Resolved URL Preview", "解析结果预览"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _previewKindText = new TextBlock { FontSize = 11, FontWeight = FontWeight.Medium };
        _previewKindPill = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2),
            Child = _previewKindText,
        };
        Grid.SetColumn(_previewKindPill, 1);
        previewHeader.Children.Add(_previewHeading);
        previewHeader.Children.Add(_previewKindPill);
        previewSection.Children.Add(previewHeader);

        _previewUrlText = new SelectableTextBlock
        {
            FontFamily = MonoFont,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
        };
        _previewCard = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = _previewUrlText,
        };
        previewSection.Children.Add(_previewCard);

        _openWithHint = new TextBlock
        {
            FontSize = 11.5,
            Text = string.IsNullOrWhiteSpace(entry.OpenWith)
                ? ""
                : L.T($"Opens with: {entry.OpenWith}", $"打开方式：{entry.OpenWith}"),
            IsVisible = !string.IsNullOrWhiteSpace(entry.OpenWith),
        };
        previewSection.Children.Add(_openWithHint);
        stack.Children.Add(previewSection);

        _root = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(22, 10, 22, 16),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = stack,
        };

        UpdatePreview();
        ApplyTheme(_host.CurrentTheme);
    }

    public void Update(string query)
    {
        if (!_initialized)
        {
            _initialized = true;
            Dispatcher.UIThread.Post(FocusInitialField, DispatcherPriority.Input);
        }
    }

    public string PrimaryTitle(Row row) => L.OpenQuicklink;
    public void Activate(Row row) => Submit();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
    public void ActivateCustomPrimary() => Submit();

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new MenuItem(L.OpenQuicklink, "\uE8A7", Submit) { Shortcut = new Chord(VirtualKey.Enter) },
        new MenuItem(L.T("Copy Resolved Link", "复制解析后的链接"), "\uE8C8", CopyResolvedLink)
        {
            Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true),
        },
        new MenuItem(L.Cancel, "\uE711", Cancel) { StartsSection = true },
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        var ctrl = mods.HasFlag(KeyModifiers.Control);
        var shift = mods.HasFlag(KeyModifiers.Shift);
        var alt = mods.HasFlag(KeyModifiers.Alt);

        if (!ctrl && !alt && e.Key == Key.Tab && _fields.Count > 0)
        {
            CycleField(shift ? -1 : 1);
            return true;
        }

        if (!ctrl && !alt && !shift && e.Key == Key.Enter)
        {
            Submit();
            return true;
        }

        if (ctrl && shift && !alt && e.Key == Key.C)
        {
            CopyResolvedLink();
            return true;
        }

        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);

    public void Deactivate() { }

    private void Submit()
    {
        foreach (var field in _fields)
        {
            var value = (field.Input.Text ?? "").Trim();
            if (field.Placeholder.IsRequired && value.Length == 0)
            {
                _errorText.Text = L.T(
                    $"Please enter a value for \"{field.Placeholder.Name}\".",
                    $"请填写“{field.Placeholder.Name}”。");
                _errorBanner.IsVisible = true;
                field.Input.Focus();
                return;
            }
        }

        var resolved = ResolveCurrent(freshClipboard: true);
        QuicklinksFeature.LaunchResolved(_host, _entry, resolved);
    }

    private void CopyResolvedLink()
    {
        var resolved = ResolveCurrent(freshClipboard: true);
        if (string.IsNullOrWhiteSpace(resolved.Target))
        {
            _host.ShowNotice(L.T("Nothing to copy yet.", "暂无可复制内容。"), isError: true);
            return;
        }

        try
        {
            FileEffects.CopyText(resolved.Target);
            _host.ShowNotice(L.Copied);
        }
        catch (Exception ex)
        {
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

    private void UpdatePreview()
    {
        var resolved = ResolveCurrent(freshClipboard: false);
        _previewUrlText.Text = string.IsNullOrEmpty(resolved.Target)
            ? _entry.Link
            : resolved.Target;
        _previewKindText.Text = QuicklinksFeature.DescribeDestination(resolved.Kind);
    }

    private QuicklinkTargetResult ResolveCurrent(bool freshClipboard)
    {
        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _fields.Count; i++)
        {
            var field = _fields[i];
            var text = (field.Input.Text ?? "").Trim();
            if (text.Length > 0)
            {
                args[field.Placeholder.Name] = text;
            }
        }

        var clipboard = freshClipboard && QuicklinkTemplate.UsesClipboard(_entry.Link)
            ? QuicklinksFeature.TryReadClipboardText()
            : _clipboardSnapshot;

        return QuicklinkTemplate.Resolve(
            _entry.Link,
            arguments: args,
            clipboard: clipboard,
            selection: null,
            now: DateTimeOffset.Now);
    }

    private void FocusInitialField()
    {
        if (_fields.Count == 0) return;

        var target = _fields.FirstOrDefault(f => string.IsNullOrWhiteSpace(f.Input.Text)) ?? _fields[0];
        target.Input.Focus();
        target.Input.CaretIndex = target.Input.Text?.Length ?? 0;
    }

    private void CycleField(int direction)
    {
        var currentIndex = -1;
        for (var i = 0; i < _fields.Count; i++)
        {
            if (_fields[i].Input.IsFocused)
            {
                currentIndex = i;
                break;
            }
        }

        var next = currentIndex < 0
            ? 0
            : (currentIndex + direction + _fields.Count) % _fields.Count;
        var input = _fields[next].Input;
        input.Focus();
        input.CaretIndex = input.Text?.Length ?? 0;
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _titleText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _previewHeading.Foreground = theme.TextSecondary;
        _previewKindText.Foreground = theme.TextSecondary;
        _previewKindPill.Background = theme.ControlSurface;
        _previewKindPill.BorderBrush = theme.CardStroke;
        _previewCard.Background = theme.CardFill;
        _previewCard.BorderBrush = theme.CardStroke;
        _previewUrlText.Foreground = theme.TextPrimary;
        _openWithHint.Foreground = theme.TextTertiary;

        _errorText.Foreground = theme.Destructive;
        _errorBanner.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, 255, 69, 58));
        _errorBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)110 : (byte)90, 255, 69, 58));

        foreach (var field in _fields)
        {
            field.Label.Foreground = theme.TextPrimary;
            field.Badge.Foreground = theme.TextTertiary;
            field.Prompt.Foreground = theme.TextTertiary;
            field.Frame.Background = theme.ControlSurface;
            field.Frame.BorderBrush = theme.CardStroke;
            field.Input.Foreground = theme.TextPrimary;
            field.Input.CaretBrush = theme.TextPrimary;

            foreach (var btn in field.OptionButtons)
            {
                btn.Background = theme.CardFill;
                btn.BorderBrush = theme.CardStroke;
                if (btn.Content is TextBlock tb)
                {
                    tb.Foreground = theme.TextPrimary;
                }
            }
        }
    }
}
