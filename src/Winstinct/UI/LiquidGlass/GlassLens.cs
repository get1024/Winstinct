using Avalonia.Media;
using SkiaSharp;

namespace Winstinct.UI.LiquidGlass;

/// <summary>Immutable rendering inputs for one surface. Neither render path needs the visual tree.</summary>
internal readonly record struct GlassLens(
    SKSize Size, LiquidGlassPreset Material, bool IsDark, float Strength,
    float TopLeft, float TopRight, float BottomRight, float BottomLeft)
{
    private float Width => Size.Width;
    private float Height => Size.Height;
    private float HalfExtent => Math.Min(Width, Height) * 0.5f;
    private float TopLeftRadius => Math.Min(TopLeft, HalfExtent);
    private float TopRightRadius => Math.Min(TopRight, HalfExtent);
    private float BottomRightRadius => Math.Min(BottomRight, HalfExtent);
    private float BottomLeftRadius => Math.Min(BottomLeft, HalfExtent);
    private float BlurSigma => (float)Material.BlurSigma;
    private float BevelWidth => (float)Material.BevelWidth;
    private float RimBoost => (float)Material.RimBoost;
    // Source-over attenuates the sampled color under the reflection. Compensate
    // for that loss on dark lenses without affecting the separate footer overlay.
    private float SampledRimBoost => IsDark ? 1.45f * RimBoost : RimBoost;
    private float ShadowElevation => (float)Material.ShadowElevation;
    private Color TintColor => Material.TintColor;
    private float Refraction => (float)Material.Refraction * Strength;
    private float SharpMix => Math.Clamp((float)Material.SharpMix * (0.35f + 0.65f * Strength), 0f, 1f);
    private float TintAlpha => !IsDark && Strength <= 0.25f
        ? Math.Min(0.75f, (float)Material.TintAlpha + (1f - Strength) * 0.16f)
        : (float)Material.TintAlpha;

    internal float SamplingMargin => BlurSigma * 2.2f + Refraction + 4f;

    // The shader retains its two image inputs, never a borrowed canvas or surface.
    // Its lifetime is one retained menu draw operation. A theme, layout or backdrop
    // invalidation replaces that operation and releases both inputs together.
    internal sealed class MenuSample : IDisposable
    {
        private SKShader? _shader;
        private SKMatrix _matrix;
        private IntPtr _context;

        public SKShader? Resolve(GlassLens lens, SKCanvas canvas, SKSurface? surface, GRContext? context)
        {
            var matrix = canvas.TotalMatrix;
            var handle = context?.Handle ?? IntPtr.Zero;
            var bounds = matrix.MapRect(new SKRect(0, 0, lens.Width, lens.Height));
            // The clip bounds can also be the union of several disjoint dirty rects.
            // Pixels outside a partial repaint include the previous menu and its text.
            var full = canvas.IsClipRect && canvas.DeviceClipBounds.Contains(SKRectI.Round(bounds));
            if (!full && _shader is not null && _matrix == matrix && _context == handle)
                return _shader;

            Dispose();
            _context = handle;
            _matrix = matrix;
            return _shader = lens.Sample(matrix, surface, context);
        }

        public void Dispose()
        {
            _shader?.Dispose();
            _shader = null;
        }
    }

    public void Draw(SKCanvas canvas, SKSurface? surface, GRContext? grContext, MenuSample? menu = null)
    {
        if (Width <= 1f || Height <= 1f) return;
        using var path = SurfacePath();
        using var transient = menu is null ? Sample(canvas.TotalMatrix, surface, grContext) : null;
        var shader = menu is null ? transient : menu.Resolve(this, canvas, surface, grContext);
        DrawShadow(canvas, path);
        if (shader is null)
        {
            RenderBackdropLayer(canvas, path);
            return;
        }

        // The lens includes the sampled panel. Replace it once, preserving DWM
        // transmission. DrawPath supplies AA coverage without clearing the corners.
        using var paint = new SKPaint { Shader = shader, IsAntialias = true, BlendMode = SKBlendMode.Src };
        canvas.DrawPath(path, paint);
    }

    private SKShader? Sample(SKMatrix matrix, SKSurface? surface, GRContext? grContext)
    {
        if (surface is null || LiquidGlassShaders.Lens is not { } effect) return null;
        // Include the blur kernel's margin. Only this region is passed to the filter.
        var bounds = matrix.MapRect(new SKRect(0, 0, Width, Height));
        var scale = Math.Max(0.25f, Math.Max(Math.Abs(matrix.ScaleX), Math.Abs(matrix.ScaleY)));
        var pad = (int)Math.Ceiling(SamplingMargin * scale);
        var region = new SKRectI(
            Math.Max(0, (int)Math.Floor(bounds.Left) - pad), Math.Max(0, (int)Math.Floor(bounds.Top) - pad),
            (int)Math.Ceiling(bounds.Right) + pad, (int)Math.Ceiling(bounds.Bottom) + pad);
        var transform = SKMatrix.CreateScaleTranslation(
            bounds.Width / Width, bounds.Height / Height, bounds.Left - region.Left, bounds.Top - region.Top);

        // Freeze the backing frame before drawing the shadow. A texture-backed
        // image requires its recording context for Subset, even on the same GPU.
        using var frame = surface.Snapshot();
        var frameBounds = frame is null ? SKRectI.Empty : new SKRectI(0, 0, frame.Width, frame.Height);
        region = SKRectI.Intersect(region, frameBounds);
        // Subset may return the same native handle for the entire frame.
        var whole = region == frameBounds;
        using var subset = whole || region.IsEmpty ? null : frame?.Subset(grContext, region);
        var sharpSub = whole ? frame : subset;
        using var blurSub = sharpSub is null ? null : CreateBlurredCopy(grContext, sharpSub, BlurSigma * scale);
        if (sharpSub is null || blurSub is null || !transform.TryInvert(out var localToSub)) return null;

        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
        using var blurShader = blurSub.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling, localToSub);
        using var sharpShader = sharpSub.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling, localToSub);
        using var children = new SKRuntimeEffectChildren(effect)
        {
            ["u_blur"] = blurShader,
            ["u_sharp"] = sharpShader,
        };
        using var uniforms = ShapeUniforms(effect);
        uniforms["u_refraction"] = Refraction;
        uniforms["u_dispersion"] = (float)Material.Dispersion * Strength;
        uniforms["u_tintAlpha"] = TintAlpha;
        uniforms["u_rimBoost"] = SampledRimBoost;
        uniforms["u_tintColor"] = TintRgb;
        uniforms["u_sharpMix"] = SharpMix;
        return effect.ToShader(uniforms, children);
    }

    private float[] TintRgb => [TintColor.R / 255f, TintColor.G / 255f, TintColor.B / 255f];

    private SKPath SurfacePath() =>
        BuildSurfacePath(Width, Height, TopLeftRadius, TopRightRadius, BottomRightRadius, BottomLeftRadius, HalfExtent);

    private void DrawShadow(SKCanvas canvas, SKPath shapePath)
    {
        if (ShadowElevation <= 0.5f) return;
        using var saved = new SKAutoCanvasRestore(canvas, true);
        canvas.Translate(0, ShadowElevation * 0.40f);
        using var shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, ShadowElevation * 1.15f);
        using var shadow = new SKPaint
        {
            IsAntialias = true,
            Color = IsDark
                ? new SKColor(0, 0, 0, (byte)Math.Clamp(ShadowElevation * 4.0f + 6f, 10, 52))
                : new SKColor(0, 0, 0, (byte)Math.Clamp(ShadowElevation * 2.2f + 4f, 8, 30)),
            MaskFilter = shadowBlur,
        };
        canvas.DrawPath(shapePath, shadow);
    }

    private void RenderBackdropLayer(SKCanvas canvas, SKPath shapePath)
    {
        var bounds = new SKRect(0, 0, Width, Height);
        // Restoring with SrcOver would stack the sampled glass on itself a second time.
        using var replace = new SKPaint { BlendMode = SKBlendMode.Src };
        var dispEff = LiquidGlassShaders.LensDisplacement;
        var rimMaskEff = LiquidGlassShaders.LensRimMask;
        var vibrancyEff = LiquidGlassShaders.LensVibrancy;
        var overlayEff = LiquidGlassShaders.LensOverlay;

        if (dispEff is not null && rimMaskEff is not null && vibrancyEff is not null && overlayEff is not null)
        {
            var darkFlag = IsDark ? 1.0f : 0.0f;
            using var blurFilter = SKImageFilter.CreateBlur(BlurSigma, BlurSigma, SKShaderTileMode.Clamp);
            var useSharpMix = SharpMix > 0.005f;
            using var displacement = Refraction > 0.05f ? MapFilter(dispEff) : null;
            using var refractedBlur = displacement is null ? null : SKImageFilter.CreateDisplacementMapEffect(
                SKColorChannel.R, SKColorChannel.G, Refraction * 2f, displacement, blurFilter);
            using var rim = useSharpMix ? MapFilter(rimMaskEff, SharpMix) : null;
            using var refractedSharp = rim is null || displacement is null ? null : SKImageFilter.CreateDisplacementMapEffect(
                SKColorChannel.R, SKColorChannel.G, Refraction * 2f, displacement, input: null);
            using var masked = rim is null ? null : SKImageFilter.CreateBlendMode(SKBlendMode.DstIn, refractedSharp, rim);
            var baseLayer = refractedBlur ?? blurFilter;
            using var combined = masked is null ? null : SKImageFilter.CreateBlendMode(SKBlendMode.SrcOver, baseLayer, masked);
            using var vibUniforms = new SKRuntimeEffectUniforms(vibrancyEff)
            {
                ["u_isDark"] = darkFlag,
                ["u_tintAlpha"] = TintAlpha,
                ["u_tintColor"] = TintRgb,
            };
            using var vibrancy = vibrancyEff.ToColorFilter(vibUniforms);
            using var backdrop = SKImageFilter.CreateColorFilter(vibrancy, combined ?? baseLayer);
            using var restore = new SKAutoCanvasRestore(canvas, true);
            canvas.ClipPath(shapePath, SKClipOperation.Intersect, antialias: true);
            canvas.SaveLayer(new SKCanvasSaveLayerRec { Bounds = bounds, Backdrop = backdrop, Paint = replace });
            DrawHighlights(canvas, overlayEff, SampledRimBoost);
            return;
        }

        // Graceful non-SkSL fallback if runtime shader compilation is unavailable.
        canvas.Save();
        canvas.ClipPath(shapePath, SKClipOperation.Intersect, antialias: true);
        using (var blur = SKImageFilter.CreateBlur(BlurSigma, BlurSigma, SKShaderTileMode.Clamp))
        {
            canvas.SaveLayer(new SKCanvasSaveLayerRec { Bounds = bounds, Backdrop = blur, Paint = replace });
            using var tint = new SKPaint
            {
                Color = new SKColor(TintColor.R, TintColor.G, TintColor.B, (byte)Math.Clamp(TintAlpha * 255f, 0f, 255f)),
            };
            canvas.DrawRect(bounds, tint);
            using var sheenShader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, Height),
                [new SKColor(255, 255, 255, (byte)(IsDark ? 10 : 12)), SKColors.Transparent],
                SKShaderTileMode.Clamp);
            using var sheen = new SKPaint { Shader = sheenShader };
            canvas.DrawRect(bounds, sheen);
            canvas.Restore();
        }
        canvas.Restore();

        // Uniform 0.5px inset keeps the 1px Fresnel rim completely inside [0..Width, 0..Height] without
        // clipping cardinal tangents or distorting exact circles / uneven attached corners.
        var rimW = Math.Max(1f, Width - 1f);
        var rimH = Math.Max(1f, Height - 1f);
        var rimMinHalf = Math.Min(rimW, rimH) * 0.5f;
        var rimTL = Math.Clamp(TopLeftRadius - 0.5f, 0.5f, rimMinHalf);
        var rimTR = Math.Clamp(TopRightRadius - 0.5f, 0.5f, rimMinHalf);
        var rimBR = Math.Clamp(BottomRightRadius - 0.5f, 0.5f, rimMinHalf);
        var rimBL = Math.Clamp(BottomLeftRadius - 0.5f, 0.5f, rimMinHalf);
        using var rimPath = BuildSurfacePath(rimW, rimH, rimTL, rimTR, rimBR, rimBL, rimMinHalf);
        rimPath.Offset(0.5f, 0.5f);

        var boost = Math.Max(RimBoost, 0f);
        byte A(float v) => (byte)Math.Clamp(v * boost * 255f, 0f, 255f);

        if (IsDark)
        {
            using var rimShader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, Height),
                [new SKColor(255, 255, 255, A(0.38f)), new SKColor(255, 255, 255, A(0.11f)), new SKColor(255, 255, 255, A(0.20f))],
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
        else
        {
            // Light mode: neutral contrast outer hairline + crisp luminous white inner specular bevel.
            using var outerHairline = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                Color = new SKColor(0, 0, 0, 38),
            };
            canvas.DrawPath(rimPath, outerHairline);

            var innerW = Math.Max(1f, Width - 2.5f);
            var innerH = Math.Max(1f, Height - 2.5f);
            var innerMinHalf = Math.Min(innerW, innerH) * 0.5f;
            using var innerPath = BuildSurfacePath(
                innerW, innerH,
                Math.Clamp(TopLeftRadius - 1.25f, 0.5f, innerMinHalf),
                Math.Clamp(TopRightRadius - 1.25f, 0.5f, innerMinHalf),
                Math.Clamp(BottomRightRadius - 1.25f, 0.5f, innerMinHalf),
                Math.Clamp(BottomLeftRadius - 1.25f, 0.5f, innerMinHalf),
                innerMinHalf);
            innerPath.Offset(1.25f, 1.25f);
            using var innerShader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, Height),
                [new SKColor(255, 255, 255, A(0.76f)), new SKColor(255, 255, 255, A(0.20f)), new SKColor(255, 255, 255, A(0.42f))],
                [0f, 0.5f, 1f],
                SKShaderTileMode.Clamp);
            using var innerSpec = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                Shader = innerShader,
            };
            canvas.DrawPath(innerPath, innerSpec);
        }
    }

    private static SKPath BuildSurfacePath(float w, float h, float tl, float tr, float br, float bl, float minHalf)
    {
        var uniform = Math.Abs(tl - tr) < 0.01f && Math.Abs(tl - br) < 0.01f && Math.Abs(tl - bl) < 0.01f;
        if (uniform)
        {
            var r = tl;
            if (Math.Abs(w - h) < 0.01f && r >= minHalf - 0.01f)
            {
                var circle = new SKPath();
                circle.AddOval(new SKRect(0, 0, w, h));
                return circle;
            }
            if (r >= minHalf * 0.99f)
            {
                var pill = new SKPath();
                pill.AddRoundRect(new SKRect(0, 0, w, h), r, r);
                return pill;
            }
            return LiquidGlassPanel.BuildSquirclePath(w, h, r);
        }
        return LiquidGlassPanel.BuildUnevenSquirclePath(w, h, tl, tr, br, bl);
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

    // The desktop is already blurred behind the window. Reading back the Skia
    // surface here sees only the tint, potentially split across dirty rectangles.
    // Compose just the local tint and Fresnel detail, independent of that surface.
    public void DrawLiveOverlay(SKCanvas canvas)
    {
        if (LiquidGlassShaders.LensOverlay is { } overlay)
        {
            DrawHighlights(canvas, overlay, RimBoost * (0.4f + 0.6f * Strength),
                (float)Material.TintAlpha, clipCoverage: true);
            return;
        }

        // Retain a translucent fill if this GPU cannot compile the overlay.
        using var path = SurfacePath();
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(TintColor.R, TintColor.G, TintColor.B, (byte)Math.Clamp((float)Material.TintAlpha * 255f, 0f, 255f)),
        };
        canvas.DrawPath(path, paint);
    }

    private SKRuntimeEffectUniforms ShapeUniforms(SKRuntimeEffect effect) => new(effect)
    {
        ["u_size"] = new[] { Width, Height },
        ["u_radii"] = new[] { TopLeftRadius, TopRightRadius, BottomRightRadius, BottomLeftRadius },
        ["u_bevel"] = BevelWidth,
        ["u_isDark"] = IsDark ? 1.0f : 0.0f,
    };

    private SKImageFilter MapFilter(SKRuntimeEffect effect, float? sharpMix = null)
    {
        using var uniforms = ShapeUniforms(effect);
        if (sharpMix is { } mix) uniforms["u_sharpMix"] = mix;
        using var shader = effect.ToShader(uniforms);
        return SKImageFilter.CreateShader(shader);
    }

    private void DrawHighlights(SKCanvas canvas, SKRuntimeEffect overlay, float boost,
        float tint = 0, bool clipCoverage = false)
    {
        using var uniforms = ShapeUniforms(overlay);
        uniforms["u_rimBoost"] = boost;
        uniforms["u_clipCoverage"] = clipCoverage ? 1f : 0f;
        var a = Math.Clamp(tint, 0f, 1f);
        uniforms["u_base"] = new[] { TintColor.R * a / 255f, TintColor.G * a / 255f, TintColor.B * a / 255f, a };
        using var shader = overlay.ToShader(uniforms);
        using var specular = new SKPaint { Shader = shader, IsAntialias = true };
        canvas.DrawRect(0, 0, Width, Height, specular);
    }
}
