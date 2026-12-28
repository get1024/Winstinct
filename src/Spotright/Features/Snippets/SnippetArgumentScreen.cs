using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.Snippets;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.UI;
using Windows.System;
using PaletteMenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Snippets;

/// <summary>
/// Clean Liquid Glass inline prompt shown when activating a snippet that declares dynamic
/// <c>{argument}</c> placeholders, with live expanded preview and option chips.
/// </summary>
public sealed class SnippetArgumentScreen : IPaletteScreen
{
    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly SnippetEntry _snippet;
    private readonly IReadOnlyList<SnippetEntry> _allSnippets;
    private readonly IReadOnlyList<TemplateArgument> _arguments;
    private readonly bool _paste;

    private readonly List<(TemplateArgument Arg, TextBox Input, TextBlock Label, List<Button> OptionChips)> _fields = [];
    private readonly ScrollViewer _body;
    private readonly TextBlock _titleBlock;
    private readonly TextBlock _subtitleBlock;
    private readonly TextBlock _previewLabel;
    private readonly Border _previewCard;
    private readonly SelectableTextBlock _previewText;
    private readonly TextBlock _errorText = new()
    {
        FontSize = 12.5,
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };
    private readonly Button _cancelButton;
    private readonly Button _submitButton;

    public string Placeholder => string.Empty;
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public bool UsesSplitPane => false;
    public IReadOnlyList<Row> Rows => [];
    public Control? CustomBody => _body;
    public string? CustomPrimaryTitle => _paste ? L.Paste : L.Copy;

    public event Action? RowsChanged { add { } remove { } }

    public SnippetArgumentScreen(
        AppCore core,
        IPaletteHost host,
        SnippetEntry snippet,
        IReadOnlyList<SnippetEntry> allSnippets,
        IReadOnlyList<TemplateArgument> arguments,
        bool paste)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(snippet);
        ArgumentNullException.ThrowIfNull(allSnippets);
        ArgumentNullException.ThrowIfNull(arguments);

        _core = core;
        _host = host;
        _snippet = snippet;
        _allSnippets = allSnippets;
        _arguments = arguments;
        _paste = paste;

        var root = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(18, 6, 18, 12),
        };

        var header = new StackPanel { Spacing = 3 };
        _titleBlock = new TextBlock
        {
            Text = snippet.Name,
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
        };
        _subtitleBlock = new TextBlock
        {
            Text = L.T("Fill in dynamic arguments to expand this snippet", "填写动态参数以展开此文本片段"),
            FontSize = 12.5,
        };
        header.Children.Add(_titleBlock);
        header.Children.Add(_subtitleBlock);
        root.Children.Add(header);

        var fieldsPanel = new StackPanel { Spacing = 10 };
        for (var i = 0; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            var fieldIndex = i;
            var group = new StackPanel { Spacing = 5 };

            var labelText = arg.IsOptional
                ? $"{arg.Name} ({L.T("optional", "可选")})"
                : arg.Name;
            var label = new TextBlock
            {
                Text = labelText,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
            };
            group.Children.Add(label);

            var box = new TextBox
            {
                Text = arg.DefaultValue ?? string.Empty,
                PlaceholderText = arg.DefaultValue is not null
                    ? L.T($"Default: {arg.DefaultValue}", $"默认：{arg.DefaultValue}")
                    : L.T($"Enter {arg.Name}…", $"输入 {arg.Name}…"),
                FontSize = 13.5,
                Padding = new Thickness(10, 7),
                CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
                BorderThickness = new Thickness(1),
            };
            box.TextChanged += (_, _) =>
            {
                _errorText.IsVisible = false;
                UpdatePreview();
            };
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
                {
                    e.Handled = true;
                    OnFieldEnter(fieldIndex);
                }
            };
            group.Children.Add(box);

            var chips = new List<Button>();
            if (arg.Options.Count > 0)
            {
                var chipWrap = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (var opt in arg.Options)
                {
                    var capturedOpt = opt;
                    var chip = new Button
                    {
                        Content = new TextBlock { Text = capturedOpt, FontSize = 11.5 },
                        Focusable = false,
                        Padding = new Thickness(8, 3),
                        Margin = new Thickness(0, 2, 6, 2),
                        CornerRadius = new CornerRadius(7),
                        BorderThickness = new Thickness(1),
                        Cursor = new Cursor(StandardCursorType.Hand),
                    };
                    chip.Click += (_, _) =>
                    {
                        box.Text = capturedOpt;
                        box.CaretIndex = capturedOpt.Length;
                        box.Focus();
                    };
                    chips.Add(chip);
                    chipWrap.Children.Add(chip);
                }
                group.Children.Add(chipWrap);
            }

            _fields.Add((arg, box, label, chips));
            fieldsPanel.Children.Add(group);
        }
        root.Children.Add(fieldsPanel);

        var previewGroup = new StackPanel { Spacing = 5 };
        _previewLabel = new TextBlock
        {
            Text = L.T("Live Preview", "实时预览"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _previewText = new SelectableTextBlock
        {
            FontSize = 13,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
        };
        _previewCard = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9),
            Child = _previewText,
        };
        previewGroup.Children.Add(_previewLabel);
        previewGroup.Children.Add(_previewCard);
        root.Children.Add(previewGroup);

        var footer = new Grid { ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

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

        _submitButton = new Button
        {
            Content = _paste ? L.Paste : L.Copy,
            Padding = new Thickness(16, 6),
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        _submitButton.Click += (_, _) => Submit(_paste);
        Grid.SetColumn(_submitButton, 2);
        footer.Children.Add(_submitButton);

        root.Children.Add(footer);

        _body = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = root,
        };

        ApplyTheme(host.CurrentTheme);
        UpdatePreview();
    }

    public void Update(string query)
    {
        if (_fields.Count > 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _fields[0].Input.Focus();
                _fields[0].Input.SelectAll();
            }, DispatcherPriority.Input);
        }
    }

    public string PrimaryTitle(Row row) => string.Empty;
    public void Activate(Row row) { }
    public IReadOnlyList<PaletteMenuItem> Actions(Row row) => [];
    public void Deactivate() { }

    public void ActivateCustomPrimary() => Submit(_paste);

    public IReadOnlyList<PaletteMenuItem>? CustomActions() =>
    [
        new PaletteMenuItem(L.Paste, "\uE77F", () => Submit(paste: true))
        {
            Shortcut = new Chord(VirtualKey.Enter, Control: true),
        },
        new PaletteMenuItem(L.T("Copy Expanded", "复制展开结果"), "\uE8C8", () => Submit(paste: false))
        {
            Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true),
        },
        new PaletteMenuItem(L.Cancel, "\uE711", Cancel)
        {
            StartsSection = true,
        },
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Enter)
        {
            Submit(_paste);
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);

    private void OnFieldEnter(int currentIndex)
    {
        for (var i = currentIndex + 1; i < _fields.Count; i++)
        {
            if (!_fields[i].Arg.IsOptional && string.IsNullOrWhiteSpace(_fields[i].Input.Text))
            {
                _fields[i].Input.Focus();
                return;
            }
        }
        Submit(_paste);
    }

    private Dictionary<string, string> CollectArguments()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (arg, input, _, _) in _fields)
        {
            var text = input.Text ?? string.Empty;
            if (text.Length > 0 || arg.IsOptional)
            {
                values[arg.Name] = text.Length > 0 ? text : (arg.DefaultValue ?? string.Empty);
            }
        }
        return values;
    }

    private void UpdatePreview()
    {
        var context = SnippetTemplateHelper.BuildContext(_core, _allSnippets, CollectArguments());
        var expanded = TemplateEngine.Expand(_snippet.Content, context);
        _previewText.Text = expanded.Text;
    }

    private void Submit(bool paste)
    {
        foreach (var (arg, input, _, _) in _fields)
        {
            if (!arg.IsOptional && string.IsNullOrWhiteSpace(input.Text))
            {
                _errorText.Text = L.T($"Please enter a value for “{arg.Name}”.", $"请填写“{arg.Name}”。");
                _errorText.IsVisible = true;
                input.Focus();
                return;
            }
        }

        var context = SnippetTemplateHelper.BuildContext(_core, _allSnippets, CollectArguments());
        var expanded = TemplateEngine.Expand(_snippet.Content, context);
        if (!paste)
        {
            _host.PopScreen();
        }
        SnippetTemplateHelper.ExecuteExpanded(_core, _host, expanded, paste);
    }

    private void Cancel()
    {
        if (!_host.PopScreen())
        {
            _host.Dismiss();
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _titleBlock.Foreground = theme.TextPrimary;
        _subtitleBlock.Foreground = theme.TextSecondary;
        _previewLabel.Foreground = theme.TextSecondary;
        _previewCard.Background = theme.CardFill;
        _previewCard.BorderBrush = theme.CardStroke;
        _previewText.Foreground = theme.TextPrimary;
        _errorText.Foreground = theme.Destructive;

        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;
        _cancelButton.Foreground = theme.TextPrimary;

        var (top, bottom) = PaletteTheme.TileFill(IconTint.Purple);
        _submitButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };

        foreach (var (_, input, label, chips) in _fields)
        {
            label.Foreground = theme.TextPrimary;
            input.Background = theme.ControlSurface;
            input.BorderBrush = theme.CardStroke;
            input.Foreground = theme.TextPrimary;
            input.CaretBrush = theme.TextPrimary;
            input.PlaceholderForeground = theme.TextTertiary;

            foreach (var chip in chips)
            {
                chip.Background = theme.KeyCapFill;
                chip.BorderBrush = theme.KeyCapStroke;
                if (chip.Content is TextBlock tb) tb.Foreground = theme.TextPrimary;
            }
        }
    }
}
