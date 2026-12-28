using Spotright.Core.Imaging;

namespace Spotright.Core.Tests;

public sealed class IconPixelsTests
{
    [Fact]
    public void NormalizePremultipliedBgra_AllZeroAlpha_BecomesOpaque()
    {
        byte[] bgra = [10, 20, 30, 0, 200, 150, 100, 0];
        var premultiplied = IconPixels.NormalizePremultipliedBgra(bgra);

        Assert.False(premultiplied);
        Assert.Equal<byte>([10, 20, 30, 255, 200, 150, 100, 255], bgra);
    }

    [Fact]
    public void NormalizePremultipliedBgra_StraightAlpha_PremultipliesAndZerosTransparent()
    {
        // Pixel 0: straight white at ~50% alpha (R=255 > A=128) -> triggers straight premultiplication.
        // Pixel 1: straight cyan at low alpha (37, 144, 214, a=35).
        // Pixel 2: transparent with non-zero RGB (255, 255, 255, a=0) -> cleared to (0,0,0,0).
        // Pixel 3: fully opaque -> unchanged.
        byte[] bgra =
        [
            255, 255, 255, 128,
            214, 144, 37, 35,
            255, 255, 255, 0,
            40, 80, 120, 255,
        ];

        var premultiplied = IconPixels.NormalizePremultipliedBgra(bgra);

        Assert.True(premultiplied);
        Assert.Equal<byte>([128, 128, 128, 128], bgra[0..4]);
        Assert.Equal<byte>([29, 20, 5, 35], bgra[4..8]);
        Assert.Equal<byte>([0, 0, 0, 0], bgra[8..12]);
        Assert.Equal<byte>([40, 80, 120, 255], bgra[12..16]);
    }

    [Fact]
    public void NormalizePremultipliedBgra_AlreadyPremultiplied_DoesNotDoublePremultiply()
    {
        // Already premultiplied pixel (128, 64, 32, a=128) plus dirty transparent pixel (255, 255, 255, a=0).
        byte[] bgra =
        [
            128, 64, 32, 128,
            255, 255, 255, 0,
            100, 150, 200, 255,
        ];

        var premultiplied = IconPixels.NormalizePremultipliedBgra(bgra);

        Assert.False(premultiplied);
        Assert.Equal<byte>([128, 64, 32, 128], bgra[0..4]);
        Assert.Equal<byte>([0, 0, 0, 0], bgra[4..8]);
        Assert.Equal<byte>([100, 150, 200, 255], bgra[8..12]);
    }

    [Fact]
    public void IsSmallIconInFrame_DetectsCentered48In256Frame()
    {
        const int size = 256;
        var bgra = new byte[size * size * 4];
        // Draw a 48x48 opaque icon centered at (104, 104) plus a faint glass border around the 256px frame.
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = (y * size + x) * 4;
                if (x >= 104 && x < 152 && y >= 104 && y < 152)
                {
                    bgra[i + 3] = 255;
                }
                else if (x == 0 || y == 0 || x == size - 1 || y == size - 1)
                {
                    bgra[i + 3] = 32; // faint Explorer glass card rim
                }
            }
        }

        Assert.True(IconPixels.IsSmallIconInFrame(bgra, size, size));
    }

    [Fact]
    public void IsSmallIconInFrame_ReturnsFalseForFull256IconAnd48Canvas()
    {
        const int size = 256;
        var full = new byte[size * size * 4];
        for (var y = 20; y < 236; y++)
        {
            for (var x = 16; x < 240; x++) full[(y * size + x) * 4 + 3] = 255;
        }
        Assert.False(IconPixels.IsSmallIconInFrame(full, size, size));

        var smallCanvas = new byte[48 * 48 * 4];
        for (var y = 12; y < 36; y++)
        {
            for (var x = 12; x < 36; x++) smallCanvas[(y * 48 + x) * 4 + 3] = 255;
        }
        Assert.False(IconPixels.IsSmallIconInFrame(smallCanvas, 48, 48));
    }

    [Fact]
    public void IsLowContrastMonochrome_FlagsPureWhiteOrBlackGlyphsOnly()
    {
        byte[] whiteGlyph = [255, 255, 255, 255, 240, 240, 240, 255, 0, 0, 0, 0];
        byte[] blackGlyph = [10, 12, 15, 255, 0, 0, 0, 255, 0, 0, 0, 0];
        byte[] colorful = [220, 120, 40, 255, 255, 255, 255, 255, 0, 0, 0, 0];

        Assert.True(IconPixels.IsLowContrastMonochrome(whiteGlyph));
        Assert.True(IconPixels.IsLowContrastMonochrome(blackGlyph));
        Assert.False(IconPixels.IsLowContrastMonochrome(colorful));
    }

    [Fact]
    public void FitDimensions_PreservesAspectRatio()
    {
        Assert.Equal((26, 26), IconPixels.FitDimensions(256, 256, 26, allowUpscale: true));
        Assert.Equal((256, 128), IconPixels.FitDimensions(512, 256, 256, allowUpscale: false));
        Assert.Equal((100, 80), IconPixels.FitDimensions(100, 80, 256, allowUpscale: false));
        Assert.Equal((52, 52), IconPixels.FitDimensions(48, 48, 52, allowUpscale: true));
    }

    [Fact]
    public void ResizePremultipliedBgra_MaintainsPremultipliedInvariantAndNoEdgeBrightening()
    {
        // Mid-gray opaque square centered inside a transparent 256x256 canvas.
        const int srcSize = 256;
        const int dstSize = 26;
        var src = new byte[srcSize * srcSize * 4];
        const byte gray = 128;
        for (var y = 32; y < 224; y++)
        {
            for (var x = 32; x < 224; x++)
            {
                var i = (y * srcSize + x) * 4;
                src[i] = gray;
                src[i + 1] = gray;
                src[i + 2] = gray;
                src[i + 3] = 255;
            }
        }

        var dst = IconPixels.ResizePremultipliedBgra(src, srcSize, srcSize, dstSize, dstSize);
        Assert.Equal(dstSize * dstSize * 4, dst.Length);

        for (var i = 0; i < dst.Length; i += 4)
        {
            var b = dst[i];
            var g = dst[i + 1];
            var r = dst[i + 2];
            var a = dst[i + 3];
            // Strictly valid premultiplied BGRA everywhere.
            Assert.True(b <= a && g <= a && r <= a, $"Channel exceeded alpha at {i / 4}: ({r},{g},{b},a={a})");
            // Unpremultiplied gray must not overshoot bright due to Lanczos alpha lobe clamping.
            if (a > 0)
            {
                var straightR = r * 255.0 / a;
                Assert.InRange(straightR, gray - 2, gray + 2);
            }
        }

        // Corners stay completely transparent, center stays opaque mid-gray.
        Assert.Equal(0, dst[3]);
        var center = ((dstSize / 2) * dstSize + (dstSize / 2)) * 4;
        Assert.Equal(255, dst[center + 3]);
        Assert.InRange(dst[center], gray - 1, gray + 1);
    }

    [Fact]
    public void ResizePremultipliedBgra_LinearLightBlending_RedAndGreenMakeBrightYellow()
    {
        // Alternating red and green stripes downsampled 2:1 -> linear light yields ~188, not murky sRGB 128.
        const int srcSize = 64;
        var src = new byte[srcSize * srcSize * 4];
        for (var y = 0; y < srcSize; y++)
        {
            for (var x = 0; x < srcSize; x++)
            {
                var i = (y * srcSize + x) * 4;
                if ((x & 1) == 0) src[i + 2] = 255; // Red
                else src[i + 1] = 255;              // Green
                src[i + 3] = 255;
            }
        }

        var dst = IconPixels.ResizePremultipliedBgra(src, srcSize, srcSize, 16, 16);
        var center = (8 * 16 + 8) * 4;
        Assert.InRange(dst[center + 1], 175, 200); // Bright linear-averaged green
        Assert.InRange(dst[center + 2], 175, 200); // Bright linear-averaged red
        Assert.Equal(0, dst[center]);              // Zero blue
        Assert.Equal(255, dst[center + 3]);
    }
}
