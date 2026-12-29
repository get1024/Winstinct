using Winstinct.Core.Rendering;

namespace Winstinct.Core.Tests.Rendering;

public class GlassOutlineTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)] // A 35 px capsule radius puts the curve exactly through grid vertices.
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2)]
    [InlineData(2.5)]
    [InlineData(3)]
    public void PaletteAndCompactBarKeepPartiallyCoveredPixelsAtEveryScale(double scale)
    {
        int Px(int dip) => (int)Math.Round(dip * scale);
        Assert.True(CheckOutline(Px(750), Px(475), 26 * scale));
        Assert.True(CheckOutline(Px(750), Px(56), 28 * scale));
    }

    [Theory]
    [InlineData(127, 75, 33.75)] // smooth transition between squircle and pill
    [InlineData(37, 101, 60)]
    [InlineData(1, 1, 0)]
    [InlineData(2, 2, 1)]
    public void BandsCoverExactlyTheIntersectingPixels(int width, int height, double radius) =>
        CheckOutline(width, height, radius);

    [Fact]
    public void FractionalRadiiAndAspectRatiosPreserveTheContour()
    {
        var random = new Random(312);
        for (var i = 0; i < 128; i++)
        {
            var width = random.Next(1, 300);
            var height = random.Next(1, 300);
            CheckOutline(width, height, random.NextDouble() * 0.6 * Math.Min(width, height));
        }
    }

    private static bool CheckOutline(int width, int height, double radius)
    {
        // Evaluate the shader's p-norm directly, independently of the scanline inversion.
        var half = Math.Min(width, height) / 2.0;
        var r = Math.Clamp(radius, 0.5, half);
        var t = Math.Clamp((r / half - 0.80) / 0.19, 0, 1);
        var blend = t * t * (3 - 2 * t);
        var n = (1 - blend) * 3.2 + blend * 2;
        var k = Math.Min(half, r * ((1 - blend) * 1.24 + blend));
        var hasPartialPixel = false;
        var bands = GlassOutline.Build(width, height, radius);
        var nextRow = 0;
        var previousLeft = -1;
        foreach (var band in bands)
        {
            Assert.Equal(nextRow, band.Top);
            Assert.InRange(band.Bottom, band.Top + 1, height);
            Assert.InRange(band.Left, 0, (width - 1) / 2);
            Assert.Equal(width - band.Left, band.Right);
            Assert.NotEqual(previousLeft, band.Left);
            for (var y = band.Top; y < band.Bottom; y++)
            {
                // Convexity makes the two included and two excluded endpoints sufficient.
                Assert.True(Intersects(band.Left, y));
                Assert.False(Intersects(band.Left - 1, y));
                Assert.True(Intersects(band.Right - 1, y));
                Assert.False(Intersects(band.Right, y));
                hasPartialPixel |= !Intersects(band.Left, y, 0);
            }
            previousLeft = band.Left;
            nextRow = band.Bottom;
        }
        Assert.Equal(height, nextRow);
        return hasPartialPixel;

        // Minimize the p-norm over the pixel square. A single tangent point has zero area.
        bool Intersects(int x, int y, double halfPixel = 0.5)
        {
            if (x < 0 || x >= width) return false;
            var qx = Math.Max(0, Math.Abs(x + 0.5 - width / 2.0) - (width / 2.0 - k) - halfPixel);
            var qy = Math.Max(0, Math.Abs(y + 0.5 - height / 2.0) - (height / 2.0 - k) - halfPixel);
            return Math.Pow(qx, n) + Math.Pow(qy, n) < Math.Pow(k, n);
        }
    }

    [Fact]
    public void StraightSectionUsesOneBandRegardlessOfHeight()
    {
        var bands = GlassOutline.Build(750, int.MaxValue, 26);
        var center = Assert.Single(bands, b => b.Left == 0);
        Assert.InRange(center.Top, 1, 33);
        Assert.Equal(int.MaxValue - center.Top, center.Bottom);
    }

    [Fact]
    public void EmptyBoundsProduceNoBands()
    {
        Assert.Empty(GlassOutline.Build(0, 56, 28));
        Assert.Empty(GlassOutline.Build(750, -1, 28));
        Assert.Empty(GlassOutline.Build(750, 56, double.NaN));
    }
}
