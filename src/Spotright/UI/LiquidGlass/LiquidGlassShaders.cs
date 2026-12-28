using SkiaSharp;
using Spotright.Services;

namespace Spotright.UI.LiquidGlass;

/// <summary>
/// Compiled SkSL runtime shaders powering Spotright's Liquid Glass surfaces:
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

            // Smooth optical dome slope: bends scrolling rows/icons cleanly around the curved pill edge.
            float edgeCurve = pow(1.0 - t, 2.0);
            float2 n = squircleNormal(p, halfSize, u_radius);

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

            // Real optical lensing: crisper bent rim + silky frosted center so labels stay effortlessly readable.
            float3 refracted = mix(blurRgb, sharpRgb, edgeCurve * 0.58);
            refracted = adjustVibrancy(refracted, u_isDark > 0.5 ? 1.22 : 1.12);

            float3 col;
            if (u_isDark > 0.5) {
                float3 glassTint = float3(0.12, 0.145, 0.20);
                col = mix(refracted, glassTint, u_tintAlpha);
                // Delicate internal optical lift inside the curved lens bezel (pure optics, no glossy top stripe).
                col += float3(0.88, 0.94, 1.0) * (0.022 + edgeCurve * 0.075);
            } else {
                float3 glassTint = float3(0.985, 0.992, 1.0);
                col = mix(refracted, glassTint, u_tintAlpha);
                col += float3(1.0) * (0.025 + edgeCurve * 0.060);
            }

            // Razor-thin directional Fresnel rim catching ambient light along curved pill boundaries.
            float rimMask = smoothstep(1.65, 0.20, distIn);
            float2 lightTopLeft = normalize(float2(-0.55, -0.84));
            float2 lightBottomRight = normalize(float2(0.55, 0.84));
            float fTop = pow(max(dot(n, lightTopLeft), 0.0), 1.5);
            float fBot = pow(max(dot(n, lightBottomRight), 0.0), 2.0);

            if (u_isDark > 0.5) {
                float rimLum = (0.11 + 0.38 * fTop + 0.17 * fBot) * u_rimBoost;
                col += float3(0.92, 0.96, 1.0) * (rimMask * rimLum);
            } else {
                float rimLum = (0.42 + 0.50 * fTop + 0.25 * fBot) * u_rimBoost;
                col = mix(col, float3(1.0), clamp(rimMask * rimLum, 0.0, 0.90));
                float contrastRim = smoothstep(1.0, 0.15, distIn) * (1.0 - fTop * 0.70);
                col -= float3(0.08, 0.10, 0.14) * contrastRim;
            }

            col = clamp(col, 0.0, 1.0);
            return half4(half3(col * mask), half(mask));
        }
        """;
}
