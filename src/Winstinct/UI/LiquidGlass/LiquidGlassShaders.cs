using SkiaSharp;
using Winstinct.Services;

namespace Winstinct.UI.LiquidGlass;

/// <summary>
/// Compiled SkSL runtime shaders powering Winstinct's Liquid Glass surfaces:
/// exact G2-continuous squircle SDFs, Snell's Law edge refraction with 3-tap RGB chromatic
/// dispersion, adaptive luminance vibrancy, and directional Fresnel specular rims.
/// </summary>
public static class LiquidGlassShaders
{
    private static readonly Lazy<SKRuntimeEffect?> BackdropLazy = new(() => Compile("LiquidGlassBackdrop", BackdropSksl));
    private static readonly Lazy<SKRuntimeEffect?> LensLazy = new(() => Compile("LiquidGlassLens", LensSksl));

    public static SKRuntimeEffect? Backdrop => BackdropLazy.Value;
    public static SKRuntimeEffect? Lens => LensLazy.Value;

    /// <summary>Pre-warms shader compilation at startup so first summon renders with zero hitch.</summary>
    public static void WarmUp()
    {
        _ = Backdrop;
        _ = Lens;
    }

    private static SKRuntimeEffect? Compile(string name, string source)
    {
        var effect = SKRuntimeEffect.CreateShader(source, out var error);
        if (effect is null) Log.Write($"sksl compile failed ({name}): {error}");
        return effect;
    }

    /// <summary>
    /// Shared G2-continuous squircle SDF helper embedded in both shaders.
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

        float2 squircleNormal(float2 p, float2 halfSize, float radius) {
            const float e = 1.0;
            float dx = sdSquircle(p + float2(e, 0.0), halfSize, radius) - sdSquircle(p - float2(e, 0.0), halfSize, radius);
            float dy = sdSquircle(p + float2(0.0, e), halfSize, radius) - sdSquircle(p - float2(0.0, e), halfSize, radius);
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

            // Crisp sub-pixel anti-aliased G2 squircle mask.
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
            float rimClarity = edgeCurve * (u_isDark > 0.5 ? 0.52 : 0.36);
            float3 refracted = mix(blurRgb, sharpRgb, rimClarity);

            // Optical vibrancy boost so behind-window light breathes cleanly through the glass.
            refracted = adjustVibrancy(refracted, u_isDark > 0.5 ? 1.24 : 1.15);

            // Subtle chromatic edge caustic warmth/coolness from real refracted contrast.
            float ny = fragCoord.y / max(u_size.y, 1.0);
            float nx = fragCoord.x / max(u_size.x, 1.0);

            float3 col;
            if (u_isDark > 0.5) {
                // Dark Liquid Glass: deep luminous smoke tint preserving desktop waves without turning muddy.
                float3 scrim = mix(float3(0.075, 0.090, 0.132), float3(0.035, 0.042, 0.064), ny);
                float scrimAlpha = mix(0.24, 0.36, ny);
                col = mix(refracted, scrim, scrimAlpha);

                // Whisper-subtle diagonal optical refraction lift across upper glass plane.
                float caustic = exp(-pow((nx * 0.72 + ny * 0.68) - 0.16, 2.0) / 0.18) * 0.045;
                col += float3(0.82, 0.90, 1.0) * caustic;
            } else {
                // Light Liquid Glass: crisp bright optical crystal preserving warm/cool background depth.
                float3 scrim = mix(float3(0.985, 0.992, 1.0), float3(0.935, 0.952, 0.985), ny);
                float scrimAlpha = mix(0.54, 0.46, ny);
                col = mix(refracted, scrim, scrimAlpha);

                float caustic = exp(-pow((nx * 0.72 + ny * 0.68) - 0.14, 2.0) / 0.18) * 0.055;
                col += float3(1.0) * caustic;
            }

            // Inner depth attenuation just inside the glass rim (gives glass edge thickness without plastic bevel).
            float innerDepth = smoothstep(5.5, 1.6, distIn) * smoothstep(0.0, 1.4, distIn);
            col *= (1.0 - innerDepth * (u_isDark > 0.5 ? 0.055 : 0.032));

            // Razor-thin directional Fresnel specular rim along the exact G2 squircle perimeter.
            float rimMask = smoothstep(1.85, 0.25, distIn);
            float2 lightTopLeft = normalize(float2(-0.52, -0.85));
            float2 lightBottomRight = normalize(float2(0.52, 0.85));
            float fTop = pow(max(dot(n, lightTopLeft), 0.0), 1.55);
            float fBot = pow(max(dot(n, lightBottomRight), 0.0), 2.1);

            if (u_isDark > 0.5) {
                float rimLum = 0.10 + 0.44 * fTop + 0.18 * fBot;
                // Delicate refractive luminance echo on top bezel.
                float topLine = smoothstep(2.6, 0.7, distIn) * max(-n.y, 0.0) * 0.10;
                col += float3(0.90, 0.95, 1.0) * (rimMask * rimLum + topLine);
            } else {
                float rimLum = 0.36 + 0.52 * fTop + 0.28 * fBot;
                col = mix(col, float3(1.0), clamp(rimMask * rimLum, 0.0, 0.88));
                // Ultra-fine cool refractive outer contrast hairline on light glass so edges stay crisp on bright wallpapers.
                float outerHairline = smoothstep(1.1, 0.15, distIn) * (1.0 - fTop * 0.65);
                col -= float3(0.06, 0.08, 0.12) * outerHairline;
            }

            col = clamp(col, 0.0, 1.0);
            // Return premultiplied alpha.
            return half4(half3(col * mask), half(mask));
        }
        """;

    private const string LensSksl = """
        uniform shader u_blur;
        uniform shader u_sharp;
        uniform float2 u_size;
        uniform float u_radius;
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
            float d = sdSquircle(p, halfSize, u_radius);

            float mask = smoothstep(0.65, -0.65, d);
            if (mask <= 0.001) return half4(0.0);

            float distIn = max(-d, 0.0);
            float bevel = min(max(u_bevel, 1.0), min(halfSize.x, halfSize.y));
            float t = clamp(distIn / bevel, 0.0, 1.0);

            // Gentle convex optical bevel: subtle refraction at curved edges while keeping interior calm and crisp.
            float edgeCurve = pow(1.0 - t, 2.2);
            float2 n = squircleNormal(p, halfSize, u_radius);

            float2 dispBase = -n * (edgeCurve * u_refraction);
            float2 uvR = clamp(fragCoord + dispBase * (1.0 + u_dispersion), float2(0.5), u_size - float2(0.5));
            float2 uvG = clamp(fragCoord + dispBase,                        float2(0.5), u_size - float2(0.5));
            float2 uvB = clamp(fragCoord + dispBase * (1.0 - u_dispersion), float2(0.5), u_size - float2(0.5));

            // Normalize premultiplied blur by blurred alpha so transparent outer-gutter pixels never darken glass edges.
            half4 bR = u_blur.eval(uvR);
            half4 bG = u_blur.eval(uvG);
            half4 bB = u_blur.eval(uvB);
            float3 fallbackBg = u_isDark > 0.5 ? float3(0.09, 0.11, 0.16) : float3(0.95, 0.965, 0.99);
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
            refracted = adjustVibrancy(refracted, u_isDark > 0.5 ? 1.14 : 1.08);

            // Airy frosted glass tint with whisper-soft overhead sheen.
            float ny = clamp(fragCoord.y / max(u_size.y, 1.0), 0.0, 1.0);
            float3 col = mix(refracted, u_tintColor, clamp(u_tintAlpha, 0.0, 1.0));

            if (u_isDark > 0.5) {
                float topSheen = (1.0 - ny) * 0.026;
                float edgeLift = edgeCurve * 0.030;
                col += float3(0.92, 0.96, 1.0) * (topSheen + edgeLift);
            } else {
                float topSheen = (1.0 - ny) * 0.024;
                float edgeLift = edgeCurve * 0.020;
                col += float3(1.0) * (topSheen + edgeLift);
            }

            // Clean crisp 1px directional Fresnel specular rim (no harsh wire double-outline).
            float2 lightTop = normalize(float2(-0.32, -0.95));
            float2 lightBottom = normalize(float2(0.32, 0.95));
            float fTop = pow(max(dot(n, lightTop), 0.0), 1.45);
            float fBot = pow(max(dot(n, lightBottom), 0.0), 2.2);

            if (u_isDark > 0.5) {
                float rimMask = smoothstep(1.30, 0.25, distIn);
                float rimLum = (0.11 + 0.26 * fTop + 0.08 * fBot) * u_rimBoost;
                col += float3(0.94, 0.97, 1.0) * (rimMask * rimLum);
            } else {
                float outerHairline = smoothstep(1.15, 0.15, distIn);
                float borderStrength = mix(0.085, 0.055, fTop);
                col = mix(col, float3(0.08, 0.12, 0.20), outerHairline * borderStrength);
                float innerSpec = smoothstep(2.1, 0.9, distIn) * smoothstep(0.3, 1.0, distIn) * (0.20 + 0.45 * fTop) * u_rimBoost;
                col = mix(col, float3(1.0), clamp(innerSpec, 0.0, 0.65));
            }

            col = clamp(col, 0.0, 1.0);
            return half4(half3(col * mask), half(mask));
        }
        """;
}
