using Avalonia.Controls;
using Avalonia.Threading;

namespace Winstinct.Features.Camera;

/// <summary>
/// Wires Winstinct's floating mirrored <see cref="CameraWindow"/> into <see cref="AppCore"/>
/// and guarantees hardware release on shutdown.
/// </summary>
public static class CameraFeature
{
    private static CameraWindow? _window;

    /// <summary>Wires <see cref="AppCore.OpenCameraWindow"/> and registers window shutdown cleanup.</summary>
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        core.OpenCameraWindow = () => RunOnUiThread(() => ShowOrFocus(core));
        core.RegisterDisposable(() =>
        {
            if (_window is { IsOpen: true } win)
            {
                RunOnUiThread(win.Close);
            }
            _window = null;
        });
    }

    /// <summary>Opens or focuses the singleton floating Mirror &amp; Camera Preview window.</summary>
    public static CameraWindow ShowOrFocus(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (_window is null || !_window.IsOpen)
        {
            var created = new CameraWindow(core);
            created.Closed += (_, _) =>
            {
                if (ReferenceEquals(_window, created)) _window = null;
            };
            _window = created;
        }
        else if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Show();
        _window.Activate();
        return _window;
    }

    private static void RunOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}
