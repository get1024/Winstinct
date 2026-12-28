namespace Spotright.Core.Imaging;

/// <summary>
/// Pure premultiplied-BGRA normalization and linear-light Lanczos-3 resampling for shell icons and thumbnails.
/// </summary>
public static class IconPixels
{
    private const double LanczosRadius = 3.0;
    private static readonly float[] SrgbToLinearByteLut = BuildSrgbToLinearLut();

    /// <summary>
    /// Normalizes a 32-bit BGRA buffer in place to valid premultiplied BGRA (as required by WinUI 3
    /// <c>WriteableBitmap</c>). Legacy all-zero-alpha bitmaps become opaque, straight-alpha bitmaps
    /// (detected by any semi-transparent pixel with <c>R/G/B &gt; A</c>) are premultiplied cleanly,
    /// and already-premultiplied bitmaps are preserved without double-premultiplication while still
    /// zeroing RGB on fully transparent pixels.
    /// </summary>
    /// <returns><c>true</c> if straight-alpha premultiplication was applied; otherwise <c>false</c>.</returns>
    public static bool NormalizePremultipliedBgra(Span<byte> bgra)
    {
        var hasAlpha = false;
        var isStraight = false;
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            var a = bgra[i + 3];
            if (a == 0) continue;
            hasAlpha = true;
            if (a < 255 && (bgra[i] > a || bgra[i + 1] > a || bgra[i + 2] > a))
            {
                isStraight = true;
                break;
            }
        }

        if (!hasAlpha)
        {
            for (var i = 3; i < bgra.Length; i += 4) bgra[i] = 255;
            return false;
        }

        if (isStraight)
        {
            for (var i = 0; i + 3 < bgra.Length; i += 4)
            {
                var a = bgra[i + 3];
                if (a == 0)
                {
                    bgra[i] = 0;
                    bgra[i + 1] = 0;
                    bgra[i + 2] = 0;
                }
                else if (a < 255)
                {
                    bgra[i] = (byte)((bgra[i] * a + 127) / 255);
                    bgra[i + 1] = (byte)((bgra[i + 1] * a + 127) / 255);
                    bgra[i + 2] = (byte)((bgra[i + 2] * a + 127) / 255);
                }
            }
            return true;
        }

        // Already premultiplied (or binary 0/255 alpha): clear any stray RGB on fully transparent pixels.
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            if (bgra[i + 3] == 0)
            {
                bgra[i] = 0;
                bgra[i + 1] = 0;
                bgra[i + 2] = 0;
            }
        }
        return false;
    }

    /// <summary>
    /// Detects Windows Explorer's legacy fallback when requesting large icons (&gt;= 128 px) for an app
    /// whose largest embedded icon is &lt;= 48 px: the shell places the tiny icon centered inside a
    /// large translucent card/frame.
    /// </summary>
    public static bool IsSmallIconInFrame(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width < 128 || height < 128 || bgra.Length < width * height * 4) return false;

        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (var y = 0; y < height; y++)
        {
            var row = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                if (bgra[row + x * 4 + 3] < 128) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < minX) return false;
        var boxW = maxX - minX + 1;
        var boxH = maxY - minY + 1;
        var marginX = width / 4;
        var marginY = height / 4;
        return boxW <= width * 3 / 8
            && boxH <= height * 3 / 8
            && minX >= marginX
            && maxX < width - marginX
            && minY >= marginY
            && maxY < height - marginY;
    }

    /// <summary>
    /// Detects unplated packaged-app glyphs whose opaque pixels are almost entirely pure white or pure
    /// black, which would disappear against a light or dark translucent glass backdrop without a tile plate.
    /// Expects premultiplied BGRA.
    /// </summary>
    public static bool IsLowContrastMonochrome(ReadOnlySpan<byte> bgra)
    {
        int opaque = 0, nearWhite = 0, nearBlack = 0;
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            var a = bgra[i + 3];
            if (a < 200) continue;
            opaque++;
            var b = a == 255 ? bgra[i] : Math.Min(255, bgra[i] * 255 / a);
            var g = a == 255 ? bgra[i + 1] : Math.Min(255, bgra[i + 1] * 255 / a);
            var r = a == 255 ? bgra[i + 2] : Math.Min(255, bgra[i + 2] * 255 / a);
            if (r >= 220 && g >= 220 && b >= 220) nearWhite++;
            if (r <= 35 && g <= 35 && b <= 35) nearBlack++;
        }

        if (opaque == 0) return false;
        return nearWhite * 100 >= opaque * 92 || nearBlack * 100 >= opaque * 92;
    }

    /// <summary>
    /// Computes aspect-preserving target dimensions fitting inside <paramref name="maxSide"/>.
    /// </summary>
    public static (int Width, int Height) FitDimensions(int srcWidth, int srcHeight, int maxSide, bool allowUpscale)
    {
        if (srcWidth <= 0 || srcHeight <= 0 || maxSide <= 0) return (srcWidth, srcHeight);
        if (!allowUpscale && srcWidth <= maxSide && srcHeight <= maxSide) return (srcWidth, srcHeight);
        if (srcWidth == srcHeight) return (maxSide, maxSide);
        if (srcWidth > srcHeight)
        {
            return (maxSide, Math.Max(1, (int)Math.Round(srcHeight * (double)maxSide / srcWidth, MidpointRounding.AwayFromZero)));
        }
        return (Math.Max(1, (int)Math.Round(srcWidth * (double)maxSide / srcHeight, MidpointRounding.AwayFromZero)), maxSide);
    }

    /// <summary>
    /// Resamples a premultiplied sRGB BGRA image using separable 2-pass Lanczos-3 filtering in
    /// premultiplied linear-light space, producing strictly valid premultiplied sRGB BGRA.
    /// </summary>
    public static byte[] ResizePremultipliedBgra(
        ReadOnlySpan<byte> src, int srcWidth, int srcHeight, int dstWidth, int dstHeight)
    {
        if (srcWidth <= 0 || srcHeight <= 0 || dstWidth <= 0 || dstHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dstWidth), "Dimensions must be positive.");
        }
        if (src.Length < srcWidth * srcHeight * 4)
        {
            throw new ArgumentException("Source buffer is smaller than srcWidth * srcHeight * 4.", nameof(src));
        }
        if (srcWidth == dstWidth && srcHeight == dstHeight)
        {
            return src[..(srcWidth * srcHeight * 4)].ToArray();
        }

        // 1. Convert premultiplied sRGB BGRA -> premultiplied linear-light float4 (B, G, R, A).
        var linear = new float[srcWidth * srcHeight * 4];
        for (var i = 0; i < linear.Length; i += 4)
        {
            var a = src[i + 3];
            if (a == 0) continue;
            if (a == 255)
            {
                linear[i] = SrgbToLinearByteLut[src[i]];
                linear[i + 1] = SrgbToLinearByteLut[src[i + 1]];
                linear[i + 2] = SrgbToLinearByteLut[src[i + 2]];
                linear[i + 3] = 1f;
            }
            else
            {
                var af = a / 255f;
                var invA = 1f / a;
                linear[i] = SrgbToLinearFloat(Math.Min(1f, src[i] * invA)) * af;
                linear[i + 1] = SrgbToLinearFloat(Math.Min(1f, src[i + 1] * invA)) * af;
                linear[i + 2] = SrgbToLinearFloat(Math.Min(1f, src[i + 2] * invA)) * af;
                linear[i + 3] = af;
            }
        }

        // 2. Separable horizontal pass: srcWidth x srcHeight -> dstWidth x srcHeight.
        var xTaps = BuildLanczosTaps(srcWidth, dstWidth);
        var temp = new float[dstWidth * srcHeight * 4];
        for (var y = 0; y < srcHeight; y++)
        {
            var srcRow = y * srcWidth * 4;
            var dstRow = y * dstWidth * 4;
            for (var x = 0; x < dstWidth; x++)
            {
                var tap = xTaps[x];
                float b = 0f, g = 0f, r = 0f, a = 0f;
                var weights = tap.Weights;
                for (var k = 0; k < weights.Length; k++)
                {
                    var w = weights[k];
                    var si = srcRow + (tap.Start + k) * 4;
                    b += linear[si] * w;
                    g += linear[si + 1] * w;
                    r += linear[si + 2] * w;
                    a += linear[si + 3] * w;
                }
                var di = dstRow + x * 4;
                temp[di] = b;
                temp[di + 1] = g;
                temp[di + 2] = r;
                temp[di + 3] = a;
            }
        }

        // 3. Separable vertical pass: dstWidth x srcHeight -> dstWidth x dstHeight -> premultiplied sRGB BGRA.
        var yTaps = BuildLanczosTaps(srcHeight, dstHeight);
        var dst = new byte[dstWidth * dstHeight * 4];
        for (var y = 0; y < dstHeight; y++)
        {
            var tap = yTaps[y];
            var weights = tap.Weights;
            var dstRow = y * dstWidth * 4;
            for (var x = 0; x < dstWidth; x++)
            {
                float b = 0f, g = 0f, r = 0f, a = 0f;
                for (var k = 0; k < weights.Length; k++)
                {
                    var w = weights[k];
                    var si = ((tap.Start + k) * dstWidth + x) * 4;
                    b += temp[si] * w;
                    g += temp[si + 1] * w;
                    r += temp[si + 2] * w;
                    a += temp[si + 3] * w;
                }

                var di = dstRow + x * 4;
                if (a <= 1e-6f) continue;

                // Divide by unclamped alpha sum so negative Lanczos lobes cannot over-brighten mid-tone edges.
                var invAlpha = 1f / a;
                var linB = Math.Clamp(b * invAlpha, 0f, 1f);
                var linG = Math.Clamp(g * invAlpha, 0f, 1f);
                var linR = Math.Clamp(r * invAlpha, 0f, 1f);
                var outAlpha = Math.Clamp(a, 0f, 1f);
                var a8 = (byte)Math.Clamp((int)Math.Round(outAlpha * 255f), 0, 255);
                if (a8 == 0) continue;

                var scale = outAlpha * 255f;
                dst[di] = (byte)Math.Clamp((int)Math.Round(LinearToSrgb(linB) * scale), 0, a8);
                dst[di + 1] = (byte)Math.Clamp((int)Math.Round(LinearToSrgb(linG) * scale), 0, a8);
                dst[di + 2] = (byte)Math.Clamp((int)Math.Round(LinearToSrgb(linR) * scale), 0, a8);
                dst[di + 3] = a8;
            }
        }

        return dst;
    }

    private readonly record struct FilterTap(int Start, float[] Weights);

    private static FilterTap[] BuildLanczosTaps(int srcLen, int dstLen)
    {
        var taps = new FilterTap[dstLen];
        var scale = (double)srcLen / dstLen;
        var filterScale = Math.Max(1.0, scale);
        var invFilterScale = 1.0 / filterScale;
        var support = LanczosRadius * filterScale;

        for (var dst = 0; dst < dstLen; dst++)
        {
            var center = (dst + 0.5) * scale - 0.5;
            var left = Math.Max(0, (int)Math.Ceiling(center - support));
            var right = Math.Min(srcLen - 1, (int)Math.Floor(center + support));
            if (left > right)
            {
                var nearest = Math.Clamp((int)Math.Round(center), 0, srcLen - 1);
                taps[dst] = new FilterTap(nearest, [1f]);
                continue;
            }

            var count = right - left + 1;
            var weights = new float[count];
            var sum = 0.0;
            for (var i = 0; i < count; i++)
            {
                var dx = (left + i - center) * invFilterScale;
                var w = Lanczos3(dx);
                weights[i] = (float)w;
                sum += w;
            }

            if (Math.Abs(sum) < 1e-9)
            {
                var nearest = Math.Clamp((int)Math.Round(center), 0, srcLen - 1);
                taps[dst] = new FilterTap(nearest, [1f]);
                continue;
            }

            var invSum = (float)(1.0 / sum);
            for (var i = 0; i < count; i++) weights[i] *= invSum;
            taps[dst] = new FilterTap(left, weights);
        }

        return taps;
    }

    private static double Lanczos3(double x)
    {
        x = Math.Abs(x);
        if (x < 1e-9) return 1.0;
        if (x >= LanczosRadius) return 0.0;
        var px = Math.PI * x;
        var pxOverA = px / LanczosRadius;
        return (Math.Sin(px) / px) * (Math.Sin(pxOverA) / pxOverA);
    }

    private static float[] BuildSrgbToLinearLut()
    {
        var lut = new float[256];
        for (var i = 0; i < 256; i++) lut[i] = SrgbToLinearFloat(i / 255f);
        return lut;
    }

    private static float SrgbToLinearFloat(float c) =>
        c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    private static float LinearToSrgb(float c) =>
        c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
}
