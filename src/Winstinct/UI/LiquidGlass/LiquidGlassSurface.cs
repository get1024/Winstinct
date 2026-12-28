using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Winstinct.UI.LiquidGlass;

/// <summary>
/// A floating in-app Liquid Glass surface (used for footer capsules, notice pills, and popup menus).
/// Takes a zero-copy GPU sub-rect snapshot of the live framebuffer directly underneath itself,
/// runs <see cref="LiquidGlassShaders.Lens"/> to physically refract and disperse scrolling rows/icons
/// gliding beneath it, and renders child controls crisply on top.
/// </summary>
public sealed class LiquidGlassSurface : ContentControl
{
    public static readonly StyledProperty<double> GlassCornerRadiusProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(GlassCornerRadius), 18.0);

    public static readonly StyledProperty<bool> IsDarkProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, bool>(nameof(IsDark), true);

    public static readonly StyledProperty<double> BlurSigmaProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(BlurSigma), 12.0);

    public static readonly StyledProperty<double> RefractionProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(Refraction), 4.0);

    public static readonly StyledProperty<double> DispersionProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(Dispersion), 0.08);

    public static readonly StyledProperty<double> BevelWidthProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(BevelWidth), 7.0);

    public static readonly StyledProperty<double> TintAlphaProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(TintAlpha), 0.095);

    public static readonly StyledProperty<Color> TintColorProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, Color>(nameof(TintColor), Colors.White);

    public static readonly StyledProperty<double> SharpMixProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(SharpMix), 0.15);

    public static readonly StyledProperty<double> RimBoostProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(RimBoost), 1.0);

    public static readonly StyledProperty<double> ShadowElevationProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(ShadowElevation), 2.0);

    static LiquidGlassSurface()
    {
        AffectsRender<LiquidGlassSurface>(
            GlassCornerRadiusProperty, IsDarkProperty, BlurSigmaProperty, RefractionProperty,
            DispersionProperty, BevelWidthProperty, TintAlphaProperty, TintColorProperty,
            SharpMixProperty, RimBoostProperty, ShadowElevationProperty);
    }

    public double GlassCornerRadius { get => GetValue(GlassCornerRadiusProperty); set => SetValue(GlassCornerRadiusProperty, value); }
    public bool IsDark { get => GetValue(IsDarkProperty); set => SetValue(IsDarkProperty, value); }
    public double BlurSigma { get => GetValue(BlurSigmaProperty); set => SetValue(BlurSigmaProperty, value); }
    public double Refraction { get => GetValue(RefractionProperty); set => SetValue(RefractionProperty, value); }
    public double Dispersion { get => GetValue(DispersionProperty); set => SetValue(DispersionProperty, value); }
    public double BevelWidth { get => GetValue(BevelWidthProperty); set => SetValue(BevelWidthProperty, value); }
    public double TintAlpha { get => GetValue(TintAlphaProperty); set => SetValue(TintAlphaProperty, value); }
    public Color TintColor { get => GetValue(TintColorProperty); set => SetValue(TintColorProperty, value); }
    public double SharpMix { get => GetValue(SharpMixProperty); set => SetValue(SharpMixProperty, value); }
    public double RimBoost { get => GetValue(RimBoostProperty); set => SetValue(RimBoostProperty, value); }
    public double ShadowElevation { get => GetValue(ShadowElevationProperty); set => SetValue(ShadowElevationProperty, value); }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        var pad = Math.Max(4, ShadowElevation * 2.8);
        var drawBounds = new Rect(-pad, -pad, w + pad * 2, h + pad * 2);

        context.Custom(new LensDrawOp(
            drawBounds,
            new SKSize((float)w, (float)h),
            (float)GlassCornerRadius,
            IsDark,
            (float)BlurSigma,
            (float)Refraction,
            (float)Dispersion,
            (float)BevelWidth,
            (float)TintAlpha,
            TintColor,
            (float)SharpMix,
            (float)RimBoost,
            (float)ShadowElevation));
    }

    private sealed class LensDrawOp(
        Rect bounds,
        SKSize size,
        float radius,
        bool isDark,
        float blurSigma,
        float refraction,
        float dispersion,
        float bevelWidth,
        float tintAlpha,
        Color tintColor,
        float sharpMix,
        float rimBoost,
        float shadowElevation) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => p.X >= 0 && p.Y >= 0 && p.X <= size.Width && p.Y <= size.Height;

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            var surface = lease.SkSurface;
            var w = size.Width;
            var h = size.Height;
            var minHalf = Math.Min(w, h) * 0.5f;
            var r = Math.Min(radius, minHalf);

            using var shapePath = BuildSurfacePath(w, h, r, minHalf);

            // 1. Capture the live GPU framebuffer directly behind this control BEFORE drawing its shadow/lens.
            SKImage? sharpSub = null;
            SKImage? blurSub = null;
            SKMatrix localToSub = SKMatrix.Identity;
            var hasBackdrop = false;

            if (surface is not null)
            {
                var total = canvas.TotalMatrix;
                var devRect = total.MapRect(new SKRect(0, 0, w, h));
                var scaleX = Math.Max(0.25f, Math.Abs(total.ScaleX));
                var scaleY = Math.Max(0.25f, Math.Abs(total.ScaleY));
                var marginPx = (int)Math.Ceiling((blurSigma * 2.2f + refraction + 4f) * Math.Max(scaleX, scaleY));

                // Surface dimensions from full surface snapshot bounds.
                using var fullProbe = surface.Snapshot();
                if (fullProbe is not null)
                {
                    var surfW = fullProbe.Width;
                    var surfH = fullProbe.Height;
                    var left = Math.Clamp((int)Math.Floor(devRect.Left) - marginPx, 0, Math.Max(0, surfW - 1));
                    var top = Math.Clamp((int)Math.Floor(devRect.Top) - marginPx, 0, Math.Max(0, surfH - 1));
                    var right = Math.Clamp((int)Math.Ceiling(devRect.Right) + marginPx, left + 1, surfW);
                    var bottom = Math.Clamp((int)Math.Ceiling(devRect.Bottom) + marginPx, top + 1, surfH);
                    var subset = new SKRectI(left, top, right, bottom);

                    if (subset.Width > 2 && subset.Height > 2)
                    {
                        sharpSub = fullProbe.Subset(subset);
                        if (sharpSub is not null)
                        {
                            blurSub = CreateBlurredCopy(lease.GrContext, sharpSub, blurSigma * Math.Max(scaleX, scaleY));
                            // Map local DIP (0..w, 0..h) into subset pixel coords.
                            var ox = devRect.Left - subset.Left;
                            var oy = devRect.Top - subset.Top;
                            localToSub = SKMatrix.CreateScaleTranslation(
                                devRect.Width / Math.Max(w, 0.001f),
                                devRect.Height / Math.Max(h, 0.001f),
                                ox,
                                oy);
                            // Invert because SKShader localMatrix maps shader-space -> local-space; we want local -> image.
                            if (localToSub.TryInvert(out var inv))
                            {
                                localToSub = inv;
                                hasBackdrop = blurSub is not null;
                            }
                        }
                    }
                }
            }

            try
            {
                // 2. Delicate soft drop shadow under floating menus / pills (never dark or muddy).
                if (shadowElevation > 0.5f)
                {
                    canvas.Save();
                    canvas.Translate(0, shadowElevation * 0.40f);
                    using var shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shadowElevation * 1.15f);
                    using var shadow = new SKPaint
                    {
                        IsAntialias = true,
                        Color = isDark
                            ? new SKColor(0, 0, 0, (byte)Math.Clamp(shadowElevation * 4.2f + 6f, 10, 56))
                            : new SKColor(15, 24, 48, (byte)Math.Clamp(shadowElevation * 2.2f + 4f, 8, 32)),
                        MaskFilter = shadowBlur,
                    };
                    canvas.DrawPath(shapePath, shadow);
                    canvas.Restore();
                }

                // 3. Execute SkSL Liquid Glass lens shader over live refracted pixels.
                var effect = LiquidGlassShaders.Lens;
                if (hasBackdrop && effect is not null && blurSub is not null && sharpSub is not null)
                {
                    var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                    using var blurShader = blurSub.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling, localToSub);
                    using var sharpShader = sharpSub.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling, localToSub);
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
                        ["u_bevel"] = bevelWidth,
                        ["u_refraction"] = refraction,
                        ["u_dispersion"] = dispersion,
                        ["u_tintAlpha"] = tintAlpha,
                        ["u_rimBoost"] = rimBoost,
                        ["u_tintColor"] = new[] { tintColor.R / 255f, tintColor.G / 255f, tintColor.B / 255f },
                        ["u_sharpMix"] = sharpMix,
                    };
                    using var shader = effect.ToShader(uniforms, children);
                    using var paint = new SKPaint { Shader = shader, IsAntialias = true };
                    canvas.DrawRect(0, 0, w, h, paint);
                    return;
                }

                // Live composition rendering usually exposes no SKSurface to snapshot. Without this path the
                // glass was a faint outline over sharp rows, so icons scrolling beneath broke its silhouette.
                RenderBackdropLayer(canvas, shapePath, w, h, r);
            }
            finally
            {
                blurSub?.Dispose();
                sharpSub?.Dispose();
            }
        }

        /// <summary>
        /// Frosts whatever is already drawn beneath the shape with a Skia backdrop layer, then applies the
        /// same tint, top sheen and directional rim the lens shader produces.
        /// </summary>
        private void RenderBackdropLayer(SKCanvas canvas, SKPath shapePath, float w, float h, float r)
        {
            var bounds = new SKRect(0, 0, w, h);
            canvas.Save();
            canvas.ClipPath(shapePath, SKClipOperation.Intersect, antialias: true);
            using (var blur = SKImageFilter.CreateBlur(blurSigma, blurSigma, SKShaderTileMode.Clamp))
            {
                canvas.SaveLayer(new SKCanvasSaveLayerRec { Bounds = bounds, Backdrop = blur });
                using var tint = new SKPaint
                {
                    Color = new SKColor(tintColor.R, tintColor.G, tintColor.B, (byte)Math.Clamp(tintAlpha * 255f, 0f, 255f)),
                };
                canvas.DrawRect(bounds, tint);
                using var sheenShader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0), new SKPoint(0, h),
                    [new SKColor(255, 255, 255, (byte)(isDark ? 9 : 7)), SKColors.Transparent],
                    SKShaderTileMode.Clamp);
                using var sheen = new SKPaint { Shader = sheenShader };
                canvas.DrawRect(bounds, sheen);
                canvas.Restore();
            }
            canvas.Restore();

            // Uniform 0.5px inset keeps the 1px stroke completely inside [0..w, 0..h] without
            // clipping cardinal tangents or distorting pill end-caps into ellipses when w != h.
            var rimW = Math.Max(1f, w - 1f);
            var rimH = Math.Max(1f, h - 1f);
            var rimMinHalf = Math.Min(rimW, rimH) * 0.5f;
            var rimR = Math.Clamp(r - 0.5f, 0.5f, rimMinHalf);
            using var rimPath = BuildSurfacePath(rimW, rimH, rimR, rimMinHalf);
            rimPath.Offset(0.5f, 0.5f);

            byte A(float v) => (byte)Math.Clamp(v * Math.Max(rimBoost, 0f) * 255f, 0f, 255f);
            using var rimShader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, h),
                isDark
                    ? [new SKColor(240, 247, 255, A(0.37f)), new SKColor(240, 247, 255, A(0.11f)), new SKColor(240, 247, 255, A(0.19f))]
                    : [new SKColor(255, 255, 255, A(0.65f)), new SKColor(20, 31, 51, 22), new SKColor(255, 255, 255, A(0.30f))],
                [0f, 0.5f, 1f],
                SKShaderTileMode.Clamp);
            using var rim = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                Shader = rimShader,
            };
            canvas.DrawPath(rimPath, rim);
        }

        private static SKPath BuildSurfacePath(float w, float h, float r, float minHalf)
        {
            if (Math.Abs(w - h) < 0.01f && r >= minHalf - 0.01f)
            {
                var circle = new SKPath();
                circle.AddOval(new SKRect(0, 0, w, h));
                return circle;
            }
            if (r >= minHalf * 0.92f)
            {
                var pill = new SKPath();
                pill.AddRoundRect(new SKRect(0, 0, w, h), r, r);
                return pill;
            }
            return LiquidGlassPanel.BuildSquirclePath(w, h, r);
        }

        private static SKImage? CreateBlurredCopy(GRContext? grContext, SKImage source, float sigmaPx)
        {
            var info = new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var offscreen = grContext is not null
                ? SKSurface.Create(grContext, false, info) ?? SKSurface.Create(info)
                : SKSurface.Create(info);
            if (offscreen is null) return null;

            var c = offscreen.Canvas;
            c.Clear(SKColors.Transparent);
            using var filter = SKImageFilter.CreateBlur(sigmaPx, sigmaPx, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { ImageFilter = filter, IsAntialias = true };
            c.DrawImage(source, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
            return offscreen.Snapshot();
        }
    }
}
