using System.Text;
using Avalonia.Threading;
using Winstinct.Core.AI;
using Winstinct.Core.QuickActions;
using Winstinct.Features.AI;
using Winstinct.Features.TextInjection;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;

namespace Winstinct.Features.QuickActions;

/// <summary>
/// Wires Winstinct's AI Quick Actions palette screen and floating Liquid Glass Diff/Replace panel
/// into <see cref="AppCore"/>.
/// </summary>
public static class QuickActionsFeature
{
    private static QuickActionDiffWindow? _activeDiffWindow;

    /// <summary>Wires <see cref="AppCore.RunQuickActionHandler"/> and registers window shutdown cleanup.</summary>
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.RunQuickActionHandler = (actionId, host) =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                RunQuickAction(core, actionId, host);
            }
            else
            {
                Dispatcher.UIThread.Post(() => RunQuickAction(core, actionId, host));
            }
        };
        core.RegisterDisposable(new DiffWindowCleanup());
    }

    /// <summary>Creates the split-pane Quick Actions palette screen.</summary>
    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new QuickActionsScreen(core, host);
    }

    /// <summary>Creates the in-palette Custom Quick Action creator/editor screen.</summary>
    public static IPaletteScreen CreateEditorScreen(
        AppCore core,
        IPaletteHost host,
        QuickActionEntry? existing = null,
        Action<QuickActionEntry>? onSaved = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new QuickActionEditorScreen(core, host, existing, onSaved);
    }

    /// <summary>
    /// Executes the specified <see cref="QuickActionEntry"/> against the active clipboard/selection text,
    /// opening <see cref="QuickActionDiffWindow"/> in <see cref="QuickActionMode.PreviewDiff"/> mode
    /// or streaming directly and replacing via <see cref="AppCore.PasteText"/> in <see cref="QuickActionMode.ReplaceSelection"/> mode.
    /// </summary>
    public static void RunQuickAction(AppCore core, string actionId, IPaletteHost? host = null, bool forcePreviewDiff = false)
    {
        ArgumentNullException.ThrowIfNull(core);

        var entry = core.QuickActions.Find(actionId) ?? core.QuickActions.FindByAlias(actionId);
        if (entry is null)
        {
            var notFound = L.T($"Quick Action '{actionId}' was not found.", $"未找到快捷操作「{actionId}」。");
            if (host is not null) host.ShowStatusNotice("\uE783", L.QuickActions, notFound, isError: true);
            else core.ShowHud?.Invoke("\uE783", L.QuickActions, notFound);
            return;
        }

        var sourceText = WindowsTextInjector.TryGetClipboardText();
        if (string.IsNullOrWhiteSpace(sourceText))
        {
            var emptyMsg = L.T("Copy or select text first before running a Quick Action.", "请先复制或选中一段文本后再执行快捷操作。");
            if (host is not null) host.ShowStatusNotice("\uE7BA", DisplayName(entry), emptyMsg, isError: true);
            else core.ShowHud?.Invoke("\uE7BA", DisplayName(entry), emptyMsg);
            return;
        }

        host?.Dismiss();

        if (entry.Mode == QuickActionMode.PreviewDiff || forcePreviewDiff)
        {
            OpenDiffWindow(core, entry, sourceText);
            return;
        }

        // Direct ReplaceSelection mode: stream in background, paste cleanly, or fall back to diff window on error.
        core.ShowHud?.Invoke(entry.Glyph, DisplayName(entry), L.T("Transforming selection…", "正在处理文本…"));
        _ = Task.Run(() => RunDirectReplaceAsync(core, entry, sourceText));
    }

    /// <summary>Renders an off-activation verification PNG of the Quick Actions Diff Panel.</summary>
    public static Task RenderDiffPreviewPngAsync(AppCore core, string path, bool isDark) =>
        QuickActionDiffWindow.RenderPreviewPngAsync(core, path, isDark);

    internal static IconTint ResolveTint(QuickActionEntry entry) => entry.Id.ToLowerInvariant() switch
    {
        "builtin-fix-grammar" => IconTint.Pink,
        "builtin-rewrite" => IconTint.Purple,
        "builtin-translate" => IconTint.Blue,
        "builtin-summarize" => IconTint.Indigo,
        _ => entry.Mode == QuickActionMode.ReplaceSelection ? IconTint.Teal : IconTint.Pink,
    };

    private static void OpenDiffWindow(AppCore core, QuickActionEntry entry, string sourceText, string? initialError = null)
    {
        if (_activeDiffWindow is { IsOpen: true } previous)
        {
            try { previous.Close(); } catch { /* ignored */ }
        }

        var win = new QuickActionDiffWindow(
            core,
            entry,
            sourceText,
            initialError: initialError,
            autoRun: string.IsNullOrWhiteSpace(initialError));

        _activeDiffWindow = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeDiffWindow, win)) _activeDiffWindow = null;
        };
        win.Show();
        win.Activate();
    }

    private static async Task RunDirectReplaceAsync(AppCore core, QuickActionEntry entry, string sourceText)
    {
        var client = new AIStreamingClient();
        var (provider, model) = AIStreamingClient.ResolveProviderAndModel(core, modelOverride: entry.ModelOverride);
        var (systemPrompt, userMessage) = QuickActionPromptBuilder.Build(entry, sourceText, core.Settings.AI.TranslateTargetLanguage);

        var request = new AIStreamRequest(
            Provider: provider,
            Model: model,
            Messages:
            [
                new AIChatMessage(
                    Id: Guid.NewGuid().ToString("N"),
                    Role: AIRole.User,
                    Content: userMessage,
                    ThinkingContent: null,
                    Citations: [],
                    SuggestedReplies: [],
                    Model: model,
                    TokensIn: 0,
                    TokensOut: 0,
                    CreatedAtUtc: DateTimeOffset.UtcNow),
            ],
            SystemPrompt: systemPrompt,
            Temperature: 0.3);

        var sb = new StringBuilder();
        string? error = null;
        var tokensIn = 0;
        var tokensOut = 0;

        try
        {
            await foreach (var ev in client.StreamAsync(request).ConfigureAwait(false))
            {
                switch (ev.Kind)
                {
                    case AIStreamEventKind.TextDelta when !string.IsNullOrEmpty(ev.Text):
                        sb.Append(ev.Text);
                        break;
                    case AIStreamEventKind.Usage:
                        if (ev.TokensIn > 0) tokensIn = ev.TokensIn;
                        if (ev.TokensOut > 0) tokensOut = ev.TokensOut;
                        break;
                    case AIStreamEventKind.Error when !string.IsNullOrWhiteSpace(ev.ErrorMessage):
                        error = ev.ErrorMessage;
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        if (tokensIn > 0 || tokensOut > 0)
        {
            try
            {
                var cost = AIStreamingClient.EstimateCostUsd(provider.Kind, model, tokensIn, tokensOut);
                core.AIChats.RecordUsage(provider.Id, model, tokensIn, tokensOut, cost);
            }
            catch (Exception ex)
            {
                Log.Write($"QuickActions direct replace RecordUsage failed: {ex.Message}");
            }
        }

        var result = sb.ToString().Trim();
        Dispatcher.UIThread.Post(() =>
        {
            if (!string.IsNullOrWhiteSpace(error) || result.Length == 0)
            {
                OpenDiffWindow(
                    core,
                    entry,
                    sourceText,
                    initialError: error ?? L.T("AI returned an empty response.", "AI 返回了空结果。"));
                return;
            }

            if (core.PasteText is { } paste)
            {
                paste(result);
                core.ShowHud?.Invoke(entry.Glyph, DisplayName(entry), L.T("Replaced selection", "已替换选中文本"));
            }
            else
            {
                FileEffects.CopyText(result);
                core.ShowHud?.Invoke(entry.Glyph, DisplayName(entry), L.T("Copied result to clipboard", "结果已复制到剪贴板"));
            }
        });
    }

    private static string DisplayName(QuickActionEntry entry) =>
        L.IsChinese && !string.IsNullOrWhiteSpace(entry.ChineseName) ? entry.ChineseName : entry.Name;

    private sealed class DiffWindowCleanup : IDisposable
    {
        public void Dispose()
        {
            if (_activeDiffWindow is { IsOpen: true } win)
            {
                Dispatcher.UIThread.Post(() => win.Close());
            }
            _activeDiffWindow = null;
        }
    }
}
