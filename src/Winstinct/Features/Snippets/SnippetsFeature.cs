using System.Globalization;
using System.Runtime.CompilerServices;
using Winstinct.Core.Clipboard;
using Winstinct.Core.Snippets;
using Winstinct.Features.TextInjection;
using Winstinct.Palette;
using Winstinct.Services;

namespace Winstinct.Features.Snippets;

/// <summary>
/// Public entry point for Winstinct's Snippets and Win32 text-injection subsystem.
/// Wires <see cref="AppCore.PasteText"/>, <see cref="AppCore.InjectText"/>, and the global
/// <see cref="SnippetAutoExpanderService"/> lifecycle, and constructs Snippets palette screens.
/// </summary>
public static class SnippetsFeature
{
    private static readonly ConditionalWeakTable<AppCore, SnippetAutoExpanderService> Expanders = new();

    /// <summary>Raised whenever a snippet is created, edited, duplicated, toggled, or deleted.</summary>
    internal static event Action<AppCore>? SnippetsChanged;

    /// <summary>
    /// Attaches Win32 text injection hooks (<see cref="AppCore.PasteText"/> and <see cref="AppCore.InjectText"/>)
    /// and starts the <see cref="SnippetAutoExpanderService"/> for <paramref name="core"/>.
    /// </summary>
    public static SnippetAutoExpanderService Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        core.PasteText = text => WindowsTextInjector.PasteToWindow(
            core.Palette?.PreviousForegroundHwnd ?? IntPtr.Zero,
            text,
            beforeClipboardWrite: () => core.SuppressNextClipboardCapture?.Invoke(),
            restorePreviousClipboard: false);

        core.InjectText = (text, cursorOffsetFromStart) => WindowsTextInjector.InjectExpandedText(
            core.Palette?.PreviousForegroundHwnd ?? IntPtr.Zero,
            text,
            cursorOffsetFromStart,
            beforeClipboardWrite: () => core.SuppressNextClipboardCapture?.Invoke(),
            restorePreviousClipboard: true);

        var expander = new SnippetAutoExpanderService(core);
        Expanders.AddOrUpdate(core, expander);
        core.RegisterDisposable(expander);
        return expander;
    }

    /// <summary>Creates the split-pane Search Snippets screen.</summary>
    public static IPaletteScreen CreateSearchScreen(AppCore core, IPaletteHost host) =>
        new SnippetsScreen(core, host);

    /// <summary>Creates the Liquid Glass in-palette Snippet Editor screen for creating or editing a snippet.</summary>
    public static IPaletteScreen CreateEditorScreen(AppCore core, IPaletteHost host, SnippetEntry? existing = null) =>
        new SnippetEditorScreen(core, host, existing);

    /// <summary>Reloads the attached auto-expander (if any) and notifies open Snippets screens to refresh.</summary>
    public static void NotifySnippetsChanged(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (Expanders.TryGetValue(core, out var expander))
        {
            expander.ReloadSnippets();
        }
        SnippetsChanged?.Invoke(core);
    }
}

/// <summary>Shared template context and paste/copy execution helper used by Snippets screens.</summary>
internal static class SnippetTemplateHelper
{
    public static TemplateContext BuildContext(
        AppCore core,
        IReadOnlyList<SnippetEntry> allSnippets,
        IReadOnlyDictionary<string, string>? arguments = null)
    {
        var clipboardText = WindowsTextInjector.TryGetClipboardText() ?? string.Empty;
        IReadOnlyList<string>? clipboardHistory = null;
        try
        {
            var entries = core.Clipboard.Search(string.Empty, ClipboardFilter.All, limit: 15);
            if (entries.Count > 0)
            {
                var texts = new List<string>(entries.Count);
                foreach (var entry in entries)
                {
                    if (!string.IsNullOrEmpty(entry.PlainText))
                    {
                        texts.Add(entry.PlainText);
                    }
                }
                clipboardHistory = texts;
            }
        }
        catch
        {
            // Clipboard history lookup is best-effort for {clipboard offset=N}.
        }

        return new TemplateContext
        {
            Clipboard = clipboardText,
            ClipboardHistory = clipboardHistory,
            Now = DateTimeOffset.Now,
            Culture = CultureInfo.CurrentCulture,
            Arguments = arguments,
            Snippets = allSnippets,
        };
    }

    public static int? ResolveCursorOffset(ExpandedTemplate expanded) =>
        expanded.CursorOffsetFromEnd is { } fromEnd
            ? Math.Clamp(expanded.Text.Length - fromEnd, 0, expanded.Text.Length)
            : null;

    public static void ExecuteExpanded(AppCore core, IPaletteHost host, ExpandedTemplate expanded, bool paste)
    {
        if (paste)
        {
            var cursorOffsetFromStart = ResolveCursorOffset(expanded);

            host.Dismiss();
            if (core.InjectText is { } inject)
            {
                inject(expanded.Text, cursorOffsetFromStart);
            }
            else
            {
                WindowsTextInjector.InjectExpandedText(
                    core.Palette?.PreviousForegroundHwnd ?? IntPtr.Zero,
                    expanded.Text,
                    cursorOffsetFromStart,
                    beforeClipboardWrite: () => core.SuppressNextClipboardCapture?.Invoke(),
                    restorePreviousClipboard: true);
            }
        }
        else
        {
            if (!WindowsTextInjector.TrySetClipboardText(expanded.Text))
            {
                FileEffects.CopyText(expanded.Text);
            }
            host.ShowNotice(L.Copied);
        }
    }
}
