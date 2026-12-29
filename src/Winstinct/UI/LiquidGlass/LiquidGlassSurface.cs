using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using SkiaSharp;

namespace Winstinct.UI.LiquidGlass;

/// <summary>
/// Semantic Liquid Glass material presets. Selecting a <see cref="LiquidGlassVariant"/> drives every
/// optical parameter (<c>BlurSigma</c>, <c>Refraction</c>, <c>Dispersion</c>, <c>BevelWidth</c>,
/// <c>TintColor</c>, <c>TintAlpha</c>, <c>SharpMix</c>, <c>RimBoost</c>, <c>ShadowElevation</c>,
/// and default <c>GlassCornerRadius</c>) from one central preset table so callers never hardcode
/// optical values ad hoc.
/// </summary>
public enum LiquidGlassVariant
{
    /// <summary>Footer action capsule, circular menu button, and floating status/notice pills.</summary>
    Capsule,
    /// <summary>True translucent frosted PopoverMenu (Actions, App, Filter dropdowns).</summary>
    PopoverMenu,
    /// <summary>Untinted Liquid Glass composer bar (AI Chat, Quick AI, note prompt surfaces).</summary>
    Composer,
    /// <summary>Modal confirmation, prompt, and floating editor glass surfaces.</summary>
    Dialog,
    /// <summary>Transient HUD surfaces (Volume HUD, Message pill, Dictation capsule).</summary>
    Hud,
    /// <summary>Floating compact bar / toolbar control capsules.</summary>
    Bar,
}

/// <summary>
/// Identifies which bottom corner of a <see cref="LiquidGlassSurface"/> meets an adjacent circular
/// or capsule control (matching Tinycast <c>PopoverMenu.SurfaceShape</c>: attached corner rises to
/// <c>18px</c> while other corners keep <c>16px</c>).
/// </summary>
public enum LiquidGlassAttachedCorner
{
    None,
    BottomLeft,
    BottomRight,
}

/// <summary>Central optical preset table entry for <see cref="LiquidGlassSurface"/>.</summary>
public readonly record struct LiquidGlassPreset(
    double BlurSigma,
    double Refraction,
    double Dispersion,
    double BevelWidth,
    Color TintColor,
    double TintAlpha,
    double SharpMix,
    double RimBoost,
    double ShadowElevation,
    double CornerRadius);

/// <summary>
/// A floating in-app Liquid Glass surface (used for footer capsules, notice pills, popover menus,
/// composers, dialogs, and HUDs). Drives all optical parameters from <see cref="GlassVariant"/> and
/// renders true frosted Liquid Glass identically on both the SkSL GPU lens path and the live
/// Windows composition backdrop-layer path.
/// </summary>
public sealed class LiquidGlassSurface : ContentControl
{
    public static readonly StyledProperty<LiquidGlassVariant> GlassVariantProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, LiquidGlassVariant>(nameof(GlassVariant), LiquidGlassVariant.Capsule);

    public static readonly StyledProperty<LiquidGlassAttachedCorner> AttachedCornerProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, LiquidGlassAttachedCorner>(nameof(AttachedCorner), LiquidGlassAttachedCorner.None);

    public static readonly StyledProperty<double> AttachedCornerRadiusProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(AttachedCornerRadius), 18.0);

    public static readonly StyledProperty<double> GlassCornerRadiusProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(GlassCornerRadius), 18.0);

    public static readonly StyledProperty<bool> IsDarkProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, bool>(nameof(IsDark), true);

    public static readonly StyledProperty<double> BlurSigmaProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(BlurSigma), 14.0);

    public static readonly StyledProperty<double> RefractionProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(Refraction), 4.5);

    public static readonly StyledProperty<double> DispersionProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(Dispersion), 0.09);

    public static readonly StyledProperty<double> BevelWidthProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(BevelWidth), 7.5);

    public static readonly StyledProperty<double> TintAlphaProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(TintAlpha), 0.095);

    public static readonly StyledProperty<Color> TintColorProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, Color>(nameof(TintColor), Colors.White);

    public static readonly StyledProperty<double> SharpMixProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(SharpMix), 0.14);

    public static readonly StyledProperty<double> RimBoostProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(RimBoost), 0.95);

    public static readonly StyledProperty<double> ShadowElevationProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(ShadowElevation), 2.0);

    public static readonly StyledProperty<double> RefractionScaleProperty =
        AvaloniaProperty.Register<LiquidGlassSurface, double>(nameof(RefractionScale), 1.0);

    private bool _applyingPreset;
    private bool _syncingTheme;
    private bool _hasExplicitIsDark;
    private bool _hasCustomCornerRadius;

    static LiquidGlassSurface()
    {
        AffectsRender<LiquidGlassSurface>(
            GlassVariantProperty, AttachedCornerProperty, AttachedCornerRadiusProperty,
            GlassCornerRadiusProperty, IsDarkProperty, BlurSigmaProperty, RefractionProperty,
            DispersionProperty, BevelWidthProperty, TintAlphaProperty, TintColorProperty,
            SharpMixProperty, RimBoostProperty, ShadowElevationProperty, RefractionScaleProperty);
    }

    public LiquidGlassSurface()
    {
        ApplyPreset();
    }

    public LiquidGlassVariant GlassVariant { get => GetValue(GlassVariantProperty); set => SetValue(GlassVariantProperty, value); }
    public LiquidGlassAttachedCorner AttachedCorner { get => GetValue(AttachedCornerProperty); set => SetValue(AttachedCornerProperty, value); }
    public double AttachedCornerRadius { get => GetValue(AttachedCornerRadiusProperty); set => SetValue(AttachedCornerRadiusProperty, value); }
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
    /// <summary>Scales Snell refraction, dispersion, and rim clarity for Regular / Subtle / Reduced intensity.</summary>
    public double RefractionScale { get => GetValue(RefractionScaleProperty); set => SetValue(RefractionScaleProperty, value); }

    /// <summary>
    /// Single source of truth for every Liquid Glass surface preset across Dark and Light themes.
    /// Every preset is pure neutral (zero artificial blue tint) and translucent frosted glass.
    /// </summary>
    public static LiquidGlassPreset ResolvePreset(LiquidGlassVariant variant, bool isDark) => (variant, isDark) switch
    {
        // Floating footer capsules & status pills (Tinycast frosted(in: Capsule()) / Circle()).
        // Light mode stays crystal translucent (~0.16) with crisp convex rim refraction so 36px pills never turn chalky.
        (LiquidGlassVariant.Capsule, true) => new(
            BlurSigma: 14.0, Refraction: 4.5, Dispersion: 0.09, BevelWidth: 7.5,
            TintColor: Colors.White, TintAlpha: 0.095, SharpMix: 0.14, RimBoost: 0.95,
            ShadowElevation: 2.0, CornerRadius: 18.0),
        (LiquidGlassVariant.Capsule, false) => new(
            BlurSigma: 7.5, Refraction: 7.5, Dispersion: 0.14, BevelWidth: 10.0,
            TintColor: Colors.White, TintAlpha: 0.16, SharpMix: 0.38, RimBoost: 1.05,
            ShadowElevation: 2.4, CornerRadius: 18.0),

        // PopoverMenu (Actions / App / Filter dropdowns): true translucent frosted Liquid Glass, never an opaque slab.
        (LiquidGlassVariant.PopoverMenu, true) => new(
            BlurSigma: 20.0, Refraction: 4.5, Dispersion: 0.08, BevelWidth: 10.0,
            TintColor: Color.FromRgb(16, 18, 22), TintAlpha: 0.38, SharpMix: 0.08, RimBoost: 0.92,
            ShadowElevation: 6.0, CornerRadius: 16.0),
        (LiquidGlassVariant.PopoverMenu, false) => new(
            BlurSigma: 16.0, Refraction: 5.0, Dispersion: 0.09, BevelWidth: 10.5,
            TintColor: Colors.White, TintAlpha: 0.42, SharpMix: 0.16, RimBoost: 1.00,
            ShadowElevation: 5.5, CornerRadius: 16.0),

        // Untinted Liquid Glass composer bar (Tinycast AI Chat / Quick AI composer at Radius.dialog = 20).
        (LiquidGlassVariant.Composer, true) => new(
            BlurSigma: 18.0, Refraction: 4.0, Dispersion: 0.07, BevelWidth: 10.0,
            TintColor: Colors.White, TintAlpha: 0.065, SharpMix: 0.12, RimBoost: 0.90,
            ShadowElevation: 4.0, CornerRadius: 20.0),
        (LiquidGlassVariant.Composer, false) => new(
            BlurSigma: 12.0, Refraction: 5.0, Dispersion: 0.09, BevelWidth: 10.0,
            TintColor: Colors.White, TintAlpha: 0.22, SharpMix: 0.22, RimBoost: 0.98,
            ShadowElevation: 3.5, CornerRadius: 20.0),

        // Modal dialog / floating editor sibling surface (Tinycast DialogView .glassEffect(.regular) + panelScrim).
        (LiquidGlassVariant.Dialog, true) => new(
            BlurSigma: 22.0, Refraction: 5.0, Dispersion: 0.08, BevelWidth: 12.0,
            TintColor: Color.FromRgb(10, 11, 14), TintAlpha: 0.44, SharpMix: 0.06, RimBoost: 0.90,
            ShadowElevation: 10.0, CornerRadius: 20.0),
        (LiquidGlassVariant.Dialog, false) => new(
            BlurSigma: 18.0, Refraction: 5.5, Dispersion: 0.09, BevelWidth: 12.0,
            TintColor: Colors.White, TintAlpha: 0.46, SharpMix: 0.12, RimBoost: 0.98,
            ShadowElevation: 8.5, CornerRadius: 20.0),

        // Transient HUDs (Volume HUD, Message pill, Dictation capsule: neutral panelScrim depth).
        (LiquidGlassVariant.Hud, true) => new(
            BlurSigma: 18.0, Refraction: 4.0, Dispersion: 0.08, BevelWidth: 9.0,
            TintColor: Colors.Black, TintAlpha: 0.40, SharpMix: 0.10, RimBoost: 0.88,
            ShadowElevation: 6.0, CornerRadius: 20.0),
        (LiquidGlassVariant.Hud, false) => new(
            BlurSigma: 14.0, Refraction: 5.0, Dispersion: 0.10, BevelWidth: 9.5,
            TintColor: Colors.White, TintAlpha: 0.36, SharpMix: 0.20, RimBoost: 1.00,
            ShadowElevation: 5.5, CornerRadius: 20.0),

        // Floating toolbar / compact bar control pills.
        (LiquidGlassVariant.Bar, true) => new(
            BlurSigma: 16.0, Refraction: 4.0, Dispersion: 0.08, BevelWidth: 8.0,
            TintColor: Colors.White, TintAlpha: 0.08, SharpMix: 0.12, RimBoost: 0.90,
            ShadowElevation: 1.5, CornerRadius: 18.0),
        (LiquidGlassVariant.Bar, false) => new(
            BlurSigma: 9.5, Refraction: 6.0, Dispersion: 0.11, BevelWidth: 9.0,
            TintColor: Colors.White, TintAlpha: 0.18, SharpMix: 0.30, RimBoost: 1.02,
            ShadowElevation: 2.0, CornerRadius: 18.0),

        _ => ResolvePreset(LiquidGlassVariant.Capsule, isDark),
    };

    /// <summary>Computes the matching Avalonia <see cref="CornerRadius"/> for inner content clipping.</summary>
    public CornerRadius EffectiveCornerRadius()
    {
        var r = GlassCornerRadius;
        var attached = AttachedCornerRadius;
        return AttachedCorner switch
        {
            LiquidGlassAttachedCorner.BottomLeft => new CornerRadius(r, r, r, attached),
            LiquidGlassAttachedCorner.BottomRight => new CornerRadius(r, r, attached, r),
            _ => new CornerRadius(r),
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeVariantChanged;
        SyncThemeFromVariant();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) => SyncThemeFromVariant();

    private void SyncThemeFromVariant()
    {
        if (_hasExplicitIsDark) return;
        _syncingTheme = true;
        try
        {
            SetCurrentValue(IsDarkProperty, ActualThemeVariant != ThemeVariant.Light);
            ApplyPreset();
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GlassCornerRadiusProperty && !_applyingPreset)
        {
            _hasCustomCornerRadius = true;
            return;
        }
        if (change.Property == IsDarkProperty)
        {
            if (!_syncingTheme) _hasExplicitIsDark = true;
            ApplyPreset();
            return;
        }
        if (change.Property == GlassVariantProperty)
        {
            _hasCustomCornerRadius = false;
            ApplyPreset();
        }
    }

    private void ApplyPreset()
    {
        if (_applyingPreset) return;
        _applyingPreset = true;
        try
        {
            var preset = ResolvePreset(GlassVariant, IsDark);
            SetCurrentValue(BlurSigmaProperty, preset.BlurSigma);
            SetCurrentValue(RefractionProperty, preset.Refraction);
            SetCurrentValue(DispersionProperty, preset.Dispersion);
            SetCurrentValue(BevelWidthProperty, preset.BevelWidth);
            SetCurrentValue(TintColorProperty, preset.TintColor);
            SetCurrentValue(TintAlphaProperty, preset.TintAlpha);
            SetCurrentValue(SharpMixProperty, preset.SharpMix);
            SetCurrentValue(RimBoostProperty, preset.RimBoost);
            SetCurrentValue(ShadowElevationProperty, preset.ShadowElevation);
            if (!_hasCustomCornerRadius)
            {
                SetCurrentValue(GlassCornerRadiusProperty, preset.CornerRadius);
            }
        }
        finally
        {
            _applyingPreset = false;
        }
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        var pad = Math.Max(4, ShadowElevation * 2.8);
        var drawBounds = new Rect(-pad, -pad, w + pad * 2, h + pad * 2);

        var rBase = (float)GlassCornerRadius;
        var rAttached = (float)AttachedCornerRadius;
        var rTL = rBase;
        var rTR = rBase;
        var rBR = AttachedCorner == LiquidGlassAttachedCorner.BottomRight ? rAttached : rBase;
        var rBL = AttachedCorner == LiquidGlassAttachedCorner.BottomLeft ? rAttached : rBase;

        context.Custom(new LensDrawOp(
            drawBounds,
            new SKSize((float)w, (float)h),
            rTL,
            rTR,
            rBR,
            rBL,
            IsDark,
            (float)BlurSigma,
            (float)Refraction,
            (float)Dispersion,
            (float)BevelWidth,
            (float)TintAlpha,
            TintColor,
            (float)SharpMix,
            (float)RimBoost,
            (float)ShadowElevation,
            (float)Math.Clamp(RefractionScale, 0.0, 1.5)));
    }

    /// <summary>
    /// Deterministic CPU/GPU verification hook exercising the exact same rendering pipeline as
    /// <see cref="LensDrawOp.Render"/> for both the SkSL lens path (<paramref name="forceBackdropLayer"/> = false
    /// with a non-null <paramref name="surface"/>) and the live Windows DirectComposition fallback path
    /// (<paramref name="forceBackdropLayer"/> = true).
    /// </summary>
    internal static void RenderLensForTest(
        SKCanvas canvas,
        SKSurface? surface,
        SKSize size,
        float rTL,
        float rTR,
        float rBR,
        float rBL,
        bool isDark,
        LiquidGlassPreset preset,
        float refractionScale = 1.0f,
        bool forceBackdropLayer = false)
    {
        if (size.Width <= 1f || size.Height <= 1f) return;
        RenderLensCore(
            canvas,
            surface,
            grContext: null,
            size,
            rTL,
            rTR,
            rBR,
            rBL,
            isDark,
            (float)preset.BlurSigma,
            (float)preset.Refraction,
            (float)preset.Dispersion,
            (float)preset.BevelWidth,
            (float)preset.TintAlpha,
            preset.TintColor,
            (float)preset.SharpMix,
            (float)preset.RimBoost,
            (float)preset.ShadowElevation,
            Math.Clamp(refractionScale, 0f, 1.5f),
            forceBackdropLayer);
    }

    private static void RenderLensCore(
        SKCanvas canvas,
        SKSurface? surface,
        GRContext? grContext,
        SKSize size,
        float rTL,
        float rTR,
        float rBR,
        float rBL,
        bool isDark,
        float blurSigma,
        float refraction,
        float dispersion,
        float bevelWidth,
        float tintAlpha,
        Color tintColor,
        float sharpMix,
        float rimBoost,
        float shadowElevation,
        float refractionScale,
        bool forceBackdropLayer)
    {
        var w = size.Width;
        var h = size.Height;
        var minHalf = Math.Min(w, h) * 0.5f;
        var tl = Math.Min(rTL, minHalf);
        var tr = Math.Min(rTR, minHalf);
        var br = Math.Min(rBR, minHalf);
        var bl = Math.Min(rBL, minHalf);

        var scale = Math.Clamp(refractionScale, 0f, 1.5f);
        var effRefraction = refraction * scale;
        var effDispersion = dispersion * scale;
        var effSharpMix = Math.Clamp(sharpMix * (0.35f + 0.65f * scale), 0f, 1f);
        var effTintAlpha = (!isDark && scale <= 0.25f)
            ? Math.Min(0.75f, tintAlpha + (1f - scale) * 0.16f)
            : tintAlpha;

        using var shapePath = BuildSurfacePath(w, h, tl, tr, br, bl, minHalf);

        // 1. Capture the live GPU framebuffer directly behind this control BEFORE drawing its shadow/lens.
        SKImage? fullProbe = null;
        SKImage? sharpSub = null;
        SKImage? blurSub = null;
        SKMatrix localToSub = SKMatrix.Identity;
        var hasBackdrop = false;

        try
        {
            if (!forceBackdropLayer && surface is not null)
            {
                var total = canvas.TotalMatrix;
                var devRect = total.MapRect(new SKRect(0, 0, w, h));
                var scaleX = Math.Max(0.25f, Math.Abs(total.ScaleX));
                var scaleY = Math.Max(0.25f, Math.Abs(total.ScaleY));
                var marginPx = (int)Math.Ceiling((blurSigma * 2.2f + effRefraction + 4f) * Math.Max(scaleX, scaleY));

                fullProbe = surface.Snapshot();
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
                        // Avoid calling Subset when the requested rect spans the entire snapshot: SkiaSharp's
                        // HandleDictionary aliases identical native SKImage pointers back to fullProbe.
                        sharpSub = (subset.Left == 0 && subset.Top == 0 && subset.Right == surfW && subset.Bottom == surfH)
                            ? fullProbe
                            : fullProbe.Subset(subset);
                        if (sharpSub is not null)
                        {
                            blurSub = CreateBlurredCopy(grContext, sharpSub, blurSigma * Math.Max(scaleX, scaleY));
                            var ox = devRect.Left - subset.Left;
                            var oy = devRect.Top - subset.Top;
                            localToSub = SKMatrix.CreateScaleTranslation(
                                devRect.Width / Math.Max(w, 0.001f),
                                devRect.Height / Math.Max(h, 0.001f),
                                ox,
                                oy);
                            if (localToSub.TryInvert(out var inv))
                            {
                                localToSub = inv;
                                hasBackdrop = blurSub is not null;
                            }
                        }
                    }
                }
            }

            // 2. Delicate soft ambient shadow under floating menus / pills / dialogs (never dark or muddy).
            if (shadowElevation > 0.5f)
            {
                canvas.Save();
                canvas.Translate(0, shadowElevation * 0.40f);
                using var shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shadowElevation * 1.15f);
                using var shadow = new SKPaint
                {
                    IsAntialias = true,
                    Color = isDark
                        ? new SKColor(0, 0, 0, (byte)Math.Clamp(shadowElevation * 4.0f + 6f, 10, 52))
                        : new SKColor(0, 0, 0, (byte)Math.Clamp(shadowElevation * 2.2f + 4f, 8, 30)),
                    MaskFilter = shadowBlur,
                };
                canvas.DrawPath(shapePath, shadow);
                canvas.Restore();
            }

            // 3. Execute SkSL Liquid Glass lens shader over live refracted pixels.
            var effect = LiquidGlassShaders.Lens;
            if (!forceBackdropLayer && hasBackdrop && effect is not null && blurSub is not null && sharpSub is not null)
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
                    ["u_radii"] = new[] { tl, tr, br, bl },
                    ["u_isDark"] = isDark ? 1.0f : 0.0f,
                    ["u_bevel"] = bevelWidth,
                    ["u_refraction"] = effRefraction,
                    ["u_dispersion"] = effDispersion,
                    ["u_tintAlpha"] = effTintAlpha,
                    ["u_rimBoost"] = rimBoost,
                    ["u_tintColor"] = new[] { tintColor.R / 255f, tintColor.G / 255f, tintColor.B / 255f },
                    ["u_sharpMix"] = effSharpMix,
                };
                using var shader = effect.ToShader(uniforms, children);
                using var paint = new SKPaint { Shader = shader, IsAntialias = true };
                canvas.DrawRect(0, 0, w, h, paint);
                return;
            }

            // Live Windows DirectComposition path (where SkSurface is null):
            // runs a genuine GPU Skia ImageFilter DAG (Blur + Snell DisplacementMapEffect + Sharp RimMix +
            // Vibrancy/Quartz ColorFilter) plus pixel-exact SDF LensOverlay (innerDepth + dual Fresnel + hairline).
            RenderBackdropLayer(
                canvas, shapePath, w, h, tl, tr, br, bl,
                isDark, blurSigma, effRefraction, bevelWidth, effTintAlpha, tintColor, effSharpMix, rimBoost);
        }
        finally
        {
            blurSub?.Dispose();
            if (!ReferenceEquals(sharpSub, fullProbe)) sharpSub?.Dispose();
            fullProbe?.Dispose();
        }
    }

    private static void RenderBackdropLayer(
        SKCanvas canvas,
        SKPath shapePath,
        float w,
        float h,
        float tl,
        float tr,
        float br,
        float bl,
        bool isDark,
        float blurSigma,
        float effRefraction,
        float bevelWidth,
        float effTintAlpha,
        Color tintColor,
        float effSharpMix,
        float rimBoost)
    {
        var bounds = new SKRect(0, 0, w, h);
        var dispEff = LiquidGlassShaders.LensDisplacement;
        var rimMaskEff = LiquidGlassShaders.LensRimMask;
        var vibrancyEff = LiquidGlassShaders.LensVibrancy;
        var overlayEff = LiquidGlassShaders.LensOverlay;

        if (dispEff is not null && rimMaskEff is not null && vibrancyEff is not null && overlayEff is not null)
        {
            var isDarkFlag = isDark ? 1.0f : 0.0f;
            var sizeArr = new[] { w, h };
            var radiiArr = new[] { tl, tr, br, bl };

            SKRuntimeEffectUniforms? dispUniforms = null;
            SKShader? dispShader = null;
            SKImageFilter? dispFilter = null;
            SKRuntimeEffectUniforms? rimUniforms = null;
            SKShader? rimShader = null;
            SKImageFilter? rimFilter = null;
            SKImageFilter? blurFilter = null;
            SKImageFilter? refractedBlur = null;
            SKImageFilter? refractedSharp = null;
            SKImageFilter? maskedSharp = null;
            SKImageFilter? combined = null;
            SKRuntimeEffectUniforms? vibUniforms = null;
            SKColorFilter? vibColorFilter = null;
            SKImageFilter? backdropFilter = null;
            SKRuntimeEffectUniforms? ovUniforms = null;
            SKShader? ovShader = null;
            SKPaint? ovPaint = null;

            try
            {
                blurFilter = SKImageFilter.CreateBlur(blurSigma, blurSigma, SKShaderTileMode.Clamp);
                var useRefraction = effRefraction > 0.05f;
                var useSharpMix = effSharpMix > 0.005f;

                if (useRefraction)
                {
                    dispUniforms = new SKRuntimeEffectUniforms(dispEff)
                    {
                        ["u_size"] = sizeArr,
                        ["u_radii"] = radiiArr,
                        ["u_bevel"] = bevelWidth,
                        ["u_isDark"] = isDarkFlag,
                    };
                    dispShader = dispEff.ToShader(dispUniforms);
                    dispFilter = SKImageFilter.CreateShader(dispShader);
                    refractedBlur = SKImageFilter.CreateDisplacementMapEffect(
                        SKColorChannel.R, SKColorChannel.G, effRefraction * 2f, dispFilter, blurFilter);
                }

                var baseLayer = refractedBlur ?? blurFilter;
                SKImageFilter opticalBase = baseLayer;

                if (useSharpMix)
                {
                    rimUniforms = new SKRuntimeEffectUniforms(rimMaskEff)
                    {
                        ["u_size"] = sizeArr,
                        ["u_radii"] = radiiArr,
                        ["u_bevel"] = bevelWidth,
                        ["u_isDark"] = isDarkFlag,
                        ["u_sharpMix"] = effSharpMix,
                    };
                    rimShader = rimMaskEff.ToShader(rimUniforms);
                    rimFilter = SKImageFilter.CreateShader(rimShader);

                    if (useRefraction && dispFilter is not null)
                    {
                        refractedSharp = SKImageFilter.CreateDisplacementMapEffect(
                            SKColorChannel.R, SKColorChannel.G, effRefraction * 2f, dispFilter, input: null);
                    }
                    maskedSharp = SKImageFilter.CreateBlendMode(SKBlendMode.DstIn, refractedSharp, rimFilter);
                    combined = SKImageFilter.CreateBlendMode(SKBlendMode.SrcOver, baseLayer, maskedSharp);
                    opticalBase = combined;
                }

                vibUniforms = new SKRuntimeEffectUniforms(vibrancyEff)
                {
                    ["u_isDark"] = isDarkFlag,
                    ["u_tintAlpha"] = effTintAlpha,
                    ["u_tintColor"] = new[] { tintColor.R / 255f, tintColor.G / 255f, tintColor.B / 255f },
                };
                vibColorFilter = vibrancyEff.ToColorFilter(vibUniforms);
                backdropFilter = SKImageFilter.CreateColorFilter(vibColorFilter, opticalBase);

                ovUniforms = new SKRuntimeEffectUniforms(overlayEff)
                {
                    ["u_size"] = sizeArr,
                    ["u_radii"] = radiiArr,
                    ["u_isDark"] = isDarkFlag,
                    ["u_bevel"] = bevelWidth,
                    ["u_rimBoost"] = rimBoost,
                };
                ovShader = overlayEff.ToShader(ovUniforms);
                ovPaint = new SKPaint
                {
                    Shader = ovShader,
                    IsAntialias = true,
                    BlendMode = isDark ? SKBlendMode.Plus : SKBlendMode.SrcOver,
                };

                canvas.Save();
                canvas.ClipPath(shapePath, SKClipOperation.Intersect, antialias: true);
                canvas.SaveLayer(new SKCanvasSaveLayerRec { Bounds = bounds, Backdrop = backdropFilter });
                canvas.DrawRect(bounds, ovPaint);
                canvas.Restore();
                canvas.Restore();
                return;
            }
            finally
            {
                ovPaint?.Dispose();
                ovShader?.Dispose();
                ovUniforms?.Dispose();
                backdropFilter?.Dispose();
                vibColorFilter?.Dispose();
                vibUniforms?.Dispose();
                combined?.Dispose();
                maskedSharp?.Dispose();
                refractedSharp?.Dispose();
                refractedBlur?.Dispose();
                blurFilter?.Dispose();
                rimFilter?.Dispose();
                rimShader?.Dispose();
                rimUniforms?.Dispose();
                dispFilter?.Dispose();
                dispShader?.Dispose();
                dispUniforms?.Dispose();
            }
        }

        // Graceful non-SkSL fallback if runtime shader compilation is unavailable.
        canvas.Save();
        canvas.ClipPath(shapePath, SKClipOperation.Intersect, antialias: true);
        using (var blur = SKImageFilter.CreateBlur(blurSigma, blurSigma, SKShaderTileMode.Clamp))
        {
            canvas.SaveLayer(new SKCanvasSaveLayerRec { Bounds = bounds, Backdrop = blur });
            using var tint = new SKPaint
            {
                Color = new SKColor(tintColor.R, tintColor.G, tintColor.B, (byte)Math.Clamp(effTintAlpha * 255f, 0f, 255f)),
            };
            canvas.DrawRect(bounds, tint);
            using var sheenShader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, h),
                [new SKColor(255, 255, 255, (byte)(isDark ? 10 : 12)), SKColors.Transparent],
                SKShaderTileMode.Clamp);
            using var sheen = new SKPaint { Shader = sheenShader };
            canvas.DrawRect(bounds, sheen);
            canvas.Restore();
        }
        canvas.Restore();

        // Uniform 0.5px inset keeps the 1px Fresnel rim completely inside [0..w, 0..h] without
        // clipping cardinal tangents or distorting exact circles / uneven attached corners.
        var rimW = Math.Max(1f, w - 1f);
        var rimH = Math.Max(1f, h - 1f);
        var rimMinHalf = Math.Min(rimW, rimH) * 0.5f;
        var rimTL = Math.Clamp(tl - 0.5f, 0.5f, rimMinHalf);
        var rimTR = Math.Clamp(tr - 0.5f, 0.5f, rimMinHalf);
        var rimBR = Math.Clamp(br - 0.5f, 0.5f, rimMinHalf);
        var rimBL = Math.Clamp(bl - 0.5f, 0.5f, rimMinHalf);
        using var rimPath = BuildSurfacePath(rimW, rimH, rimTL, rimTR, rimBR, rimBL, rimMinHalf);
        rimPath.Offset(0.5f, 0.5f);

        byte A(float v) => (byte)Math.Clamp(v * Math.Max(rimBoost, 0f) * 255f, 0f, 255f);

        if (isDark)
        {
            using var rimShader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, h),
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

            var innerW = Math.Max(1f, w - 2.5f);
            var innerH = Math.Max(1f, h - 2.5f);
            var innerMinHalf = Math.Min(innerW, innerH) * 0.5f;
            using var innerPath = BuildSurfacePath(
                innerW, innerH,
                Math.Clamp(tl - 1.25f, 0.5f, innerMinHalf),
                Math.Clamp(tr - 1.25f, 0.5f, innerMinHalf),
                Math.Clamp(br - 1.25f, 0.5f, innerMinHalf),
                Math.Clamp(bl - 1.25f, 0.5f, innerMinHalf),
                innerMinHalf);
            innerPath.Offset(1.25f, 1.25f);
            using var innerShader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, h),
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
            if (r >= minHalf * 0.92f)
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

    private sealed class LensDrawOp(
        Rect bounds,
        SKSize size,
        float rTL,
        float rTR,
        float rBR,
        float rBL,
        bool isDark,
        float blurSigma,
        float refraction,
        float dispersion,
        float bevelWidth,
        float tintAlpha,
        Color tintColor,
        float sharpMix,
        float rimBoost,
        float shadowElevation,
        float refractionScale) : ICustomDrawOperation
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
            RenderLensCore(
                lease.SkCanvas,
                lease.SkSurface,
                lease.GrContext,
                size,
                rTL,
                rTR,
                rBR,
                rBL,
                isDark,
                blurSigma,
                refraction,
                dispersion,
                bevelWidth,
                tintAlpha,
                tintColor,
                sharpMix,
                rimBoost,
                shadowElevation,
                refractionScale,
                forceBackdropLayer: false);
        }
    }
}
