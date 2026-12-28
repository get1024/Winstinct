using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Spotright.Native;

namespace Spotright.Services;

/// <summary>
/// Shell icons and thumbnails, decoded on one STA worker and cached on the UI thread. A transient
/// cache serves file rows and is purged whenever the palette hides, as Tinycast's fitted cache is.
/// </summary>
public sealed class IconCache
{
    private readonly DispatcherQueue _dispatcher;
    private readonly BlockingCollection<Action> _work = new();
    private readonly Dictionary<string, ImageSource> _persistent = new();
    private readonly Dictionary<string, ImageSource> _transient = new();
    private readonly Dictionary<string, Task<ImageSource?>> _pending = new();
    private int _generation;

    public IconCache(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        var thread = new Thread(() =>
        {
            foreach (var action in _work.GetConsumingEnumerable()) action();
        })
        { IsBackground = true, Name = "Spotright icons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public ImageSource? Cached(string shellPath, int pixels)
    {
        var key = Key(shellPath, pixels);
        return _persistent.GetValueOrDefault(key) ?? _transient.GetValueOrDefault(key);
    }

    /// <param name="transient">File results: dropped by <see cref="PurgeTransient"/>.</param>
    /// <param name="thumbnail">Lets the shell draw the file's content, not just its type icon.</param>
    public Task<ImageSource?> GetAsync(string shellPath, int pixels, bool transient = false, bool thumbnail = false)
    {
        var key = Key(shellPath, pixels) + (thumbnail ? "|t" : "");
        if ((transient ? _transient : _persistent).TryGetValue(key, out var cached)) return Task.FromResult<ImageSource?>(cached);
        if (_pending.TryGetValue(key, out var pending)) return pending;

        var generation = _generation;
        var completion = new TaskCompletionSource<ImageSource?>();
        _pending[key] = completion.Task;
        _work.Add(() =>
        {
            var pixelsBgra = Decode(shellPath, pixels, thumbnail, out var width, out var height);
            _dispatcher.TryEnqueue(() =>
            {
                _pending.Remove(key);
                if (pixelsBgra is null || generation != _generation && transient)
                {
                    completion.SetResult(null);
                    return;
                }
                var bitmap = new WriteableBitmap(width, height);
                using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixelsBgra, 0, pixelsBgra.Length);
                bitmap.Invalidate();
                (transient ? _transient : _persistent)[key] = bitmap;
                completion.SetResult(bitmap);
            });
        });
        return completion.Task;
    }

    /// <summary>Drops file icons and invalidates their in-flight decodes.</summary>
    public void PurgeTransient()
    {
        _transient.Clear();
        _generation++;
    }

    private static string Key(string path, int pixels) => path.ToLowerInvariant() + "|" + pixels;

    private static byte[]? Decode(string shellPath, int pixels, bool thumbnail, out int width, out int height)
    {
        width = height = 0;
        IntPtr hbitmap = IntPtr.Zero;
        try
        {
            var iid = Shell.IID_IShellItemImageFactory;
            Shell.SHCreateItemFromParsingName(shellPath, IntPtr.Zero, ref iid, out var factoryObject);
            var factory = (Shell.IShellItemImageFactory)factoryObject;
            var flags = Shell.SIIGBF.BiggerSizeOk | (thumbnail ? Shell.SIIGBF.ResizeToFit : Shell.SIIGBF.IconOnly);
            if (factory.GetImage(new Shell.SIZE(pixels, pixels), flags, out hbitmap) != 0 || hbitmap == IntPtr.Zero)
            {
                return null;
            }
            Marshal.ReleaseComObject(factoryObject);
            return ReadPixels(hbitmap, out width, out height);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or FileNotFoundException)
        {
            return null;
        }
        finally
        {
            if (hbitmap != IntPtr.Zero) Win32.DeleteObject(hbitmap);
        }
    }

    /// <summary>Top-down premultiplied BGRA; a bitmap with no alpha at all is opaque.</summary>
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
        var hasAlpha = false;
        for (var i = 3; i < bits.Length; i += 4)
        {
            if (bits[i] != 0) { hasAlpha = true; break; }
        }
        if (!hasAlpha)
        {
            for (var i = 3; i < bits.Length; i += 4) bits[i] = 255;
        }
        return bits;
    }
}
