using Winstinct.Core.Search;

namespace Winstinct.Core.Widgets;

/// <summary>Built-in and extensible dashboard widget types supported in Winstinct.</summary>
public enum WidgetKind
{
    Weather,
    FlightTracker,
    Agenda,
    WorldClocks,
    Notes,
    AIUsage,
    AIChatSessions,
    NowPlaying,
    Network,
    Memory,
    Cpu,
    Extension,
}

/// <summary>A single placed widget slot in Winstinct's 12-track dashboard widget row.</summary>
public sealed record WidgetSlot(
    string Id,
    WidgetKind Kind,
    int SpanColumns,
    string? TitleOverride = null,
    IReadOnlyDictionary<string, string>? Config = null);

/// <summary>Metadata describing an available widget type for pickers and search.</summary>
public sealed record WidgetKindInfo(
    WidgetKind Kind,
    string DefaultTitle,
    string Description,
    int RecommendedSpanColumns);

/// <summary>Static catalog of widget kinds with default display labels and fuzzy search.</summary>
public static class WidgetCatalog
{
    private static readonly IReadOnlyList<WidgetKindInfo> AllEntries =
    [
        new(WidgetKind.Weather, "Weather", "Current conditions and next 6-hour temperature forecast", 4),
        new(WidgetKind.FlightTracker, "Flight Tracker", "Live flight status, gate, and route progress", 4),
        new(WidgetKind.Agenda, "Agenda", "Upcoming meetings and one-click join links", 4),
        new(WidgetKind.WorldClocks, "World Clocks", "Multi-timezone digital clocks", 4),
        new(WidgetKind.Notes, "Notes", "Pinned quick notes preview", 4),
        new(WidgetKind.AIUsage, "AI Usage", "Token usage and daily request budget", 4),
        new(WidgetKind.AIChatSessions, "AI Chat Sessions", "Recent AI conversations", 4),
        new(WidgetKind.NowPlaying, "Now Playing", "Active media track and playback controls", 4),
        new(WidgetKind.Network, "Network", "Upload and download throughput sparkline", 4),
        new(WidgetKind.Memory, "Memory", "System RAM utilization and history", 4),
        new(WidgetKind.Cpu, "CPU", "Processor utilization and 60-second sparkline", 4),
        new(WidgetKind.Extension, "Extension", "Custom Winstinct extension widget", 4),
    ];

    public static IReadOnlyList<WidgetKindInfo> All => AllEntries;

    public static string GetDefaultTitle(WidgetKind kind)
    {
        foreach (var entry in AllEntries)
        {
            if (entry.Kind == kind)
            {
                return entry.DefaultTitle;
            }
        }

        return kind.ToString();
    }

    public static IReadOnlyList<WidgetKindInfo> Search(string? query)
    {
        var trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return AllEntries;
        }

        var queryText = new SearchText(trimmed, transliterated: true);
        if (queryText.IsEmpty)
        {
            return AllEntries;
        }

        var matches = new List<(WidgetKindInfo Info, int Score)>();
        foreach (var info in AllEntries)
        {
            var titleMatch = LauncherMatch.Match(queryText, new SearchText(info.DefaultTitle, transliterated: true));
            var descMatch = LauncherMatch.Match(queryText, new SearchText(info.Description, transliterated: true));
            var best = Math.Max(titleMatch?.Value ?? int.MinValue, descMatch?.Value ?? int.MinValue);
            if (best != int.MinValue)
            {
                matches.Add((info, best));
            }
        }

        matches.Sort(static (a, b) => b.Score.CompareTo(a.Score));
        return matches.Select(static m => m.Info).ToArray();
    }
}
