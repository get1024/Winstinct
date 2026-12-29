using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Quicklinks;
using Winstinct.Features.TextInjection;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Quicklinks;

/// <summary>
/// In-palette prompt collecting dynamic placeholder arguments for a quicklink,
/// with a live resolved target preview card.
/// </summary>
public sealed class QuicklinkArgumentScreen : IPaletteScreen
{
    private sealed record ArgumentField(
        QuicklinkPlaceholder Placeholder,
        TextBox Input,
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
    private readonly ContentControl _errorHost;
    private readonly TextBlock _previewHeading;
    private readonly Border _previewKindPill;
    private readonly TextBlock _previewKindText;
    private readonly SelectableTextBlock _previewUrlText;
    private readonly TextBlock _openWithHint;

    private string? _errorMessage;
    private PaletteTheme _theme;
    private bool _initialized;

    public string Placeholder => "";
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
        _theme = host.CurrentTheme;
        _clipboardSnapshot = QuicklinkTemplate.UsesClipboard(entry.Link)
            ? WindowsTextInjector.TryGetClipboardText()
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
        _errorHost = new ContentControl { IsVisible = false };
        stack.Children.Add(_errorHost);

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
            var textBox = PreviewUi.CreateFormTextBox(
                watermark: arg.DefaultValue ?? L.T($"Enter {arg.Name}…", $"输入 {arg.Name}…"),
                text: initialText,
                fontSize: 14);
            textBox.TextChanged += (_, _) =>
            {
                ClearError();
                UpdatePreview();
            };

            fieldPanel.Children.Add(PreviewUi.CreateFormField(textBox, padding: new Thickness(12, 8)));

            var optionButtons = new List<Button>();
            if (arg.Options.Count > 0)
            {
                var optionWrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
                foreach (var opt in arg.Options)
                {
                    var capturedOpt = opt;
                    var capturedBox = textBox;
                    var optBtn = PreviewUi.CreateBarButton(
                        new TextBlock
                        {
                            Text = capturedOpt,
                            FontSize = 11.5,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        onClick: () =>
                        {
                            capturedBox.Text = capturedOpt;
                            capturedBox.Focus();
                            capturedBox.CaretIndex = capturedOpt.Length;
                        },
                        rounded: true,
                        compact: true);
                    optBtn.Margin = new Thickness(0, 0, 4, 4);
                    optionButtons.Add(optBtn);
                    optionWrap.Children.Add(optBtn);
                }
                fieldPanel.Children.Add(optionWrap);
            }

            _fields.Add(new ArgumentField(arg, textBox, label, badge, optionButtons));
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
        _previewKindPill = PreviewUi.MakePill(string.Empty, _theme);
        _previewKindText = (TextBlock)_previewKindPill.Child!;
        Grid.SetColumn(_previewKindPill, 1);
        previewHeader.Children.Add(_previewHeading);
        previewHeader.Children.Add(_previewKindPill);
        previewSection.Children.Add(previewHeader);

        _previewUrlText = new SelectableTextBlock
        {
            FontFamily = PaletteTheme.MonoFont,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
        };
        var previewCard = PreviewUi.CreateGlassCard(
            _previewUrlText,
            padding: new Thickness(12, 10),
            cornerRadius: PaletteTheme.Radius.CodeBlock);
        previewSection.Children.Add(previewCard);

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
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = stack,
        };
        EdgeDissolve.AttachToScrollViewer(_root, topBand: 32, bottomBand: 28);

        UpdatePreview();
        ApplyTheme(_theme);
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
                ShowError(L.T(
                    $"Please enter a value for \"{field.Placeholder.Name}\".",
                    $"请填写“{field.Placeholder.Name}”。"));
                field.Input.Focus();
                return;
            }
        }

        var resolved = ResolveCurrent(freshClipboard: true);
        QuicklinksFeature.LaunchResolved(_host, _entry, resolved);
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
            ? WindowsTextInjector.TryGetClipboardText()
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
        _theme = theme;
        _titleText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _previewHeading.Foreground = theme.TextSecondary;
        _previewKindText.Foreground = theme.TextSecondary;
        _previewKindPill.Background = theme.ControlSurface;
        _previewUrlText.Foreground = theme.InlineCodeInk;
        _openWithHint.Foreground = theme.TextTertiary;

        if (_errorHost.IsVisible && !string.IsNullOrEmpty(_errorMessage))
        {
            _errorHost.Content = PreviewUi.CreateNoticeBanner("\uEA39", _errorMessage, NoticeBannerTone.Danger, theme);
        }

        foreach (var field in _fields)
        {
            field.Label.Foreground = theme.TextPrimary;
            field.Badge.Foreground = theme.TextTertiary;

            foreach (var btn in field.OptionButtons)
            {
                if (btn.Content is TextBlock tb)
                {
                    tb.Foreground = theme.TextSecondary;
                }
            }
        }
    }
}
