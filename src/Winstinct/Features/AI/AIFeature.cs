using Avalonia.Controls;
using Avalonia.Threading;
using Winstinct.Palette;

namespace Winstinct.Features.AI;

/// <summary>
/// Wires Winstinct's Quick AI palette screen and multi-session AI Chat window into <see cref="AppCore"/>.
/// </summary>
public static class AIFeature
{
    private static AIChatWindow? _chatWindow;

    /// <summary>Wires <see cref="AppCore.OpenAIChatWindow"/> and registers window shutdown cleanup.</summary>
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.OpenAIChatWindow = sessionId =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                ShowChatWindow(core, sessionId);
            }
            else
            {
                Dispatcher.UIThread.Post(() => ShowChatWindow(core, sessionId));
            }
        };
        core.RegisterDisposable(() =>
        {
            if (_chatWindow is { IsOpen: true } win)
            {
                Dispatcher.UIThread.Post(win.Close);
            }
            _chatWindow = null;
        });
    }

    /// <summary>Shows or focuses the singleton multi-session AI Chat window.</summary>
    public static AIChatWindow ShowChatWindow(AppCore core, string? sessionId = null)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (_chatWindow is null || !_chatWindow.IsOpen)
        {
            var win = new AIChatWindow(core);
            _chatWindow = win;
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_chatWindow, win)) _chatWindow = null;
            };
        }
        else if (_chatWindow.WindowState == WindowState.Minimized)
        {
            _chatWindow.WindowState = WindowState.Normal;
        }

        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            _chatWindow.OpenSession(sessionId);
        }

        _chatWindow.Show();
        _chatWindow.Activate();
        return _chatWindow;
    }

    /// <summary>Creates the in-palette Quick AI screen.</summary>
    public static IPaletteScreen CreateQuickAIScreen(AppCore core, IPaletteHost host, string initialPrompt = "")
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new QuickAIScreen(core, host, initialPrompt);
    }

    /// <summary>Renders an off-activation verification PNG of the AI Chat Window in Dark or Light theme.</summary>
    public static Task RenderChatPreviewPngAsync(AppCore core, string path, bool isDark) =>
        AIChatWindow.RenderPreviewPngAsync(core, path, isDark);
}
