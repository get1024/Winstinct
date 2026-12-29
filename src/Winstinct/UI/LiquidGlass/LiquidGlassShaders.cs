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
    private static readonly Lazy<SKRuntimeEffect?> LiveLazy = new(() => CompileShader("LiveGlass", LiveSksl));
    private static readonly Lazy<SKRuntimeEffect?> LensLazy = new(() => CompileShader("LiquidGlassLens", LensSksl));
    private static readonly Lazy<SKRuntimeEffect?> LensDisplacementLazy = new(() => CompileShader("LiquidGlassLensDisplacement", LensDisplacementSksl));
    private static readonly Lazy<SKRuntimeEffect?> LensRimMaskLazy = new(() => CompileShader("LiquidGlassLensRimMask", LensRimMaskSksl));
    private static readonly Lazy<SKRuntimeEffect?> LensVibrancyLazy = new(() => CompileColorFilter("LiquidGlassLensVibrancy", LensVibrancySksl));
    private static readonly Lazy<SKRuntimeEffect?> LensOverlayLazy = new(() => CompileShader("LiquidGlassLensOverlay", LensOverlaySksl));

    public static SKRuntimeEffect? Backdrop => BackdropLazy.Value;
    internal static SKRuntimeEffect? Live => LiveLazy.Value;
    public static SKRuntimeEffect? Lens => LensLazy.Value;
    public static SKRuntimeEffect? LensDisplacement => LensDisplacementLazy.Value;
    public static SKRuntimeEffect? LensRimMask => LensRimMaskLazy.Value;
    public static SKRuntimeEffect? LensVibrancy => LensVibrancyLazy.Value;
    public static SKRuntimeEffect? LensOverlay => LensOverlayLazy.Value;

    /// <summary>Pre-warms shader compilation at startup so first summon renders with zero hitch.</summary>
    public static void WarmUp()
    {
        _ = Backdrop;
        _ = Live;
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

        float2 squircleGradient(float2 p, float2 halfSize, float radius) {
            const float e = 1.0;
            float dx = sdSquircle(p + float2(e, 0.0), halfSize, radius) - sdSquircle(p - float2(e, 0.0), halfSize, radius);
            float dy = sdSquircle(p + float2(0.0, e), halfSize, radius) - sdSquircle(p - float2(0.0, e), halfSize, radius);
            return float2(dx, dy) * (0.5 / e);
        }

        float2 squircleNormal(float2 p, float2 halfSize, float radius) {
            float2 g = squircleGradient(p, halfSize, radius);
            float len = length(g);
            return len > 0.0001 ? g / len : float2(0.0, -1.0);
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

    // Store C and (1 - T) in the window so DWM evaluates C + T * blur(desktop)
    // against each new frame. Never bake desktop pixels into the foreground.
    private const string LiveSksl = """
        uniform float2 u_size;
        uniform float u_radius;
        uniform float u_isDark;
        uniform float u_strength;
        uniform float u_textScrim;
        uniform float u_pixel;

        """ + SharedSdf + """

        // Area of a unit pixel inside the local tangent half-plane. Projecting
        // the two pixel axes onto the normal gives a trapezoidal density.
        float coverageAt(float d, float2 n) {
            float a = max(abs(n.x), abs(n.y));
            float b = min(abs(n.x), abs(n.y));
            float h = max(0.0, 0.5 * (a + b) - abs(d) / u_pixel);
            float tail = h < b ? 0.5 * h * h / max(a * b, 0.00001) : (h - 0.5 * b) / a;
            return d < 0.0 ? tail : 1.0 - tail;
        }

        half4 main(float2 xy) {
            float2 h = 0.5 * u_size;
            float2 p = xy - h;
            bool dark = u_isDark > 0.5;
            float y = xy.y / u_size.y;
            float a = max(dark ? 0.40 : 0.49, u_textScrim);
            float c = dark ? 0.018 * (1.0 - y) : a * (1.0 - 0.02 * y);
            float bevel = min(18.0, h.y * 0.5);
            // The flat interior needs neither distance-field powers nor normals.
            float2 inset = h - abs(p);
            if (min(inset.x, inset.y) > max(bevel, 1.24 * u_radius))
                return half4(half3(c), half(a));

            float d = -sdSquircle(p, h, u_radius);
            if (d < -u_pixel) return half4(0.0);
            float coverage = 1.0;
            if (d < bevel) {
                float2 gradient = squircleGradient(p, h, u_radius);
                float slope = max(length(gradient), 0.0001);
                float2 n = gradient / slope;
                // The p-norm field's gradient is shorter along the diagonals.
                // Convert to physical distance before integrating the two edges.
                d /= slope;
                coverage = coverageAt(d, n);
                if (coverage < 0.001) return half4(0.0);
                float t = clamp(1.0 - max(d, 0.5 * u_pixel) / bevel, 0.0, 1.0);
                // Schlick reflectance, air to glass (index 1.5), with a convex bevel.
                float cosTheta = sqrt(max(0.0, 1.0 - t * t));
                float F = 0.04 + 0.96 * pow(1.0 - cosTheta, 5.0);
                float light = dot(n, normalize(float2(-0.35, -0.93)));
                float spec = 0.22 + 0.65 * max(light, 0.0) + 0.27 * max(-light, 0.0);
                float rim = 1.0 - coverageAt(d - 1.0, n) / coverage;
                float reflection = clamp((F * t * t + 0.44 * rim) * spec * (0.4 + 0.6 * u_strength), 0.0, 0.92);
                float depth = smoothstep(0.5, 2.0, d) * (1.0 - smoothstep(2.0, 6.0, d));
                float shade = 0.055 * depth + (dark ? 0.05 : 0.20) * rim;
                float transmission = (1.0 - shade) * (1.0 - reflection);
                c = c * transmission + reflection;
                a = 1.0 - (1.0 - a) * transmission;
            }
            return half4(half3(c * coverage), half(a * coverage));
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
        uniform float u_textScrim;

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

            // With an explicit studio texture we can relax the reading scrim
            // wherever the wallpaper already provides good contrast.
            float3 col;
            float bgLuma = dot(refracted, float3(0.2126, 0.7152, 0.0722));
            if (u_isDark > 0.5) {
                float darkScrim = mix(0.40, max(0.40, u_textScrim), smoothstep(0.50, 0.90, bgLuma));
                col = mix(refracted, float3(0.0), darkScrim);
                // Whisper-subtle neutral top clarity lift.
                col += float3(1.0) * ((1.0 - ny) * 0.018);
            } else {
                float lightScrim = mix(max(0.55, u_textScrim), 0.38, smoothstep(0.22, 0.85, bgLuma));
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

            // DrawPath provides coverage. Alpha here represents optical opacity only.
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

            float sharpWeight = edgeCurve * clamp(u_sharpMix, 0.0, 1.0);
            float3 refracted = mix(blurRgb, sharpRgb, sharpWeight);
            refracted = adjustVibrancy(refracted, u_isDark > 0.5 ? 1.14 : 1.26);
            // Alpha is achromatic. Use the central ray for the transmitted desktop.
            float a = mix(float(bG.a), float(sG.a), sharpWeight);

            float ny = clamp(fragCoord.y / max(u_size.y, 1.0), 0.0, 1.0);
            float2 lightTop = normalize(float2(-0.32, -0.95));
            float2 lightBottom = normalize(float2(0.32, 0.95));
            float fTop = pow(max(dot(n, lightTop), 0.0), 1.45);
            float fBot = pow(max(dot(n, lightBottom), 0.0), 2.1);

            float3 col;
            if (u_isDark > 0.5) {
                float tint = clamp(u_tintAlpha, 0.0, 1.0);
                col = mix(refracted * a, u_tintColor, tint);
                a = mix(a, 1.0, tint);
                float topSheen = (1.0 - ny) * 0.028;
                float edgeLift = edgeCurve * 0.032;

                float rimMask = smoothstep(1.30, 0.25, distIn);
                float rimLum = (0.11 + 0.27 * fTop + 0.09 * fBot) * u_rimBoost;
                // Composite specular light over the tinted sample. Adding the same
                // value to RGB and alpha cancels the rim over a white desktop.
                float shine = clamp(topSheen + edgeLift + rimMask * rimLum, 0.0, 1.0);
                col = mix(col, float3(1.0), shine);
                a = mix(a, 1.0, shine);
            } else {
                // Pure neutral Light Optical Crystal: preserves wallpaper chroma while maintaining
                // unmistakable 3D Fresnel separation even over pure #FFFFFF bright surfaces.
                float bgLuma = dot(refracted, float3(0.2126, 0.7152, 0.0722));
                float brightFactor = smoothstep(0.72, 0.98, bgLuma);

                // Adaptive white tint so bright backgrounds never wash out into chalky slabs.
                float effTint = clamp(u_tintAlpha, 0.0, 1.0) * mix(1.0, 0.45, brightFactor);
                col = mix(refracted * a, u_tintColor, effTint);
                a = mix(a, 1.0, effTint);

                // Neutral optical quartz density (~4% headroom on #FFFFFF so white Fresnel arcs gleam cleanly).
                float3 glassBodyQuartz = float3(0.956, 0.958, 0.962);
                col *= mix(float3(1.0), glassBodyQuartz, brightFactor * 0.85);

                // Non-clipping soft overhead sheen + gentle lower pillow depth.
                float topSheen = pow(1.0 - ny, 1.6) * mix(0.10, 0.04, brightFactor);
                col = mix(col, float3(1.0), topSheen);
                a = mix(a, 1.0, topSheen);
                float lowShade = ny * mix(0.024, 0.040, brightFactor);
                col *= (1.0 - lowShade);
                a = mix(a, 1.0, lowShade);

                // Concentric refractive inner-depth trough (distIn 1.4..5.6px, pure neutral contrast bed).
                float innerDepth = smoothstep(5.6, 2.0, distIn) * smoothstep(0.6, 2.0, distIn);
                float3 depthTint = float3(0.86, 0.87, 0.89);
                float depthAmt = innerDepth * mix(0.32, 0.50, brightFactor) * (1.0 - 0.35 * fTop);
                col = mix(col, col * depthTint, depthAmt);
                a = mix(a, 1.0, depthAmt * (1.0 - depthTint.g));

                // Dual-directional Fresnel inner specular rim (BOTH fTop + fBot).
                float specBand = smoothstep(2.4, 1.05, distIn) * smoothstep(0.35, 1.05, distIn);
                float specIntensity = (0.24 + 0.62 * fTop + 0.36 * fBot) * u_rimBoost;
                float spec = clamp(specBand * specIntensity, 0.0, 0.92);
                col = mix(col, float3(1.0), spec);
                a = mix(a, 1.0, spec);

                // Crisp pure neutral black outer containment hairline.
                float outerHairline = smoothstep(1.15, 0.15, distIn);
                float hairlineAmt = mix(0.15, 0.22, brightFactor) * mix(1.0, 0.68, fTop);
                col = mix(col, float3(0.0), outerHairline * hairlineAmt);
                a = mix(a, 1.0, outerHairline * hairlineAmt);
            }

            return half4(half3(clamp(col, 0.0, a)), half(a));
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

            float tint = clamp(u_tintAlpha, 0.0, 1.0);
            if (u_isDark > 0.5) {
                rgb = mix(rgb * a, u_tintColor, tint);
            } else {
                float bgLuma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
                float brightFactor = smoothstep(0.72, 0.98, bgLuma);
                tint *= mix(1.0, 0.45, brightFactor);
                rgb = mix(rgb * a, u_tintColor, tint);
                float3 glassBodyQuartz = float3(0.956, 0.958, 0.962);
                rgb *= mix(float3(1.0), glassBodyQuartz, brightFactor * 0.85);
            }
            a = mix(a, 1.0, tint);
            return half4(half3(clamp(rgb, 0.0, a)), half(a));
        }
        """;

    /// <summary>
    /// Live Windows DirectComposition pixel-exact SDF overlay shader rendering overhead sheen,
    /// lower pillow depth, concentric neutral inner-depth trough, dual-directional Fresnel specular
    /// (<c>fTop + fBot</c>), and pure neutral outer containment hairline inside the refracted SaveLayer.
    /// Premultiplied source-over keeps the rim visible on both bright and dark desktops.
    /// </summary>
    private const string LensOverlaySksl = """
        uniform float2 u_size;
        uniform float4 u_radii;
        uniform float u_isDark;
        uniform float u_bevel;
        uniform float u_rimBoost;
        uniform float4 u_base;
        uniform float u_clipCoverage;

        """ + SharedSdf + """

        // Apply one coverage to the entire premultiplied overlay. A separate
        // antialiased path can round differently along a dirty rectangle's edge.
        half4 compose(float3 light, float alpha, float coverage) {
            return half4((float4(light, alpha) + (1.0 - alpha) * u_base) * coverage);
        }

        half4 main(float2 fragCoord) {
            float2 halfSize = u_size * 0.5;
            float2 p = fragCoord - halfSize;
            float d = sdUnevenSquircle(p, halfSize, u_radii);
            // A backdrop layer is already antialiased by the shape clip.
            float mask = u_clipCoverage > 0.5 ? 1.0 - smoothstep(-0.65, 0.65, d) : 1.0;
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
                return compose(float3(addLum), addLum, mask);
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

            return compose(clamp(srcRgb, 0.0, 1.0), clamp(srcA, 0.0, 1.0), mask);
        }
        """;
}
