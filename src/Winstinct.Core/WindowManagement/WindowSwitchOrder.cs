using Winstinct.Core.Launcher;
using Winstinct.Core.Search;

namespace Winstinct.Core.WindowManagement;

/// <summary>Pure immutable snapshot of one top-level OS window used by the Winstinct Window Switcher.</summary>
public sealed record WindowInfo(
    long Handle,
    string Title,
    string ProcessName,
    string? ExecutablePath,
    int ProcessId,
    bool IsMinimized,
    bool IsCloaked,
    bool IsToolWindow,
    bool IsVisible,
    int ZOrder,
    WindowRect Bounds);

/// <summary>
/// Pure filtering and ranking rules for the Winstinct Window Switcher.
/// Excludes non-switchable shell/cloaked/tool/invisible/untitled windows, orders by MRU Z-order
/// (minimized last) when empty, and ranks filtered queries via <see cref="LauncherOrder.Ranked{T}"/>.
/// </summary>
public static class WindowSwitchOrder
{
    /// <summary>Returns true when <paramref name="window"/> should appear in the Window Switcher.</summary>
    public static bool IsSwitchable(WindowInfo window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return window.IsVisible
            && !window.IsCloaked
            && !window.IsToolWindow
            && !string.IsNullOrWhiteSpace(window.Title);
    }

    /// <summary>
    /// Filters out unswitchable windows and orders the remainder by MRU Z-order (minimized last) when
    /// <paramref name="query"/> is empty, or by <see cref="LauncherOrder.Ranked{T}"/> when filtering.
    /// </summary>
    public static IReadOnlyList<WindowInfo> FilterAndOrder(
        IEnumerable<WindowInfo> windows,
        string? query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 200)
    {
        ArgumentNullException.ThrowIfNull(windows);
        if (limit <= 0) return [];

        var eligible = windows
            .Where(w => w is not null && IsSwitchable(w))
            .Select((window, index) => (Window: window, Index: index))
            .OrderBy(x => x.Window.IsMinimized ? 1 : 0)
            .ThenBy(x => x.Window.ZOrder)
            .ThenBy(x => x.Index)
            .Select(x => x.Window)
            .ToList();

        if (eligible.Count == 0) return [];

        var parsed = new LauncherOrder.Query(query ?? string.Empty);
        if (parsed.IsEmpty)
        {
            return eligible.Take(limit).ToList();
        }

        // Map priority so ties in fuzzy match score fall back to non-minimized + most recently active (lowest ZOrder).
        return LauncherOrder.Ranked(
            eligible,
            parsed,
            sensitivity,
            limit,
            BuildProfile,
            w => new LauncherOrder.Signals(
                Alias: null,
                Usage: LauncherUsage.Unused,
                Priority: PriorityFor(w),
                Title: w.Title.Trim()));
    }

    public static SearchProfile BuildProfile(WindowInfo window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var title = window.Title.Trim();
        var processClean = EntryNaming.StrippingExecutableExtension(window.ProcessName?.Trim() ?? string.Empty);

        var keywords = new List<string>();
        if (!string.IsNullOrWhiteSpace(window.ExecutablePath))
        {
            var fileName = Path.GetFileName(window.ExecutablePath.Trim());
            var exeClean = EntryNaming.StrippingExecutableExtension(fileName);
            if (!string.IsNullOrWhiteSpace(exeClean))
            {
                keywords.Add(exeClean);
            }
        }

        return EntryNaming.Profile(new EntryNaming.Sources(title)
        {
            Subtitle = string.IsNullOrWhiteSpace(processClean) ? null : processClean,
            Keywords = keywords,
        });
    }

    private static int PriorityFor(WindowInfo window)
    {
        var activeBonus = window.IsMinimized ? 0 : 1_000_000;
        var clampedZ = Math.Clamp(window.ZOrder, 0, 500_000);
        return activeBonus - clampedZ;
    }
}
