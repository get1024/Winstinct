using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Winstinct.Core.Settings;
using Winstinct.UI;

namespace Winstinct.Features.Hud;

/// <summary>
/// Wires Winstinct's shared floating Liquid Glass HUD into <see cref="AppCore.ShowHud"/> and
/// <see cref="AppCore.ShowVolumeHud"/>, honoring <see cref="SystemActionsSettings.ShowHud"/>.
/// </summary>
public static class HudFeature
{
    private static LiquidGlassHudWindow? _window;

    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        core.ShowHud = (glyph, title, subtitle) =>
        {
            if (!core.Settings.SystemActions.ShowHud) return;
            Dispatcher.UIThread.Post(() =>
            {
                var hud = GetOrCreateWindow();
                hud.ShowStatus(glyph, title, subtitle, ResolveTheme(core));
            });
        };

        core.ShowVolumeHud = (level, isMuted, isMic) =>
        {
            if (!core.Settings.SystemActions.ShowHud) return;
            Dispatcher.UIThread.Post(() =>
            {
                var hud = GetOrCreateWindow();
                hud.ShowVolume(level, isMuted, isMic, ResolveTheme(core));
            });
        };

        core.RegisterDisposable(new HudCleanup());
    }

    /// <summary>
    /// Renders a crisp verification PNG of the floating Liquid Glass volume HUD in Dark or Light
    /// mode without stealing activation from the foreground window.
    /// </summary>
    public static async Task RenderVolumePreviewPngAsync(string path, bool isDark)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;
        var win = new LiquidGlassHudWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        win.ApplyVolumeState(level: 0.68, isMuted: false, isMic: false, theme);

        try
        {
            win.Show();
            win.EnsureNativeStyles();
            await Task.Delay(220);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            var scale = win.RenderScaling > 0 ? win.RenderScaling : 1.0;
            var root = win.CaptureRoot;
            var dipW = root.Bounds.Width > 0 ? root.Bounds.Width : win.Width;
            var dipH = root.Bounds.Height > 0 ? root.Bounds.Height : win.Height;
            var pxW = Math.Max(1, (int)Math.Round(dipW * scale));
            var pxH = Math.Max(1, (int)Math.Round(dipH * scale));

            using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
            rtb.Render(root);

            using var stream = File.Create(path);
            rtb.Save(stream, new PngBitmapEncoderOptions());
        }
        finally
        {
            win.Shutdown();
        }
    }

    private static LiquidGlassHudWindow GetOrCreateWindow()
    {
        if (_window is null)
        {
            _window = new LiquidGlassHudWindow();
            _window.Closed += (_, _) => _window = null;
        }
        return _window;
    }

    private static PaletteTheme ResolveTheme(AppCore core)
    {
        if (core.Palette is { } palette) return palette.CurrentTheme;
        return core.Settings.ThemeMode == ThemeMode.Light ? PaletteTheme.Light : PaletteTheme.Dark;
    }

    private sealed class HudCleanup : IDisposable
    {
        public void Dispose()
        {
            var win = _window;
            _window = null;
            if (win is not null)
            {
                Dispatcher.UIThread.Post(() => win.Shutdown());
            }
        }
    }
}
