using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using Winstinct.Core.Rendering;

namespace Winstinct.UI.LiquidGlass;

/// <summary>
/// Renders Winstinct's top-level Liquid Glass panel (palette or floating sibling panels such as
/// Notes, Camera, Quick Actions, and HUDs): a clean G2-continuous superellipse squircle (or full
/// capsule in compact mode). Live windows transmit the system backdrop through an optical
/// overlay. Offline studio renders can supply an explicit pair of Skia textures instead.
/// </summary>
public sealed class LiquidGlassPanel : Control
{
#if DEBUG
    internal static int LiveDrawCount;
#endif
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
    internal bool HasStudioBackdrop => _capture is not null;
    // Long-form text needs a stronger floor against a white (dark mode)
    // or black (light mode) desktop. Keep the palette and HUD unchanged.
    internal float TextScrim { get; init; }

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

    /// <summary>Scales live rim reflection and studio refraction for Regular / Subtle / Reduced intensity.</summary>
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
            TextScrim,
            !HasStudioBackdrop,
            _capture?.AcquireSnapshot()));
    }

    internal static void DrawLive(SKCanvas canvas, SKRuntimeEffect overlay, float w, float h,
        float r, bool isDark, float refractionScale, float textScrim)
    {
        using var uniforms = new SKRuntimeEffectUniforms(overlay)
        {
            ["u_pixel"] = 1f / Math.Max(0.25f, Math.Abs(canvas.TotalMatrix.ScaleX)),
            ["u_size"] = new[] { w, h },
            ["u_radius"] = r,
            ["u_isDark"] = isDark ? 1.0f : 0.0f,
            ["u_strength"] = refractionScale,
            ["u_textScrim"] = textScrim,
        };
        using var shader = overlay.ToShader(uniforms);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, 0, w, h, paint);
    }

    private sealed class BackdropDrawOp(
        Rect bounds,
        SKSize panelSize,
        float captureDipH,
        float radius,
        bool isDark,
        float refractionScale,
        float textScrim,
        bool live,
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

            if (live && LiquidGlassShaders.Live is { } overlay)
            {
#if DEBUG
                Interlocked.Increment(ref LiveDrawCount);
#endif
                DrawLive(canvas, overlay, w, h, r, isDark, refractionScale, textScrim);
                return;
            }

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
                    ["u_textScrim"] = textScrim,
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

    /// <summary>Trace the shader's superellipse, including its transition to a capsule.</summary>
    public static SKPath BuildUnevenSquirclePath(float w, float h, float rTL, float rTR, float rBR, float rBL)
    {
        var path = new SKPath();
        var half = Math.Min(w, h) * 0.5f;
        if (half < 0.5f) return path;

        // Split each quadrant on its diagonal. For slope u in [0,1], the outline
        // is (u,1) / (1+u^n)^(1/n). Its analytic tangent gives the cubic handles.
        // Three segments per octant keep the error below 0.012 DIP at k = 32.24.
        const int steps = 3;
        void Corner(float x, float y, int nx, int ny, float radius)
        {
            var (k, n) = GlassCorner.FromRadius(half, radius);
            // Rotate the same arc into each corner. (nx,ny) is the initial outward normal.
            SKPoint Point(double a, double b) => new(
                (float)(x + nx * (b - k) - ny * (a - k)),
                (float)(y + ny * (b - k) + nx * (a - k)));

            SKPoint outgoing = default;
            for (var i = 0; i <= steps * 2; i++)
            {
                var u = Math.Min(i, 2 * steps - i) / (double)steps;
                var f = 1 + Math.Pow(u, n);
                var b = k * Math.Pow(f, -1 / n);
                var a = u * b;
                var da = b / (3 * steps * f);
                var db = -da * Math.Pow(u, n - 1);
                if (i > steps)
                {
                    (a, b) = (b, a);
                    (da, db) = (-db, -da);
                }

                var point = Point(a, b);
                if (i != 0) path.CubicTo(outgoing, Point(a - da, b - db), point);
                else if (path.IsEmpty) path.MoveTo(point);
                else path.LineTo(point);
                outgoing = Point(a + da, b + db);
            }
        }

        Corner(w, 0, 0, -1, rTR);
        Corner(w, h, 1, 0, rBR);
        Corner(0, h, 0, 1, rBL);
        Corner(0, 0, -1, 0, rTL);
        path.Close();
        return path;
    }
}
