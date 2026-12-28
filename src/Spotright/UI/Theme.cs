using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Spotright.Launcher;
using Windows.UI;

namespace Spotright.UI;

/// <summary>
/// The single design-token source, ported from Tinycast's Theme.swift. Dark is the design; Light
/// is the same ramp with the ink inverted. Surfaces carry no grays: ink sits at fixed alpha stops.
/// </summary>
public sealed class Theme
{
    public static class Spacing
    {
        public const double Xxs = 2, Xs = 4, Sm = 6, Md = 8, Lg = 10, Xl = 12, Xxl = 20;
        public const double SectionSpacing = 10, SectionHeaderBottom = 4;
    }

    public static class Radius
    {
        public const double Row = 10, MenuPanel = 16, MenuRow = 10, BarControl = 8, KeyCap = 6, Menu = 6, Card = 10;
    }

    public static class Size
    {
        public const double PanelWidth = 750, PanelHeight = 475, HeaderHeight = 56, BottomBarHeight = 52;
        public const double ResultRowIcon = 26, KeyCap = 18, MenuButton = 36, BarButtonHeight = 28;
        public const double ListColumnWidth = 290, MenuWidth = 306, MenuRowHeight = 34;
        /// <summary>The expanded panel's centre sits this fraction of the screen above centre.</summary>
        public const double PanelRaiseFraction = 0.08;
    }

    public static class Typography
    {
        public const double SearchField = 20, RowTitle = 14, RowTrailing = 13, SectionHeader = 12, KeyCap = 11, Bar = 13;
    }

    public static class Fade
    {
        /// <summary>Rows soften as they near a floating bar and floor here mid-scroll.</summary>
        public const double TopFloor = 0.15, BottomFloor = 0.25;
        public const double TopBand = Size.HeaderHeight + 32, BottomBand = Size.BottomBarHeight + 28;
    }

    public bool IsDark { get; }

    private Theme(bool isDark) => IsDark = isDark;

    public static Theme Dark { get; } = new(true);
    public static Theme Light { get; } = new(false);
    public static Theme For(ElementTheme theme) => theme == ElementTheme.Light ? Light : Dark;

    private SolidColorBrush Ramp(double dark, double light) =>
        IsDark ? Ink(255, dark) : Ink(0, light);

    private static SolidColorBrush Ink(byte value, double alpha) =>
        new(Color.FromArgb((byte)Math.Round(alpha * 255), value, value, value));

    public Color PanelScrim => IsDark ? Color.FromArgb(102, 0, 0, 0) : Color.FromArgb(140, 255, 255, 255);
    public Brush Selection => Ramp(0.10, 0.09);
    public Brush RowHover => Ramp(0.05, 0.045);
    public Brush MenuHover => Ramp(0.10, 0.09);
    public Brush Separator => Ramp(0.10, 0.12);
    public Brush ControlSurface => Ramp(0.10, 0.08);
    public Brush Border => Ramp(0.20, 0.18);
    public Brush TextPrimary => Ramp(1.0, 1.0);
    public Brush TextSecondary => Ramp(0.60, 0.60);
    public Brush TextTertiary => Ramp(0.40, 0.42);
    public Brush MenuSymbol => Ramp(0.70, 0.70);
    public Brush IconPlaceholder => Ramp(0.06, 0.06);
    public Brush CardFill => Ramp(0.05, 0.04);
    public Brush CardStroke => Ramp(0.10, 0.10);
    public Brush Destructive { get; } = new SolidColorBrush(Color.FromArgb(255, 255, 69, 58));
    public static Brush Transparent { get; } = new SolidColorBrush(Colors.Transparent);

    /// <summary>Floating controls are glass: the in-app acrylic blurs the rows passing beneath.</summary>
    public Brush Glass => new Microsoft.UI.Xaml.Media.AcrylicBrush
    {
        TintColor = IsDark ? Color.FromArgb(255, 40, 40, 40) : Color.FromArgb(255, 250, 250, 250),
        TintOpacity = IsDark ? 0.55 : 0.6,
        TintLuminosityOpacity = IsDark ? 0.35 : 0.85,
        FallbackColor = IsDark ? Color.FromArgb(235, 40, 40, 40) : Color.FromArgb(240, 250, 250, 250),
    };

    /// <summary>The icon pack's tile grounds: fixed in both appearances, the white glyph carries contrast.</summary>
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
