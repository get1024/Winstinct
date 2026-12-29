using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Winstinct.UI.LiquidGlass;

/// <summary>
/// Renders Winstinct's top-level Liquid Glass panel (palette or floating sibling panels such as
/// Notes, Camera, Quick Actions, and HUDs): a clean G2-continuous superellipse squircle (or full
/// capsule in compact mode) refracting real behind-window desktop pixels via SkSL under Tinycast's
/// neutral panel scrim.
/// </summary>
public sealed class LiquidGlassPanel : Control
{
    public static readonly StyledProperty<double> CornerRadiusValueProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(CornerRadiusValue), 26.0);

    public static readonly StyledProperty<bool> IsDarkProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, bool>(nameof(IsDark), true);

    public static readonly StyledProperty<double> PanelHeightProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(PanelHeight), double.PositiveInfinity);

    public static readonly StyledProperty<double> CaptureHeightProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(CaptureHeight), double.NaN);

    public static readonly StyledProperty<double> RefractionScaleProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(RefractionScale), 1.0);

    private BehindWindowCapture? _capture;

    static LiquidGlassPanel()
    {
        AffectsRender<LiquidGlassPanel>(
            CornerRadiusValueProperty, IsDarkProperty, PanelHeightProperty, CaptureHeightProperty, RefractionScaleProperty);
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

    /// <summary>
    /// Full height (DIPs) of the captured behind-window backdrop texture. Defaults to <see cref="double.NaN"/>
    /// (matches current rendered height); set to <c>475</c> on the command palette so compact mode (56 DIP)
    /// crops the top band of the full capture without vertical stretching.
    /// </summary>
    public double CaptureHeight
    {
        get => GetValue(CaptureHeightProperty);
        set => SetValue(CaptureHeightProperty, value);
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
        var h = double.IsFinite(PanelHeight) ? Math.Min(Bounds.Height, PanelHeight) : Bounds.Height;
        if (w <= 1 || h <= 1) return;

        var drawBounds = new Rect(-PaletteTheme.Size.ShadowGutter, -PaletteTheme.Size.ShadowGutter,
            w + PaletteTheme.Size.ShadowGutter * 2, h + PaletteTheme.Size.ShadowGutter * 2);

        context.Custom(new BackdropDrawOp(
            drawBounds,
            new SKSize((float)w, (float)h),
            double.IsFinite(CaptureHeight) && CaptureHeight > 1 ? (float)CaptureHeight : 0f,
            (float)CornerRadiusValue,
            IsDark,
            (float)Math.Clamp(RefractionScale, 0.0, 1.5),
            _capture?.AcquireSnapshot()));
    }

    private sealed class BackdropDrawOp(
        Rect bounds,
        SKSize panelSize,
        float captureDipH,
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

            // Real SkSL optical Liquid Glass (G2 squircle / full capsule SDF + Snell rim refraction + neutral panelScrim + Fresnel rim).
            var snap = Volatile.Read(ref _snapshot);
            var effect = LiquidGlassShaders.Backdrop;
            if (effect is not null && snap is not null)
            {
                var blurred = snap.Blurred;
                var rimSharp = snap.RimSharp;
                var effectiveCaptureW = snap.CaptureDipWidth > 1 ? (float)snap.CaptureDipWidth : w;
                var effectiveCaptureH = captureDipH > 1
                    ? captureDipH
                    : (snap.CaptureDipHeight > 1 ? (float)snap.CaptureDipHeight : h);
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                var blurMatrix = SKMatrix.CreateScale(effectiveCaptureW / blurred.Width, effectiveCaptureH / blurred.Height);
                var sharpMatrix = SKMatrix.CreateScale(effectiveCaptureW / rimSharp.Width, effectiveCaptureH / rimSharp.Height);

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
                    ["u_bevel"] = h < 80 ? 14.0f : 18.0f,
                    ["u_refraction"] = (h < 80 ? 11.5f : 15.5f) * refractionScale,
                    ["u_dispersion"] = 0.18f * refractionScale,
                };
                using var shader = effect.ToShader(uniforms, children);
                using var paint = new SKPaint { Shader = shader, IsAntialias = true };
                canvas.DrawRect(0, 0, w, h, paint);
                return;
            }

            // Graceful neutral fallback when behind-window desktop pixels haven't been captured yet.
            using var shapePath = r >= Math.Min(w, h) * 0.46f
                ? BuildPillPath(w, h, r)
                : BuildSquirclePath(w, h, r);
            using var fallbackFill = new SKPaint
            {
                IsAntialias = true,
                Color = isDark ? new SKColor(18, 18, 20, 208) : new SKColor(248, 248, 250, 224),
            };
            canvas.DrawPath(shapePath, fallbackFill);
            using var fallbackRim = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                Color = isDark ? new SKColor(255, 255, 255, 52) : new SKColor(0, 0, 0, 32),
            };
            canvas.DrawPath(shapePath, fallbackRim);
        }

        private static SKPath BuildPillPath(float w, float h, float r)
        {
            var path = new SKPath();
            path.AddRoundRect(new SKRect(0, 0, w, h), r, r);
            return path;
        }
    }

    /// <summary>Builds a smooth G2-like continuous squircle SKPath matching the SkSL SDF silhouette.</summary>
    public static SKPath BuildSquirclePath(float w, float h, float radius) =>
        BuildUnevenSquirclePath(w, h, radius, radius, radius, radius);

    /// <summary>Builds a smooth G2-like continuous squircle SKPath with independent per-corner radii.</summary>
    public static SKPath BuildUnevenSquirclePath(float w, float h, float rTL, float rTR, float rBR, float rBL)
    {
        var path = new SKPath();
        var minHalf = Math.Min(w, h) * 0.5f;

        float K(float r) => Math.Min(Math.Clamp(r, 0.5f, minHalf) * 1.24f, minHalf);
        var kTL = K(rTL);
        var kTR = K(rTR);
        var kBR = K(rBR);
        var kBL = K(rBL);

        // Cubic Bezier control-point factor approximating superellipse n = 3.2 continuity.
        var cTL = kTL * 0.52f;
        var cTR = kTR * 0.52f;
        var cBR = kBR * 0.52f;
        var cBL = kBL * 0.52f;

        path.MoveTo(kTL, 0);
        path.LineTo(w - kTR, 0);
        path.CubicTo(w - cTR, 0, w, cTR, w, kTR);
        path.LineTo(w, h - kBR);
        path.CubicTo(w, h - cBR, w - cBR, h, w - kBR, h);
        path.LineTo(kBL, h);
        path.CubicTo(cBL, h, 0, h - cBL, 0, h - kBL);
        path.LineTo(0, kTL);
        path.CubicTo(0, cTL, cTL, 0, kTL, 0);
        path.Close();
        return path;
    }
}
