using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Spotright.Core.DeepLinks;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.DeepLinks;

/// <summary>
/// Liquid Glass in-palette consent gate displayed before executing any risky external <c>spotright://</c> deep link.
/// Offers <c>Always Allow</c>, <c>Run Once</c>, and <c>Cancel</c>.
/// </summary>
public sealed class DeepLinkConsentScreen : IPaletteScreen
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private readonly IPaletteHost _host;
    private readonly Action<bool> _onApprove;

    private readonly ScrollViewer _root;
    private readonly TextBlock _headingText;
    private readonly TextBlock _subtitleText;
    private readonly Border _riskCard;
    private readonly TextBlock _riskDescription;
    private readonly Border _uriCard;
    private readonly TextBlock _uriHeading;
    private readonly SelectableTextBlock _uriText;
    private readonly Button _cancelButton;
    private readonly TextBlock _cancelLabel;
    private readonly Button _alwaysAllowButton;
    private readonly TextBlock _alwaysAllowLabel;
    private readonly Button _runOnceButton;

    public string Placeholder => "";
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.T("Run Once", "仅运行本次");
    public event Action? RowsChanged { add { } remove { } }

    public DeepLinkConsentScreen(
        AppCore core,
        IPaletteHost host,
        DeepLinkRequest request,
        Action<bool> onApprove)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(request);
        _host = host;
        _onApprove = onApprove;

        var stack = new StackPanel { Spacing = 14 };

        // Header
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        tile.Bind("\uE72E", IconTint.Orange);
        header.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _headingText = new TextBlock
        {
            Text = L.T("Confirm External Deep Link", "确认外部深层链接请求"),
            FontSize = 16.5,
            FontWeight = FontWeight.SemiBold,
        };
        _subtitleText = new TextBlock
        {
            Text = L.T("An external app or link requested Spotright to perform an action.",
                "外部应用或链接请求 Spotright 执行以下操作。"),
            FontSize = 12,
        };
        titleStack.Children.Add(_headingText);
        titleStack.Children.Add(_subtitleText);
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);
        stack.Children.Add(header);

        // Risk explanation card
        var riskStack = new StackPanel { Spacing = 6 };
        riskStack.Children.Add(new TextBlock
        {
            Text = $"{DeepLinkParser.ToSlug(request.Kind).ToUpperInvariant()} · {request.TargetId}",
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
        });
        _riskDescription = new TextBlock
        {
            Text = DeepLinkConsentPolicy.DescribeRisk(request),
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            TextWrapping = TextWrapping.Wrap,
        };
        riskStack.Children.Add(_riskDescription);

        if (request.Arguments.Count > 0)
        {
            riskStack.Children.Add(new TextBlock
            {
                Text = L.T($"Arguments: {string.Join(", ", request.Arguments)}", $"参数：{string.Join(", ", request.Arguments)}"),
                FontFamily = MonoFont,
                FontSize = 11.5,
                Foreground = _host.CurrentTheme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        _riskCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 11),
            Child = riskStack,
        };
        stack.Children.Add(_riskCard);

        // Raw URI inspection card
        var uriStack = new StackPanel { Spacing = 5 };
        _uriHeading = new TextBlock
        {
            Text = L.T("Requested URI", "完整链接"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _uriText = new SelectableTextBlock
        {
            Text = request.RawUri,
            FontFamily = MonoFont,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
        };
        _uriCard = new Border
        {
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9),
            Child = _uriText,
        };
        uriStack.Children.Add(_uriHeading);
        uriStack.Children.Add(_uriCard);
        stack.Children.Add(uriStack);

        // Action buttons: Cancel, Always Allow, Run Once
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0),
        };

        _cancelLabel = new TextBlock { Text = L.Cancel, FontSize = 13, FontWeight = FontWeight.Medium };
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

        _alwaysAllowLabel = new TextBlock { Text = L.T("Always Allow", "始终允许"), FontSize = 13, FontWeight = FontWeight.SemiBold };
        _alwaysAllowButton = new Button
        {
            Height = 32,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = _alwaysAllowLabel,
        };
        _alwaysAllowButton.Click += (_, _) => Approve(alwaysAllow: true);

        _runOnceButton = new Button
        {
            Height = 32,
            Padding = new Thickness(16, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new TextBlock
            {
                Text = L.T("Run Once", "仅运行本次"),
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brushes.White,
            },
        };
        _runOnceButton.Click += (_, _) => Approve(alwaysAllow: false);

        buttons.Children.Add(_cancelButton);
        buttons.Children.Add(_alwaysAllowButton);
        buttons.Children.Add(_runOnceButton);
        stack.Children.Add(buttons);

        _root = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(22, 12, 22, 16),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = stack,
        };

        ApplyTheme(_host.CurrentTheme);
    }

    public void Update(string query) { }
    public string PrimaryTitle(Row row) => CustomPrimaryTitle;
    public void Activate(Row row) => Approve(alwaysAllow: false);
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
    public void ActivateCustomPrimary() => Approve(alwaysAllow: false);

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new MenuItem(L.T("Run Once", "仅运行本次"), "\uE768", () => Approve(alwaysAllow: false))
        {
            Shortcut = new Chord(VirtualKey.Enter),
        },
        new MenuItem(L.T("Always Allow", "始终允许"), "\uE73E", () => Approve(alwaysAllow: true))
        {
            Shortcut = new Chord(VirtualKey.Enter, Shift: true),
        },
        new MenuItem(L.Cancel, "\uE711", Cancel) { StartsSection = true },
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            Approve(alwaysAllow: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);
    public void Deactivate() { }

    private void Approve(bool alwaysAllow)
    {
        _host.PopScreen();
        _onApprove(alwaysAllow);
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
        _headingText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _riskDescription.Foreground = theme.TextPrimary;
        _riskCard.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)34 : (byte)24, 245, 158, 11));
        _riskCard.BorderBrush = new SolidColorBrush(Color.FromArgb(120, 245, 158, 11));

        _uriHeading.Foreground = theme.TextSecondary;
        _uriCard.Background = theme.CardFill;
        _uriCard.BorderBrush = theme.CardStroke;
        _uriText.Foreground = theme.TextPrimary;

        _cancelLabel.Foreground = theme.TextPrimary;
        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;

        _alwaysAllowLabel.Foreground = theme.TextPrimary;
        _alwaysAllowButton.Background = theme.CardFill;
        _alwaysAllowButton.BorderBrush = theme.CardStroke;

        var (top, bottom) = PaletteTheme.TileFill(IconTint.Blue);
        _runOnceButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };
        _runOnceButton.BorderBrush = theme.SelectionStroke;
    }
}
