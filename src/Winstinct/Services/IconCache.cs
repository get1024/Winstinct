using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Winstinct.Core.Imaging;
using Winstinct.Native;

namespace Winstinct.Services;

/// <summary>
/// Shell icons and thumbnails, decoded on one STA worker and cached on the UI thread. Icons are
/// fetched from high-resolution shell artwork, normalized to premultiplied BGRA, and downsampled
/// in linear light to exact physical pixels via 2-pass Lanczos-3. A transient cache serves file
/// rows and is purged whenever the palette hides to bound memory use.
/// </summary>
public sealed class IconCache : IDisposable
{
    private const int HighResIconSource = 256;
    private const int LegacyIconFallback = 48;

    private readonly BlockingCollection<Action> _work = new();
    private readonly Cache _persistent = new();
    private readonly Cache _transient = new();
    private bool _disposed;

    private sealed class Cache
    {
        public Dictionary<string, Bitmap> Images { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, TaskCompletionSource<Bitmap?>> Pending { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Clear()
        {
            foreach (var pending in Pending.Values) pending.SetResult(null);
            Pending.Clear();
            foreach (var bitmap in Images.Values) bitmap.Dispose();
            Images.Clear();
        }
    }

    public IconCache()
    {
        var thread = new Thread(() =>
        {
            using (_work)
            {
                foreach (var action in _work.GetConsumingEnumerable()) action();
            }
        })
        { IsBackground = true, Name = "Winstinct icons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public Bitmap? Cached(string shellPath, int pixels, bool thumbnail = false)
    {
        var key = CacheKey(shellPath, pixels, thumbnail);
        return _persistent.Images.GetValueOrDefault(key) ?? _transient.Images.GetValueOrDefault(key);
    }

    /// <param name="transient">File results: dropped by <see cref="PurgeTransient"/>.</param>
    /// <param name="thumbnail">Lets the shell draw the file's content, not just its type icon.</param>
    public Task<Bitmap?> GetAsync(string shellPath, int pixels, bool transient = false, bool thumbnail = false)
    {
        if (_disposed) return Task.FromResult<Bitmap?>(null);
        var key = CacheKey(shellPath, pixels, thumbnail);
        var cache = transient ? _transient : _persistent;
        if (cache.Images.TryGetValue(key, out var cached)) return Task.FromResult<Bitmap?>(cached);
        if (cache.Pending.TryGetValue(key, out var pending)) return pending.Task;

        var completion = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        cache.Pending.Add(key, completion);
        _work.Add(() =>
        {
            if (completion.Task.IsCompleted) return;
            var pixelsBgra = Decode(shellPath, pixels, thumbnail, out var width, out var height);
            Dispatcher.UIThread.Post(() =>
            {
                // A purge may have completed this task and scheduled a new decode with the same key.
                if (completion.Task.IsCompleted) return;
                cache.Pending.Remove(key);
                var bitmap = pixelsBgra is null ? null : CreatePremultipliedBitmap(pixelsBgra, width, height);
                if (bitmap is not null) cache.Images.Add(key, bitmap);
                completion.SetResult(bitmap);
            });
        });
        return completion.Task;
    }

    /// <summary>Drops file icons and invalidates their in-flight decodes.</summary>
    public void PurgeTransient() => _transient.Clear();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transient.Clear();
        _persistent.Clear();
        _work.CompleteAdding();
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
        path + "|" + pixels + (thumbnail ? "|t" : "");

    private static byte[]? Decode(string shellPath, int targetPixels, bool thumbnail, out int width, out int height)
    {
        width = height = 0;
        object? factoryObject = null;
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
            var bits = Fetch(factory, requestPixels, flags, out var srcWidth, out var srcHeight);
            // Legacy shell cards can contain tiny glyphs. Monochrome unplated MSIX glyphs
            // can disappear on glass. In both cases prefer a 48 px full-canvas icon.
            if (!thumbnail && (isPackagedApp
                ? bits is null || IconPixels.IsLowContrastMonochrome(bits)
                : bits is not null && IconPixels.IsSmallIconInFrame(bits, srcWidth, srcHeight)))
            {
                var fallback = Fetch(factory, LegacyIconFallback, Shell.SIIGBF.IconOnly, out var w, out var h);
                if (fallback is not null) (bits, srcWidth, srcHeight) = (fallback, w, h);
            }
            if (bits is null) return null;
            var (dstWidth, dstHeight) = IconPixels.FitDimensions(srcWidth, srcHeight, targetPixels, allowUpscale: !thumbnail);
            width = dstWidth;
            height = dstHeight;
            return srcWidth == dstWidth && srcHeight == dstHeight
                ? bits
                : IconPixels.ResizePremultipliedBgra(bits, srcWidth, srcHeight, dstWidth, dstHeight);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or IOException or UnauthorizedAccessException or OverflowException)
        {
            return null;
        }
        finally
        {
            if (factoryObject is not null) Marshal.ReleaseComObject(factoryObject);
        }
    }

    private static byte[]? Fetch(Shell.IShellItemImageFactory factory, int size, Shell.SIIGBF flags, out int width, out int height)
    {
        width = height = 0;
        var result = factory.GetImage(new Shell.SIZE(size, size), flags, out var handle);
        if (handle == IntPtr.Zero) return null;
        try
        {
            if (result != 0) return null;
            var bits = ReadPixels(handle, out width, out height);
            if (bits is not null) IconPixels.NormalizePremultipliedBgra(bits);
            return bits;
        }
        finally { Win32.DeleteObject(handle); }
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
        var bits = new byte[checked(width * height * 4)];
        var hdc = Win32.GetDC(IntPtr.Zero);
        try
        {
            if (Win32.GetDIBits(hdc, hbitmap, 0, (uint)height, bits, ref header, 0) != height) return null;
        }
        finally
        {
            Win32.ReleaseDC(IntPtr.Zero, hdc);
        }
        return bits;
    }
}
