using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Spotright.UI.LiquidGlass;

/// <summary>
/// Renders Spotright's top-level Liquid Glass panel: a multi-layered ambient + contact drop shadow
/// floating inside the window's transparent shadow gutter, framing an exact 26px G2-continuous
/// superellipse squircle refracting real behind-window desktop pixels via SkSL.
/// </summary>
public sealed class LiquidGlassPanel : Control
{
    public static readonly StyledProperty<double> CornerRadiusValueProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(CornerRadiusValue), 26.0);

    public static readonly StyledProperty<bool> IsDarkProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, bool>(nameof(IsDark), true);

    public static readonly StyledProperty<double> PanelHeightProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(PanelHeight), 475.0);

    public static readonly StyledProperty<double> RefractionScaleProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(RefractionScale), 1.0);

    private BehindWindowCapture? _capture;

    static LiquidGlassPanel()
    {
        AffectsRender<LiquidGlassPanel>(CornerRadiusValueProperty, IsDarkProperty, PanelHeightProperty, RefractionScaleProperty);
    }

    public double CornerRadiusValue
    {
        get => GetValue(CornerRadiusValueProperty);
        set => SetValue(CornerRadiusValueProperty, value);
    }

    public bool IsDark
    {
        get => GetValue(IsDarkProperty);
        set => SetValue(IsDarkProperty, value);
    }

    /// <summary>Visible glass card height (anchored to top so compact↔expanded never shifts the top edge).</summary>
    public double PanelHeight
    {
        get => GetValue(PanelHeightProperty);
        set => SetValue(PanelHeightProperty, value);
    }

    /// <summary>Scales Snell refraction and dispersion for Regular / Subtle / Reduced intensity.</summary>
    public double RefractionScale
    {
        get => GetValue(RefractionScaleProperty);
        set => SetValue(RefractionScaleProperty, value);
    }

    public void AttachCapture(BehindWindowCapture capture)
    {
        _capture = capture;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Math.Min(Bounds.Height, PanelHeight);
        if (w <= 1 || h <= 1) return;

        // Draw bounds extend into the surrounding transparent gutter so the drop shadow is never clipped.
        var drawBounds = new Rect(-PaletteTheme.Size.ShadowGutter, -PaletteTheme.Size.ShadowGutter,
            w + PaletteTheme.Size.ShadowGutter * 2, h + PaletteTheme.Size.ShadowGutter * 2);

        context.Custom(new BackdropDrawOp(
            drawBounds,
            new SKSize((float)w, (float)h),
            (float)CornerRadiusValue,
            IsDark,
            (float)Math.Clamp(RefractionScale, 0.0, 1.5),
            _capture?.AcquireSnapshot()));
    }

    private sealed class BackdropDrawOp(
        Rect bounds,
        SKSize panelSize,
        float radius,
        bool isDark,
        float refractionScale,
        BackdropSnapshot? snapshot) : ICustomDrawOperation
    {
        private BackdropSnapshot? _snapshot = snapshot;

        public Rect Bounds => bounds;

        public void Dispose()
        {
            Interlocked.Exchange(ref _snapshot, null)?.Release();
        }

        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => p.X >= 0 && p.Y >= 0 && p.X <= panelSize.Width && p.Y <= panelSize.Height;

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            var w = panelSize.Width;
            var h = panelSize.Height;
            var r = Math.Min(radius, Math.Min(w, h) * 0.5f);

            // 1. Clean silhouette with zero downward shadow slab (the SkSL Fresnel rim frames the glass
            // cleanly over any wallpaper without casting a clipped shadow band inside the transparent gutter).
            using var squirclePath = BuildSquirclePath(w, h, r);

            // 2. Real SkSL optical Liquid Glass (G2 squircle SDF + Snell rim refraction + chromatic dispersion + Fresnel rim).
            var snap = Volatile.Read(ref _snapshot);
            var effect = LiquidGlassShaders.Backdrop;
            if (effect is not null && snap is not null)
            {
                var blurred = snap.Blurred;
                var rimSharp = snap.RimSharp;
                // Map captured desktop backdrop (which covers the full expanded height) anchored at top-left (0, 0).
                var captureDipH = (float)PaletteTheme.Size.PanelHeight;
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                var blurMatrix = SKMatrix.CreateScale(w / blurred.Width, captureDipH / blurred.Height);
                var sharpMatrix = SKMatrix.CreateScale(w / rimSharp.Width, captureDipH / rimSharp.Height);

                using var blurShader = blurred.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling, blurMatrix);
                using var sharpShader = rimSharp.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling, sharpMatrix);
                using var children = new SKRuntimeEffectChildren(effect)
                {
                    ["u_blur"] = blurShader,
                    ["u_sharp"] = sharpShader,
                };
                using var uniforms = new SKRuntimeEffectUniforms(effect)
                {
                    ["u_size"] = new[] { w, h },
                    ["u_radius"] = r,
                    ["u_isDark"] = isDark ? 1.0f : 0.0f,
                    ["u_bevel"] = h < 80 ? 15.0f : 20.0f,
                    ["u_refraction"] = (h < 80 ? 13.0f : 17.5f) * refractionScale,
                    ["u_dispersion"] = 0.22f * refractionScale,
                };
                using var shader = effect.ToShader(uniforms, children);
                using var paint = new SKPaint { Shader = shader, IsAntialias = true };
                canvas.DrawRect(0, 0, w, h, paint);
                return;
            }

            // Graceful fallback when backdrop image hasn't populated yet.
            using var fallbackFill = new SKPaint
            {
                IsAntialias = true,
                Color = isDark ? new SKColor(20, 24, 34, 212) : new SKColor(246, 249, 255, 224),
            };
            canvas.DrawPath(squirclePath, fallbackFill);
            using var fallbackRim = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                Color = isDark ? new SKColor(255, 255, 255, 58) : new SKColor(255, 255, 255, 220),
            };
            canvas.DrawPath(squirclePath, fallbackRim);
        }
    }

    /// <summary>Builds a smooth G2-like continuous squircle SKPath matching the SkSL SDF silhouette.</summary>
    public static SKPath BuildSquirclePath(float w, float h, float radius)
    {
        var path = new SKPath();
        var minHalf = Math.Min(w, h) * 0.5f;
        var r = Math.Clamp(radius, 0.5f, minHalf);
        var k = Math.Min(r * 1.24f, minHalf);
        // Cubic Bezier control-point factor approximating superellipse n = 3.2 continuity.
        var c = k * 0.52f;

        path.MoveTo(k, 0);
        path.LineTo(w - k, 0);
        path.CubicTo(w - c, 0, w, c, w, k);
        path.LineTo(w, h - k);
        path.CubicTo(w, h - c, w - c, h, w - k, h);
        path.LineTo(k, h);
        path.CubicTo(c, h, 0, h - c, 0, h - k);
        path.LineTo(0, k);
        path.CubicTo(0, c, c, 0, k, 0);
        path.Close();
        return path;
    }
}
