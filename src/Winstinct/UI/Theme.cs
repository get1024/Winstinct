using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Winstinct.Launcher;

namespace Winstinct.UI;

/// <summary>
/// Central design tokens for Winstinct's Liquid Glass palette in both Dark and Light appearances.
/// Synced verbatim to Tinycast's <c>Theme.swift</c>: frozen neutral alpha-ramped Dark baseline,
/// inverted ink Light branch, exact spacing/radius/size scales, and zero artificial gray/blue chrome.
/// </summary>
public sealed class PaletteTheme
{
    public static class Spacing
    {
        public const double Xxs = 2, Xs = 4, Sm = 6, Md = 8, Lg = 10, Xl = 12, DialogInset = 18, Xxl = 20, Xxxl = 28;
        public const double SectionSpacing = 12, SectionHeaderBottom = 4, EmojiSectionSpacing = 14, ChatLine = 4;
    }

    public static class Radius
    {
        public const double Panel = 26, Row = 10, FormField = 10, EmojiCell = 12;
        public const double Menu = 6, MenuRow = 10, BarControl = 8, MenuPanel = 16;
        public const double DialogSymbol = 16, Dialog = 20, Thumbnail = 6, Glyph = 2, AttachmentChip = 8;
        public const double Card = 10, CodeBlock = 14, RoomCard = 16, KeyCap = 6, RecorderKeyCap = 4;
    }

    public static class Size
    {
        public const double PanelWidth = 750, PanelHeight = 475;
        public const double HeaderContentHeight = 36, HeaderPadding = 10, HeaderHeight = 56, CompactHeight = 56;
        public const double WidgetRowHeight = 64, BottomBarHeight = 52, ShadowGutter = 28;
        public const double TextAreaUnit = 44, BarButtonHeight = 28;
        public const double RowIcon = 24, ResultRowIcon = 26, HeaderIconSlot = 22;
        public const double KeyCap = 18, RecorderKeyCap = 16, CompactKeyCap = 15, HeroKeyCap = 22;
        public const double MenuButton = 36;
        public const double ListColumnWidth = 290, ClipboardListWidth = 290;
        public const double EmojiGridInset = 16, EmojiCell = 56;
        public const double MenuWidth = 276, ActionMenuWidth = 320;
        public const double ClipboardFilterMenuWidth = 200, FileSearchFilterMenuWidth = 200;
        public const double EmojiCategoryMenuWidth = 220, FormMenuMinimumWidth = 200;
        public const double MenuIcon = 20, MenuRowHeight = MenuIcon + Spacing.Md * 2; // 36
        public const double MenuRowSpacing = 1, MenuSectionHeader = 16, MenuVisibleRows = 5.5;
        public const double MenuRowsMaxHeight = 204; // round(5.5 * (36 + 1))
        public const double FormFieldFocusStroke = 2, Hairline = 1;
        public const double DialogCompactWidth = 290, DialogWidth = 420, DialogButtonHeight = 34;
        public const double DialogSymbol = 28, DialogSymbolContainer = 52, DialogIcon = 32;
        public const double HudWidth = 200, HudHeight = 100, HudMaxWidth = 420, HudEdgeOffset = 48;
        public const double VolumeTrackHeight = 6, VolumeReadout = 38;
        public const double SettingsSidebar = 232, SettingsControlHeight = 28;
        public const double AiChatReadingWidth = 960, AiChatComposerControl = 28;
        /// <summary>The expanded panel's centre sits this fraction of the screen above centre.</summary>
        public const double PanelRaiseFraction = 0.08;
    }

    public static class Typography
    {
        public const double SearchField = 20, HeaderIcon = 18, RowTitle = 14, RowTrailing = 13;
        public const double SectionHeader = 12, PanelTitle = 15, KeyCap = 11, CompactKeyCap = 10, HeroKeyCap = 14;
        public const double Bar = 13, Disclosure = 10, MenuRow = 13.5, MenuSymbol = 14;
    }

    public static class Fade
    {
        /// <summary>Tinycast EdgeDissolve floors &amp; bands: 0.15 top, 0.25 bottom; overshoot 32px top, 28px bottom.</summary>
        public const double TopFloor = 0.15, BottomFloor = 0.25;
        public const double TopBand = Size.HeaderHeight + 32, BottomBand = Size.BottomBarHeight + 28;
    }

    /// <summary>Adaptive code syntax highlighting palette (Tinycast <c>Theme.Colors.Syntax</c>).</summary>
    public sealed class SyntaxPalette
    {
        public IBrush Keyword { get; }
        public IBrush String { get; }
        public IBrush Number { get; }
        public IBrush Comment { get; }
        public IBrush Type { get; }
        public IBrush Function { get; }
        public IBrush Constant { get; }
        public IBrush Attribute { get; }
        public IBrush Property { get; }
        public IBrush Inserted { get; }
        public IBrush Deleted { get; }

        internal SyntaxPalette(bool isDark, bool onGlass)
        {
            IBrush Pair(uint dark, uint light) => new SolidColorBrush(Rgb(isDark ? dark : light));
            Keyword = Pair(0xFC5FA3, 0xAD3DA4);
            String = Pair(0xFC6A5D, 0xD12F1B);
            Number = Pair(0xD0BF69, 0x272AD8);
            Comment = Pair(0x7F8C98, 0x5D6C79);
            Type = Pair(0x5DD8FF, 0x1F7A85);
            Function = Pair(0x67B7A4, 0x2B6A72);
            Constant = onGlass ? Pair(0xF7F1FF, 0x300956) : Pair(0xD0A8FF, 0x6C36A9);
            Attribute = Pair(0xFD8F3F, 0x78492A);
            Property = Pair(0x6BBCDD, 0x0F68A0);
            Inserted = onGlass ? Pair(0xACFFC3, 0x003719) : Pair(0x67D97E, 0x1F7F3A);
            Deleted = onGlass ? Pair(0xFFD5CE, 0x570916) : Pair(0xFC6A5D, 0xC0301F);
        }
    }

    public static FontFamily GlyphFont { get; } = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static FontFamily MonoFont { get; } = new("Cascadia Mono, Consolas");

    public bool IsDark { get; }

    public static PaletteTheme Dark { get; } = new(true);
    public static PaletteTheme Light { get; } = new(false);
    public static PaletteTheme For(ThemeVariant? variant) => variant == ThemeVariant.Light ? Light : Dark;

    // Keep small labels, markdown and diff tokens legible on the changing
    // desktop without adding opaque backing plates beneath the text.
    private static readonly PaletteTheme DarkGlass = new(true, onGlass: true);
    private static readonly PaletteTheme LightGlass = new(false, onGlass: true);
    internal PaletteTheme OnGlass => IsDark ? DarkGlass : LightGlass;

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

    private PaletteTheme(bool isDark, bool onGlass = false)
    {
        IsDark = isDark;
        IBrush Ramp(double dark, double light) => isDark ? Ink(255, dark) : Ink(0, light);

        // Exact Tinycast Theme.Colors neutral scrim & alpha ramp (NO gradients, NO shiny outlines).
        PanelScrim = isDark ? Ink(0, 0.40) : Ink(255, 0.55);
        DialogDimming = Ink(0, 0.34);

        Selection = Ramp(0.10, 0.09);
        RowHover = Ramp(0.05, 0.045);
        MenuHover = Ramp(0.10, 0.09);
        MenuSelectionStroke = Transparent;
        Separator = Ramp(0.10, 0.12);

        ControlSurface = Ramp(0.10, 0.08);
        ControlHover = Ramp(0.16, 0.14);
        ControlPressed = Ramp(0.24, 0.20);
        Border = Ramp(0.20, 0.18);
        SelectionStroke = Border; // Kept clean & flat for backward compatibility until callers drop row borders.
        KeyCapFill = ControlSurface;
        KeyCapStroke = Border;

        TextPrimary = Ramp(1.0, 1.0);
        TextSecondary = Ramp(0.60, 0.60);
        TextTertiary = Ramp(0.40, 0.42);
        MenuSymbol = Ramp(0.70, 0.70);
        NoteText = Ramp(0.90, 0.85);
        IconPlaceholder = Ramp(0.06, 0.06);

        CardFill = Ramp(0.05, 0.04);
        CardStroke = Ramp(0.10, 0.10);

        EmojiCell = Ramp(0.045, 0.04);
        EmojiHoverBorder = Ramp(0.42, 0.34);
        EmojiSelectionBorder = Ramp(0.92, 0.72);
        EmojiInnerBorder = isDark ? Ink(0, 0.72) : Ink(255, 0.72);

        ComposerSend = Ramp(0.92, 0.92);
        ComposerSendInk = isDark ? Ink(0, 0.85) : Ink(255, 1.0);
        TerminalSurface = new SolidColorBrush(isDark ? Color.FromRgb(18, 18, 18) : Color.FromRgb(252, 252, 252));

        CodeBlockFill = CardFill;
        InlineCodeInk = Ramp(0.90, 0.90);

        LayoutPreviewGround = isDark ? Ink(0, 0.55) : Ink(0, 0.50);
        LayoutPreviewWindow = isDark ? Ink(255, 0.22) : Ink(255, 0.28);
        LayoutPreviewWindowSelected = isDark ? Ink(255, 0.38) : Ink(255, 0.44);
        LayoutPreviewOuter = CardFill;
        LayoutPreviewOuterStroke = CardStroke;
        LayoutPreviewFrameFill = LayoutPreviewGround;
        LayoutPreviewFrameStroke = Border;

        Accent = new SolidColorBrush(isDark ? Color.FromArgb(255, 77, 163, 255) : Color.FromArgb(255, 0, 122, 255));
        Success = new SolidColorBrush(isDark ? Color.FromArgb(255, 48, 209, 88) : Color.FromArgb(255, 40, 205, 65));
        Warning = new SolidColorBrush(isDark ? Color.FromArgb(255, 255, 159, 10) : Color.FromArgb(255, 255, 149, 0));
        WarningAmber = Warning;
        Destructive = new SolidColorBrush(isDark ? Color.FromArgb(255, 255, 69, 58) : Color.FromArgb(255, 215, 0, 21));

        DangerSurface = new SolidColorBrush(isDark ? Rgba(255, 69, 58, 0.14) : Rgba(215, 0, 21, 0.10));
        DangerBorder = new SolidColorBrush(isDark ? Rgba(255, 69, 58, 0.40) : Rgba(215, 0, 21, 0.34));
        WarningSurface = new SolidColorBrush(isDark ? Rgba(255, 159, 10, 0.14) : Rgba(255, 149, 0, 0.11));
        WarningBorder = new SolidColorBrush(isDark ? Rgba(255, 159, 10, 0.40) : Rgba(255, 149, 0, 0.35));
        SuccessSurface = new SolidColorBrush(isDark ? Rgba(48, 209, 88, 0.14) : Rgba(40, 205, 65, 0.11));
        SuccessBorder = new SolidColorBrush(isDark ? Rgba(48, 209, 88, 0.40) : Rgba(40, 205, 65, 0.35));

        _tintedSurfaces = Enum.GetValues<IconTint>().ToDictionary(t => t, t =>
        {
            var tile = TileFill(t);
            var c = onGlass && isDark ? tile.Bottom : tile.Top;
            return (IBrush)new SolidColorBrush(Rgba(c.R, c.G, c.B, isDark ? 0.15 : 0.11));
        });
        _tintedBorders = Enum.GetValues<IconTint>().ToDictionary(t => t, t =>
        {
            var c = TileFill(t).Top;
            return (IBrush)new SolidColorBrush(Rgba(c.R, c.G, c.B, isDark ? 0.40 : 0.34));
        });

        Syntax = new SyntaxPalette(isDark, onGlass);
        if (onGlass)
        {
            TextSecondary = Ramp(0.98, 0.95);
            TextTertiary = Ramp(0.96, 0.92);
            InlineCodeInk = TextPrimary;
            CardFill = isDark ? Ink(0, 0.08) : Ink(255, 0.12);
            byte control = isDark ? (byte)96 : (byte)156;
            ControlSurface = Ink(control, 0.15);
            ControlHover = Ink(control, 0.32);
            ControlPressed = Ink(control, 0.46);
            Accent = new SolidColorBrush(Rgb(isDark ? 0xE1F4FFu : 0x002458u));
            Success = Syntax.Inserted;
            Destructive = Syntax.Deleted;
            SuccessSurface = new SolidColorBrush(isDark ? Rgba(0, 78, 32, 0.30) : Rgba(99, 250, 156, 0.26));
            DangerSurface = new SolidColorBrush(isDark ? Rgba(119, 6, 24, 0.30) : Rgba(255, 148, 161, 0.28));
        }
    }

    private readonly Dictionary<IconTint, IBrush> _tintedSurfaces;
    private readonly Dictionary<IconTint, IBrush> _tintedBorders;

    /// <summary>Subtle translucent tinted chip/banner fill derived from an <see cref="IconTint"/>.</summary>
    public IBrush TintedSurface(IconTint tint) =>
        _tintedSurfaces.TryGetValue(tint, out var b) ? b : _tintedSurfaces[IconTint.Gray];

    /// <summary>Subtle tinted 1px stroke derived from an <see cref="IconTint"/>.</summary>
    public IBrush TintedBorder(IconTint tint) =>
        _tintedBorders.TryGetValue(tint, out var b) ? b : _tintedBorders[IconTint.Gray];

    public IBrush PanelScrim { get; }
    public IBrush DialogDimming { get; }
    /// <summary>Clean flat alpha selection fill (white 0.10 dark / black 0.09 light — zero outline).</summary>
    public IBrush Selection { get; }
    /// <summary>Subtle neutral stroke kept for backward-compatibility with legacy callers.</summary>
    public IBrush SelectionStroke { get; }
    public IBrush RowHover { get; }
    public IBrush MenuHover { get; }
    public IBrush MenuSelectionStroke { get; }
    public IBrush Separator { get; }
    public IBrush ControlSurface { get; }
    public IBrush ControlHover { get; }
    public IBrush ControlPressed { get; }
    public IBrush Border { get; }
    public IBrush KeyCapFill { get; }
    public IBrush KeyCapStroke { get; }
    public IBrush TextPrimary { get; }
    public IBrush TextSecondary { get; }
    public IBrush TextTertiary { get; }
    public IBrush MenuSymbol { get; }
    public IBrush NoteText { get; }
    public IBrush IconPlaceholder { get; }
    public IBrush CardFill { get; }
    public IBrush CardStroke { get; }
    public IBrush EmojiCell { get; }
    public IBrush EmojiHoverBorder { get; }
    public IBrush EmojiSelectionBorder { get; }
    public IBrush EmojiInnerBorder { get; }
    public IBrush ComposerSend { get; }
    public IBrush ComposerSendInk { get; }
    public IBrush TerminalSurface { get; }
    public IBrush CodeBlockFill { get; }
    public IBrush InlineCodeInk { get; }
    public IBrush LayoutPreviewGround { get; }
    public IBrush LayoutPreviewWindow { get; }
    public IBrush LayoutPreviewWindowSelected { get; }
    public IBrush LayoutPreviewOuter { get; }
    public IBrush LayoutPreviewOuterStroke { get; }
    public IBrush LayoutPreviewFrameFill { get; }
    public IBrush LayoutPreviewFrameStroke { get; }
    public IBrush Accent { get; }
    public IBrush Success { get; }
    public IBrush Warning { get; }
    public IBrush WarningAmber { get; }
    public IBrush Destructive { get; }
    public IBrush DangerSurface { get; }
    public IBrush DangerBorder { get; }
    public IBrush WarningSurface { get; }
    public IBrush WarningBorder { get; }
    public IBrush SuccessSurface { get; }
    public IBrush SuccessBorder { get; }
    public SyntaxPalette Syntax { get; }

    public static IBrush Brand { get; } = new SolidColorBrush(Rgb(0x863BFF));
    public static IBrush BrandHighlight { get; } = new SolidColorBrush(Rgb(0xDEC9FF));
    public static IBrush Transparent { get; } = Brushes.Transparent;

    /// <summary>Faint white top edge-light stroke matching Tinycast <c>Theme.IconTile.edgeLight</c> (0.26 → 0.03).</summary>
    public static IBrush TileEdgeLight { get; } = Linear(
        new Point(0.5, 0),
        new Point(0.5, 1),
        (0.0, Rgba(255, 255, 255, 0.26)),
        (0.6, Rgba(255, 255, 255, 0.03)),
        (1.0, Rgba(255, 255, 255, 0.0)));

    private static readonly Dictionary<IconTint, IBrush> TileBrushes = Enum.GetValues<IconTint>()
        .ToDictionary(tint => tint, tint =>
        {
            var (top, bottom) = TileFill(tint);
            return (IBrush)Linear(new Point(0.5, 0), new Point(0.5, 1), (0.0, top), (1.0, bottom));
        });

    /// <summary>Cached top-to-bottom gradient brush for a command tile tint.</summary>
    public static IBrush TileBrush(IconTint tint) =>
        TileBrushes.TryGetValue(tint, out var brush) ? brush : TileBrushes[IconTint.Gray];

    // Unlike icons, action tiles carry small white text. Bound the weighted
    // channel RMS to leave headroom for the 14% white hover highlight.
    internal static IBrush ActionBrush(IconTint tint)
    {
        var color = TileFill(tint).Bottom;
        var rms = Math.Sqrt(0.2126 * color.R * color.R + 0.7152 * color.G * color.G + 0.0722 * color.B * color.B);
        var scale = Math.Min(1, 89 / rms);
        Color Shade(double s) => Color.FromRgb((byte)(color.R * s), (byte)(color.G * s), (byte)(color.B * s));
        return Linear(new Point(0, 0), new Point(0, 1), (0, Shade(scale)), (1, Shade(scale * 0.8)));
    }

    /// <summary>Command tile grounds synced verbatim to Tinycast <c>Theme.IconTile.fill</c>.</summary>
    public static (Color Top, Color Bottom) TileFill(IconTint tint) => tint switch
    {
        IconTint.Red => (Rgb(0xFF6A60), Rgb(0xEE3B31)),
        IconTint.Orange => (Rgb(0xFFAD42), Rgb(0xFF8600)),
        IconTint.Yellow => (Rgb(0xFFD43B), Rgb(0xF5AB00)),
        IconTint.Green => (Rgb(0x5FDD70), Rgb(0x2DBB49)),
        IconTint.Mint => (Rgb(0x56D6C4), Rgb(0x12B2A0)),
        IconTint.Teal => (Rgb(0x54D0D6), Rgb(0x16A5B8)),
        IconTint.Cyan => (Rgb(0x5CC8F7), Rgb(0x1B9BE0)),
        IconTint.Blue => (Rgb(0x4AA3FF), Rgb(0x0B6BF5)),
        IconTint.Indigo => (Rgb(0x8583FF), Rgb(0x5451E0)),
        IconTint.Purple => (Rgb(0xC96BF7), Rgb(0xA235DB)),
        IconTint.Pink => (Rgb(0xFF6B87), Rgb(0xF52E57)),
        IconTint.Brown => (Rgb(0xC2A07A), Rgb(0x96744F)),
        _ => (Rgb(0xA9A9AF), Rgb(0x77777D)),
    };

    private static Color Rgb(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
