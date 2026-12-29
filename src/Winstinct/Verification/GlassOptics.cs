#if DEBUG
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using SkiaSharp;
using Winstinct.UI.LiquidGlass;

namespace Winstinct.Verification;

/// <summary>CPU-only optical measurements shared by desktop tests and the interactive verifier.</summary>
internal static class GlassOptics
{
    internal readonly record struct LiveCapsuleStats(float ClearAnnulusMeanLuma, float ClearAnnulusMeanChroma, float PerimeterMinLuma);

    /// <summary>
    /// Samples the clear optical glass annulus of the circular 36×36 <c>MenuCapsule</c>
    /// (radius 8..14 DIP from center, cleanly avoiding the center 14×8 hamburger icon bars)
    /// and its outer perimeter band (distIn 0.2..4.5 DIP) directly from a captured PNG.
    /// </summary>
    internal static LiveCapsuleStats MeasureCapsule(SKImage image, SKPoint panelOrigin, double scale, Rect menuDip)
    {
        var pixels = ReadPremulBgra(image, out var w, out var h);
        var cx = panelOrigin.X + (float)((menuDip.X + menuDip.Width * 0.5) * scale);
        var cy = panelOrigin.Y + (float)((menuDip.Y + menuDip.Height * 0.5) * scale);
        var radius = (float)(Math.Min(menuDip.Width, menuDip.Height) * 0.5 * scale);
        var s = (float)scale;

        var x0 = Math.Clamp((int)Math.Floor(cx - radius - 1), 0, w - 1);
        var x1 = Math.Clamp((int)Math.Ceiling(cx + radius + 1), 0, w - 1);
        var y0 = Math.Clamp((int)Math.Floor(cy - radius - 1), 0, h - 1);
        var y1 = Math.Clamp((int)Math.Ceiling(cy + radius + 1), 0, h - 1);

        double lumaSum = 0;
        double chromaSum = 0;
        var annulusCount = 0;
        var perimMinLuma = 1.0f;

        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var dx = (x + 0.5f) - cx;
                var dy = (y + 0.5f) - cy;
                var distFromCenter = MathF.Sqrt(dx * dx + dy * dy);
                var distInDip = (radius - distFromCenter) / s;
                var distCenterDip = distFromCenter / s;

                var idx = (y * w + x) * 4;
                var (r, g, b, _) = Unpremul(pixels, idx);
                var luma = Luma(r, g, b);

                if (distInDip >= 0.2f && distInDip <= 4.5f)
                {
                    if (luma < perimMinLuma) perimMinLuma = luma;
                }

                // Clear glass annulus around center bars (bars span ~[-7..7] x [-3..3] DIP).
                if (distCenterDip >= 8.5f && distInDip >= 4.0f)
                {
                    lumaSum += luma;
                    chromaSum += Chroma(r, g, b);
                    annulusCount++;
                }
            }
        }

        return new LiveCapsuleStats(
            ClearAnnulusMeanLuma: annulusCount > 0 ? (float)(lumaSum / annulusCount) : 1f,
            ClearAnnulusMeanChroma: annulusCount > 0 ? (float)(chromaSum / annulusCount) : 0f,
            PerimeterMinLuma: perimMinLuma);
    }

    // =========================================================================
    // Deterministic CPU Skia Optical Self-Tests (LensSksl + RenderBackdropLayer)
    // =========================================================================

    internal static bool Run(StringBuilder report)
    {
        var allPassed = true;

        void RunCheck(string name, Func<(bool Ok, string Detail)> test)
        {
            try
            {
                var (ok, detail) = test();
                if (!ok) allPassed = false;
                report.AppendLine($"selftest_{name}={(ok ? "PASS" : "FAIL")} ({detail})");
            }
            catch (Exception ex)
            {
                allPassed = false;
                report.AppendLine($"selftest_{name}=FAIL (exception: {ex.GetType().Name}: {ex.Message})");
            }
        }

        RunCheck("shader_compile_and_premul", TestShaderCompileAndPremulSafety);
        RunCheck("preset_anti_slab_contract", TestPresetAntiSlabContract);
        RunCheck("light_colorful_hue_survival", TestLightColorfulHueSurvival);
        RunCheck("snell_refraction_and_parity", TestSnellRefractionAndParity);
        RunCheck("white_bg_rim_and_dual_fresnel", TestWhiteBgRimAndDualFresnel);
        RunCheck("dark_mode_non_regression", TestDarkModeNonRegression);
        RunCheck("uneven_corners_and_intensity_scaling", TestUnevenCornersAndIntensityScaling);

        return allPassed;
    }

    private static (bool Ok, string Detail) TestShaderCompileAndPremulSafety()
    {
        LiquidGlassShaders.WarmUp();
        if (LiquidGlassShaders.Backdrop is null) return (false, "Backdrop SkSL failed to compile");
        if (LiquidGlassShaders.Live is null) return (false, "Live glass SkSL failed to compile");
        if (LiquidGlassShaders.LensOverlay is null) return (false, "Lens overlay SkSL failed to compile");
        if (LiquidGlassShaders.Lens is null) return (false, "Lens SkSL failed to compile");

        var issues = new List<string>();
        foreach (var isDark in new[] { false, true })
        {
            var preset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark) with { ShadowElevation = 0 };
            foreach (var fallback in new[] { false, true })
            {
                var pathName = $"{(isDark ? "dark" : "light")}/{(fallback ? "fallback" : "sksl")}";
                // Transparent inputs must leave room for the compositor's live desktop.
                using var img = RenderLensScene(
                    36, 36, pad: 8, 18, 18, 18, 18, isDark, preset, refractionScale: 1f, forceBackdropLayer: fallback,
                    drawBackdrop: (c, _, _) => c.Clear(SKColors.Transparent));
                var px = ReadPremulBgra(img, out var w, out var h);
                for (var i = 0; i < px.Length; i += 4)
                {
                    var a = px[i + 3];
                    if (px[i] > a || px[i + 1] > a || px[i + 2] > a)
                    {
                        issues.Add($"{pathName}:premul_violation@{i / 4}");
                        break;
                    }
                }
                if (px[3] != 0) issues.Add($"{pathName}:outside_alpha={px[3]}");
                var centerIdx = ((8 + 18) * w + (8 + 18)) * 4;
                if (px[centerIdx + 3] is 0 or 255) issues.Add($"{pathName}:center_alpha={px[centerIdx + 3]}");

                foreach (var variant in new[] { LiquidGlassVariant.Capsule, LiquidGlassVariant.PopoverMenu })
                {
                    var material = LiquidGlassSurface.ResolvePreset(variant, isDark) with { ShadowElevation = 0 };
                    byte baseAlpha = isDark ? (byte)102 : (byte)125;
                    using var sample = RenderLensScene(140, 80, 12, 16, 16, 16, 16, isDark, material, 1f, fallback,
                        (c, _, _) => c.Clear(new SKColor(55, 90, 105, baseAlpha)));
                    var pixels = ReadPremulBgra(sample, out var width, out _);
                    var alpha = pixels[(52 * width + 82) * 4 + 3];
                    if (alpha <= baseAlpha || alpha > 220) issues.Add($"{pathName}/{variant}:alpha={alpha}");
                }
            }
        }

        return (issues.Count == 0, issues.Count == 0 ? "Backdrop+Lens compiled, premul+mask clean across Dark/Light x SkSL/Fallback" : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestPresetAntiSlabContract()
    {
        var issues = new List<string>();
        foreach (var variant in Enum.GetValues<LiquidGlassVariant>())
        {
            foreach (var isDark in new[] { true, false })
            {
                var p = LiquidGlassSurface.ResolvePreset(variant, isDark);
                if (p.BlurSigma <= 0 || p.Refraction <= 0 || p.BevelWidth <= 0 || p.RimBoost <= 0 || p.CornerRadius <= 0 || p.TintAlpha <= 0 || p.TintAlpha >= 1)
                {
                    issues.Add($"{variant}/{(isDark ? "dark" : "light")}:invalid_bounds");
                }
                if (!isDark)
                {
                    var maxTint = variant is LiquidGlassVariant.Capsule or LiquidGlassVariant.Bar or LiquidGlassVariant.Composer ? 0.35 : 0.55;
                    if (p.TintAlpha > maxTint)
                    {
                        issues.Add($"{variant}/light:TintAlpha={p.TintAlpha:0.##}>{maxTint:0.##}");
                    }
                }
            }
        }

        var darkCap = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: true);
        var darkMenu = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.PopoverMenu, isDark: true);
        if (darkCap.TintAlpha > 0.15) issues.Add($"dark_capsule_tint={darkCap.TintAlpha:0.###}");
        if (darkMenu.TintAlpha < 0.25 || darkMenu.TintAlpha > 0.50) issues.Add($"dark_menu_tint={darkMenu.TintAlpha:0.###}");

        return (issues.Count == 0, issues.Count == 0 ? "all 6 variants x 2 themes satisfy anti-slab + Dark baseline contracts" : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestLightColorfulHueSurvival()
    {
        var issues = new List<string>();
        var capPreset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: false);
        var menuPreset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.PopoverMenu, isDark: false);
        var summary = new List<string>();

        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";

            // 1. 36x36 circular MenuCapsule & 180x36 pill ActionCapsule.
            foreach (var (label, w, h, r) in new[] { ("circle36", 36, 36, 18f), ("pill180", 180, 36, 18f) })
            {
                using var img = RenderLensScene(w, h, pad: 12, r, r, r, r, isDark: false, capPreset, 1f, fallback, DrawTwoToneBackdrop);
                var stats = AnalyzeTwoToneInterior(img, 12, 12, w, h, inset: 5);
                if (stats.MeanLuma >= 0.90f) issues.Add($"{mode}/{label}:luma={stats.MeanLuma:0.000}");
                if (stats.P90Luma >= 0.94f) issues.Add($"{mode}/{label}:p90={stats.P90Luma:0.000}");
                if (stats.MeanChroma < 0.18f) issues.Add($"{mode}/{label}:chroma={stats.MeanChroma:0.000}");
                if (stats.LeftMeanB <= stats.LeftMeanR + 0.10f) issues.Add($"{mode}/{label}:left_blue_lost");
                if (stats.RightMeanR <= stats.RightMeanB + 0.08f) issues.Add($"{mode}/{label}:right_coral_lost");
                if (stats.RgbStdDev < 0.06f) issues.Add($"{mode}/{label}:stddev={stats.RgbStdDev:0.000}");
                if (label == "circle36")
                {
                    summary.Add(FormattableString.Invariant($"{mode}:luma={stats.MeanLuma:0.000},chroma={stats.MeanChroma:0.000}"));
                }
            }

            // 2. 312x200 PopoverMenu Light.
            using var menuImg = RenderLensScene(312, 200, pad: 14, 16, 16, 16, 16, isDark: false, menuPreset, 1f, fallback, DrawTwoToneBackdrop);
            var menuStats = AnalyzeTwoToneInterior(menuImg, 14, 14, 312, 200, inset: 12);
            if (menuStats.MeanLuma >= 0.93f) issues.Add($"{mode}/popover:luma={menuStats.MeanLuma:0.000}");
            if (menuStats.MeanChroma < 0.10f) issues.Add($"{mode}/popover:chroma={menuStats.MeanChroma:0.000}");
            if (menuStats.LeftMeanB <= menuStats.LeftMeanR + 0.06f) issues.Add($"{mode}/popover:left_blue_lost");
            if (menuStats.RightMeanR <= menuStats.RightMeanB + 0.05f) issues.Add($"{mode}/popover:right_coral_lost");

            // 3. Neutrality check on pure white #FFFFFF (zero visible blue cast).
            using var whiteImg = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, fallback, (c, _, _) => c.Clear(SKColors.White));
            var whiteStats = AnalyzeTwoToneInterior(whiteImg, 12, 12, 36, 36, inset: 6);
            if (whiteStats.MeanChroma > 0.03f) issues.Add($"{mode}/white_neutrality:chroma={whiteStats.MeanChroma:0.000}");
        }

        return (issues.Count == 0, issues.Count == 0 ? string.Join(", ", summary) : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestSnellRefractionAndParity()
    {
        var issues = new List<string>();
        var capPreset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: false);
        var zeroRefPreset = capPreset with { Refraction = 0.0, Dispersion = 0.0 };

        var skslBevelDelta = 0f;
        var fbBevelDelta = 0f;

        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";
            using var withRef = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, fallback, DrawStripedBackdrop);
            using var noRef = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, zeroRefPreset, 1f, fallback, DrawStripedBackdrop);
            var delta = MeasureCircleBevelDelta(withRef, noRef, 12, 12, 36, minDistIn: 1.5f, maxDistIn: (float)capPreset.BevelWidth);
            if (fallback) fbBevelDelta = delta; else skslBevelDelta = delta;
            if (delta < 3.0f / 255f) issues.Add($"{mode}:bevel_delta={delta * 255f:0.00}/255");
        }

        // SkSL <-> RenderBackdropLayer parity over vibrant two-tone scene.
        using var skslColor = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, false, DrawTwoToneBackdrop);
        using var fbColor = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, true, DrawTwoToneBackdrop);
        var sStats = AnalyzeTwoToneInterior(skslColor, 12, 12, 36, 36, inset: 5);
        var fStats = AnalyzeTwoToneInterior(fbColor, 12, 12, 36, 36, inset: 5);
        var dLuma = MathF.Abs(sStats.MeanLuma - fStats.MeanLuma);
        var dChroma = MathF.Abs(sStats.MeanChroma - fStats.MeanChroma);
        if (dLuma > 0.08f) issues.Add($"parity_dLuma={dLuma:0.000}");
        if (dChroma > 0.10f) issues.Add($"parity_dChroma={dChroma:0.000}");

        return (
            issues.Count == 0,
            issues.Count == 0
                ? FormattableString.Invariant($"bevelDelta sksl={skslBevelDelta * 255f:0.0}/255 fb={fbBevelDelta * 255f:0.0}/255, parity dLuma={dLuma:0.000} dChroma={dChroma:0.000}")
                : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestWhiteBgRimAndDualFresnel()
    {
        var issues = new List<string>();
        var capPreset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: false);
        var details = new List<string>();

        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";
            using var circle = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, fallback, (c, _, _) => c.Clear(SKColors.White));
            var profile = MeasureCircleFresnelProfile(circle, 12, 12, 36);

            if (profile.PerimeterMinLuma > 0.90f) issues.Add($"{mode}/circle:perimMin={profile.PerimeterMinLuma:0.000}");
            if (profile.InteriorMeanLuma > 0.975f) issues.Add($"{mode}/circle:interiorClipped={profile.InteriorMeanLuma:0.000}");
            if (profile.TopSpecLuma - profile.TopTroughLuma < 4.0f / 255f)
            {
                issues.Add($"{mode}/circle:topSpec({profile.TopSpecLuma:0.000})-topTrough({profile.TopTroughLuma:0.000})<4/255");
            }
            if (profile.BotSpecLuma - profile.BotTroughLuma < 3.0f / 255f)
            {
                issues.Add($"{mode}/circle:botSpec({profile.BotSpecLuma:0.000})-botTrough({profile.BotTroughLuma:0.000})<3/255");
            }

            // Also verify 180x36 pill perimeter contrast on pure white.
            using var pill = RenderLensScene(180, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, fallback, (c, _, _) => c.Clear(SKColors.White));
            var pillMin = MeasureRectEdgeMinLuma(pill, 12, 12, 180, 36);
            if (pillMin > 0.90f) issues.Add($"{mode}/pill:perimMin={pillMin:0.000}");

            details.Add(FormattableString.Invariant($"{mode}:minRim={profile.PerimeterMinLuma:0.000},top-trough={(profile.TopSpecLuma - profile.TopTroughLuma) * 255f:0.0}/255,bot-trough={(profile.BotSpecLuma - profile.BotTroughLuma) * 255f:0.0}/255"));
        }

        return (issues.Count == 0, issues.Count == 0 ? string.Join(" | ", details) : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestDarkModeNonRegression()
    {
        var issues = new List<string>();
        var darkCap = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: true);

        static void DrawDarkWave(SKCanvas c, int cw, int ch)
        {
            c.Clear(new SKColor(18, 26, 46));
            using var wavePaint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(112, 178, 255, 220),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 22f,
            };
            c.DrawLine(0, ch * 0.65f, cw, ch * 0.35f, wavePaint);
        }

        var skslInterior = 0f;
        var fbInterior = 0f;
        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";
            using var img = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: true, darkCap, 1f, fallback, DrawDarkWave);
            var stats = AnalyzeCircleDarkStats(img, 12, 12, 36);
            if (fallback) fbInterior = stats.InteriorLuma; else skslInterior = stats.InteriorLuma;

            if (stats.InteriorLuma < 0.12f || stats.InteriorLuma > 0.65f) issues.Add($"{mode}:luma={stats.InteriorLuma:0.000}");
            if (stats.InteriorChroma < 0.12f) issues.Add($"{mode}:chroma={stats.InteriorChroma:0.000}");
            if (stats.TopRimLuma - stats.InteriorLuma < 20.0f / 255f) issues.Add($"{mode}:rimLift={(stats.TopRimLuma - stats.InteriorLuma) * 255f:0.0}/255");
        }

        var parity = MathF.Abs(skslInterior - fbInterior);
        if (parity > 0.08f) issues.Add($"dark_parity={parity:0.000}");

        return (issues.Count == 0, issues.Count == 0 ? FormattableString.Invariant($"skslLuma={skslInterior:0.000}, fbLuma={fbInterior:0.000}, parity={parity:0.000}") : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestUnevenCornersAndIntensityScaling()
    {
        var issues = new List<string>();
        var menuLight = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.PopoverMenu, isDark: false) with { ShadowElevation = 0 };
        var capLight = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: false);
        var zeroRef = capLight with { Refraction = 0.0, Dispersion = 0.0 };

        var summary = new List<string>();
        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";

            // 1. Uneven AttachedCorner.BottomRight (rTL=16, rTR=16, rBR=22, rBL=16) — larger BR radius cuts deeper.
            using var uneven = RenderLensScene(120, 90, pad: 8, 16, 16, 22, 16, isDark: false, menuLight, 1f, fallback, (c, _, _) => c.Clear(SKColors.Transparent));
            var uPx = ReadPremulBgra(uneven, out var uw, out _);
            var blAlphaSum = 0;
            var brAlphaSum = 0;
            for (var dy = 0; dy < 12; dy++)
            {
                for (var dx = 0; dx < 12; dx++)
                {
                    blAlphaSum += uPx[((8 + 90 - 1 - dy) * uw + (8 + dx)) * 4 + 3];
                    brAlphaSum += uPx[((8 + 90 - 1 - dy) * uw + (8 + 120 - 1 - dx)) * 4 + 3];
                }
            }
            if (brAlphaSum >= blAlphaSum) issues.Add($"{mode}:uneven_br({brAlphaSum})>=bl({blAlphaSum})");

            // 2. Intensity scaling monotonicity: Regular (1.0) > Subtle (0.55) > Reduced (0.12).
            using var refZero = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, zeroRef, 1.0f, fallback, DrawStripedBackdrop);
            using var refReg = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capLight, 1.0f, fallback, DrawStripedBackdrop);
            using var refSub = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capLight, 0.55f, fallback, DrawStripedBackdrop);
            using var refRed = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capLight, 0.12f, fallback, DrawStripedBackdrop);

            // Compare each against zero-refraction at the SAME RefractionScale so we isolate pure optical refraction monotonicity.
            using var zeroSub = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, zeroRef, 0.55f, fallback, DrawStripedBackdrop);
            using var zeroRed = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, zeroRef, 0.12f, fallback, DrawStripedBackdrop);

            var dReg = MeasureCircleBevelDelta(refReg, refZero, 12, 12, 36, 1.5f, (float)capLight.BevelWidth);
            var dSub = MeasureCircleBevelDelta(refSub, zeroSub, 12, 12, 36, 1.5f, (float)capLight.BevelWidth);
            var dRed = MeasureCircleBevelDelta(refRed, zeroRed, 12, 12, 36, 1.5f, (float)capLight.BevelWidth);

            if (!(dReg > dSub && dSub > dRed))
            {
                issues.Add(FormattableString.Invariant($"{mode}:non_monotonic({dReg * 255f:0.00},{dSub * 255f:0.00},{dRed * 255f:0.00})"));
            }
            summary.Add(FormattableString.Invariant($"{mode}:{dReg * 255f:0.0}>{dSub * 255f:0.0}>{dRed * 255f:0.0}/255"));
        }

        return (issues.Count == 0, issues.Count == 0 ? string.Join(" | ", summary) : string.Join("; ", issues));
    }

    private static void DrawStripedBackdrop(SKCanvas c, int cw, int ch)
    {
        using var blue = new SKPaint { Color = new SKColor(59, 130, 246) };
        using var light = new SKPaint { Color = new SKColor(248, 250, 252) };
        for (var y = 0; y < ch; y += 8)
        {
            for (var x = 0; x < cw; x += 8)
            {
                c.DrawRect(x, y, 8, 8, (((x / 8) + (y / 8)) & 1) == 0 ? blue : light);
            }
        }
    }

    private static void DrawTwoToneBackdrop(SKCanvas c, int cw, int ch)
    {
        using var leftPaint = new SKPaint { Color = new SKColor(72, 152, 255) };
        using var rightPaint = new SKPaint { Color = new SKColor(240, 120, 140) };
        c.DrawRect(0, 0, cw * 0.5f, ch, leftPaint);
        c.DrawRect(cw * 0.5f, 0, cw * 0.5f, ch, rightPaint);
    }

    private static SKImage RenderLensScene(
        int w,
        int h,
        int pad,
        float rTL,
        float rTR,
        float rBR,
        float rBL,
        bool isDark,
        LiquidGlassPreset preset,
        float refractionScale,
        bool forceBackdropLayer,
        Action<SKCanvas, int, int> drawBackdrop)
    {
        var cw = w + pad * 2;
        var ch = h + pad * 2;
        using var surface = SKSurface.Create(new SKImageInfo(cw, ch, SKColorType.Bgra8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        drawBackdrop(canvas, cw, ch);

        canvas.Save();
        canvas.Translate(pad, pad);
        var lens = new GlassLens(new SKSize(w, h), preset, isDark, refractionScale, rTL, rTR, rBR, rBL);
        lens.Draw(canvas, forceBackdropLayer ? null : surface, grContext: null);
        canvas.Restore();
        return surface.Snapshot();
    }

    private static byte[] ReadPremulBgra(SKImage image, out int width, out int height)
    {
        width = image.Width;
        height = image.Height;
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bytes = new byte[width * height * 4];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            if (!image.ReadPixels(info, handle.AddrOfPinnedObject(), width * 4, 0, 0))
                throw new InvalidOperationException("Cannot sample optical test image.");
        }
        finally
        {
            handle.Free();
        }
        return bytes;
    }

    private static (float R, float G, float B, float A) Unpremul(byte[] bgra, int idx)
    {
        var a = bgra[idx + 3] / 255f;
        if (a <= 0.001f) return (0f, 0f, 0f, 0f);
        return (
            Math.Clamp((bgra[idx + 2] / 255f) / a, 0f, 1f),
            Math.Clamp((bgra[idx + 1] / 255f) / a, 0f, 1f),
            Math.Clamp((bgra[idx] / 255f) / a, 0f, 1f),
            a);
    }

    private static float Luma(float r, float g, float b) => 0.2126f * r + 0.7152f * g + 0.0722f * b;
    private static float Chroma(float r, float g, float b) => MathF.Max(r, MathF.Max(g, b)) - MathF.Min(r, MathF.Min(g, b));

    private readonly record struct TwoToneStats(
        float MeanLuma,
        float P90Luma,
        float MeanChroma,
        float LeftMeanR,
        float LeftMeanB,
        float RightMeanR,
        float RightMeanB,
        float RgbStdDev);

    private static TwoToneStats AnalyzeTwoToneInterior(SKImage img, int ox, int oy, int w, int h, int inset)
    {
        var px = ReadPremulBgra(img, out var iw, out _);
        var lumas = new List<float>();
        var rVals = new List<float>();
        var bVals = new List<float>();
        double chromaSum = 0;
        double leftR = 0, leftB = 0;
        double rightR = 0, rightB = 0;
        var leftN = 0;
        var rightN = 0;
        var cx = w * 0.5f;
        var cy = h * 0.5f;
        var isCircle = w == h;
        var maxR = w * 0.5f - inset;

        for (var y = inset; y < h - inset; y++)
        {
            for (var x = inset; x < w - inset; x++)
            {
                if (isCircle)
                {
                    var dx = (x + 0.5f) - cx;
                    var dy = (y + 0.5f) - cy;
                    if (dx * dx + dy * dy > maxR * maxR) continue;
                }

                var idx = ((oy + y) * iw + (ox + x)) * 4;
                var (r, g, b, _) = Unpremul(px, idx);
                lumas.Add(Luma(r, g, b));
                rVals.Add(r);
                bVals.Add(b);
                chromaSum += Chroma(r, g, b);

                if (x < w / 2 - 2) { leftR += r; leftB += b; leftN++; }
                else if (x > w / 2 + 2) { rightR += r; rightB += b; rightN++; }
            }
        }

        lumas.Sort();
        var meanLuma = lumas.Count > 0 ? lumas.Average() : 1f;
        var p90 = lumas.Count > 0 ? lumas[(int)Math.Clamp((lumas.Count - 1) * 0.90, 0, lumas.Count - 1)] : 1f;
        var meanR = rVals.Count > 0 ? rVals.Average() : 0f;
        var meanB = bVals.Count > 0 ? bVals.Average() : 0f;
        var varSum = 0.0;
        for (var i = 0; i < rVals.Count; i++)
        {
            var dr = rVals[i] - meanR;
            var db = bVals[i] - meanB;
            varSum += 0.5 * (dr * dr + db * db);
        }
        var stdDev = rVals.Count > 0 ? (float)Math.Sqrt(varSum / rVals.Count) : 0f;

        return new TwoToneStats(
            MeanLuma: meanLuma,
            P90Luma: p90,
            MeanChroma: lumas.Count > 0 ? (float)(chromaSum / lumas.Count) : 0f,
            LeftMeanR: leftN > 0 ? (float)(leftR / leftN) : 0f,
            LeftMeanB: leftN > 0 ? (float)(leftB / leftN) : 0f,
            RightMeanR: rightN > 0 ? (float)(rightR / rightN) : 0f,
            RightMeanB: rightN > 0 ? (float)(rightB / rightN) : 0f,
            RgbStdDev: stdDev);
    }

    private static float MeasureCircleBevelDelta(SKImage a, SKImage b, int ox, int oy, int diameter, float minDistIn, float maxDistIn)
    {
        var pa = ReadPremulBgra(a, out var aw, out _);
        var pb = ReadPremulBgra(b, out var bw, out _);
        var r = diameter * 0.5f;
        double sum = 0;
        var count = 0;

        for (var y = 0; y < diameter; y++)
        {
            for (var x = 0; x < diameter; x++)
            {
                var dx = (x + 0.5f) - r;
                var dy = (y + 0.5f) - r;
                var distIn = r - MathF.Sqrt(dx * dx + dy * dy);
                if (distIn < minDistIn || distIn > maxDistIn) continue;

                var ia = ((oy + y) * aw + (ox + x)) * 4;
                var ib = ((oy + y) * bw + (ox + x)) * 4;
                var (ra, ga, ba, _) = Unpremul(pa, ia);
                var (rb, gb, bb, _) = Unpremul(pb, ib);
                sum += (MathF.Abs(ra - rb) + MathF.Abs(ga - gb) + MathF.Abs(ba - bb)) / 3f;
                count++;
            }
        }

        return count > 0 ? (float)(sum / count) : 0f;
    }

    private readonly record struct FresnelProfile(
        float PerimeterMinLuma,
        float InteriorMeanLuma,
        float TopSpecLuma,
        float TopTroughLuma,
        float BotSpecLuma,
        float BotTroughLuma);

    private static FresnelProfile MeasureCircleFresnelProfile(SKImage img, int ox, int oy, int diameter)
    {
        var px = ReadPremulBgra(img, out var iw, out _);
        var r = diameter * 0.5f;
        var ltLen = MathF.Sqrt(0.32f * 0.32f + 0.95f * 0.95f);
        var ltX = -0.32f / ltLen;
        var ltY = -0.95f / ltLen;

        var perimMin = 1f;
        double interiorSum = 0, topSum = 0, topTroughSum = 0, botSum = 0, botTroughSum = 0;
        int interiorN = 0, topN = 0, topTroughN = 0, botN = 0, botTroughN = 0;

        for (var y = 0; y < diameter; y++)
        {
            for (var x = 0; x < diameter; x++)
            {
                var dx = (x + 0.5f) - r;
                var dy = (y + 0.5f) - r;
                var len = MathF.Sqrt(dx * dx + dy * dy);
                var distIn = r - len;
                if (distIn < 0.2f) continue;

                var idx = ((oy + y) * iw + (ox + x)) * 4;
                var (rc, gc, bc, _) = Unpremul(px, idx);
                var luma = Luma(rc, gc, bc);

                if (distIn <= 4.5f && luma < perimMin) perimMin = luma;
                if (distIn >= 6.5f) { interiorSum += luma; interiorN++; }

                if (len > 0.5f)
                {
                    var nx = dx / len;
                    var ny = dy / len;
                    var dotTop = nx * ltX + ny * ltY;
                    var dotBot = -dotTop;

                    if (distIn >= 0.8f && distIn <= 2.1f)
                    {
                        if (dotTop >= 0.70f) { topSum += luma; topN++; }
                        else if (dotBot >= 0.70f) { botSum += luma; botN++; }
                    }
                    else if (distIn >= 2.3f && distIn <= 4.8f)
                    {
                        if (dotTop >= 0.50f) { topTroughSum += luma; topTroughN++; }
                        else if (dotBot >= 0.50f) { botTroughSum += luma; botTroughN++; }
                    }
                }
            }
        }

        return new FresnelProfile(
            PerimeterMinLuma: perimMin,
            InteriorMeanLuma: interiorN > 0 ? (float)(interiorSum / interiorN) : 1f,
            TopSpecLuma: topN > 0 ? (float)(topSum / topN) : 0f,
            TopTroughLuma: topTroughN > 0 ? (float)(topTroughSum / topTroughN) : 1f,
            BotSpecLuma: botN > 0 ? (float)(botSum / botN) : 0f,
            BotTroughLuma: botTroughN > 0 ? (float)(botTroughSum / botTroughN) : 1f);
    }

    private static float MeasureRectEdgeMinLuma(SKImage img, int ox, int oy, int w, int h)
    {
        var px = ReadPremulBgra(img, out var iw, out _);
        var minLuma = 1f;
        for (var x = 24; x < w - 24; x++)
        {
            for (var band = 0; band < 4; band++)
            {
                var topIdx = ((oy + band) * iw + (ox + x)) * 4;
                var botIdx = ((oy + h - 1 - band) * iw + (ox + x)) * 4;
                var (rt, gt, bt, _) = Unpremul(px, topIdx);
                var (rb, gb, bb, _) = Unpremul(px, botIdx);
                minLuma = MathF.Min(minLuma, MathF.Min(Luma(rt, gt, bt), Luma(rb, gb, bb)));
            }
        }
        return minLuma;
    }

    private static (float InteriorLuma, float InteriorChroma, float TopRimLuma) AnalyzeCircleDarkStats(SKImage img, int ox, int oy, int diameter)
    {
        var px = ReadPremulBgra(img, out var iw, out _);
        var r = diameter * 0.5f;
        var ltLen = MathF.Sqrt(0.32f * 0.32f + 0.95f * 0.95f);
        var ltX = -0.32f / ltLen;
        var ltY = -0.95f / ltLen;

        double intLuma = 0, intChroma = 0, topRim = 0;
        int intN = 0, rimN = 0;

        for (var y = 0; y < diameter; y++)
        {
            for (var x = 0; x < diameter; x++)
            {
                var dx = (x + 0.5f) - r;
                var dy = (y + 0.5f) - r;
                var len = MathF.Sqrt(dx * dx + dy * dy);
                var distIn = r - len;
                if (distIn < 0.25f) continue;

                var idx = ((oy + y) * iw + (ox + x)) * 4;
                var (rc, gc, bc, _) = Unpremul(px, idx);
                var luma = Luma(rc, gc, bc);

                if (distIn >= 5.0f)
                {
                    intLuma += luma;
                    intChroma += Chroma(rc, gc, bc);
                    intN++;
                }
                else if (distIn <= 1.35f && len > 0.5f)
                {
                    var dotTop = (dx / len) * ltX + (dy / len) * ltY;
                    if (dotTop >= 0.70f)
                    {
                        topRim += luma;
                        rimN++;
                    }
                }
            }
        }

        return (
            InteriorLuma: intN > 0 ? (float)(intLuma / intN) : 0f,
            InteriorChroma: intN > 0 ? (float)(intChroma / intN) : 0f,
            TopRimLuma: rimN > 0 ? (float)(topRim / rimN) : 0f);
    }
}
#endif
