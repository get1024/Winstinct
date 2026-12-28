using System.Runtime.CompilerServices;
using Winstinct.Palette;

namespace Winstinct.Features.Clipboard;

/// <summary>Composition entry point for Winstinct's Clipboard History and Sequential Paste feature module.</summary>
public static class ClipboardFeature
{
    private static readonly ConditionalWeakTable<AppCore, ClipboardMonitorService> Monitors = new();

    /// <summary>Attaches and starts <see cref="ClipboardMonitorService"/> on <paramref name="core"/>.</summary>
    public static ClipboardMonitorService Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        var monitor = new ClipboardMonitorService(core);
        core.SuppressNextClipboardCapture = monitor.SuppressNext;
        core.RegisterDisposable(monitor);
        monitor.Start();
        Monitors.AddOrUpdate(core, monitor);
        return monitor;
    }

    /// <summary>Creates a live split-pane Clipboard History palette screen.</summary>
    public static IPaletteScreen CreateHistoryScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        Monitors.TryGetValue(core, out var monitor);
        return new ClipboardScreen(core, host, monitor);
    }

    /// <summary>Creates a Sequential Paste queue management palette screen.</summary>
    public static IPaletteScreen CreateSequentialPasteScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        Monitors.TryGetValue(core, out var monitor);
        return new SequentialPasteScreen(core, host, monitor);
    }

    internal static void NotifyHistoryChanged(AppCore core)
    {
        if (Monitors.TryGetValue(core, out var monitor))
        {
            monitor.NotifyHistoryChanged();
        }
    }
}
