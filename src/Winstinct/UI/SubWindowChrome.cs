using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.Threading;
using SkiaSharp;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.Native;
using Winstinct.UI.LiquidGlass;
using Path = System.IO.Path;

namespace Winstinct.UI;

/// <summary>
/// Lightweight non-interactive Liquid Glass perimeter rim &amp; whisper-soft top caustic sheen overlay
/// placed over titled AcrylicBlur/Mica sub-windows so their chrome shares the palette's specular edge.
/// </summary>
public sealed class SubWindowGlassOverlay : Control
{
    public static readonly StyledProperty<bool> IsDarkProperty =
        AvaloniaProperty.Register<SubWindowGlassOverlay, bool>(nameof(IsDark), true);

    public static readonly StyledProperty<double> CornerRadiusValueProperty =
        AvaloniaProperty.Register<SubWindowGlassOverlay, double>(nameof(CornerRadiusValue), 8.0);

    private bool _hasExplicitIsDark;
    private bool _syncingTheme;

    static SubWindowGlassOverlay()
    {
        AffectsRender<SubWindowGlassOverlay>(IsDarkProperty, CornerRadiusValueProperty);
    }

    public SubWindowGlassOverlay()
    {
        IsHitTestVisible = false;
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

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        SyncTheme();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => SyncTheme();

    private void SyncTheme()
    {
        if (_hasExplicitIsDark) return;
        _syncingTheme = true;
        try
        {
            SetCurrentValue(IsDarkProperty, ActualThemeVariant != ThemeVariant.Light);
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsDarkProperty && !_syncingTheme)
        {
            _hasExplicitIsDark = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 2 || h <= 2) return;
        context.Custom(new OverlayDrawOp(new Rect(0, 0, w, h), (float)w, (float)h, (float)CornerRadiusValue, IsDark));
    }

    private sealed class OverlayDrawOp(Rect bounds, float w, float h, float radius, bool isDark) : ICustomDrawOperation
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
            var r = Math.Clamp(radius, 0f, Math.Min(w, h) * 0.5f);

            // Whisper-soft top optical sheen clipped to the window silhouette.
            var outerRect = new SKRect(0, 0, w, h);
            using var clipPath = new SKPath();
            if (r > 0.5f) clipPath.AddRoundRect(outerRect, r, r);
            else clipPath.AddRect(outerRect);

            canvas.Save();
            canvas.ClipPath(clipPath, SKClipOperation.Intersect, antialias: true);
            using var sheenShader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(0, Math.Min(h, 96f)),
                [new SKColor(255, 255, 255, (byte)(isDark ? 10 : 28)), SKColors.Transparent],
                SKShaderTileMode.Clamp);
            using var sheen = new SKPaint { Shader = sheenShader };
            canvas.DrawRect(0, 0, w, Math.Min(h, 96f), sheen);
            canvas.Restore();

            // Uniform 0.5px inset neutral Fresnel perimeter rim.
            var rimRect = new SKRect(0.5f, 0.5f, w - 0.5f, h - 0.5f);
            var rimR = Math.Max(0f, r - 0.5f);
            using var rimShader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(0, h),
                isDark
                    ? [new SKColor(255, 255, 255, 48), new SKColor(255, 255, 255, 16), new SKColor(255, 255, 255, 26)]
                    : [new SKColor(255, 255, 255, 150), new SKColor(0, 0, 0, 22), new SKColor(0, 0, 0, 28)],
                [0f, 0.45f, 1f],
                SKShaderTileMode.Clamp);
            using var rimPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                Shader = rimShader,
            };
            if (rimR > 0.5f) canvas.DrawRoundRect(rimRect, rimR, rimR, rimPaint);
            else canvas.DrawRect(rimRect, rimPaint);
        }
    }
}

/// <summary>
/// Shared Avalonia 12 extended-chrome configuration, Tier A translucent AcrylicBlur/Mica and
/// Tier B borderless Liquid Glass panel recipes, window theming, icon loading, badges, and
/// studio-composited offscreen preview capture for all Winstinct sub-windows.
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

    /// <summary>Preferred Windows 11 translucency fallback chain for Tier A titled sub-windows.</summary>
    public static IReadOnlyList<WindowTransparencyLevel> TranslucentWindowHints { get; } =
    [
        WindowTransparencyLevel.AcrylicBlur,
        WindowTransparencyLevel.Mica,
        WindowTransparencyLevel.Blur,
        WindowTransparencyLevel.Transparent,
    ];

    // Pure neutral translucent scrims over Windows AcrylicBlur/Mica (zero artificial blue cast).
    private static readonly IBrush DarkWindowRegular = new SolidColorBrush(Color.FromArgb(148, 12, 12, 14));    // ~58%
    private static readonly IBrush DarkWindowSubtle = new SolidColorBrush(Color.FromArgb(174, 12, 12, 14));     // ~68%
    private static readonly IBrush DarkWindowReduced = new SolidColorBrush(Color.FromArgb(214, 14, 14, 16));    // ~84%
    private static readonly IBrush LightWindowRegular = new SolidColorBrush(Color.FromArgb(191, 252, 252, 254)); // ~75%
    private static readonly IBrush LightWindowSubtle = new SolidColorBrush(Color.FromArgb(209, 252, 252, 254));  // ~82%
    private static readonly IBrush LightWindowReduced = new SolidColorBrush(Color.FromArgb(230, 250, 250, 252)); // ~90%
    private static readonly IBrush DarkSidebarScrim = new SolidColorBrush(Color.FromArgb(41, 0, 0, 0));          // subtle 16% darker rail
    private static readonly IBrush LightSidebarScrim = new SolidColorBrush(Color.FromArgb(13, 0, 0, 0));         // subtle 5% cool rail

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

    /// <summary>
    /// Tier A neutral translucent scrim over Windows AcrylicBlur/Mica for titled sub-windows
    /// (Settings, AI Chat, Updates, Onboarding, Support, Command Output).
    /// </summary>
    public static IBrush WindowCanvas(PaletteTheme theme) => WindowCanvas(theme, LiquidGlassIntensity.Regular);

    /// <summary>Tier A neutral translucent scrim calibrated to <see cref="LiquidGlassIntensity"/>.</summary>
    public static IBrush WindowCanvas(PaletteTheme theme, LiquidGlassIntensity intensity) => (theme.IsDark, intensity) switch
    {
        (true, LiquidGlassIntensity.Subtle) => DarkWindowSubtle,
        (true, LiquidGlassIntensity.Reduced) => DarkWindowReduced,
        (true, _) => DarkWindowRegular,
        (false, LiquidGlassIntensity.Subtle) => LightWindowSubtle,
        (false, LiquidGlassIntensity.Reduced) => LightWindowReduced,
        (false, _) => LightWindowRegular,
    };

    /// <summary>Translucent sidebar scrim separating navigation rails cleanly over <see cref="WindowCanvas(PaletteTheme)"/>.</summary>
    public static IBrush SidebarCanvas(PaletteTheme theme) =>
        theme.IsDark ? DarkSidebarScrim : LightSidebarScrim;

    /// <summary>
    /// Exact Tinycast floating-panel scrim (<c>Theme.Colors.panelScrim</c>: black 0.40 Dark / white 0.55 Light)
    /// for borderless floating sibling panels (Notes, Camera, Quick Actions, HUDs).
    /// </summary>
    public static IBrush FloatingPanelScrim(PaletteTheme theme) => theme.PanelScrim;

    /// <summary>
    /// Captures a live sub-window and composites it over a blurred studio wallpaper backdrop with
    /// rounded clipping and soft ambient drop shadow so translucent Acrylic/Liquid Glass renders
    /// accurately in verification PNGs.
    /// </summary>
    public static async Task CapturePreviewPngAsync(Window window, Control captureTarget, string path, int settleDelayMs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        try
        {
            window.Show();
            await Task.Delay(settleDelayMs);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            var isDark = ResolveWindowTheme(window).IsDark;
            var scale = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
            var dipW = captureTarget.Bounds.Width > 0 ? captureTarget.Bounds.Width : window.Width;
            var dipH = captureTarget.Bounds.Height > 0 ? captureTarget.Bounds.Height : window.Height;
            var pxW = Math.Max(1, (int)Math.Round(dipW * scale));
            var pxH = Math.Max(1, (int)Math.Round(dipH * scale));

            using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
            rtb.Render(captureTarget);

            using var ms = new MemoryStream();
            rtb.Save(ms, new PngBitmapEncoderOptions());
            ms.Position = 0;
            using var fgImage = SKImage.FromEncodedData(ms);

            var pad = (int)Math.Round(24 * scale);
            var outW = pxW + pad * 2;
            var outH = pxH + pad * 2;
            var cornerR = (float)(10 * scale);

            using var outSurface = SKSurface.Create(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul));
            var canvas = outSurface.Canvas;
            DrawStudioBackdrop(canvas, outW, outH, isDark, scale);

            var winRect = new SKRect(pad, pad, pad + pxW, pad + pxH);
            using var winPath = new SKPath();
            winPath.AddRoundRect(winRect, cornerR, cornerR);

            // Soft ambient + contact drop shadow beneath the window card.
            canvas.Save();
            canvas.Translate(0, (float)(8 * scale));
            using var shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(14 * scale));
            using var shadowPaint = new SKPaint
            {
                IsAntialias = true,
                Color = isDark ? new SKColor(0, 0, 0, 118) : new SKColor(0, 0, 0, 52),
                MaskFilter = shadowBlur,
            };
            canvas.DrawPath(winPath, shadowPaint);
            canvas.Restore();

            // Simulate blurred Acrylic desktop directly under translucent window pixels.
            canvas.Save();
            canvas.ClipPath(winPath, SKClipOperation.Intersect, antialias: true);
            using (var acrylicBlur = SKImageFilter.CreateBlur((float)(16 * scale), (float)(16 * scale), SKShaderTileMode.Clamp))
            {
                canvas.SaveLayer(new SKCanvasSaveLayerRec { Bounds = winRect, Backdrop = acrylicBlur });
                if (fgImage is not null) canvas.DrawImage(fgImage, pad, pad);
                canvas.Restore();
            }
            canvas.Restore();

            using var finalImg = outSurface.Snapshot();
            using var encoded = finalImg.Encode(SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(path, encoded.ToArray());
        }
        finally
        {
            window.Close();
        }
    }

    private static void DrawStudioBackdrop(SKCanvas canvas, int width, int height, bool isDark, double scale)
    {
        canvas.Clear(isDark ? new SKColor(16, 17, 22) : new SKColor(226, 232, 240));
        using var bgPaint = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(width, height),
                isDark
                    ? [new SKColor(24, 28, 40), new SKColor(16, 18, 24), new SKColor(12, 14, 20)]
                    : [new SKColor(238, 242, 248), new SKColor(220, 228, 240), new SKColor(240, 236, 246)],
                [0f, 0.55f, 1f],
                SKShaderTileMode.Clamp),
        };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        using var waveBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(42 * scale));
        using var waveShader = SKShader.CreateLinearGradient(
            new SKPoint(0, height * 0.12f),
            new SKPoint(width, height * 0.85f),
            isDark
                ? [new SKColor(120, 172, 255, 165), new SKColor(148, 118, 255, 130), new SKColor(90, 196, 235, 115)]
                : [new SKColor(126, 182, 255, 95), new SKColor(186, 154, 255, 85), new SKColor(120, 206, 242, 85)],
            [0f, 0.55f, 1f],
            SKShaderTileMode.Clamp);
        using var wavePaint = new SKPaint
        {
            IsAntialias = true,
            BlendMode = isDark ? SKBlendMode.Screen : SKBlendMode.SrcOver,
            MaskFilter = waveBlur,
            Shader = waveShader,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(64 * scale),
            StrokeCap = SKStrokeCap.Round,
        };
        using var path = new SKPath();
        path.MoveTo(-width * 0.08f, height * 0.18f);
        path.CubicTo(width * 0.30f, height * 0.44f, width * 0.58f, height * 0.78f, width * 1.08f, height * 0.52f);
        canvas.DrawPath(path, wavePaint);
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
    /// Tier A recipe: configures a titled sub-window with extended client chrome and live Windows 11
    /// AcrylicBlur / Mica translucency (<c>AcrylicBlur → Mica → Blur → Transparent</c>) plus transparent
    /// window background. Pair with <see cref="WindowCanvas(PaletteTheme)"/> and <see cref="SubWindowGlassOverlay"/>.
    /// </summary>
    public static void ConfigureTranslucentWindow(Window window, double titleBarHeight = 34)
    {
        Configure(window, titleBarHeight);
        window.TransparencyLevelHint = TranslucentWindowHints;
        window.TransparencyBackgroundFallback = Brushes.Transparent;
        window.Background = Brushes.Transparent;
    }

    /// <summary>
    /// Tier B recipe: disables Win32 DWM default 8px rounding, NC rendering, and border color on a
    /// transparent HWND so only the continuous Liquid Glass squircle renders over the desktop.
    /// </summary>
    public static void ConfigureBorderlessGlass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        var noRound = Win32.DWMWCP_DONOTROUND;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, sizeof(int));
        var noNc = Win32.DWMNCRP_DISABLED;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_NCRENDERING_POLICY, ref noNc, sizeof(int));
        var noBorder = Win32.DWMWA_COLOR_NONE;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
    }

    /// <summary>
    /// Tier B window recipe: configures a borderless floating Liquid Glass sibling panel (Notes, Camera,
    /// Quick Actions, Dictation HUD) matching <c>PaletteWindow</c>.
    /// </summary>
    public static void ConfigureFloatingGlassPanel(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.WindowDecorations = WindowDecorations.None;
        window.ExtendClientAreaToDecorationsHint = true;
        window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        window.TransparencyBackgroundFallback = Brushes.Transparent;
        window.Background = Brushes.Transparent;
        ApplyBorderlessGlassHwnd(window);
        window.Opened += (_, _) => ApplyBorderlessGlassHwnd(window);
    }

    /// <summary>Applies <see cref="ConfigureBorderlessGlass"/> to a <see cref="Window"/>'s Win32 handle.</summary>
    public static void ApplyBorderlessGlassHwnd(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ConfigureBorderlessGlass(window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    /// <summary>
    /// Builds a borderless Liquid Glass floating sibling panel container powered by <see cref="LiquidGlassPanel"/>
    /// behind-window SkSL refraction + exact continuous corner clip (same recipe as <c>PaletteWindow</c>).
    /// </summary>
    public static Border CreateFloatingBackdropHost(
        Control content,
        BehindWindowCapture capture,
        double width,
        double height,
        out LiquidGlassPanel glassPanel,
        double cornerRadius = PaletteTheme.Radius.Panel,
        double shadowGutter = 0)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(capture);

        glassPanel = new LiquidGlassPanel
        {
            Width = width,
            Height = height,
            CornerRadiusValue = cornerRadius,
            IsHitTestVisible = false,
        };
        glassPanel.AttachCapture(capture);

        var clip = new Border
        {
            CornerRadius = new CornerRadius(cornerRadius),
            ClipToBounds = true,
            Background = Brushes.Transparent,
            Child = content,
        };

        var stack = new Grid { Children = { glassPanel, clip } };
        return new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(shadowGutter),
            Child = stack,
        };
    }

    /// <summary>
    /// Wraps floating surface content in a variant-driven <see cref="LiquidGlassSurface"/> clipped cleanly
    /// to continuous corners (ideal for Dialogs, HUDs, Dictation pills, and Composers).
    /// </summary>
    public static LiquidGlassSurface CreateFloatingGlassSurface(
        Control content,
        LiquidGlassVariant variant = LiquidGlassVariant.Dialog,
        double? cornerRadius = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        var surface = PreviewUi.CreateGlassSurface(variant, cornerRadius: cornerRadius);
        surface.Content = new Border
        {
            CornerRadius = surface.EffectiveCornerRadius(),
            ClipToBounds = true,
            Child = content,
        };
        return surface;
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

    /// <summary>Creates a rounded gradient icon badge matching Tinycast <c>IconTile</c> (26% corner, 60% glyph, top edge light).</summary>
    public static Border CreateIconBadge(string glyph, IconTint tint, double size = 24) =>
        new()
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Round(size * 0.26, 1)),
            VerticalAlignment = VerticalAlignment.Center,
            Background = PaletteTheme.TileBrush(tint),
            BorderBrush = PaletteTheme.TileEdgeLight,
            BorderThickness = new Thickness(Math.Max(0.5, size * 0.02)),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = PaletteTheme.GlyphFont,
                FontSize = Math.Round(size * 0.60, 1),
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
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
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

    // Shared LiquidGlassStyles.axaml factories forwarded cleanly for sub-window consumers.

    public static Border CreateSidebar(Control? child = null)
    {
        var border = new Border { Child = child };
        border.Classes.Add("glass-sidebar");
        return border;
    }

    public static Border CreateGlassCard(Control? child = null, Thickness? padding = null, double? cornerRadius = null) =>
        PreviewUi.CreateGlassCard(child, padding, cornerRadius);

    public static Border CreateComposerCard(Control? child = null, Thickness? padding = null)
    {
        var border = new Border { Child = child };
        border.Classes.Add("glass-composer");
        if (padding is { } p) border.Padding = p;
        return border;
    }

    public static LiquidGlassSurface CreateComposerSurface(Control? child = null) =>
        PreviewUi.CreateGlassSurface(LiquidGlassVariant.Composer, child);

    public static Border CreateFormField(Control input, Thickness? padding = null, double? minHeight = null) =>
        PreviewUi.CreateFormField(input, padding, minHeight);

    public static TextBox CreateFormTextBox(
        string? watermark = null,
        string? text = null,
        bool multiline = false,
        bool monospace = false,
        double fontSize = 13.5) =>
        PreviewUi.CreateFormTextBox(watermark, text, multiline, monospace, fontSize);

    public static Button CreateBarButton(
        object content,
        Action? onClick = null,
        bool rounded = false,
        bool compact = false,
        bool selected = false,
        string? tooltip = null) =>
        PreviewUi.CreateBarButton(content, onClick, rounded, compact, selected, tooltip);

    public static Button CreateModalButton(
        string label,
        ModalButtonRole role,
        Action? onClick = null,
        bool fillsWidth = false,
        string? tooltip = null) =>
        PreviewUi.CreateModalButton(label, role, onClick, fillsWidth, tooltip);

    public static LiquidGlassSurface CreateGlassSurface(
        LiquidGlassVariant variant,
        Control? child = null,
        LiquidGlassAttachedCorner attachedCorner = LiquidGlassAttachedCorner.None,
        double? cornerRadius = null) =>
        PreviewUi.CreateGlassSurface(variant, child, attachedCorner, cornerRadius);

    public static Border CreateNoticeBanner(string glyph, string text, NoticeBannerTone tone, PaletteTheme theme) =>
        PreviewUi.CreateNoticeBanner(glyph, text, tone, theme);
}
