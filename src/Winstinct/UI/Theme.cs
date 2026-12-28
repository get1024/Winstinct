using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Winstinct.Launcher;

namespace Winstinct.UI;

/// <summary>
/// Central design tokens for Winstinct's Liquid Glass palette in both Dark and Light appearances.
/// Pairs exact 26px G2-continuous squircle geometry and optical glass refraction with clean alpha-ramped ink.
/// </summary>
public sealed class PaletteTheme
{
    public static class Spacing
    {
        public const double Xxs = 2, Xs = 4, Sm = 6, Md = 8, Lg = 10, Xl = 12, Xxl = 20;
        public const double SectionSpacing = 10, SectionHeaderBottom = 4;
    }

    public static class Radius
    {
        public const double Panel = 26, Row = 11, MenuPanel = 16, MenuRow = 8, BarControl = 9, KeyCap = 6, Menu = 6, Card = 12;
    }

    public static class Size
    {
        public const double PanelWidth = 750, PanelHeight = 475, HeaderHeight = 56, BottomBarHeight = 52;
        public const double ShadowGutter = 28;
        public const double ResultRowIcon = 26, KeyCap = 18, MenuButton = 36, BarButtonHeight = 28;
        public const double ListColumnWidth = 290, MenuWidth = 312, MenuRowHeight = 32;
        /// <summary>The expanded panel's centre sits this fraction of the screen above centre.</summary>
        public const double PanelRaiseFraction = 0.08;
    }

    public static class Typography
    {
        public const double SearchField = 20, RowTitle = 14, RowTrailing = 13, SectionHeader = 12, KeyCap = 11, Bar = 13;
    }

    public static class Fade
    {
        /// <summary>Rows soften as they near a floating bar and ghost cleanly beneath the glass capsules.</summary>
        public const double TopFloor = 0.22, BottomFloor = 0.28;
        public const double TopBand = Size.HeaderHeight + 28, BottomBand = Size.BottomBarHeight + 26;
    }

    public static FontFamily GlyphFont { get; } = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static FontFamily MonoFont { get; } = new("Cascadia Mono, Consolas");

    public bool IsDark { get; }

    public static PaletteTheme Dark { get; } = new(true);
    public static PaletteTheme Light { get; } = new(false);
    public static PaletteTheme For(ThemeVariant? variant) => variant == ThemeVariant.Light ? Light : Dark;

    private static SolidColorBrush Ink(byte value, double alpha) =>
        new(Color.FromArgb((byte)Math.Round(alpha * 255), value, value, value));

    private static Color Rgba(byte r, byte g, byte b, double alpha) =>
        Color.FromArgb((byte)Math.Round(alpha * 255), r, g, b);

    private static LinearGradientBrush Linear(Point start, Point end, params (double Offset, Color Color)[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(start, RelativeUnit.Relative),
            EndPoint = new RelativePoint(end, RelativeUnit.Relative),
        };
        foreach (var (offset, color) in stops)
        {
            brush.GradientStops.Add(new GradientStop { Offset = offset, Color = color });
        }
        return brush;
    }

    private PaletteTheme(bool isDark)
    {
        IsDark = isDark;
        IBrush Ramp(double dark, double light) => isDark ? Ink(255, dark) : Ink(0, light);

        Selection = isDark
            ? Linear(new Point(0.5, 0), new Point(0.5, 1),
                (0.0, Rgba(255, 255, 255, 0.15)),
                (1.0, Rgba(255, 255, 255, 0.085)))
            : Linear(new Point(0.5, 0), new Point(0.5, 1),
                (0.0, Rgba(255, 255, 255, 0.72)),
                (1.0, Rgba(255, 255, 255, 0.46)));

        SelectionStroke = isDark
            ? Linear(new Point(0.1, 0), new Point(0.9, 1),
                (0.0, Rgba(255, 255, 255, 0.28)),
                (0.45, Rgba(255, 255, 255, 0.08)),
                (1.0, Rgba(255, 255, 255, 0.16)))
            : Linear(new Point(0.1, 0), new Point(0.9, 1),
                (0.0, Rgba(255, 255, 255, 0.94)),
                (0.55, Rgba(20, 32, 56, 0.08)),
                (1.0, Rgba(255, 255, 255, 0.70)));

        RowHover = Ramp(0.065, 0.055);
        MenuHover = isDark ? new SolidColorBrush(Rgba(255, 255, 255, 0.11)) : new SolidColorBrush(Rgba(0, 0, 0, 0.075));
        MenuSelectionStroke = isDark ? new SolidColorBrush(Rgba(255, 255, 255, 0.10)) : new SolidColorBrush(Rgba(0, 0, 0, 0.05));
        Separator = Ramp(0.11, 0.11);
        ControlSurface = isDark ? new SolidColorBrush(Rgba(255, 255, 255, 0.10)) : new SolidColorBrush(Rgba(255, 255, 255, 0.56));
        Border = Ramp(0.24, 0.18);
        KeyCapFill = isDark ? new SolidColorBrush(Rgba(255, 255, 255, 0.09)) : new SolidColorBrush(Rgba(0, 0, 0, 0.055));
        KeyCapStroke = isDark ? new SolidColorBrush(Rgba(255, 255, 255, 0.14)) : new SolidColorBrush(Rgba(0, 0, 0, 0.11));

        TextPrimary = Ramp(0.98, 0.94);
        TextSecondary = Ramp(0.65, 0.60);
        TextTertiary = Ramp(0.45, 0.44);
        MenuSymbol = Ramp(0.80, 0.74);

        Accent = new SolidColorBrush(isDark ? Color.FromArgb(255, 77, 163, 255) : Color.FromArgb(255, 26, 111, 235));
        Success = new SolidColorBrush(isDark ? Color.FromArgb(255, 74, 222, 128) : Color.FromArgb(255, 22, 163, 74));
        Warning = new SolidColorBrush(isDark ? Color.FromArgb(255, 251, 191, 36) : Color.FromArgb(255, 217, 119, 6));
        WarningAmber = new SolidColorBrush(isDark ? Color.FromArgb(255, 245, 158, 11) : Color.FromArgb(255, 217, 119, 6));

        CardFill = isDark
            ? Linear(new Point(0.5, 0), new Point(0.5, 1),
                (0.0, Rgba(255, 255, 255, 0.08)),
                (1.0, Rgba(255, 255, 255, 0.035)))
            : Linear(new Point(0.5, 0), new Point(0.5, 1),
                (0.0, Rgba(255, 255, 255, 0.62)),
                (1.0, Rgba(255, 255, 255, 0.38)));

        CardStroke = isDark
            ? Linear(new Point(0.1, 0), new Point(0.9, 1),
                (0.0, Rgba(255, 255, 255, 0.24)),
                (0.5, Rgba(255, 255, 255, 0.07)),
                (1.0, Rgba(255, 255, 255, 0.14)))
            : Linear(new Point(0.1, 0), new Point(0.9, 1),
                (0.0, Rgba(255, 255, 255, 0.88)),
                (0.5, Rgba(0, 0, 0, 0.08)),
                (1.0, Rgba(255, 255, 255, 0.55)));
    }

    /// <summary>Selected row frosted lens fill.</summary>
    public IBrush Selection { get; }
    /// <summary>Delicate specular edge on the selected row lens.</summary>
    public IBrush SelectionStroke { get; }
    public IBrush RowHover { get; }
    public IBrush MenuHover { get; }
    public IBrush MenuSelectionStroke { get; }
    public IBrush Separator { get; }
    public IBrush ControlSurface { get; }
    public IBrush Border { get; }
    public IBrush KeyCapFill { get; }
    public IBrush KeyCapStroke { get; }
    public IBrush TextPrimary { get; }
    public IBrush TextSecondary { get; }
    public IBrush TextTertiary { get; }
    public IBrush MenuSymbol { get; }
    public IBrush CardFill { get; }
    public IBrush CardStroke { get; }
    public IBrush Accent { get; }
    public IBrush Success { get; }
    public IBrush Warning { get; }
    public IBrush WarningAmber { get; }

    public IBrush Destructive { get; } = new SolidColorBrush(Color.FromArgb(255, 255, 69, 58));
    public static IBrush Transparent { get; } = Brushes.Transparent;

    private static readonly Dictionary<IconTint, IBrush> TileBrushes = Enum.GetValues<IconTint>()
        .ToDictionary(tint => tint, tint =>
        {
            var (top, bottom) = TileFill(tint);
            return (IBrush)Linear(new Point(0.5, 0), new Point(0.5, 1), (0.0, top), (1.0, bottom));
        });

    /// <summary>Cached top-to-bottom gradient brush for a command tile tint.</summary>
    public static IBrush TileBrush(IconTint tint) =>
        TileBrushes.TryGetValue(tint, out var brush) ? brush : TileBrushes[IconTint.Gray];

    /// <summary>Command tile grounds: fixed in both appearances, with white glyphs carrying contrast.</summary>
    public static (Color Top, Color Bottom) TileFill(IconTint tint) => tint switch
    {
        IconTint.Red => (Rgb(0xFF6A5F), Rgb(0xE5372C)),
        IconTint.Orange => (Rgb(0xFFAA45), Rgb(0xF0820F)),
        IconTint.Yellow => (Rgb(0xFFD84A), Rgb(0xF2B705)),
        IconTint.Green => (Rgb(0x5EDB7C), Rgb(0x28B44C)),
        IconTint.Mint => (Rgb(0x4FE3C8), Rgb(0x10BFA2)),
        IconTint.Teal => (Rgb(0x55C8D8), Rgb(0x1E9FB3)),
        IconTint.Cyan => (Rgb(0x6AD3FF), Rgb(0x2AA9EB)),
        IconTint.Blue => (Rgb(0x4DA3FF), Rgb(0x1A6FEB)),
        IconTint.Indigo => (Rgb(0x7D7BFF), Rgb(0x4F4BD9)),
        IconTint.Purple => (Rgb(0xC77DFF), Rgb(0x9B45E0)),
        IconTint.Pink => (Rgb(0xFF6F9C), Rgb(0xE83E72)),
        IconTint.Brown => (Rgb(0xC9A27E), Rgb(0x9C7552)),
        _ => (Rgb(0xA3A3A8), Rgb(0x75757A)),
    };

    private static Color Rgb(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
