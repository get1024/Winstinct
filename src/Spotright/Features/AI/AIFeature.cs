using Avalonia.Controls;
using Avalonia.Threading;
using Spotright.Palette;

namespace Spotright.Features.AI;

/// <summary>
/// Wires Spotright's Quick AI palette screen and multi-session Liquid Glass AI Chat window into <see cref="AppCore"/>.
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
        core.RegisterDisposable(new ChatWindowCleanup());
    }

    /// <summary>Shows or focuses the singleton multi-session Liquid Glass AI Chat window.</summary>
    public static AIChatWindow ShowChatWindow(AppCore core, string? sessionId = null)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (_chatWindow is null || !_chatWindow.IsOpen)
        {
            _chatWindow = new AIChatWindow(core);
            _chatWindow.Closed += (_, _) => _chatWindow = null;
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                _chatWindow.OpenSession(sessionId);
            }
            _chatWindow.Show();
            _chatWindow.Activate();
            return _chatWindow;
        }

        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            _chatWindow.OpenSession(sessionId);
        }

        if (_chatWindow.WindowState == WindowState.Minimized)
        {
            _chatWindow.WindowState = WindowState.Normal;
        }
        _chatWindow.Show();
        _chatWindow.Activate();
        return _chatWindow;
    }

    /// <summary>Creates the in-palette Liquid Glass Quick AI screen.</summary>
    public static IPaletteScreen CreateQuickAIScreen(AppCore core, IPaletteHost host, string initialPrompt = "")
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new QuickAIScreen(core, host, initialPrompt);
    }

    /// <summary>Renders an off-activation verification PNG of the AI Chat Window in Dark or Light theme.</summary>
    public static Task RenderChatPreviewPngAsync(AppCore core, string path, bool isDark) =>
        AIChatWindow.RenderPreviewPngAsync(core, path, isDark);

    private sealed class ChatWindowCleanup : IDisposable
    {
        public void Dispose()
        {
            if (_chatWindow is { IsOpen: true } win)
            {
                Dispatcher.UIThread.Post(() => win.Close());
            }
            _chatWindow = null;
        }
    }
}
