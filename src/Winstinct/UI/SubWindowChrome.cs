using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Launcher;

namespace Winstinct.UI;

/// <summary>
/// Shared Avalonia 12 extended-chrome configuration for Winstinct sub-windows.
/// Suppresses Avalonia's drawn top-left <see cref="WindowDrawnDecorations"/> title overlay so
/// it never paints on top of custom branded title strips, while keeping <see cref="Window.Title"/>
/// intact for the Windows taskbar / Alt+Tab and preserving native top-right caption buttons.
/// </summary>
internal static class SubWindowChrome
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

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

    /// <summary>Creates a crisp mini rounded gradient icon badge for sub-window top-left title strips.</summary>
    public static Border CreateMiniBadge(string glyph, IconTint tint, double size = 18)
    {
        var (top, bottom) = PaletteTheme.TileFill(tint);
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Round(size * 0.28, 1)),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            },
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = GlyphFont,
                FontSize = Math.Round(size * 0.55, 1),
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }
}
