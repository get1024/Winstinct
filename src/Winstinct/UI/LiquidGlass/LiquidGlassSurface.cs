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
    private bool _hasCustomTintColor;
    private bool _hasCustomTintAlpha;
    private bool _useLiveOverlay;

    /// <summary>Draw directly over a system-blurred panel without sampling its partially repainted surface.</summary>
    internal bool UseLiveOverlay
    {
        get => _useLiveOverlay;
        set
        {
            if (_useLiveOverlay == value) return;
            _useLiveOverlay = value;
            InvalidateVisual();
        }
    }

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

        // Protect the dark-mode composer's white text against a white desktop.
        (LiquidGlassVariant.Composer, true) => new(
            BlurSigma: 18.0, Refraction: 4.0, Dispersion: 0.07, BevelWidth: 10.0,
            TintColor: Color.FromRgb(64, 64, 64), TintAlpha: 0.065, SharpMix: 0.12, RimBoost: 0.90,
            ShadowElevation: 4.0, CornerRadius: 20.0),
        (LiquidGlassVariant.Composer, false) => new(
            BlurSigma: 12.0, Refraction: 5.0, Dispersion: 0.09, BevelWidth: 10.0,
            TintColor: Colors.White, TintAlpha: 0.16, SharpMix: 0.22, RimBoost: 0.98,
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
        if (change.Property == TintColorProperty && !_applyingPreset)
        {
            _hasCustomTintColor = true;
            return;
        }
        if (change.Property == TintAlphaProperty && !_applyingPreset)
        {
            _hasCustomTintAlpha = true;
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
            _hasCustomTintColor = false;
            _hasCustomTintAlpha = false;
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
            if (!_hasCustomTintColor) SetCurrentValue(TintColorProperty, preset.TintColor);
            if (!_hasCustomTintAlpha) SetCurrentValue(TintAlphaProperty, preset.TintAlpha);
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

        var preset = new LiquidGlassPreset(BlurSigma, Refraction, Dispersion, BevelWidth, TintColor,
            TintAlpha, SharpMix, RimBoost, ShadowElevation, GlassCornerRadius);
        var radius = (float)GlassCornerRadius;
        var attached = (float)AttachedCornerRadius;
        var lens = new GlassLens(new SKSize((float)w, (float)h), preset, IsDark,
            (float)Math.Clamp(RefractionScale, 0.0, 1.5), radius, radius,
            AttachedCorner == LiquidGlassAttachedCorner.BottomRight ? attached : radius,
            AttachedCorner == LiquidGlassAttachedCorner.BottomLeft ? attached : radius);
        var menu = GlassVariant == LiquidGlassVariant.PopoverMenu && !UseLiveOverlay;
        var pad = Math.Max(menu ? lens.SamplingMargin : 4, ShadowElevation * 2.8);
        var drawBounds = new Rect(-pad, -pad, w + pad * 2, h + pad * 2);
        context.Custom(new LensDrawOp(drawBounds, lens, UseLiveOverlay, menu));
    }

    private sealed class LensDrawOp(Rect bounds, GlassLens lens, bool useLiveOverlay, bool menu) : ICustomDrawOperation
    {
        private readonly GlassLens.MenuSample? _menu = menu ? new() : null;
        public Rect Bounds => bounds;
        public void Dispose() => _menu?.Dispose();
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => p.X >= 0 && p.Y >= 0 && p.X <= lens.Size.Width && p.Y <= lens.Size.Height;

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature is null) return;
            using var lease = feature.Lease();
            if (useLiveOverlay) lens.DrawLiveOverlay(lease.SkCanvas);
            // Some Avalonia contexts expose only the canvas. Its owning surface,
            // when available, is also borrowed and must not be disposed here.
            else lens.Draw(lease.SkCanvas, lease.SkSurface ?? lease.SkCanvas.Surface, lease.GrContext, _menu);
        }
    }
}
