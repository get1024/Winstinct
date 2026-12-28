using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Spotright.Core.Imaging;
using Spotright.Native;

namespace Spotright.Services;

/// <summary>
/// Shell icons and thumbnails, decoded on one STA worker and cached on the UI thread. Icons are
/// fetched from high-resolution shell artwork, normalized to premultiplied BGRA, and downsampled
/// in linear light to exact physical pixels via 2-pass Lanczos-3. A transient cache serves file
/// rows and is purged whenever the palette hides to bound memory use.
/// </summary>
public sealed class IconCache
{
    private const int HighResIconSource = 256;
    private const int LegacyIconFallback = 48;

    private readonly BlockingCollection<Action> _work = new();
    private readonly Dictionary<string, Bitmap> _persistent = new();
    private readonly Dictionary<string, Bitmap> _transient = new();
    private readonly Dictionary<string, Task<Bitmap?>> _pending = new();
    private int _generation;

    public IconCache()
    {
        var thread = new Thread(() =>
        {
            foreach (var action in _work.GetConsumingEnumerable()) action();
        })
        { IsBackground = true, Name = "Spotright icons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public Bitmap? Cached(string shellPath, int pixels, bool thumbnail = false)
    {
        var key = CacheKey(shellPath, pixels, thumbnail);
        return _persistent.GetValueOrDefault(key) ?? _transient.GetValueOrDefault(key);
    }

    /// <param name="transient">File results: dropped by <see cref="PurgeTransient"/>.</param>
    /// <param name="thumbnail">Lets the shell draw the file's content, not just its type icon.</param>
    public Task<Bitmap?> GetAsync(string shellPath, int pixels, bool transient = false, bool thumbnail = false)
    {
        var key = CacheKey(shellPath, pixels, thumbnail);
        if ((transient ? _transient : _persistent).TryGetValue(key, out var cached)) return Task.FromResult<Bitmap?>(cached);
        if (_pending.TryGetValue(key, out var pending)) return pending;

        var generation = _generation;
        var completion = new TaskCompletionSource<Bitmap?>();
        _pending[key] = completion.Task;
        _work.Add(() =>
        {
            var pixelsBgra = Decode(shellPath, pixels, thumbnail, out var width, out var height);
            Dispatcher.UIThread.Post(() =>
            {
                _pending.Remove(key);
                if (pixelsBgra is null || generation != _generation && transient)
                {
                    completion.SetResult(null);
                    return;
                }
                var bitmap = CreatePremultipliedBitmap(pixelsBgra, width, height);
                (transient ? _transient : _persistent)[key] = bitmap;
                completion.SetResult(bitmap);
            });
        });
        return completion.Task;
    }

    /// <summary>Drops file icons and invalidates their in-flight decodes.</summary>
    public void PurgeTransient()
    {
        foreach (var bmp in _transient.Values) bmp.Dispose();
        _transient.Clear();
        _generation++;
    }

    private static WriteableBitmap CreatePremultipliedBitmap(byte[] pixelsBgra, int width, int height)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        using var locked = bitmap.Lock();
        var srcStride = width * 4;
        if (locked.RowBytes == srcStride)
        {
            Marshal.Copy(pixelsBgra, 0, locked.Address, pixelsBgra.Length);
        }
        else
        {
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(pixelsBgra, y * srcStride, locked.Address + y * locked.RowBytes, srcStride);
            }
        }
        return bitmap;
    }

    private static string CacheKey(string path, int pixels, bool thumbnail) =>
        path.ToLowerInvariant() + "|" + pixels + (thumbnail ? "|t" : "");

    private static byte[]? Decode(string shellPath, int targetPixels, bool thumbnail, out int width, out int height)
    {
        width = height = 0;
        object? factoryObject = null;
        IntPtr hbitmap = IntPtr.Zero;
        try
        {
            var iid = Shell.IID_IShellItemImageFactory;
            Shell.SHCreateItemFromParsingName(shellPath, IntPtr.Zero, ref iid, out factoryObject);
            var factory = (Shell.IShellItemImageFactory)factoryObject;

            var isPackagedApp = !thumbnail
                && shellPath.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)
                && shellPath.Contains('!');
            var requestPixels = thumbnail ? targetPixels : Math.Max(HighResIconSource, targetPixels);
            // Packaged (MSIX/UWP) apps switch to tiny-glyph Square150x150 Live Tile plates when IconOnly is
            // requested at >= 64 px; ResizeToFit returns the crisp native Windows 11 unplated app icon instead.
            var flags = Shell.SIIGBF.BiggerSizeOk | (thumbnail || isPackagedApp ? Shell.SIIGBF.ResizeToFit : Shell.SIIGBF.IconOnly);
            if (factory.GetImage(new Shell.SIZE(requestPixels, requestPixels), flags, out hbitmap) != 0 || hbitmap == IntPtr.Zero)
            {
                if (!isPackagedApp
                    || factory.GetImage(new Shell.SIZE(LegacyIconFallback, LegacyIconFallback), Shell.SIIGBF.IconOnly, out hbitmap) != 0
                    || hbitmap == IntPtr.Zero)
                {
                    return null;
                }
            }

            var bits = ReadPixels(hbitmap, out var srcWidth, out var srcHeight);
            if (bits is null) return null;

            // Legacy apps whose largest embedded icon is <= 48 px get placed tiny inside a 256 px shell card.
            // Re-fetch at 48 px without BiggerSizeOk so the icon fills its full canvas cleanly.
            if (!thumbnail && !isPackagedApp && IconPixels.IsSmallIconInFrame(bits, srcWidth, srcHeight))
            {
                if (factory.GetImage(new Shell.SIZE(LegacyIconFallback, LegacyIconFallback), Shell.SIIGBF.IconOnly, out var fallbackBitmap) == 0
                    && fallbackBitmap != IntPtr.Zero)
                {
                    Win32.DeleteObject(hbitmap);
                    hbitmap = fallbackBitmap;
                    bits = ReadPixels(hbitmap, out srcWidth, out srcHeight);
                    if (bits is null) return null;
                }
            }

            IconPixels.NormalizePremultipliedBgra(bits);

            // Unplated packaged-app glyphs that are pure white or pure black vanish on light or dark glass;
            // fall back to their full-fill 48 px plated Square44x44Logo so they stay legible in both themes.
            if (isPackagedApp && IconPixels.IsLowContrastMonochrome(bits))
            {
                if (factory.GetImage(new Shell.SIZE(LegacyIconFallback, LegacyIconFallback), Shell.SIIGBF.IconOnly, out var platedBitmap) == 0
                    && platedBitmap != IntPtr.Zero)
                {
                    Win32.DeleteObject(hbitmap);
                    hbitmap = platedBitmap;
                    bits = ReadPixels(hbitmap, out srcWidth, out srcHeight);
                    if (bits is null) return null;
                    IconPixels.NormalizePremultipliedBgra(bits);
                }
            }

            var (dstWidth, dstHeight) = IconPixels.FitDimensions(srcWidth, srcHeight, targetPixels, allowUpscale: !thumbnail);
            width = dstWidth;
            height = dstHeight;
            return srcWidth == dstWidth && srcHeight == dstHeight
                ? bits
                : IconPixels.ResizePremultipliedBgra(bits, srcWidth, srcHeight, dstWidth, dstHeight);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or FileNotFoundException)
        {
            return null;
        }
        finally
        {
            if (hbitmap != IntPtr.Zero) Win32.DeleteObject(hbitmap);
            if (factoryObject is not null) Marshal.ReleaseComObject(factoryObject);
        }
    }

    /// <summary>Reads a top-down 32-bit BGRA pixel buffer from an HBITMAP.</summary>
    private static byte[]? ReadPixels(IntPtr hbitmap, out int width, out int height)
    {
        Win32.GetObject(hbitmap, Marshal.SizeOf<Win32.BITMAP>(), out var bitmap);
        width = bitmap.bmWidth;
        height = Math.Abs(bitmap.bmHeight);
        if (width <= 0 || height <= 0) return null;
        var header = new Win32.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
        };
        var bits = new byte[width * height * 4];
        var hdc = Win32.GetDC(IntPtr.Zero);
        try
        {
            if (Win32.GetDIBits(hdc, hbitmap, 0, (uint)height, bits, ref header, 0) == 0) return null;
        }
        finally
        {
            Win32.ReleaseDC(IntPtr.Zero, hdc);
        }
        return bits;
    }
}
