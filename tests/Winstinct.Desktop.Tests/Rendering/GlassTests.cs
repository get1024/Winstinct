using SkiaSharp;
using Winstinct.Core.Rendering;
using Winstinct.UI.LiquidGlass;

namespace Winstinct.Desktop.Tests.Rendering;

public sealed class GlassTests
{
    [Theory]
    [InlineData(1f, 26)]
    [InlineData(1.25f, 26)]
    [InlineData(1.5f, 26)]
    [InlineData(2f, 26)]
    [InlineData(1f, 28)]
    public void LivePanelPreservesFractionalEdgePixels(float scale, int radius)
    {
        const int width = 160;
        var height = radius == 28 ? 56 : 96;
        using var bitmap = new SKBitmap((int)(width * scale), (int)(height * scale));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(scale);
        var effect = Assert.IsType<SKRuntimeEffect>(LiquidGlassShaders.Live);
        LiquidGlassPanel.DrawLive(canvas, effect, width, height, radius, true, 1, 0);
        var bands = GlassOutline.Build(bitmap.Width, bitmap.Height, radius * scale);
        var k = radius == 28 ? 28 * scale : 26 * 1.24 * scale;
        var n = radius == 28 ? 2 : 3.2;
        var fractional = 0;
        foreach (var band in bands)
        for (var y = band.Top; y < band.Bottom && y < k; y++)
        for (var x = Math.Max(0, band.Left - 1); x <= band.Left + 1; x++)
        {
            // Reference integration is independent of the live shader's tangent approximation.
            var samples = 0;
            const int grid = 16;
            for (var i = 0; i < grid; i++)
            for (var j = 0; j < grid; j++)
            {
                var dx = Math.Max(0, k - x - (i + 0.5) / grid);
                var dy = Math.Max(0, k - y - (j + 0.5) / grid);
                if (Math.Pow(dx / k, n) + Math.Pow(dy / k, n) < 1) samples++;
            }
            var area = (double)samples / (grid * grid);
            if (area is > 0.05 and < 0.45) fractional++;
            foreach (var px in new[] { x, bitmap.Width - x - 1 })
            foreach (var py in new[] { y, bitmap.Height - y - 1 })
            {
                var alpha = x < band.Left ? 0 : bitmap.GetPixel(px, py).Alpha / 255.0;
                Assert.InRange(alpha, area * 0.40 - 0.02, area + 0.02);
            }
        }
        Assert.True(fractional > 2);
    }

    [Fact]
    public void MenuReusesCleanBackgroundForCaretDamageAndRefreshesOnFullRedraw()
    {
        using var surface = SKSurface.Create(new SKImageInfo(320, 200, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var sample = new GlassLens.MenuSample();
        var preset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.PopoverMenu, true);
        var lens = new GlassLens(new SKSize(200, 140), preset, true, 1, 16, 16, 16, 18);
        var canvas = surface.Canvas;
        canvas.Translate(60, 30);
        canvas.Clear(SKColors.Blue);
        lens.Draw(canvas, surface, null, sample);
        using var before = surface.Snapshot();
        using var expected = SKBitmap.FromImage(before);
        // Adjacent text from the previous frame is still present outside the dirty strip.
        using var paint = new SKPaint { Color = SKColors.White };
        canvas.DrawRect(46, 0, 40, 140, paint);
        using (var saved = new SKAutoCanvasRestore(canvas, true))
        {
            canvas.ClipRect(new SKRect(18, 0, 46, 140));
            canvas.Clear(SKColors.Blue);
            lens.Draw(canvas, surface, null, sample);
        }
        using var after = surface.Snapshot();
        using var actual = SKBitmap.FromImage(after);
        for (var y = 30; y < 170; y++)
        for (var x = 78; x < 106; x++)
            Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));

        canvas.Clear(SKColors.Red);
        lens.Draw(canvas, surface, null, sample);
        using var refreshed = surface.Snapshot();
        using var red = SKBitmap.FromImage(refreshed);
        Assert.True(red.GetPixel(100, 100).Red > red.GetPixel(100, 100).Blue);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void TranslatedLensSamplesTheCorrectRegionAtTheSurfaceEdge(float scale)
    {
        using var surface = SKSurface.Create(new SKImageInfo(480, 320, SKColorType.Bgra8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Lime);
        canvas.Translate(480 - 160 * scale, 320 - 90 * scale);
        canvas.Scale(scale);
        using var paint = new SKPaint { Color = SKColors.Blue };
        canvas.DrawRect(0, 0, 80, 90, paint);
        paint.Color = SKColors.Red;
        canvas.DrawRect(80, 0, 80, 90, paint);
        var material = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.PopoverMenu, true);
        new GlassLens(new SKSize(160, 90), material, true, 1, 16, 16, 16, 16).Draw(canvas, surface, null);
        using var result = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(result);
        var left = bitmap.GetPixel(480 - (int)(120 * scale), 320 - (int)(44 * scale));
        var right = bitmap.GetPixel(480 - (int)(40 * scale), 320 - (int)(44 * scale));
        Assert.InRange(left.Blue - left.Red, 50, 230);
        Assert.InRange(right.Red - right.Blue, 50, 230);
        Assert.Equal(SKColors.Lime, bitmap.GetPixel(40, 40));
    }

    [Theory]
    [InlineData(36, true)]
    [InlineData(36, false)]
    [InlineData(198, true)]
    [InlineData(198, false)]
    public void FooterRetainsTransmissionAcrossSeparateDirtyRectangles(int width, bool dark)
    {
        var material = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, dark);
        var lens = new GlassLens(new SKSize(width, 36), material, dark, 1, 18, 18, 18, 18);
        using var full = new SKBitmap(width, 36);
        using var partial = new SKBitmap(width, 36);
        var tint = dark ? new SKColor(0, 0, 0, 102) : new SKColor(255, 255, 255, 125);
        full.Erase(tint);
        partial.Erase(tint);
        using (var canvas = new SKCanvas(full)) lens.DrawLiveOverlay(canvas);
        using (var canvas = new SKCanvas(partial))
        {
            foreach (var clip in new[] { new SKRect(0, 0, width, 20), new SKRect(0, 20, width, 36) })
            {
                using var saved = new SKAutoCanvasRestore(canvas, true);
                canvas.ClipRect(clip);
                lens.DrawLiveOverlay(canvas);
            }
        }
        Assert.Equal(full.Pixels, partial.Pixels);
        foreach (var y in new[] { 8, 27 })
            Assert.InRange(full.GetPixel(width / 2, y).Alpha, tint.Alpha + 1, 180);
    }

#if DEBUG
    [Fact]
    public void OpticalChecksPassWithoutOpeningAWindow()
    {
        var details = new System.Text.StringBuilder();
        var passed = Verification.GlassOptics.Run(details);
        Assert.True(passed, details.ToString());
    }
#endif

    [Fact]
    public void RenderLeaseSurvivesCaptureReplacementAndDisposal()
    {
        using var capture = new BehindWindowCapture();
        capture.SetProceduralBackdrop(120, 80, true, 1);
        var retained = Assert.IsType<BackdropSnapshot>(capture.AcquireSnapshot());
        try
        {
            capture.SetProceduralBackdrop(200, 90, false, 1);
            capture.Dispose();
            Assert.Null(capture.AcquireSnapshot());
            using var image = SKBitmap.FromImage(retained.RimSharp);
            Assert.Equal(120, image.Width);
            Assert.Equal(255, image.GetPixel(30, 30).Alpha);
        }
        finally { retained.Release(); }
        Assert.False(retained.TryAddRef());
    }
}
