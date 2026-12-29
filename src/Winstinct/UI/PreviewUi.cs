using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Palette;
using Winstinct.UI.LiquidGlass;

namespace Winstinct.UI;

/// <summary>Semantic button roles matching Tinycast <c>ModalActionButtonStyle.Role</c>.</summary>
public enum ModalButtonRole
{
    Primary,
    Secondary,
    Cancel,
    Destructive,
}

/// <summary>Semantic tones for shared inline notice / warning / error banners.</summary>
public enum NoticeBannerTone
{
    Neutral,
    Info,
    Success,
    Warning,
    Danger,
}

/// <summary>
/// Shared split-pane preview primitives, relative-time formatting, guarded action execution,
/// and reusable Liquid Glass UI factories backed by <c>LiquidGlassStyles.axaml</c> classes.
/// </summary>
internal static class PreviewUi
{
    public static ScrollViewer WrapScroll(Control content, Thickness? padding = null)
    {
        var scroller = new ScrollViewer
        {
            Focusable = false,
            Padding = padding ?? new Thickness(16, 10, 16, 14),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = content,
        };
        EdgeDissolve.AttachToScrollViewer(scroller, topBand: 32, bottomBand: 28);
        return scroller;
    }

    public static Control BuildEmptyPreview(string message, PaletteTheme theme) =>
        new Border
        {
            Padding = new Thickness(24),
            Child = new TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = theme.TextTertiary,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

    public static Border MakeInfoRow(
        string label,
        string value,
        PaletteTheme theme,
        double fontSize = 12.5,
        double verticalPadding = 6,
        bool showBottomBorder = true,
        bool monospaceValue = false)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = fontSize,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var val = new SelectableTextBlock
        {
            Text = value,
            FontSize = fontSize,
            FontFamily = monospaceValue ? PaletteTheme.MonoFont : FontFamily.Default,
            Foreground = theme.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(val, 1);
        row.Children.Add(val);

        return new Border
        {
            Padding = new Thickness(0, verticalPadding),
            BorderBrush = showBottomBorder ? theme.Separator : null,
            BorderThickness = showBottomBorder ? new Thickness(0, 0, 0, 1) : default,
            Child = row,
        };
    }

    public static Border MakePill(
        string text,
        PaletteTheme theme,
        double fontSize = 11,
        double cornerRadius = PaletteTheme.Radius.KeyCap,
        IBrush? foreground = null,
        IBrush? background = null,
        IBrush? borderBrush = null,
        bool monospace = false) =>
        new()
        {
            CornerRadius = new CornerRadius(cornerRadius),
            Padding = new Thickness(8, 2.5),
            Background = background ?? theme.ControlSurface,
            BorderBrush = borderBrush,
            BorderThickness = borderBrush is not null ? new Thickness(1) : default,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontFamily = monospace ? PaletteTheme.MonoFont : FontFamily.Default,
                Foreground = foreground ?? theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

    /// <summary>Creates a themed card backed by <c>Border.glass-card</c> (<c>CardFillBrush</c>, 1px <c>CardStrokeBrush</c>, r=10).</summary>
    public static Border CreateGlassCard(
        Control? child = null,
        Thickness? padding = null,
        double? cornerRadius = null)
    {
        var border = new Border { Child = child };
        border.Classes.Add("glass-card");
        if (padding is { } p) border.Padding = p;
        if (cornerRadius is { } r) border.CornerRadius = new CornerRadius(r);
        return border;
    }

    /// <summary>
    /// Wraps an input control in Tinycast <c>FormFieldChrome</c> (<c>Border.form-field</c>: r=10,
    /// <c>CardFillBrush</c>, 1px <c>CardStrokeBrush</c> → automatic 2px <c>BorderBrush</c> on focus).
    /// </summary>
    public static Border CreateFormField(
        Control input,
        Thickness? padding = null,
        double? minHeight = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var border = new Border { Child = input };
        border.Classes.Add("form-field");
        if (padding is { } p) border.Padding = p;
        if (minHeight is { } h) border.MinHeight = h;
        return border;
    }

    /// <summary>Creates a borderless <c>TextBox.form-input</c> ready to place inside <see cref="CreateFormField"/>.</summary>
    public static TextBox CreateFormTextBox(
        string? watermark = null,
        string? text = null,
        bool multiline = false,
        bool monospace = false,
        double fontSize = 13.5)
    {
        var box = new TextBox
        {
            PlaceholderText = watermark,
            Text = text ?? "",
            FontSize = fontSize,
            FontFamily = monospace ? PaletteTheme.MonoFont : FontFamily.Default,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        box.Classes.Add("form-input");
        return box;
    }

    /// <summary>Creates a Tinycast <c>BarButton</c> (<c>Button.bar-button</c>): bare at rest, <c>RowHoverBrush</c> on hover, <c>SelectionBrush</c> when selected.</summary>
    public static Button CreateBarButton(
        object content,
        Action? onClick = null,
        bool rounded = false,
        bool compact = false,
        bool selected = false,
        string? tooltip = null)
    {
        var button = new Button { Content = content };
        button.Classes.Add("bar-button");
        if (rounded) button.Classes.Add("rounded");
        if (compact) button.Classes.Add("compact");
        if (selected) button.Classes.Add("selected");
        if (!string.IsNullOrEmpty(tooltip)) ToolTip.SetTip(button, tooltip);
        if (onClick is not null) button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>Creates a Tinycast <c>ModalActionButtonStyle</c> capsule button (<c>.modal-primary/secondary/cancel/destructive</c>).</summary>
    public static Button CreateModalButton(
        string label,
        ModalButtonRole role,
        Action? onClick = null,
        bool fillsWidth = false,
        string? tooltip = null)
    {
        var button = new Button
        {
            Content = label,
            HorizontalAlignment = fillsWidth ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
        };
        button.Classes.Add(role switch
        {
            ModalButtonRole.Primary => "modal-primary",
            ModalButtonRole.Cancel => "modal-cancel",
            ModalButtonRole.Destructive => "modal-destructive",
            _ => "modal-secondary",
        });
        if (!string.IsNullOrEmpty(tooltip)) ToolTip.SetTip(button, tooltip);
        if (onClick is not null) button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>Creates a variant-driven <see cref="LiquidGlassSurface"/> with zero hardcoded optical parameters.</summary>
    public static LiquidGlassSurface CreateGlassSurface(
        LiquidGlassVariant variant,
        Control? child = null,
        LiquidGlassAttachedCorner attachedCorner = LiquidGlassAttachedCorner.None,
        double? cornerRadius = null)
    {
        var surface = new LiquidGlassSurface
        {
            GlassVariant = variant,
            AttachedCorner = attachedCorner,
            Content = child,
        };
        if (cornerRadius is { } r) surface.GlassCornerRadius = r;
        return surface;
    }

    /// <summary>Creates a shared semantic inline notice/warning/error banner replacing duplicated feature banners.</summary>
    public static Border CreateNoticeBanner(
        string glyph,
        string text,
        NoticeBannerTone tone,
        PaletteTheme theme)
    {
        var accent = tone switch
        {
            NoticeBannerTone.Info => theme.Accent,
            NoticeBannerTone.Success => theme.Success,
            NoticeBannerTone.Warning => theme.Warning,
            NoticeBannerTone.Danger => theme.Destructive,
            _ => theme.TextSecondary,
        };
        var accentColor = accent is ISolidColorBrush sb ? sb.Color : Colors.Gray;
        var bg = tone == NoticeBannerTone.Neutral
            ? theme.CardFill
            : new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)32 : (byte)22, accentColor.R, accentColor.G, accentColor.B));
        var stroke = tone == NoticeBannerTone.Neutral
            ? theme.CardStroke
            : new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)96 : (byte)80, accentColor.R, accentColor.G, accentColor.B));

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = PaletteTheme.GlyphFont,
            FontSize = 13,
            Foreground = accent,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var msg = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            Foreground = tone == NoticeBannerTone.Danger ? theme.Destructive : theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(msg, 1);
        grid.Children.Add(msg);

        return new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Padding = new Thickness(12, 8),
            Background = bg,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1),
            Child = grid,
        };
    }

    public static string FormatRelativeTime(DateTimeOffset utcTime, DateTimeOffset? now = null)
    {
        var reference = now ?? DateTimeOffset.UtcNow;
        var diff = reference - utcTime;
        if (diff.TotalSeconds < 60) return L.T("Just now", "刚刚");
        if (diff.TotalMinutes < 60)
        {
            var m = Math.Max(1, (int)diff.TotalMinutes);
            return L.T($"{m}m ago", $"{m} 分钟前");
        }
        if (diff.TotalHours < 24)
        {
            var h = Math.Max(1, (int)diff.TotalHours);
            return L.T($"{h}h ago", $"{h} 小时前");
        }
        if (diff.TotalDays < 7)
        {
            var d = Math.Max(1, (int)diff.TotalDays);
            return L.T($"{d}d ago", $"{d} 天前");
        }
        return utcTime.ToLocalTime().ToString("MM-dd HH:mm");
    }

    /// <summary>Executes a UI action and surfaces any unexpected failure as an error notice on the host.</summary>
    public static void Guard(this IPaletteHost host, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }
}
