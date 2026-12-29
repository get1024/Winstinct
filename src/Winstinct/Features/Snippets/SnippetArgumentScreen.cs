using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Snippets;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using PaletteMenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Snippets;

/// <summary>
/// Inline prompt shown when activating a snippet that declares dynamic
/// <c>{argument}</c> placeholders, with live expanded preview and option chips.
/// </summary>
public sealed class SnippetArgumentScreen : IPaletteScreen
{
    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly SnippetEntry _snippet;
    private readonly IReadOnlyList<SnippetEntry> _allSnippets;
    private readonly bool _paste;

    private readonly List<(TemplateArgument Arg, TextBox Input, TextBlock Label, List<Button> OptionChips)> _fields = [];
    private readonly ScrollViewer _body;
    private readonly TextBlock _titleBlock;
    private readonly TextBlock _subtitleBlock;
    private readonly TextBlock _previewLabel;
    private readonly SelectableTextBlock _previewText;
    private readonly ContentControl _errorHost = new() { IsVisible = false };
    private readonly Button _cancelButton;
    private readonly Button _submitButton;

    private string? _errorMessage;
    private PaletteTheme _theme;

    public string Placeholder => string.Empty;
    public bool ShowSearchBox => false;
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
        _paste = paste;
        _theme = host.CurrentTheme;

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

        root.Children.Add(_errorHost);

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

            var box = PreviewUi.CreateFormTextBox(
                watermark: arg.DefaultValue is not null
                    ? L.T($"Default: {arg.DefaultValue}", $"默认：{arg.DefaultValue}")
                    : L.T($"Enter {arg.Name}…", $"输入 {arg.Name}…"),
                text: arg.DefaultValue);
            box.TextChanged += (_, _) =>
            {
                ClearError();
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
            group.Children.Add(PreviewUi.CreateFormField(box));

            var chips = new List<Button>();
            if (arg.Options.Count > 0)
            {
                var chipWrap = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (var opt in arg.Options)
                {
                    var capturedOpt = opt;
                    var chip = PreviewUi.CreateBarButton(
                        new TextBlock
                        {
                            Text = capturedOpt,
                            FontSize = 11.5,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        onClick: () =>
                        {
                            box.Text = capturedOpt;
                            box.CaretIndex = capturedOpt.Length;
                            box.Focus();
                        },
                        rounded: true,
                        compact: true);
                    chip.Margin = new Thickness(0, 2, 4, 2);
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
        var previewCard = PreviewUi.CreateGlassCard(_previewText, padding: new Thickness(12, 9));
        previewGroup.Children.Add(_previewLabel);
        previewGroup.Children.Add(previewCard);
        root.Children.Add(previewGroup);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        _cancelButton = PreviewUi.CreateModalButton(L.Cancel, ModalButtonRole.Cancel, Cancel);
        _submitButton = PreviewUi.CreateModalButton(_paste ? L.Paste : L.Copy, ModalButtonRole.Primary, () => Submit(_paste));
        footer.Children.Add(_cancelButton);
        footer.Children.Add(_submitButton);
        root.Children.Add(footer);

        _body = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = root,
        };
        EdgeDissolve.AttachToScrollViewer(_body, topBand: 32, bottomBand: 28);

        ApplyTheme(_theme);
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

    private ExpandedTemplate ExpandCurrent()
    {
        var context = SnippetTemplateHelper.BuildContext(_core, _allSnippets, CollectArguments());
        return TemplateEngine.Expand(_snippet.Content, context);
    }

    private void UpdatePreview()
    {
        _previewText.Text = ExpandCurrent().Text;
    }

    private void Submit(bool paste)
    {
        foreach (var (arg, input, _, _) in _fields)
        {
            if (!arg.IsOptional && string.IsNullOrWhiteSpace(input.Text))
            {
                ShowError(L.T($"Please enter a value for “{arg.Name}”.", $"请填写“{arg.Name}”。"));
                input.Focus();
                return;
            }
        }

        var expanded = ExpandCurrent();
        if (!paste)
        {
            _host.PopScreen();
        }
        SnippetTemplateHelper.ExecuteExpanded(_core, _host, expanded, paste);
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

    private void Cancel()
    {
        if (!_host.PopScreen())
        {
            _host.Dismiss();
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _theme = theme;
        _titleBlock.Foreground = theme.TextPrimary;
        _subtitleBlock.Foreground = theme.TextSecondary;
        _previewLabel.Foreground = theme.TextSecondary;
        _previewText.Foreground = theme.TextPrimary;

        if (_errorHost.IsVisible && !string.IsNullOrEmpty(_errorMessage))
        {
            _errorHost.Content = PreviewUi.CreateNoticeBanner("\uEA39", _errorMessage, NoticeBannerTone.Danger, theme);
        }

        foreach (var (_, _, label, chips) in _fields)
        {
            label.Foreground = theme.TextPrimary;
            foreach (var chip in chips)
            {
                if (chip.Content is TextBlock tb) tb.Foreground = theme.TextSecondary;
            }
        }
    }
}
