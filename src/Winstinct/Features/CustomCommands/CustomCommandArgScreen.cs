using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.CustomCommands;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.CustomCommands;

/// <summary>
/// Inline Liquid Glass prompt collecting 1–3 positional arguments and/or confirmation
/// before executing a <see cref="CustomCommandEntry"/>.
/// </summary>
public sealed class CustomCommandArgScreen : IPaletteScreen
{
    private sealed record ArgField(
        CustomCommandArgument Spec,
        TextBox Input,
        TextBlock Label,
        TextBlock Badge);

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly CustomCommandEntry _entry;
    private readonly List<ArgField> _fields = [];

    private readonly ScrollViewer _root;
    private readonly TextBlock _titleText;
    private readonly TextBlock _subtitleText;
    private readonly ContentControl _confirmHost;
    private readonly ContentControl _errorHost;
    private readonly TextBlock _previewHeading;
    private readonly SelectableTextBlock _previewText;
    private readonly Button _cancelButton;
    private readonly Button _runButton;

    private string? _errorMessage;
    private PaletteTheme _theme;
    private bool _initialized;

    public string Placeholder => "";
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
        _theme = host.CurrentTheme;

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
        _confirmHost = new ContentControl { IsVisible = entry.RequiresConfirmation };
        stack.Children.Add(_confirmHost);

        // Validation error banner
        _errorHost = new ContentControl { IsVisible = false };
        stack.Children.Add(_errorHost);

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
                Text = $"{spec.Name}  (WINSTINCT_ARG_{i + 1})",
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
            var input = PreviewUi.CreateFormTextBox(
                watermark: spec.Placeholder ?? spec.DefaultValue ?? L.T($"Enter {spec.Name}…", $"输入 {spec.Name}…"),
                text: initial,
                fontSize: 14);
            input.TextChanged += (_, _) =>
            {
                ClearError();
                UpdatePreview();
            };

            fieldPanel.Children.Add(PreviewUi.CreateFormField(input, padding: new Thickness(12, 8)));

            _fields.Add(new ArgField(spec, input, label, badge));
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
            FontFamily = PaletteTheme.MonoFont,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
        };
        var previewCard = PreviewUi.CreateGlassCard(
            _previewText,
            padding: new Thickness(12, 10),
            cornerRadius: PaletteTheme.Radius.CodeBlock);
        previewSection.Children.Add(_previewHeading);
        previewSection.Children.Add(previewCard);
        stack.Children.Add(previewSection);

        // Footer action buttons
        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
        };

        _cancelButton = PreviewUi.CreateModalButton(L.Cancel, ModalButtonRole.Cancel, Cancel);
        _runButton = PreviewUi.CreateModalButton(
            entry.RequiresConfirmation ? L.T("Confirm & Run", "确认并运行") : L.RunCommand,
            ModalButtonRole.Primary,
            Submit);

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
        EdgeDissolve.AttachToScrollViewer(_root, topBand: 32, bottomBand: 28);

        UpdatePreview();
        ApplyTheme(_theme);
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
                ShowError(L.T(
                    $"Please enter a value for \"{field.Spec.Name}\".",
                    $"请填写“{field.Spec.Name}”。"));
                field.Input.Focus();
                return;
            }
            values.Add(value.Length == 0 ? null : value);
        }

        _host.PopScreen();
        CustomCommandsFeature.ExecuteCommand(_core, _host, _entry, values, skipPrompt: true);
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

    private void UpdatePreview()
    {
        var lines = new List<string> { _entry.Command };
        for (var i = 0; i < _fields.Count; i++)
        {
            var val = (_fields[i].Input.Text ?? "").Trim();
            if (val.Length == 0) val = _fields[i].Spec.DefaultValue ?? "";
            if (val.Length > 0)
            {
                lines.Add($"WINSTINCT_ARG_{i + 1}={val}");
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
        _theme = theme;
        _titleText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;

        if (_entry.RequiresConfirmation)
        {
            _confirmHost.Content = PreviewUi.CreateNoticeBanner(
                "\uE7BA",
                L.T("This command requires explicit confirmation before execution.", "此命令需要确认后才会执行。"),
                NoticeBannerTone.Warning,
                theme);
        }

        if (_errorHost.IsVisible && !string.IsNullOrEmpty(_errorMessage))
        {
            _errorHost.Content = PreviewUi.CreateNoticeBanner("\uEA39", _errorMessage, NoticeBannerTone.Danger, theme);
        }

        _previewHeading.Foreground = theme.TextSecondary;
        _previewText.Foreground = theme.InlineCodeInk;

        foreach (var field in _fields)
        {
            field.Label.Foreground = theme.TextPrimary;
            field.Badge.Foreground = theme.TextTertiary;
        }
    }
}
