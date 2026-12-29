using System.Runtime.InteropServices;
using SkiaSharp;
using Winstinct.Native;

namespace Winstinct.UI.LiquidGlass;

/// <summary>
/// Thread-safe, reference-counted pair of behind-window optical textures.
/// Prevents native <see cref="SKImage"/> disposal on the UI thread while Avalonia's render
/// thread is still executing a previously queued <c>ICustomDrawOperation</c>.
/// </summary>
public sealed class BackdropSnapshot
{
    private int _refCount = 1;

    public SKImage Blurred { get; }
    public SKImage RimSharp { get; }
    public double CaptureDipWidth { get; }
    public double CaptureDipHeight { get; }

    public BackdropSnapshot(SKImage blurred, SKImage rimSharp, double captureDipWidth = 0, double captureDipHeight = 0)
    {
        Blurred = blurred;
        RimSharp = rimSharp;
        CaptureDipWidth = captureDipWidth;
        CaptureDipHeight = captureDipHeight;
    }

    public bool TryAddRef()
    {
        while (true)
        {
            var current = Volatile.Read(ref _refCount);
            if (current <= 0) return false;
            if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current) return true;
        }
    }

    public void Release()
    {
        if (Interlocked.Decrement(ref _refCount) == 0)
        {
            Blurred.Dispose();
            RimSharp.Dispose();
        }
    }
}

/// <summary>
/// Prepares paired blur and rim textures for offline previews and optical verification.
/// Interactive windows use <see cref="LiveGlassBackdrop"/> instead of capturing the screen.
/// </summary>
public sealed class BehindWindowCapture : IDisposable
{
    private readonly object _gate = new();
    private BackdropSnapshot? _current;

    /// <summary>Acquires a retained snapshot for a single render operation; caller MUST call Release().</summary>
    public BackdropSnapshot? AcquireSnapshot()
    {
        lock (_gate)
        {
            return _current is { } snap && snap.TryAddRef() ? snap : null;
        }
    }

    /// <summary>
    /// Captures a screen rectangle via GDI BitBlt
    /// and pre-blurs it into paired Liquid Glass optical layers.
    /// </summary>
    public bool CaptureScreenRect(int x, int y, int width, int height, double scale)
    {
        if (width <= 0 || height <= 0) return false;
        var raw = GrabDesktopImage(x, y, width, height);
        if (raw is null) return false;
        using (raw)
        {
            SetFromSourceImage(raw, scale);
            return true;
        }
    }

    /// <summary>
    /// Generates a smooth procedural luminous studio backdrop (used for headless verification or fallback
    /// when desktop pixels cannot be read).
    /// </summary>
    public void SetProceduralBackdrop(int width, int height, bool isDark, double scale)
    {
        width = Math.Max(64, width);
        height = Math.Max(64, height);
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        DrawStudioBackdrop(surface.Canvas, width, height, isDark, scale);
        using var snapshot = surface.Snapshot();
        SetFromSourceImage(snapshot, scale);
    }

    internal static void DrawStudioBackdrop(SKCanvas canvas, int width, int height, bool isDark, double scale)
    {
        // Deep studio base + luminous diagonal light waves so glass refraction & dispersion read unmistakably.
        canvas.Clear(isDark ? new SKColor(10, 13, 21) : new SKColor(214, 226, 244));

        using var bgShader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(width, height),
            isDark
                ? [new SKColor(18, 26, 46), new SKColor(12, 16, 28), new SKColor(8, 12, 22)]
                : [new SKColor(224, 236, 252), new SKColor(206, 222, 246), new SKColor(232, 238, 250)],
            [0f, 0.55f, 1f],
            SKShaderTileMode.Clamp);
        using var bgPaint = new SKPaint { Shader = bgShader };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        using var waveBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(42 * scale));
        using var waveShader = SKShader.CreateLinearGradient(
            new SKPoint(0, height * 0.1f),
            new SKPoint(width, height * 0.85f),
            isDark
                ? [new SKColor(112, 178, 255, 195), new SKColor(72, 134, 255, 165), new SKColor(156, 120, 255, 130)]
                : [new SKColor(124, 178, 255, 110), new SKColor(175, 152, 255, 95), new SKColor(120, 204, 248, 100)],
            [0f, 0.55f, 1f],
            SKShaderTileMode.Clamp);
        using var wavePaint = new SKPaint
        {
            IsAntialias = true,
            BlendMode = isDark ? SKBlendMode.Screen : SKBlendMode.SrcOver,
            MaskFilter = waveBlur,
            Shader = waveShader,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(64 * scale),
            StrokeCap = SKStrokeCap.Round,
        };
        using var path = new SKPath();
        path.MoveTo(-width * 0.08f, height * 0.16f);
        path.CubicTo(width * 0.30f, height * 0.44f, width * 0.58f, height * 0.78f, width * 1.08f, height * 0.54f);
        canvas.DrawPath(path, wavePaint);

        using var wave2Blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(32 * scale));
        using var wave2 = new SKPaint
        {
            IsAntialias = true,
            BlendMode = isDark ? SKBlendMode.Screen : SKBlendMode.SrcOver,
            MaskFilter = wave2Blur,
            Color = isDark ? new SKColor(82, 156, 255, 140) : new SKColor(100, 166, 255, 85),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(40 * scale),
        };
        using var path2 = new SKPath();
        path2.MoveTo(-width * 0.05f, height * 0.86f);
        path2.CubicTo(width * 0.34f, height * 0.74f, width * 0.70f, height * 0.68f, width * 1.06f, height * 0.76f);
        canvas.DrawPath(path2, wave2);
    }

    internal void SetFromSourceImage(SKImage source, double scale)
    {
        var w = source.Width;
        var h = source.Height;
        if (w <= 0 || h <= 0) return;

        // Downscale 2x for fast, silky wide optical frost blur; keep full-res lightly softened rim layer for crisp refraction.
        var halfW = Math.Max(16, w / 2);
        var halfH = Math.Max(16, h / 2);
        var blurSigma = (float)Math.Clamp(11.5 * scale, 9.0, 22.0);
        var rimSigma = (float)Math.Clamp(2.4 * scale, 1.8, 5.0);

        var safeScale = scale > 0 ? scale : 1.0;
        var nextBlur = RenderFiltered(source, halfW, halfH, blurSigma);
        SKImage nextRim;
        try { nextRim = RenderFiltered(source, w, h, rimSigma); }
        catch
        {
            nextBlur.Dispose();
            throw;
        }
        SwapSnapshot(new BackdropSnapshot(nextBlur, nextRim, w / safeScale, h / safeScale));
    }

    public void Clear() => SwapSnapshot(null);

    public void Dispose() => Clear();

    private void SwapSnapshot(BackdropSnapshot? next)
    {
        BackdropSnapshot? previous;
        lock (_gate)
        {
            previous = _current;
            _current = next;
        }
        previous?.Release();
    }

    private static SKImage RenderFiltered(SKImage source, int dstW, int dstH, float sigma)
    {
        using var surface = SKSurface.Create(new SKImageInfo(dstW, dstH, SKColorType.Bgra8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var paint = new SKPaint
        {
            ImageFilter = filter,
            IsAntialias = true,
        };
        canvas.DrawImage(source, new SKRect(0, 0, dstW, dstH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
        return surface.Snapshot();
    }

    internal static SKImage? GrabDesktopImage(int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        var screenDc = Win32.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;
        var memDc = Win32.CreateCompatibleDC(screenDc);
        var bmp = memDc != IntPtr.Zero ? Win32.CreateCompatibleBitmap(screenDc, width, height) : IntPtr.Zero;
        var old = bmp != IntPtr.Zero ? Win32.SelectObject(memDc, bmp) : IntPtr.Zero;
        try
        {
            if (old == IntPtr.Zero || !Win32.BitBlt(memDc, 0, 0, width, height, screenDc, x, y, Win32.SRCCOPY)) return null;

            // GetDIBits requires a bitmap that is no longer selected into the DC.
            if (Win32.SelectObject(memDc, old) == IntPtr.Zero) return null;
            old = IntPtr.Zero;
            var header = new Win32.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
            };
            var pixels = new byte[checked(width * height * 4)];
            if (Win32.GetDIBits(memDc, bmp, 0, (uint)height, pixels, ref header, 0) != height) return null;

            // GDI BitBlt leaves desktop alpha bytes undefined/zero; desktop backdrop is always opaque.
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                return SKImage.FromPixelCopy(info, handle.AddrOfPinnedObject(), width * 4);
            }
            finally
            {
                handle.Free();
            }
        }
        finally
        {
            if (old != IntPtr.Zero) Win32.SelectObject(memDc, old);
            if (bmp != IntPtr.Zero) Win32.DeleteObject(bmp);
            if (memDc != IntPtr.Zero) Win32.DeleteDC(memDc);
            Win32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
