using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.Threading;
using SkiaSharp;
using Spotright.Launcher;
using Spotright.Native;
using Spotright.UI;
using Spotright.UI.LiquidGlass;

namespace Spotright.Features.Hud;

/// <summary>
/// Borderless, transparent, always-on-top, click-through Liquid Glass HUD capsule anchored near
/// the bottom center of the cursor monitor. Displays crisp system action status and volume/mic
/// feedback without ever stealing keyboard focus or window activation.
/// </summary>
public sealed partial class LiquidGlassHudWindow : Window
{
    private const double CapsuleWidth = 236;
    private const double CapsuleHeight = 66;
    private const double CapsuleRadius = 22;
    private const double ShadowGutter = 20;
    private const double BottomMarginDip = 76;
    private const double ProgressTrackWidth = 152;
    private const double ProgressBarHeight = 7;

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;

    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly DispatcherTimer _hideTimer;
    private readonly Border _outerRoot;
    private readonly HudGlassBackdrop _glassBackdrop;
    private readonly Border _iconWell;
    private readonly TextBlock _iconGlyph;

    // Status mode controls
    private readonly StackPanel _statusStack;
    private readonly TextBlock _statusTitle;
    private readonly TextBlock _statusSubtitle;

    // Volume mode controls
    private readonly StackPanel _volumeStack;
    private readonly TextBlock _volumeLabel;
    private readonly TextBlock _volumeReadout;
    private readonly Border _progressTrack;
    private readonly Border _progressFill;

    private bool _isShown;
    private bool _isShuttingDown;
    private bool _stylesApplied;

    /// <summary>Root visual captured by <see cref="HudFeature.RenderVolumePreviewPngAsync"/>.</summary>
    internal Control CaptureRoot => _outerRoot;

    public LiquidGlassHudWindow()
    {
        Title = "Spotright HUD";
        Width = CapsuleWidth + ShadowGutter * 2;
        Height = CapsuleHeight + ShadowGutter * 2;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        ExtendClientAreaToDecorationsHint = true;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        TransparencyBackgroundFallback = Brushes.Transparent;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;

        _glassBackdrop = new HudGlassBackdrop
        {
            Width = CapsuleWidth,
            Height = CapsuleHeight,
            CornerRadiusValue = CapsuleRadius,
            IsHitTestVisible = false,
        };

        _iconGlyph = new TextBlock
        {
            FontFamily = GlyphFont,
            FontSize = 17,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _iconWell = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _iconGlyph,
        };

        // Status layout
        _statusTitle = new TextBlock
        {
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _statusSubtitle = new TextBlock
        {
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsVisible = false,
        };
        _statusStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _statusTitle, _statusSubtitle },
        };

        // Volume layout
        _volumeLabel = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _volumeReadout = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var volumeHeader = new Grid { ColumnSpacing = 8 };
        volumeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        volumeHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        volumeHeader.Children.Add(_volumeLabel);
        Grid.SetColumn(_volumeReadout, 1);
        volumeHeader.Children.Add(_volumeReadout);

        _progressFill = new Border
        {
            Height = ProgressBarHeight,
            CornerRadius = new CornerRadius(ProgressBarHeight * 0.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _progressTrack = new Border
        {
            Width = ProgressTrackWidth,
            Height = ProgressBarHeight,
            CornerRadius = new CornerRadius(ProgressBarHeight * 0.5),
            BorderThickness = new Thickness(0.75),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = _progressFill,
        };

        _volumeStack = new StackPanel
        {
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Children = { volumeHeader, _progressTrack },
        };

        var rightHost = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _statusStack, _volumeStack },
        };

        var contentGrid = new Grid
        {
            Margin = new Thickness(14, 10, 16, 10),
            ColumnSpacing = 12,
        };
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        contentGrid.Children.Add(_iconWell);
        Grid.SetColumn(rightHost, 1);
        contentGrid.Children.Add(rightHost);

        var capsuleLayer = new Grid
        {
            Width = CapsuleWidth,
            Height = CapsuleHeight,
            ClipToBounds = false,
            Children = { _glassBackdrop, contentGrid },
        };

        _outerRoot = new Border
        {
            Width = CapsuleWidth + ShadowGutter * 2,
            Height = CapsuleHeight + ShadowGutter * 2,
            Padding = new Thickness(ShadowGutter),
            Background = Brushes.Transparent,
            ClipToBounds = false,
            Child = capsuleLayer,
        };

        Content = _outerRoot;

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            _isShown = false;
            Hide();
        };

        Closing += (_, e) =>
        {
            if (_isShuttingDown) return;
            e.Cancel = true;
            _hideTimer.Stop();
            _isShown = false;
            Hide();
        };
    }

    public void ShowStatus(string glyph, string title, string? subtitle, PaletteTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ApplyStatusState(glyph, title, subtitle, theme);
        PresentAndRestartTimer();
    }

    public void ShowVolume(double level, bool isMuted, bool isMic, PaletteTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ApplyVolumeState(level, isMuted, isMic, theme);
        PresentAndRestartTimer();
    }

    internal void ApplyStatusState(string glyph, string title, string? subtitle, PaletteTheme theme)
    {
        ApplyChromeTheme(theme, mutedAccent: false);
        _iconGlyph.Text = string.IsNullOrWhiteSpace(glyph) ? "\uE73E" : glyph;

        _statusTitle.Text = title;
        var hasSub = !string.IsNullOrWhiteSpace(subtitle);
        _statusSubtitle.Text = subtitle ?? "";
        _statusSubtitle.IsVisible = hasSub;

        _statusStack.IsVisible = true;
        _volumeStack.IsVisible = false;
    }

    internal void ApplyVolumeState(double level, bool isMuted, bool isMic, PaletteTheme theme)
    {
        var clamped = Math.Clamp(level, 0.0, 1.0);
        var pct = (int)Math.Round(clamped * 100);
        var mutedVisual = isMuted || (!isMic && pct == 0);

        ApplyChromeTheme(theme, mutedAccent: mutedVisual);

        _iconGlyph.Text = isMic
            ? (isMuted ? "\uF781" : "\uE720")
            : mutedVisual
                ? "\uE74F"
                : pct < 34
                    ? "\uE993"
                    : pct < 67
                        ? "\uE994"
                        : "\uE995";

        _volumeLabel.Text = isMic ? L.T("Microphone", "麦克风") : L.T("Volume", "音量");
        _volumeReadout.Text = isMuted
            ? L.T("Muted", "已静音")
            : isMic
                ? L.T("Active", "已开启")
                : $"{pct}%";

        var fillRatio = isMuted ? 0.0 : isMic ? 1.0 : clamped;
        _progressFill.Width = Math.Round(ProgressTrackWidth * fillRatio, 1);

        _statusStack.IsVisible = false;
        _volumeStack.IsVisible = true;
    }

    public void Shutdown()
    {
        _isShuttingDown = true;
        _hideTimer.Stop();
        _isShown = false;
        Close();
    }

    private void ApplyChromeTheme(PaletteTheme theme, bool mutedAccent)
    {
        RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        _glassBackdrop.IsDark = theme.IsDark;

        _iconWell.Background = mutedAccent
            ? new SolidColorBrush(theme.IsDark ? Color.FromArgb(46, 255, 69, 58) : Color.FromArgb(30, 239, 68, 68))
            : theme.IsDark
                ? new SolidColorBrush(Color.FromArgb(30, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(148, 255, 255, 255));
        _iconWell.BorderBrush = mutedAccent
            ? new SolidColorBrush(Color.FromArgb(128, 255, 69, 58))
            : theme.CardStroke;
        _iconGlyph.Foreground = mutedAccent ? theme.Destructive : theme.TextPrimary;

        _statusTitle.Foreground = theme.TextPrimary;
        _statusSubtitle.Foreground = theme.TextSecondary;
        _volumeLabel.Foreground = theme.TextPrimary;
        _volumeReadout.Foreground = mutedAccent ? theme.Destructive : theme.TextSecondary;

        _progressTrack.Background = theme.IsDark
            ? new SolidColorBrush(Color.FromArgb(38, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(30, 15, 23, 42));
        _progressTrack.BorderBrush = theme.IsDark
            ? new SolidColorBrush(Color.FromArgb(42, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(26, 15, 23, 42));

        _progressFill.Background = mutedAccent
            ? theme.Destructive
            : theme.IsDark
                ? new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(245, 212, 234, 255), 0),
                        new GradientStop(Color.FromArgb(255, 255, 255, 255), 1),
                    },
                }
                : new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(255, 26, 111, 235), 0),
                        new GradientStop(Color.FromArgb(255, 77, 163, 255), 1),
                    },
                };
    }

    private void PresentAndRestartTimer()
    {
        var (winX, winY, winPxW, winPxH) = ResolveCursorMonitorFrame();
        Position = new PixelPoint(winX, winY);

        if (!_isShown)
        {
            ShowActivated = false;
            Show();
            EnsureNativeStyles();
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd != IntPtr.Zero)
            {
                Win32.SetWindowPos(
                    hwnd,
                    Win32.HWND_TOPMOST,
                    winX,
                    winY,
                    winPxW,
                    winPxH,
                    Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
                Win32.ShowWindow(hwnd, Win32.SW_SHOWNOACTIVATE);
            }
            _isShown = true;
        }
        else
        {
            EnsureNativeStyles();
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd != IntPtr.Zero)
            {
                Win32.SetWindowPos(
                    hwnd,
                    Win32.HWND_TOPMOST,
                    winX,
                    winY,
                    winPxW,
                    winPxH,
                    Win32.SWP_NOACTIVATE);
            }
        }

        _glassBackdrop.InvalidateVisual();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    internal void EnsureNativeStyles()
    {
        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return;

        if (!_stylesApplied)
        {
            var noRound = Win32.DWMWCP_DONOTROUND;
            Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, sizeof(int));
            _stylesApplied = true;
        }

        var exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        var desired = exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate;
        if (desired != exStyle)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(desired));
        }
    }

    private static (int X, int Y, int WidthPx, int HeightPx) ResolveCursorMonitorFrame()
    {
        Win32.GetCursorPos(out var cursor);
        var monitor = Win32.MonitorFromPoint(cursor, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        Win32.GetMonitorInfo(monitor, ref info);
        var work = info.rcWork;
        var resolvedDpi = Win32.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi : 96u;
        var scale = resolvedDpi / 96.0;

        var winPxW = (int)Math.Round((CapsuleWidth + ShadowGutter * 2) * scale);
        var winPxH = (int)Math.Round((CapsuleHeight + ShadowGutter * 2) * scale);
        var capsulePxH = (int)Math.Round(CapsuleHeight * scale);
        var gutterPx = (int)Math.Round(ShadowGutter * scale);
        var bottomMarginPx = (int)Math.Round(BottomMarginDip * scale);

        var x = work.Left + (work.Width - winPxW) / 2;
        var y = work.Bottom - bottomMarginPx - capsulePxH - gutterPx;
        y = Math.Max(work.Top, y);

        return (x, y, winPxW, winPxH);
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    /// <summary>
    /// Custom Skia optical glass capsule renderer using the exact 22px G² continuous squircle
    /// geometry, multi-layered ambient + contact drop shadows, frosted optical fill, and Fresnel rim.
    /// </summary>
    private sealed class HudGlassBackdrop : Control
    {
        public static readonly StyledProperty<bool> IsDarkProperty =
            AvaloniaProperty.Register<HudGlassBackdrop, bool>(nameof(IsDark), true);

        public static readonly StyledProperty<double> CornerRadiusValueProperty =
            AvaloniaProperty.Register<HudGlassBackdrop, double>(nameof(CornerRadiusValue), CapsuleRadius);

        static HudGlassBackdrop()
        {
            AffectsRender<HudGlassBackdrop>(IsDarkProperty, CornerRadiusValueProperty);
        }

        public bool IsDark
        {
            get => GetValue(IsDarkProperty);
            set => SetValue(IsDarkProperty, value);
        }

        public double CornerRadiusValue
        {
            get => GetValue(CornerRadiusValueProperty);
            set => SetValue(CornerRadiusValueProperty, value);
        }

        public override void Render(DrawingContext context)
        {
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 1 || h <= 1) return;

            var drawBounds = new Rect(-ShadowGutter, -ShadowGutter, w + ShadowGutter * 2, h + ShadowGutter * 2);
            context.Custom(new CapsuleDrawOp(drawBounds, new SKSize((float)w, (float)h), (float)CornerRadiusValue, IsDark));
        }

        private sealed class CapsuleDrawOp(Rect bounds, SKSize size, float radius, bool isDark) : ICustomDrawOperation
        {
            public Rect Bounds => bounds;
            public void Dispose() { }
            public bool Equals(ICustomDrawOperation? other) => false;
            public bool HitTest(Point p) => false;

            public void Render(ImmediateDrawingContext context)
            {
                var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (leaseFeature is null) return;

                using var lease = leaseFeature.Lease();
                var canvas = lease.SkCanvas;
                var w = size.Width;
                var h = size.Height;
                var r = Math.Min(radius, Math.Min(w, h) * 0.5f);

                using var squircle = LiquidGlassPanel.BuildSquirclePath(w, h, r);

                // 1. Multi-layered soft outer drop shadow inside the transparent gutter.
                canvas.Save();
                canvas.Translate(0, 7.5f);
                using (var ambient = new SKPaint
                {
                    IsAntialias = true,
                    Color = isDark ? new SKColor(0, 0, 0, 128) : new SKColor(15, 24, 48, 56),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 11.5f),
                })
                {
                    canvas.DrawPath(squircle, ambient);
                }
                canvas.Restore();

                canvas.Save();
                canvas.Translate(0, 2.2f);
                using (var contact = new SKPaint
                {
                    IsAntialias = true,
                    Color = isDark ? new SKColor(0, 0, 0, 86) : new SKColor(18, 28, 52, 34),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4.0f),
                })
                {
                    canvas.DrawPath(squircle, contact);
                }
                canvas.Restore();

                // 2. Frosted optical glass body + subtle upper caustic sheen.
                canvas.Save();
                canvas.ClipPath(squircle, SKClipOperation.Intersect, antialias: true);

                var fillColors = isDark
                    ? new[] { new SKColor(32, 39, 56, 224), new SKColor(18, 22, 34, 232), new SKColor(24, 30, 46, 226) }
                    : new[] { new SKColor(252, 254, 255, 238), new SKColor(238, 244, 253, 228), new SKColor(246, 250, 255, 234) };
                using (var bodyShader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0),
                    new SKPoint(w * 0.15f, h),
                    fillColors,
                    [0f, 0.58f, 1f],
                    SKShaderTileMode.Clamp))
                using (var bodyPaint = new SKPaint { IsAntialias = true, Shader = bodyShader })
                {
                    canvas.DrawRect(0, 0, w, h, bodyPaint);
                }

                // Soft upper internal specular sheen for optical lens curvature.
                using (var sheenShader = SKShader.CreateRadialGradient(
                    new SKPoint(w * 0.24f, -h * 0.12f),
                    w * 0.72f,
                    isDark
                        ? [new SKColor(175, 215, 255, 30), new SKColor(175, 215, 255, 0)]
                        : [new SKColor(255, 255, 255, 118), new SKColor(255, 255, 255, 0)],
                    [0f, 1f],
                    SKShaderTileMode.Clamp))
                using (var sheenPaint = new SKPaint { IsAntialias = true, Shader = sheenShader })
                {
                    canvas.DrawRect(0, 0, w, h, sheenPaint);
                }

                // Delicate top-lip highlight line.
                using (var lipShader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0),
                    new SKPoint(0, h * 0.34f),
                    isDark
                        ? [new SKColor(255, 255, 255, 28), new SKColor(255, 255, 255, 0)]
                        : [new SKColor(255, 255, 255, 92), new SKColor(255, 255, 255, 0)],
                    [0f, 1f],
                    SKShaderTileMode.Clamp))
                using (var lipPaint = new SKPaint { IsAntialias = true, Shader = lipShader })
                {
                    canvas.DrawRect(0, 0, w, h * 0.36f, lipPaint);
                }

                canvas.Restore();

                // 3. Directional Fresnel specular rim + subtle contrast hairline.
                using (var rimShader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0),
                    new SKPoint(w, h),
                    isDark
                        ? [new SKColor(255, 255, 255, 112), new SKColor(255, 255, 255, 32), new SKColor(186, 220, 255, 68)]
                        : [new SKColor(255, 255, 255, 248), new SKColor(28, 42, 70, 24), new SKColor(255, 255, 255, 195)],
                    [0f, 0.52f, 1f],
                    SKShaderTileMode.Clamp))
                using (var rimPaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.15f,
                    Shader = rimShader,
                })
                {
                    canvas.DrawPath(squircle, rimPaint);
                }

                using var hairline = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 0.6f,
                    Color = isDark ? new SKColor(0, 0, 0, 74) : new SKColor(20, 32, 58, 22),
                };
                canvas.DrawPath(squircle, hairline);
            }
        }
    }
}
