using Avalonia.Controls;
using Avalonia.Threading;

namespace Winstinct.Features.Onboarding;

/// <summary>
/// Wires Winstinct's 4-step Liquid Glass Welcome Guide into <see cref="AppCore"/> and exposes
/// headless verification PNG rendering.
/// </summary>
public static class OnboardingFeature
{
    private static WelcomeWizardWindow? _window;

    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.OpenWelcomeWizard = () => Dispatcher.UIThread.Post(() => ShowOrFocus(core));
        core.RegisterDisposable(new WizardCleanup());
    }

    public static WelcomeWizardWindow ShowOrFocus(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (_window is null || !_window.IsOpen)
        {
            _window = new WelcomeWizardWindow(core);
            _window.Closed += (_, _) => _window = null;
            _window.Show();
            _window.Activate();
            return _window;
        }

        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Show();
        _window.Activate();
        return _window;
    }

    public static Task RenderPreviewPngAsync(AppCore core, string path, bool isDark) =>
        WelcomeWizardWindow.RenderPreviewPngAsync(core, path, isDark);

    private sealed class WizardCleanup : IDisposable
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
