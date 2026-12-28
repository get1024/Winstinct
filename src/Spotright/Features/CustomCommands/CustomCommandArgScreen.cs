using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.CustomCommands;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.CustomCommands;

/// <summary>
/// Inline Liquid Glass prompt collecting 1–3 positional arguments and/or confirmation
/// before executing a <see cref="CustomCommandEntry"/>.
/// </summary>
public sealed class CustomCommandArgScreen : IPaletteScreen
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private sealed record ArgField(
        CustomCommandArgument Spec,
        TextBox Input,
        TextBlock Prompt,
        Border Frame,
        TextBlock Label,
        TextBlock Badge);

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly CustomCommandEntry _entry;
    private readonly List<ArgField> _fields = [];

    private readonly ScrollViewer _root;
    private readonly TextBlock _titleText;
    private readonly TextBlock _subtitleText;
    private readonly Border _confirmBanner;
    private readonly TextBlock _confirmText;
    private readonly Border _errorBanner;
    private readonly TextBlock _errorText;
    private readonly TextBlock _previewHeading;
    private readonly Border _previewCard;
    private readonly SelectableTextBlock _previewText;
    private readonly Button _cancelButton;
    private readonly Button _runButton;
    private readonly TextBlock _cancelLabel;

    private bool _initialized;

    public string Placeholder => "";
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.RunCommand;
    public event Action? RowsChanged { add { } remove { } }

    public CustomCommandArgScreen(
        AppCore core,
        IPaletteHost host,
        CustomCommandEntry entry,
        IReadOnlyList<string?>? initialArgs = null)
    {
        _core = core;
        _host = host;
        _entry = entry;

        var stack = new StackPanel { Spacing = 14 };

        // Header
        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 36, Height = 36, CornerRadius = new CornerRadius(10) };
        tile.Bind(CustomCommandsFeature.ResolveGlyph(entry), CustomCommandsFeature.ResolveTint(entry));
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
            Text = entry.Arguments.Count > 0
                ? L.T("Provide command arguments and press Enter to execute.", "填写命令参数并按 Enter 执行。")
                : L.T("Confirm before running this command.", "请在运行此命令前确认。"),
            FontSize = 12,
        };
        titleStack.Children.Add(_titleText);
        titleStack.Children.Add(_subtitleText);
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);
        stack.Children.Add(headerGrid);

        // Confirmation warning banner when RequiresConfirmation is enabled
        var confirmRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        confirmRow.Children.Add(new TextBlock
        {
            Text = "\uE7BA",
            FontFamily = GlyphFont,
            FontSize = 14,
            Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
            VerticalAlignment = VerticalAlignment.Center,
        });
        _confirmText = new TextBlock
        {
            Text = L.T("This command requires explicit confirmation before execution.", "此命令需要确认后才会执行。"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        confirmRow.Children.Add(_confirmText);
        _confirmBanner = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8),
            IsVisible = entry.RequiresConfirmation,
            Child = confirmRow,
        };
        stack.Children.Add(_confirmBanner);

        // Validation error banner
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

        // Argument fields (1..3)
        for (var i = 0; i < entry.Arguments.Count && i < CustomCommandEntry.MaxArguments; i++)
        {
            var spec = entry.Arguments[i];
            var fieldPanel = new StackPanel { Spacing = 5 };

            var labelRow = new Grid();
            labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = $"{spec.Name}  (SPOTRIGHT_ARG_{i + 1})",
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var badgeText = spec.IsRequired
                ? L.T("Required", "必填")
                : !string.IsNullOrEmpty(spec.DefaultValue)
                    ? L.T($"Default: {spec.DefaultValue}", $"默认：{spec.DefaultValue}")
                    : L.T("Optional", "可选");
            var badge = new TextBlock
            {
                Text = badgeText,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(badge, 1);
            labelRow.Children.Add(label);
            labelRow.Children.Add(badge);
            fieldPanel.Children.Add(labelRow);

            var initial = initialArgs is not null && i < initialArgs.Count && !string.IsNullOrEmpty(initialArgs[i])
                ? initialArgs[i]!
                : "";
            var prompt = new TextBlock
            {
                Text = spec.Placeholder ?? spec.DefaultValue ?? L.T($"Enter {spec.Name}…", $"输入 {spec.Name}…"),
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsVisible = initial.Length == 0,
            };

            var input = new TextBox
            {
                FontSize = 14,
                Text = initial,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                MinHeight = 22,
                VerticalContentAlignment = VerticalAlignment.Center,
                Classes = { "palette-search" },
            };
            input.TextChanged += (_, _) =>
            {
                prompt.IsVisible = string.IsNullOrEmpty(input.Text);
                _errorBanner.IsVisible = false;
                UpdatePreview();
            };

            var inputGrid = new Grid();
            inputGrid.Children.Add(prompt);
            inputGrid.Children.Add(input);

            var frame = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8),
                Child = inputGrid,
            };
            fieldPanel.Children.Add(frame);

            _fields.Add(new ArgField(spec, input, prompt, frame, label, badge));
            stack.Children.Add(fieldPanel);
        }

        // Command preview
        var previewSection = new StackPanel { Spacing = 6 };
        _previewHeading = new TextBlock
        {
            Text = L.T($"Command ({CustomCommandsFeature.DescribeShell(entry.Shell)} · {CustomCommandsFeature.DescribeOutputMode(entry.OutputMode)})",
                $"命令（{CustomCommandsFeature.DescribeShell(entry.Shell)} · {CustomCommandsFeature.DescribeOutputMode(entry.OutputMode)}）"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _previewText = new SelectableTextBlock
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
            Child = _previewText,
        };
        previewSection.Children.Add(_previewHeading);
        previewSection.Children.Add(_previewCard);
        stack.Children.Add(previewSection);

        // Footer action buttons
        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
        };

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

        _runButton = new Button
        {
            Height = 32,
            Padding = new Thickness(16, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new TextBlock
            {
                Text = entry.RequiresConfirmation ? L.T("Confirm & Run", "确认并运行") : L.RunCommand,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brushes.White,
            },
        };
        _runButton.Click += (_, _) => Submit();

        buttonRow.Children.Add(_cancelButton);
        buttonRow.Children.Add(_runButton);
        stack.Children.Add(buttonRow);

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
            Dispatcher.UIThread.Post(() =>
            {
                if (_fields.Count > 0)
                {
                    var target = _fields.FirstOrDefault(f => string.IsNullOrWhiteSpace(f.Input.Text)) ?? _fields[0];
                    target.Input.Focus();
                    target.Input.CaretIndex = target.Input.Text?.Length ?? 0;
                }
                else
                {
                    _runButton.Focus();
                }
            }, DispatcherPriority.Input);
        }
    }

    public string PrimaryTitle(Row row) => L.RunCommand;
    public void Activate(Row row) => Submit();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
    public void ActivateCustomPrimary() => Submit();

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new MenuItem(L.RunCommand, "\uE768", Submit) { Shortcut = new Chord(VirtualKey.Enter) },
        new MenuItem(L.Cancel, "\uE711", Cancel) { StartsSection = true },
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (!ctrl && !alt && e.Key == Key.Tab && _fields.Count > 0)
        {
            CycleField(shift ? -1 : 1);
            return true;
        }

        if (!ctrl && !alt && !shift && e.Key == Key.Enter)
        {
            if (e.Source is Control src && src == _cancelButton) return false;
            Submit();
            return true;
        }

        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);
    public void Deactivate() { }

    private void Submit()
    {
        var values = new List<string?>(_fields.Count);
        foreach (var field in _fields)
        {
            var value = (field.Input.Text ?? "").Trim();
            if (field.Spec.IsRequired && value.Length == 0)
            {
                _errorText.Text = L.T(
                    $"Please enter a value for \"{field.Spec.Name}\".",
                    $"请填写“{field.Spec.Name}”。");
                _errorBanner.IsVisible = true;
                field.Input.Focus();
                return;
            }
            values.Add(value.Length == 0 ? null : value);
        }

        _host.PopScreen();
        CustomCommandsFeature.ExecuteCommand(_core, _host, _entry, values, skipPrompt: true);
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
        var lines = new List<string> { _entry.Command };
        for (var i = 0; i < _fields.Count; i++)
        {
            var val = (_fields[i].Input.Text ?? "").Trim();
            if (val.Length == 0) val = _fields[i].Spec.DefaultValue ?? "";
            if (val.Length > 0)
            {
                lines.Add($"SPOTRIGHT_ARG_{i + 1}={val}");
            }
        }
        _previewText.Text = string.Join('\n', lines);
    }

    private void CycleField(int direction)
    {
        var idx = -1;
        for (var i = 0; i < _fields.Count; i++)
        {
            if (_fields[i].Input.IsFocused)
            {
                idx = i;
                break;
            }
        }
        var next = idx < 0 ? 0 : (idx + direction + _fields.Count) % _fields.Count;
        _fields[next].Input.Focus();
        _fields[next].Input.CaretIndex = _fields[next].Input.Text?.Length ?? 0;
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _titleText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _confirmText.Foreground = theme.TextPrimary;
        _confirmBanner.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)26, 245, 158, 11));
        _confirmBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(120, 245, 158, 11));

        _errorText.Foreground = theme.Destructive;
        _errorBanner.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, 255, 69, 58));
        _errorBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(110, 255, 69, 58));

        _previewHeading.Foreground = theme.TextSecondary;
        _previewCard.Background = theme.CardFill;
        _previewCard.BorderBrush = theme.CardStroke;
        _previewText.Foreground = theme.TextPrimary;

        _cancelLabel.Foreground = theme.TextPrimary;
        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;

        var (top, bottom) = PaletteTheme.TileFill(_entry.RequiresConfirmation ? IconTint.Orange : IconTint.Blue);
        _runButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };
        _runButton.BorderBrush = theme.SelectionStroke;

        foreach (var field in _fields)
        {
            field.Label.Foreground = theme.TextPrimary;
            field.Badge.Foreground = theme.TextTertiary;
            field.Prompt.Foreground = theme.TextTertiary;
            field.Frame.Background = theme.ControlSurface;
            field.Frame.BorderBrush = theme.CardStroke;
            field.Input.Foreground = theme.TextPrimary;
            field.Input.CaretBrush = theme.TextPrimary;
        }
    }
}
