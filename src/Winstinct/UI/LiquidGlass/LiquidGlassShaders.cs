using SkiaSharp;
using Winstinct.Services;

namespace Winstinct.UI.LiquidGlass;

/// <summary>
/// Compiled SkSL runtime shaders powering Winstinct's Liquid Glass surfaces:
/// exact G2-continuous squircle SDFs (uniform &amp; uneven per-corner radii), Snell's Law edge
/// refraction with 3-tap RGB chromatic dispersion, adaptive luminance vibrancy, neutral
/// Tinycast-aligned scrims, and directional Fresnel specular rims.
/// </summary>
public static class LiquidGlassShaders
{
    private static readonly Lazy<SKRuntimeEffect?> BackdropLazy = new(() => CompileShader("LiquidGlassBackdrop", BackdropSksl));
    private static readonly Lazy<SKRuntimeEffect?> LensLazy = new(() => CompileShader("LiquidGlassLens", LensSksl));
    private static readonly Lazy<SKRuntimeEffect?> LensDisplacementLazy = new(() => CompileShader("LiquidGlassLensDisplacement", LensDisplacementSksl));
    private static readonly Lazy<SKRuntimeEffect?> LensRimMaskLazy = new(() => CompileShader("LiquidGlassLensRimMask", LensRimMaskSksl));
    private static readonly Lazy<SKRuntimeEffect?> LensVibrancyLazy = new(() => CompileColorFilter("LiquidGlassLensVibrancy", LensVibrancySksl));
    private static readonly Lazy<SKRuntimeEffect?> LensOverlayLazy = new(() => CompileShader("LiquidGlassLensOverlay", LensOverlaySksl));

    public static SKRuntimeEffect? Backdrop => BackdropLazy.Value;
    public static SKRuntimeEffect? Lens => LensLazy.Value;
    public static SKRuntimeEffect? LensDisplacement => LensDisplacementLazy.Value;
    public static SKRuntimeEffect? LensRimMask => LensRimMaskLazy.Value;
    public static SKRuntimeEffect? LensVibrancy => LensVibrancyLazy.Value;
    public static SKRuntimeEffect? LensOverlay => LensOverlayLazy.Value;

    /// <summary>Pre-warms shader compilation at startup so first summon renders with zero hitch.</summary>
    public static void WarmUp()
    {
        _ = Backdrop;
        _ = Lens;
        _ = LensDisplacement;
        _ = LensRimMask;
        _ = LensVibrancy;
        _ = LensOverlay;
    }

    private static SKRuntimeEffect? CompileShader(string name, string source)
    {
        var effect = SKRuntimeEffect.CreateShader(source, out var error);
        if (effect is null) Log.Write($"sksl shader compile failed ({name}): {error}");
        return effect;
    }

    private static SKRuntimeEffect? CompileColorFilter(string name, string source)
    {
        var effect = SKRuntimeEffect.CreateColorFilter(source, out var error);
        if (effect is null) Log.Write($"sksl colorfilter compile failed ({name}): {error}");
        return effect;
    }

    /// <summary>
    /// Shared G2-continuous squircle SDF helpers embedded in both shaders.
    /// Uses normalized p-norm (n = 3.2) across the expanded corner zone so curvature transitions
    /// continuously (G2) from flat edge into rounded corner without abrupt circular kinks.
    /// </summary>
    private const string SharedSdf = """
        float pnormSafe(float2 v, float n) {
            float m = max(v.x, v.y);
            if (m <= 0.0001) return 0.0;
            float2 s = v / m;
            float sx = s.x > 0.00001 ? pow(s.x, n) : 0.0;
            float sy = s.y > 0.00001 ? pow(s.y, n) : 0.0;
            return m * pow(sx + sy, 1.0 / n);
        }

        float sdSquircle(float2 p, float2 halfSize, float radius) {
            float minHalf = min(halfSize.x, halfSize.y);
            float r = clamp(radius, 0.5, minHalf);
            // Circular capsules (when radius reaches half-height) stay exact smooth pills;
            // larger panel corners use G2-continuous superellipse curvature (n = 3.2).
            float pillBlend = smoothstep(minHalf * 0.80, minHalf * 0.99, r);
            float n = mix(3.2, 2.0, pillBlend);
            float k = min(r * mix(1.24, 1.0, pillBlend), minHalf);
            float2 q = abs(p) - (halfSize - float2(k));
            float2 pos = max(q, 0.0);
            float outside = pnormSafe(pos, n) - k;
            float inside = min(max(q.x, q.y), 0.0);
            return outside + inside;
        }

        float sdUnevenSquircle(float2 p, float2 halfSize, float4 radii) {
            // Quadrant corner mapping: TL (x), TR (y), BR (z), BL (w).
            float rTop = p.x < 0.0 ? radii.x : radii.y;
            float rBot = p.x < 0.0 ? radii.w : radii.z;
            float radius = p.y < 0.0 ? rTop : rBot;
            return sdSquircle(p, halfSize, radius);
        }

        float2 squircleNormal(float2 p, float2 halfSize, float radius) {
            const float e = 1.0;
            float dx = sdSquircle(p + float2(e, 0.0), halfSize, radius) - sdSquircle(p - float2(e, 0.0), halfSize, radius);
            float dy = sdSquircle(p + float2(0.0, e), halfSize, radius) - sdSquircle(p - float2(0.0, e), halfSize, radius);
            float len = length(float2(dx, dy));
            return len > 0.0001 ? float2(dx, dy) / len : float2(0.0, -1.0);
        }

        float2 squircleNormalUneven(float2 p, float2 halfSize, float4 radii) {
            const float e = 1.0;
            float dx = sdUnevenSquircle(p + float2(e, 0.0), halfSize, radii) - sdUnevenSquircle(p - float2(e, 0.0), halfSize, radii);
            float dy = sdUnevenSquircle(p + float2(0.0, e), halfSize, radii) - sdUnevenSquircle(p - float2(0.0, e), halfSize, radii);
            float len = length(float2(dx, dy));
            return len > 0.0001 ? float2(dx, dy) / len : float2(0.0, -1.0);
        }

        float3 adjustVibrancy(float3 rgb, float saturation) {
            float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
            return clamp(mix(float3(luma), rgb, saturation), 0.0, 1.0);
        }
        """;

    private const string BackdropSksl = """
        uniform shader u_blur;
        uniform shader u_sharp;
        uniform float2 u_size;
        uniform float u_radius;
        uniform float u_isDark;
        uniform float u_bevel;
        uniform float u_refraction;
        uniform float u_dispersion;

        """ + SharedSdf + """

        half4 main(float2 fragCoord) {
            float2 halfSize = u_size * 0.5;
            float2 p = fragCoord - halfSize;
            float d = sdSquircle(p, halfSize, u_radius);

            // Crisp sub-pixel anti-aliased G2 squircle / compact capsule mask.
            float mask = smoothstep(0.65, -0.65, d);
            if (mask <= 0.001) return half4(0.0);

            float distIn = max(-d, 0.0);
            float bevel = max(u_bevel, 1.0);
            float t = clamp(distIn / bevel, 0.0, 1.0);

            // Convex optical bezel slope: steepest near perimeter, smoothly flattening to 0 inside.
            float edgeCurve = pow(1.0 - t, 2.35);
            float2 n = squircleNormal(p, halfSize, u_radius);

            // Snell's Law inward ray bending with subtle 3-tap RGB chromatic dispersion along rim.
            float2 dispBase = -n * (edgeCurve * u_refraction);
            float2 uvR = clamp(fragCoord + dispBase * (1.0 + u_dispersion), float2(0.5), u_size - float2(0.5));
            float2 uvG = clamp(fragCoord + dispBase,                        float2(0.5), u_size - float2(0.5));
            float2 uvB = clamp(fragCoord + dispBase * (1.0 - u_dispersion), float2(0.5), u_size - float2(0.5));

            float3 blurRgb = float3(
                u_blur.eval(uvR).r,
                u_blur.eval(uvG).g,
                u_blur.eval(uvB).b
            );
            float3 sharpRgb = float3(
                u_sharp.eval(uvR).r,
                u_sharp.eval(uvG).g,
                u_sharp.eval(uvB).b
            );

            // Keep interior smoothly frosted for effortless text contrast while letting rim bend sharp light.
            float rimClarity = edgeCurve * 0.42;
            float3 refracted = mix(blurRgb, sharpRgb, rimClarity);

            // Subtle optical vibrancy so wallpaper hues stay clean without artificial tinting.
            refracted = adjustVibrancy(refracted, u_isDark > 0.5 ? 1.16 : 1.18);

            float ny = clamp(fragCoord.y / max(u_size.y, 1.0), 0.0, 1.0);

            // Pure neutral Tinycast-aligned panelScrim: fixed 0.40 black in Dark; adaptive neutral white
            // in Light (0.55 over dark desktop windows for WCAG AAA black ink, relaxing to 0.38 over bright
            // pastel wallpapers so crystal refraction shines through with zero blue cast).
            float3 col;
            if (u_isDark > 0.5) {
                col = mix(refracted, float3(0.0), 0.40);
                // Whisper-subtle neutral top clarity lift.
                col += float3(1.0) * ((1.0 - ny) * 0.018);
            } else {
                float bgLuma = dot(refracted, float3(0.2126, 0.7152, 0.0722));
                float lightScrim = mix(0.55, 0.38, smoothstep(0.22, 0.85, bgLuma));
                col = mix(refracted, float3(1.0), lightScrim);
                col = mix(col, float3(1.0), (1.0 - ny) * 0.022);
            }

            // Gentle inner glass edge depth just inside the rim.
            float innerDepth = smoothstep(5.0, 1.5, distIn) * smoothstep(0.0, 1.3, distIn);
            col *= (1.0 - innerDepth * 0.045);

            // Razor-thin neutral directional Fresnel specular rim + crisp outer boundary hairline
            // so both compact capsule (r=28) and expanded panel (r=26) read sharp over bright wallpapers.
            float rimMask = smoothstep(1.65, 0.25, distIn);
            float2 lightTop = normalize(float2(-0.35, -0.93));
            float2 lightBottom = normalize(float2(0.35, 0.93));
            float fTop = pow(max(dot(n, lightTop), 0.0), 1.55);
            float fBot = pow(max(dot(n, lightBottom), 0.0), 2.1);

            if (u_isDark > 0.5) {
                float rimLum = 0.09 + 0.32 * fTop + 0.13 * fBot;
                float topLine = smoothstep(2.4, 0.7, distIn) * max(-n.y, 0.0) * 0.07;
                col += float3(1.0) * (rimMask * rimLum + topLine);
                // Ultra-fine neutral dark containment on the outermost sub-pixel so edges stay crisp over bright white desktops.
                float outerContain = smoothstep(0.95, 0.0, distIn) * (1.0 - fTop * 0.55);
                col = mix(col, float3(0.0), outerContain * 0.18);
            } else {
                float innerSpec = smoothstep(2.1, 0.85, distIn) * smoothstep(0.25, 0.95, distIn) * (0.26 + 0.52 * fTop + 0.26 * fBot);
                col = mix(col, float3(1.0), clamp(innerSpec, 0.0, 0.85));
                // Clean pure neutral hairline so light glass never disappears against bright wallpapers.
                float outerHairline = smoothstep(1.15, 0.15, distIn);
                col = mix(col, float3(0.0), outerHairline * mix(0.15, 0.10, fTop));
            }

            col = clamp(col, 0.0, 1.0);
            return half4(half3(col * mask), half(mask));
        }
        """;

    private const string LensSksl = """
        uniform shader u_blur;
        uniform shader u_sharp;
        uniform float2 u_size;
        uniform float4 u_radii;
        uniform float u_isDark;
        uniform float u_bevel;
        uniform float u_refraction;
        uniform float u_dispersion;
        uniform float u_tintAlpha;
        uniform float u_rimBoost;
        uniform float3 u_tintColor;
        uniform float u_sharpMix;

        """ + SharedSdf + """

        half4 main(float2 fragCoord) {
            float2 halfSize = u_size * 0.5;
            float2 p = fragCoord - halfSize;
            float d = sdUnevenSquircle(p, halfSize, u_radii);

            float mask = smoothstep(0.65, -0.65, d);
            if (mask <= 0.001) return half4(0.0);

            float distIn = max(-d, 0.0);
            float bevel = min(max(u_bevel, 1.0), min(halfSize.x, halfSize.y));
            float t = clamp(distIn / bevel, 0.0, 1.0);

            // Convex optical bevel: Dark retains calm 2.2 slope; Light uses fuller 1.80 droplet profile on pills.
            float edgeCurve = pow(1.0 - t, u_isDark > 0.5 ? 2.2 : 1.80);
            float2 n = squircleNormalUneven(p, halfSize, u_radii);

            float2 dispBase = -n * (edgeCurve * u_refraction);
            float2 uvR = clamp(fragCoord + dispBase * (1.0 + u_dispersion), float2(0.5), u_size - float2(0.5));
            float2 uvG = clamp(fragCoord + dispBase,                        float2(0.5), u_size - float2(0.5));
            float2 uvB = clamp(fragCoord + dispBase * (1.0 - u_dispersion), float2(0.5), u_size - float2(0.5));

            // Normalize premultiplied blur by blurred alpha so transparent outer-gutter pixels never darken glass edges.
            half4 bR = u_blur.eval(uvR);
            half4 bG = u_blur.eval(uvG);
            half4 bB = u_blur.eval(uvB);
            float3 fallbackBg = u_isDark > 0.5 ? float3(0.08, 0.08, 0.09) : float3(0.96, 0.96, 0.97);
            float3 blurRgb = float3(
                bR.a > 0.005 ? float(bR.r) / float(bR.a) : fallbackBg.r,
                bG.a > 0.005 ? float(bG.g) / float(bG.a) : fallbackBg.g,
                bB.a > 0.005 ? float(bB.b) / float(bB.a) : fallbackBg.b
            );

            half4 sR = u_sharp.eval(uvR);
            half4 sG = u_sharp.eval(uvG);
            half4 sB = u_sharp.eval(uvB);
            float3 sharpRgb = float3(
                sR.a > 0.02 ? float(sR.r) / float(sR.a) : blurRgb.r,
                sG.a > 0.02 ? float(sG.g) / float(sG.a) : blurRgb.g,
                sB.a > 0.02 ? float(sB.b) / float(sB.a) : blurRgb.b
            );

            float3 refracted = mix(blurRgb, sharpRgb, edgeCurve * clamp(u_sharpMix, 0.0, 1.0));
            refracted = adjustVibrancy(refracted, u_isDark > 0.5 ? 1.14 : 1.26);

            float ny = clamp(fragCoord.y / max(u_size.y, 1.0), 0.0, 1.0);
            float2 lightTop = normalize(float2(-0.32, -0.95));
            float2 lightBottom = normalize(float2(0.32, 0.95));
            float fTop = pow(max(dot(n, lightTop), 0.0), 1.45);
            float fBot = pow(max(dot(n, lightBottom), 0.0), 2.1);

            float3 col;
            if (u_isDark > 0.5) {
                col = mix(refracted, u_tintColor, clamp(u_tintAlpha, 0.0, 1.0));
                float topSheen = (1.0 - ny) * 0.028;
                float edgeLift = edgeCurve * 0.032;
                col += float3(1.0) * (topSheen + edgeLift);

                float rimMask = smoothstep(1.30, 0.25, distIn);
                float rimLum = (0.11 + 0.27 * fTop + 0.09 * fBot) * u_rimBoost;
                col += float3(1.0) * (rimMask * rimLum);
            } else {
                // Pure neutral Light Optical Crystal: preserves wallpaper chroma while maintaining
                // unmistakable 3D Fresnel separation even over pure #FFFFFF bright surfaces.
                float bgLuma = dot(refracted, float3(0.2126, 0.7152, 0.0722));
                float brightFactor = smoothstep(0.72, 0.98, bgLuma);

                // Adaptive white tint so bright backgrounds never wash out into chalky slabs.
                float effTint = clamp(u_tintAlpha, 0.0, 1.0) * mix(1.0, 0.45, brightFactor);
                col = mix(refracted, u_tintColor, effTint);

                // Neutral optical quartz density (~4% headroom on #FFFFFF so white Fresnel arcs gleam cleanly).
                float3 glassBodyQuartz = float3(0.956, 0.958, 0.962);
                col *= mix(float3(1.0), glassBodyQuartz, brightFactor * 0.85);

                // Non-clipping soft overhead sheen + gentle lower pillow depth.
                float topSheen = pow(1.0 - ny, 1.6) * mix(0.10, 0.04, brightFactor);
                col = mix(col, float3(1.0), topSheen);
                col *= (1.0 - ny * mix(0.024, 0.040, brightFactor));

                // Concentric refractive inner-depth trough (distIn 1.4..5.6px, pure neutral contrast bed).
                float innerDepth = smoothstep(5.6, 2.0, distIn) * smoothstep(0.6, 2.0, distIn);
                float3 depthTint = float3(0.86, 0.87, 0.89);
                float depthAmt = innerDepth * mix(0.32, 0.50, brightFactor) * (1.0 - 0.35 * fTop);
                col = mix(col, col * depthTint, depthAmt);

                // Dual-directional Fresnel inner specular rim (BOTH fTop + fBot).
                float specBand = smoothstep(2.4, 1.05, distIn) * smoothstep(0.35, 1.05, distIn);
                float specIntensity = (0.24 + 0.62 * fTop + 0.36 * fBot) * u_rimBoost;
                col = mix(col, float3(1.0), clamp(specBand * specIntensity, 0.0, 0.92));

                // Crisp pure neutral black outer containment hairline.
                float outerHairline = smoothstep(1.15, 0.15, distIn);
                float hairlineAmt = mix(0.15, 0.22, brightFactor) * mix(1.0, 0.68, fTop);
                col = mix(col, float3(0.0), outerHairline * hairlineAmt);
            }

            col = clamp(col, 0.0, 1.0);
            return half4(half3(col * mask), half(mask));
        }
        """;

    /// <summary>
    /// Live Windows DirectComposition Snell displacement map shader (for <c>SKImageFilter.CreateDisplacementMapEffect</c>).
    /// Encodes inward normal bend <c>-n * edgeCurve</c> in R/G channels (<c>0.5 + 0.5 * disp</c>) using the exact
    /// uneven G2-continuous squircle SDF so live composition refracts identically to <see cref="Lens"/>.
    /// </summary>
    private const string LensDisplacementSksl = """
        uniform float2 u_size;
        uniform float4 u_radii;
        uniform float u_bevel;
        uniform float u_isDark;

        """ + SharedSdf + """

        half4 main(float2 fragCoord) {
            float2 halfSize = u_size * 0.5;
            float2 p = fragCoord - halfSize;
            float d = sdUnevenSquircle(p, halfSize, u_radii);
            float distIn = max(-d, 0.0);
            float bevel = min(max(u_bevel, 1.0), min(halfSize.x, halfSize.y));
            float t = clamp(distIn / bevel, 0.0, 1.0);
            float edgeCurve = pow(1.0 - t, u_isDark > 0.5 ? 2.2 : 1.80);
            float2 n = squircleNormalUneven(p, halfSize, u_radii);
            float2 enc = clamp(float2(0.5) + (-n * edgeCurve) * 0.5, 0.0, 1.0);
            return half4(half(enc.x), half(enc.y), half(0.0), half(1.0));
        }
        """;

    /// <summary>
    /// Live Windows DirectComposition rim-clarity alpha mask shader controlling sharp-vs-blurred
    /// blending around the curved bevel (<c>edgeCurve * u_sharpMix</c>).
    /// </summary>
    private const string LensRimMaskSksl = """
        uniform float2 u_size;
        uniform float4 u_radii;
        uniform float u_bevel;
        uniform float u_isDark;
        uniform float u_sharpMix;

        """ + SharedSdf + """

        half4 main(float2 fragCoord) {
            float2 halfSize = u_size * 0.5;
            float2 p = fragCoord - halfSize;
            float d = sdUnevenSquircle(p, halfSize, u_radii);
            float distIn = max(-d, 0.0);
            float bevel = min(max(u_bevel, 1.0), min(halfSize.x, halfSize.y));
            float t = clamp(distIn / bevel, 0.0, 1.0);
            float edgeCurve = pow(1.0 - t, u_isDark > 0.5 ? 2.2 : 1.80);
            float a = clamp(edgeCurve * clamp(u_sharpMix, 0.0, 1.0), 0.0, 1.0);
            return half4(0.0, 0.0, 0.0, half(a));
        }
        """;

    /// <summary>
    /// Live Windows DirectComposition premul-safe optical vibrancy, adaptive tint, and neutral quartz
    /// density color filter matching <see cref="Lens"/> without requiring framebuffer snapshots.
    /// </summary>
    private const string LensVibrancySksl = """
        uniform float u_isDark;
        uniform float u_tintAlpha;
        uniform float3 u_tintColor;

        half4 main(half4 color) {
            float a = float(color.a);
            float3 fallbackBg = u_isDark > 0.5 ? float3(0.08, 0.08, 0.09) : float3(0.96, 0.96, 0.97);
            float3 rgb = a > 0.005 ? float3(color.rgb) / a : fallbackBg;
            float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
            float sat = u_isDark > 0.5 ? 1.14 : 1.26;
            rgb = clamp(mix(float3(luma), rgb, sat), 0.0, 1.0);

            if (u_isDark > 0.5) {
                rgb = mix(rgb, u_tintColor, clamp(u_tintAlpha, 0.0, 1.0));
            } else {
                float bgLuma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
                float brightFactor = smoothstep(0.72, 0.98, bgLuma);
                float effTint = clamp(u_tintAlpha, 0.0, 1.0) * mix(1.0, 0.45, brightFactor);
                rgb = mix(rgb, u_tintColor, effTint);
                float3 glassBodyQuartz = float3(0.956, 0.958, 0.962);
                rgb *= mix(float3(1.0), glassBodyQuartz, brightFactor * 0.85);
            }
            return half4(half3(clamp(rgb, 0.0, 1.0)), half(1.0));
        }
        """;

    /// <summary>
    /// Live Windows DirectComposition pixel-exact SDF overlay shader rendering overhead sheen,
    /// lower pillow depth, concentric neutral inner-depth trough, dual-directional Fresnel specular
    /// (<c>fTop + fBot</c>), and pure neutral outer containment hairline inside the refracted SaveLayer.
    /// Drawn with <c>SKBlendMode.Plus</c> in Dark Mode and <c>SKBlendMode.SrcOver</c> in Light Mode.
    /// </summary>
    private const string LensOverlaySksl = """
        uniform float2 u_size;
        uniform float4 u_radii;
        uniform float u_isDark;
        uniform float u_bevel;
        uniform float u_rimBoost;

        """ + SharedSdf + """

        half4 main(float2 fragCoord) {
            float2 halfSize = u_size * 0.5;
            float2 p = fragCoord - halfSize;
            float d = sdUnevenSquircle(p, halfSize, u_radii);
            float mask = smoothstep(0.65, -0.65, d);
            if (mask <= 0.001) return half4(0.0);

            float distIn = max(-d, 0.0);
            float bevel = min(max(u_bevel, 1.0), min(halfSize.x, halfSize.y));
            float t = clamp(distIn / bevel, 0.0, 1.0);
            float edgeCurve = pow(1.0 - t, u_isDark > 0.5 ? 2.2 : 1.80);
            float2 n = squircleNormalUneven(p, halfSize, u_radii);
            float ny = clamp(fragCoord.y / max(u_size.y, 1.0), 0.0, 1.0);

            float2 lightTop = normalize(float2(-0.32, -0.95));
            float2 lightBottom = normalize(float2(0.32, 0.95));
            float fTop = pow(max(dot(n, lightTop), 0.0), 1.45);
            float fBot = pow(max(dot(n, lightBottom), 0.0), 2.1);

            if (u_isDark > 0.5) {
                float topSheen = (1.0 - ny) * 0.028;
                float edgeLift = edgeCurve * 0.032;
                float rimMask = smoothstep(1.30, 0.25, distIn);
                float rimLum = (0.11 + 0.27 * fTop + 0.09 * fBot) * u_rimBoost;
                float addLum = clamp(topSheen + edgeLift + rimMask * rimLum, 0.0, 1.0);
                return half4(half3(addLum * mask), half(addLum * mask));
            }

            // Light Mode: analytically composite sequential pure-neutral SrcOver passes into one premul RGBA.
            float topA = pow(1.0 - ny, 1.6) * 0.065;
            float3 srcRgb = float3(1.0) * topA;
            float srcA = topA;

            // Gentle lower pillow depth (pure neutral black alpha).
            float lowA = ny * 0.032;
            srcRgb = srcRgb * (1.0 - lowA);
            srcA = lowA + srcA * (1.0 - lowA);

            // Concentric refractive inner-depth trough (pure neutral black alpha, zero blue cast).
            float innerDepth = smoothstep(5.6, 2.0, distIn) * smoothstep(0.6, 2.0, distIn);
            float depthA = innerDepth * 0.062 * (1.0 - 0.35 * fTop);
            srcRgb = srcRgb * (1.0 - depthA);
            srcA = depthA + srcA * (1.0 - depthA);

            // Dual-directional Fresnel inner specular (fTop + fBot).
            float specBand = smoothstep(2.4, 1.05, distIn) * smoothstep(0.35, 1.05, distIn);
            float specA = clamp(specBand * (0.24 + 0.62 * fTop + 0.36 * fBot) * u_rimBoost, 0.0, 0.92);
            srcRgb = float3(1.0) * specA + srcRgb * (1.0 - specA);
            srcA = specA + srcA * (1.0 - specA);

            // Crisp pure neutral black outer containment hairline.
            float outerHairline = smoothstep(1.15, 0.15, distIn);
            float hairA = outerHairline * 0.19 * mix(1.0, 0.68, fTop);
            srcRgb = srcRgb * (1.0 - hairA);
            srcA = hairA + srcA * (1.0 - hairA);

            return half4(half3(clamp(srcRgb, 0.0, 1.0) * mask), half(clamp(srcA, 0.0, 1.0) * mask));
        }
        """;
}
