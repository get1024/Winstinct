using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.Settings;
using Winstinct.UI;
using Winstinct.UI.LiquidGlass;

namespace Winstinct.Features.Settings;

/// <summary>Local studio scene for comparing glass intensities. The settings pane owns persistence.</summary>
internal static class SettingsGlassPreview
{
    public static Border Create(LiquidGlassIntensity intensity, PaletteTheme theme, Action<LiquidGlassIntensity> select)
    {
        var surface = CreateSurface(LiquidGlassVariant.Dialog, 20, intensity, theme.IsDark);
        surface.Margin = new Thickness(22, 18);
        surface.VerticalAlignment = VerticalAlignment.Center;
        surface.Content = new Border
        {
            CornerRadius = surface.EffectiveCornerRadius(),
            ClipToBounds = true,
            Child = new StackPanel
            {
                Children =
                {
                    CreateHeader(theme),
                    new Rectangle { Height = 1, Fill = theme.Separator },
                    CreateFooter(intensity, theme, select),
                },
            },
        };

        return new Border
        {
            Margin = new Thickness(14),
            CornerRadius = new CornerRadius(12),
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new Grid { MinHeight = 136, Children = { CreateBackdrop(theme.IsDark), surface } },
        };
    }

    private static Grid CreateHeader(PaletteTheme theme)
    {
        var title = new TextBlock
        {
            Text = L.T("Winstinct Liquid Glass · 26px G² Squircle", "Winstinct 液态玻璃 · 26px G² 连续超椭圆"),
            FontSize = 14, FontWeight = FontWeight.Medium, Foreground = theme.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        var status = SettingsUiKit.StatusPill(
            theme.IsDark ? L.T("Dark Glass", "深色玻璃") : L.T("Light Glass", "浅色玻璃"),
            SettingsUiKit.AccentBrush(theme), theme);
        Grid.SetColumn(title, 1);
        Grid.SetColumn(status, 2);
        return new Grid
        {
            Margin = new Thickness(16, 12, 14, 10), ColumnSpacing = 10,
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children =
            {
                new TextBlock
                {
                    Text = "\uE721", FontFamily = SettingsUiKit.GlyphFont, FontSize = 15,
                    Foreground = theme.TextSecondary, VerticalAlignment = VerticalAlignment.Center,
                },
                title,
                status,
            },
        };
    }

    private static Grid CreateFooter(LiquidGlassIntensity intensity, PaletteTheme theme, Action<LiquidGlassIntensity> select)
    {
        var switcher = CreateSurface(LiquidGlassVariant.Capsule, 15, intensity, theme.IsDark);
        Grid.SetColumn(switcher, 1);
        var switcherRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Margin = new Thickness(3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var intensityPills = new (LiquidGlassIntensity Mode, string Label)[]
        {
            (LiquidGlassIntensity.Regular, L.T("Regular", "标准")),
            (LiquidGlassIntensity.Subtle, L.T("Subtle", "柔和")),
            (LiquidGlassIntensity.Reduced, L.T("Reduced", "减弱")),
        };
        foreach (var (mode, label) in intensityPills)
        {
            var isSelected = intensity == mode;
            var pill = SubWindowChrome.CreateBarButton(
                new TextBlock
                {
                    Text = label,
                    FontSize = 11.5,
                    FontWeight = isSelected ? FontWeight.SemiBold : FontWeight.Medium,
                    Foreground = isSelected ? theme.TextPrimary : theme.TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                onClick: () => select(mode),
                compact: true,
                selected: isSelected);
            pill.Height = 24;
            pill.MinHeight = 24;
            pill.CornerRadius = new CornerRadius(12);
            pill.Padding = new Thickness(9, 0);
            switcherRow.Children.Add(pill);
        }
        switcher.Content = switcherRow;

        var opticalNote = intensity switch
        {
            LiquidGlassIntensity.Subtle => L.T("Snell 0.55× · Gentle Dispersion · Soft Translucent Frost", "0.55× 折射 · 柔和色散 · 轻透磨砂层次"),
            LiquidGlassIntensity.Reduced => L.T("Snell 0.12× · Zero Dispersion · High-Contrast Frost", "0.12× 折射 · 零色散 · 高对比度磨砂"),
            _ => L.T("Snell 1.0× · Specular Fresnel Rim · Full Translucent Depth", "1.0× 折射 · 菲涅尔高光边 · 完整通透景深"),
        };

        return new Grid
        {
            Margin = new Thickness(16, 8, 10, 9),
            ColumnSpacing = 10,
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                new TextBlock
                {
                    Text = opticalNote,
                    FontSize = 11.5,
                    Foreground = theme.TextSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                switcher,
            },
        };
    }

    private static Grid CreateBackdrop(bool isDark)
    {
        var backdropLayer = new Grid { IsHitTestVisible = false };
        backdropLayer.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(isDark ? Color.FromArgb(204, 18, 22, 36) : Color.FromArgb(212, 232, 240, 252), 0),
                    new GradientStop(isDark ? Color.FromArgb(196, 12, 16, 26) : Color.FromArgb(204, 220, 232, 248), 0.55),
                    new GradientStop(isDark ? Color.FromArgb(204, 20, 18, 34) : Color.FromArgb(212, 240, 232, 248), 1),
                },
            },
        });

        backdropLayer.Children.Add(Glow(300, 180, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(-50, -56, 0, 0),
            isDark ? Color.FromArgb(180, 96, 166, 255) : Color.FromArgb(148, 108, 174, 255),
            isDark ? Color.FromArgb(52, 96, 166, 255) : Color.FromArgb(44, 108, 174, 255)));
        backdropLayer.Children.Add(Glow(280, 170, HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, -44, -48),
            isDark ? Color.FromArgb(168, 158, 118, 255) : Color.FromArgb(142, 174, 134, 255),
            isDark ? Color.FromArgb(46, 158, 118, 255) : Color.FromArgb(40, 174, 134, 255)));
        backdropLayer.Children.Add(Glow(220, 120, HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(24, 0, 0, -34),
            isDark ? Color.FromArgb(142, 74, 212, 232) : Color.FromArgb(124, 88, 206, 236)));

        // Luminous diagonal architectural band crossing beneath the glass bevel to reveal optical refraction.
        backdropLayer.Children.Add(new Border
        {
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(-40, 0, -40, 0),
            CornerRadius = new CornerRadius(12),
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = new RotateTransform(-11),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Colors.Transparent, 0),
                    new GradientStop(isDark ? Color.FromArgb(130, 116, 190, 255) : Color.FromArgb(128, 86, 166, 255), 0.25),
                    new GradientStop(isDark ? Color.FromArgb(150, 206, 158, 255) : Color.FromArgb(128, 178, 136, 255), 0.58),
                    new GradientStop(isDark ? Color.FromArgb(120, 96, 224, 236) : Color.FromArgb(118, 76, 204, 226), 0.85),
                    new GradientStop(Colors.Transparent, 1),
                },
            },
        });
        return backdropLayer;
    }

    private static Ellipse Glow(double width, double height, HorizontalAlignment x, VerticalAlignment y,
        Thickness margin, Color center, Color? middle = null)
    {
        var fill = new RadialGradientBrush();
        fill.GradientStops.Add(new GradientStop(center, 0));
        if (middle is { } color) fill.GradientStops.Add(new GradientStop(color, 0.55));
        fill.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        return new Ellipse
        {
            Width = width, Height = height, HorizontalAlignment = x, VerticalAlignment = y,
            Margin = margin, Fill = fill,
        };
    }

    private static LiquidGlassSurface CreateSurface(
        LiquidGlassVariant variant, double radius, LiquidGlassIntensity intensity, bool isDark)
    {
        var surface = SubWindowChrome.CreateGlassSurface(variant, cornerRadius: radius);
        // An actual property change marks the theme as explicit before attachment.
        surface.IsDark = !isDark;
        surface.IsDark = isDark;
        ApplyPreviewGlassIntensity(surface, intensity, isDark);
        surface.AttachedToVisualTree += (_, _) => ApplyPreviewGlassIntensity(surface, intensity, isDark);
        return surface;
    }

    private static void ApplyPreviewGlassIntensity(
        LiquidGlassSurface surface,
        LiquidGlassIntensity intensity,
        bool isDark)
    {
        var preset = LiquidGlassSurface.ResolvePreset(surface.GlassVariant, isDark);
        var isCapsule = surface.GlassVariant == LiquidGlassVariant.Capsule;
        switch (intensity)
        {
            case LiquidGlassIntensity.Subtle:
                surface.BlurSigma = preset.BlurSigma * 0.92;
                surface.Refraction = preset.Refraction * 0.55;
                surface.Dispersion = preset.Dispersion * 0.50;
                surface.TintAlpha = isCapsule ? (isDark ? 0.10 : 0.22) : (isDark ? 0.44 : 0.58);
                surface.SharpMix = isCapsule ? 0.10 : 0.08;
                surface.RimBoost = 0.88;
                break;
            case LiquidGlassIntensity.Reduced:
                surface.BlurSigma = preset.BlurSigma * 1.25;
                surface.Refraction = preset.Refraction * 0.12;
                surface.Dispersion = 0.0;
                surface.TintAlpha = isCapsule ? (isDark ? 0.16 : 0.34) : (isDark ? 0.68 : 0.78);
                surface.SharpMix = 0.02;
                surface.RimBoost = 0.65;
                break;
            default:
                surface.BlurSigma = preset.BlurSigma * 0.72;
                surface.Refraction = preset.Refraction * 1.40;
                surface.Dispersion = preset.Dispersion * 1.45;
                surface.TintAlpha = isCapsule ? (isDark ? 0.08 : 0.16) : (isDark ? 0.30 : 0.42);
                surface.SharpMix = 0.14;
                surface.RimBoost = 1.15;
                break;
        }
    }
}
