using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Spotright.Features.Settings;

/// <summary>
/// Wires Spotright's native Settings window into <see cref="AppCore"/> and provides a headless
/// PNG preview helper for verification captures.
/// </summary>
public static class SettingsFeature
{
    private static SettingsWindow? _window;

    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.SettingsOpener = tabId => Dispatcher.UIThread.Post(() => ShowOrFocus(core, tabId));
        core.RegisterDisposable(new WindowCleanup());
    }

    public static SettingsWindow ShowOrFocus(AppCore core, string? tabId = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (_window is null || !_window.IsOpen)
        {
            _window = new SettingsWindow(core);
            _window.Closed += (_, _) => _window = null;
            if (!string.IsNullOrWhiteSpace(tabId)) _window.SelectTab(tabId, recordHistory: false);
            _window.Show();
            _window.Activate();
            return _window;
        }

        if (!string.IsNullOrWhiteSpace(tabId)) _window.SelectTab(tabId, recordHistory: true);
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Show();
        _window.Activate();
        return _window;
    }

    /// <summary>
    /// Renders a crisp verification PNG of the Settings window in Dark or Light mode without
    /// stealing activation from the user's active window.
    /// </summary>
    public static async Task RenderPreviewPngAsync(AppCore core, string path, bool isDark, string? tabId = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var win = new SettingsWindow(core)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        if (!string.IsNullOrWhiteSpace(tabId)) win.SelectTab(tabId, recordHistory: false);
        win.ForceThemeRefresh(isDark);

        try
        {
            win.Show();
            await Task.Delay(320);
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
            win.Close();
        }
    }

    private sealed class WindowCleanup : IDisposable
    {
        public void Dispose()
        {
            if (_window is { IsOpen: true } win)
            {
                Dispatcher.UIThread.Post(() => win.Close());
            }
            _window = null;
        }
    }
}
