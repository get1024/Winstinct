using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Path = System.IO.Path;

namespace Winstinct.UI;

/// <summary>
/// Shared Avalonia 12 extended-chrome configuration, window theming, icon loading, badges, and
/// offscreen preview capture for all Winstinct sub-windows.
/// </summary>
internal static class SubWindowChrome
{
    /// <summary>
    /// Standard Windows 11 top-right caption buttons (3 × 45 DIP = 135 DIP total) without
    /// Avalonia's drawn top-left title text overlay.
    /// </summary>
    public const TitleBarDecorations CaptionButtonsOnly =
        TitleBarDecorations.MinimizeButton |
        TitleBarDecorations.MaximizeButton |
        TitleBarDecorations.CloseButton;

    /// <summary>Minimum right margin (DIPs) clearing the 3 top-right Windows caption buttons.</summary>
    public const double CaptionButtonsRightMargin = 138;

    private static readonly Lazy<Bitmap?> CachedAppLogo = new(() =>
    {
        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.png");
        return File.Exists(pngPath) ? new Bitmap(pngPath) : null;
    });

    public static Bitmap? AppLogoBitmap => CachedAppLogo.Value;

    public static void ApplyWindowIcon(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) window.Icon = new WindowIcon(icoPath);
    }

    public static ThemeVariant ToThemeVariant(ThemeMode mode) => mode switch
    {
        ThemeMode.Dark => ThemeVariant.Dark,
        ThemeMode.Light => ThemeVariant.Light,
        _ => ThemeVariant.Default,
    };

    public static PaletteTheme ResolveWindowTheme(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.RequestedThemeVariant == ThemeVariant.Dark) return PaletteTheme.Dark;
        if (window.RequestedThemeVariant == ThemeVariant.Light) return PaletteTheme.Light;
        return PaletteTheme.For(window.ActualThemeVariant);
    }

    public static IBrush WindowCanvas(PaletteTheme theme) => theme.IsDark
        ? new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(248, 17, 21, 31), 0),
                new GradientStop(Color.FromArgb(248, 13, 16, 25), 0.55),
                new GradientStop(Color.FromArgb(248, 16, 20, 32), 1),
            },
        }
        : new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(250, 243, 247, 253), 0),
                new GradientStop(Color.FromArgb(250, 236, 241, 250), 0.55),
                new GradientStop(Color.FromArgb(250, 241, 245, 252), 1),
            },
        };

    public static async Task CapturePreviewPngAsync(Window window, Control captureTarget, string path, int settleDelayMs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        try
        {
            window.Show();
            await Task.Delay(settleDelayMs);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            var scale = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
            var dipW = captureTarget.Bounds.Width > 0 ? captureTarget.Bounds.Width : window.Width;
            var dipH = captureTarget.Bounds.Height > 0 ? captureTarget.Bounds.Height : window.Height;
            var pxW = Math.Max(1, (int)Math.Round(dipW * scale));
            var pxH = Math.Max(1, (int)Math.Round(dipH * scale));

            using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
            rtb.Render(captureTarget);

            using var stream = File.Create(path);
            rtb.Save(stream, new PngBitmapEncoderOptions());
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Enables extended client-area decorations on a sub-window, aligns the system titlebar height
    /// hint with its custom drag strip, and hides Avalonia 12's drawn top-left title text.
    /// </summary>
    public static void Configure(Window window, double titleBarHeight = 34)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = Math.Max(34, titleBarHeight);
        WindowDrawnDecorations.SetTitleBarDecorations(window, CaptionButtonsOnly);
    }

    /// <summary>
    /// Marks a custom non-interactive top drag strip as a native title bar (<c>HTCAPTION</c>)
    /// so Windows 11 drag, Aero Snap, double-click maximize/restore, and right-click system menu work seamlessly.
    /// </summary>
    public static void MarkDragTitleBar(Visual titleBar)
    {
        ArgumentNullException.ThrowIfNull(titleBar);
        WindowDecorationProperties.SetElementRole(titleBar, WindowDecorationsElementRole.TitleBar);
    }

    /// <summary>Creates a rounded gradient icon badge using the cached tile brush.</summary>
    public static Border CreateIconBadge(string glyph, IconTint tint, double size = 24) =>
        new()
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Round(size * 0.27, 1)),
            VerticalAlignment = VerticalAlignment.Center,
            Background = PaletteTheme.TileBrush(tint),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = PaletteTheme.GlyphFont,
                FontSize = Math.Round(size * 0.54, 1),
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

    /// <summary>Creates a crisp mini rounded gradient icon badge for sub-window top-left title strips.</summary>
    public static Border CreateMiniBadge(string glyph, IconTint tint, double size = 18) =>
        CreateIconBadge(glyph, tint, size);

    /// <summary>Creates a compact tinted status pill used in sub-windows and palette screens.</summary>
    public static Border StatusPill(string text, IBrush color, PaletteTheme theme)
    {
        var tintColor = color is ISolidColorBrush sb ? sb.Color : Colors.Gray;
        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2),
            Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)42 : (byte)28, tintColor.R, tintColor.G, tintColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(115, tintColor.R, tintColor.G, tintColor.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = color,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }
}
