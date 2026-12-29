using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.DeepLinks;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.DeepLinks;

/// <summary>
/// Liquid Glass in-palette consent gate displayed before executing any risky external <c>winstinct://</c> deep link.
/// Offers <c>Always Allow</c>, <c>Run Once</c>, and <c>Cancel</c>.
/// </summary>
public sealed class DeepLinkConsentScreen : IPaletteScreen
{
    private readonly IPaletteHost _host;
    private readonly DeepLinkRequest _request;
    private readonly Action<bool> _onApprove;

    private readonly ScrollViewer _root;
    private readonly Border _iconTile;
    private readonly TextBlock _iconGlyph;
    private readonly TextBlock _headingText;
    private readonly TextBlock _subtitleText;
    private readonly ContentControl _riskBannerHost;
    private readonly Border _targetPill;
    private readonly TextBlock _targetPillText;
    private readonly TextBlock? _argumentsText;
    private readonly TextBlock _uriHeading;
    private readonly SelectableTextBlock _uriText;
    private readonly Button _cancelButton;
    private readonly Button _alwaysAllowButton;
    private readonly Button _runOnceButton;

    public string Placeholder => "";
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.T("Run Once", "仅运行本次");
    public event Action? RowsChanged { add { } remove { } }

    public DeepLinkConsentScreen(
        IPaletteHost host,
        DeepLinkRequest request,
        Action<bool> onApprove)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(request);
        _host = host;
        _request = request;
        _onApprove = onApprove;

        var theme = host.CurrentTheme;
        var cardStack = new StackPanel { Spacing = PaletteTheme.Spacing.Xl };

        // Tinycast DialogSymbol (52×52, r=16) + Title & Description
        _iconGlyph = new TextBlock
        {
            Text = "\uE72E",
            FontFamily = PaletteTheme.GlyphFont,
            FontSize = PaletteTheme.Size.DialogSymbol,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _iconTile = new Border
        {
            Width = PaletteTheme.Size.DialogSymbolContainer,
            Height = PaletteTheme.Size.DialogSymbolContainer,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.DialogSymbol),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = _iconGlyph,
        };

        var headerRow = new Grid { ColumnSpacing = 12 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.Children.Add(_iconTile);

        var titleStack = new StackPanel { Spacing = PaletteTheme.Spacing.Xs, VerticalAlignment = VerticalAlignment.Center };
        _headingText = new TextBlock
        {
            Text = L.T("Confirm External Deep Link", "确认外部深层链接请求"),
            FontSize = PaletteTheme.Typography.PanelTitle,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        _subtitleText = new TextBlock
        {
            Text = L.T("An external app or link requested Winstinct to perform an action.",
                "外部应用或链接请求 Winstinct 执行以下操作。"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        titleStack.Children.Add(_headingText);
        titleStack.Children.Add(_subtitleText);
        Grid.SetColumn(titleStack, 1);
        headerRow.Children.Add(titleStack);
        cardStack.Children.Add(headerRow);

        // Target pill + Risk warning banner
        _targetPill = PreviewUi.MakePill(
            $"{DeepLinkParser.ToSlug(request.Kind).ToUpperInvariant()} · {request.TargetId}",
            theme,
            fontSize: 11,
            cornerRadius: PaletteTheme.Radius.KeyCap,
            monospace: true);
        _targetPill.HorizontalAlignment = HorizontalAlignment.Left;
        _targetPillText = (TextBlock)_targetPill.Child!;
        cardStack.Children.Add(_targetPill);

        _riskBannerHost = new ContentControl();
        cardStack.Children.Add(_riskBannerHost);

        if (request.Arguments.Count > 0)
        {
            _argumentsText = new TextBlock
            {
                Text = L.T($"Arguments: {string.Join(", ", request.Arguments)}", $"参数：{string.Join(", ", request.Arguments)}"),
                FontFamily = PaletteTheme.MonoFont,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
            };
            cardStack.Children.Add(_argumentsText);
        }

        // Raw URI inspection card
        var uriStack = new StackPanel { Spacing = 4 };
        _uriHeading = new TextBlock
        {
            Text = L.T("Requested URI", "完整链接"),
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
        };
        _uriText = new SelectableTextBlock
        {
            Text = request.RawUri,
            FontFamily = PaletteTheme.MonoFont,
            FontSize = 11.5,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
        };
        uriStack.Children.Add(_uriHeading);
        uriStack.Children.Add(PreviewUi.CreateGlassCard(
            _uriText,
            padding: new Thickness(10, 8),
            cornerRadius: PaletteTheme.Radius.CodeBlock));
        cardStack.Children.Add(uriStack);

        // Capsule Modal Action Buttons: Cancel, Always Allow, Run Once
        _cancelButton = PreviewUi.CreateModalButton(
            L.Cancel,
            ModalButtonRole.Cancel,
            Cancel,
            fillsWidth: true,
            tooltip: "Esc");

        _alwaysAllowButton = PreviewUi.CreateModalButton(
            L.T("Always Allow", "始终允许"),
            ModalButtonRole.Secondary,
            () => Approve(alwaysAllow: true),
            fillsWidth: true,
            tooltip: "Shift+↵");

        _runOnceButton = PreviewUi.CreateModalButton(
            L.T("Run Once", "仅运行本次"),
            ModalButtonRole.Primary,
            () => Approve(alwaysAllow: false),
            fillsWidth: true,
            tooltip: "↵");

        var buttons = new Grid
        {
            ColumnSpacing = PaletteTheme.Spacing.Md,
            Margin = new Thickness(0, PaletteTheme.Spacing.Xs, 0, 0),
        };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.Children.Add(_cancelButton);
        Grid.SetColumn(_alwaysAllowButton, 1);
        buttons.Children.Add(_alwaysAllowButton);
        Grid.SetColumn(_runOnceButton, 2);
        buttons.Children.Add(_runOnceButton);
        cardStack.Children.Add(buttons);

        var dialogCard = PreviewUi.CreateGlassCard(
            cardStack,
            padding: new Thickness(PaletteTheme.Spacing.DialogInset),
            cornerRadius: PaletteTheme.Radius.Dialog);
        dialogCard.Width = PaletteTheme.Size.DialogWidth;
        dialogCard.HorizontalAlignment = HorizontalAlignment.Center;
        dialogCard.VerticalAlignment = VerticalAlignment.Center;

        _root = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 12),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = dialogCard,
        };
        EdgeDissolve.AttachToScrollViewer(_root, topBand: 32, bottomBand: 28);

        ApplyTheme(theme);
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
        _iconTile.Background = theme.WarningSurface;
        _iconGlyph.Foreground = theme.Warning;
        _headingText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _targetPill.Background = theme.ControlSurface;
        _targetPillText.Foreground = theme.TextSecondary;

        _riskBannerHost.Content = PreviewUi.CreateNoticeBanner(
            "\uE7BA",
            DeepLinkConsentPolicy.DescribeRisk(_request),
            NoticeBannerTone.Warning,
            theme);

        if (_argumentsText is not null) _argumentsText.Foreground = theme.TextSecondary;

        _uriHeading.Foreground = theme.TextSecondary;
        _uriText.Foreground = theme.InlineCodeInk;
    }
}
