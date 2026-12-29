using SkiaSharp;
using Winstinct.UI.LiquidGlass;

namespace Winstinct.Desktop.Tests.Rendering;

public sealed class GlassCornerTests
{
    private const int Width = 160;

    [Theory]
    [InlineData(90)] // Menu
    [InlineData(40)] // Start of the capsule transition for r = 16
    [InlineData(38)]
    [InlineData(36)] // Fully circular for r = 18
    public void OutlineStraddlesShaderBoundaryAtEveryCorner(int height)
    {
        foreach (var scale in new[] { 1f, 1.25f, 1.5f, 2f })
        foreach (var left in new[] { true, false })
        {
            using var path = LiquidGlassPanel.BuildUnevenSquirclePath(Width, height, 16, 16,
                left ? 16 : 18, left ? 18 : 16);
            path.Transform(SKMatrix.CreateScale(scale, scale));
            foreach (var (x, y, dx, dy) in Boundary(height, left))
            {
                bool Contains(float inset) => path.Contains(x * scale + dx * inset, y * scale + dy * inset);
                Assert.True(Contains(0.08f) && !Contains(-0.08f),
                    $"Outline diverged at ({x}, {y}), scale={scale}, attachedLeft={left}");
            }
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void DarkMenuRimStaysBrighterThanItsInterior(bool snapshot, bool whiteDesktop)
    {
        const int height = 90;
        using var surface = SKSurface.Create(new SKImageInfo(Width * 2, height * 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(new SKColor(0, 0, 0, 102));
        surface.Canvas.Scale(2);
        var material = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.PopoverMenu, true) with { ShadowElevation = 0 };
        new GlassLens(new SKSize(Width, height), material, true, 1, 16, 16, 16, 18)
            .Draw(surface.Canvas, snapshot ? surface : null, null);
        using var image = surface.Snapshot();
        using var pixels = new SKBitmap(image.Width, image.Height);
        using var composite = new SKCanvas(pixels);
        composite.Clear(whiteDesktop ? SKColors.White : SKColors.Black);
        composite.DrawImage(image, 0, 0);
        foreach (var (x, y, dx, dy) in Boundary(height, true))
        {
            int Red(float inset) => pixels.GetPixel((int)((x + dx * inset) * 2), (int)((y + dy * inset) * 2)).Red;
            Assert.True(Math.Max(Red(0.3f), Red(0.7f)) > Red(4) + 8, $"Missing rim at ({x}, {y})");
        }
    }

    // Independently solve sdSquircle = 0 along rays, including the tangents and diagonal.
    private static IEnumerable<(float X, float Y, float Dx, float Dy)> Boundary(int height, bool attachedLeft)
    {
        foreach (var left in new[] { true, false })
        foreach (var top in new[] { true, false })
        {
            var radius = !top && left == attachedLeft ? 18 : 16;
            var half = height / 2.0;
            var t = Math.Clamp((radius - half * 0.80) / (half * 0.19), 0, 1);
            var blend = t * t * (3 - 2 * t);
            var n = 3.2 * (1 - blend) + 2 * blend;
            var k = Math.Min(half, radius * (1.24 * (1 - blend) + blend));
            for (var degrees = 0; degrees <= 90; degrees += 3)
            {
                var angle = degrees * Math.PI / 180;
                var (s, c) = Math.SinCos(angle);
                var distance = k / Math.Pow(Math.Pow(c, n) + Math.Pow(s, n), 1 / n);
                var x = k - distance * c;
                var y = k - distance * s;
                yield return ((float)(left ? x : Width - x), (float)(top ? y : height - y),
                    (float)(left ? c : -c), (float)(top ? s : -s));
            }
        }
    }
}
