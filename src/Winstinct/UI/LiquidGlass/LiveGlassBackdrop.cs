using System.Runtime.InteropServices;
using Avalonia.Controls;
using Winstinct.Core.Rendering;
using Winstinct.Services;

namespace Winstinct.UI.LiquidGlass;

/// <summary>
/// Windows composites the moving desktop *below* the Skia surface. The foreground
/// stores only premultiplied radiance and opacity. Video frames need no readback,
/// UI invalidation, capture exclusion, timer, or application-owned frame buffers.
/// </summary>
internal sealed partial class LiveGlassBackdrop
{
    private readonly Window _window;
    private readonly LiquidGlassPanel _panel;
    private readonly double _gutter;
    private readonly IntPtr _hwnd;
    private (int Width, int Height, int Gutter, double Radius)? _clip;

    public LiveGlassBackdrop(Window window, LiquidGlassPanel panel, double gutter)
    {
        _window = window;
        _panel = panel;
        _gutter = gutter;
        _hwnd = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        EnableHostBackdrop(window);
        window.ScalingChanged += (_, _) => UpdateClip(window.RenderScaling);
    }

    // Titled windows share the same compositor path. DWM owns their resize frame
    // and corner clip, so they must not install a client-sized HWND region.
    internal static void EnableHostBackdrop(Window window) =>
        window.TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Transparent];

    public void UpdateClip(double scale)
    {
        if (_hwnd == IntPtr.Zero) return;
        var w = (int)Math.Round(_panel.Width * scale);
        var h = (int)Math.Round(Math.Min(_panel.PanelHeight, _panel.Height) * scale);
        var pad = (int)Math.Round(_gutter * scale);
        var r = _panel.CornerRadiusValue * scale;
        if (w < 1 || h < 1 || _clip == (w, h, pad, r)) return;
        var region = CreateRegion(w, h, pad, r);
        if (region != IntPtr.Zero && SetWindowRgn(_hwnd, region, _window.IsVisible) != 0)
        {
            // SetWindowRgn takes ownership on success.
            _clip = (w, h, pad, r);
            return;
        }

        // Never show a rectangular blur in the transparent gutter or leave a stale
        // compact clip cutting off expanded content.
        if (region != IntPtr.Zero) Native.Win32.DeleteObject(region);
        SetWindowRgn(_hwnd, IntPtr.Zero, true);
        _clip = null;
        _window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Log.Write("Glass clip unavailable; using live translucency without system blur.");
    }

    private static unsafe IntPtr CreateRegion(int width, int height, int pad, double radius)
    {
        var bands = GlassOutline.Build(width, height, radius);
        // RGNDATAHEADER (four DWORDs and the bounding RECT) followed by sorted RECTs.
        var data = new int[8 + bands.Count * 4];
        data[0] = 8 * sizeof(int);
        data[1] = 1; // RDH_RECTANGLES
        data[2] = bands.Count;
        data[3] = bands.Count * 4 * sizeof(int);
        data[4] = data[5] = pad;
        data[6] = pad + width;
        data[7] = pad + height;
        var i = 8;
        foreach (var band in bands)
        {
            data[i++] = pad + band.Left;
            data[i++] = pad + band.Top;
            data[i++] = pad + band.Right;
            data[i++] = pad + band.Bottom;
        }
        fixed (int* ptr = data)
            return ExtCreateRegion(IntPtr.Zero, (uint)(data.Length * sizeof(int)), ptr);
    }

    [LibraryImport("gdi32.dll")]
    private static unsafe partial IntPtr ExtCreateRegion(IntPtr transform, uint length, int* data);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowRgn(IntPtr hwnd, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
}
