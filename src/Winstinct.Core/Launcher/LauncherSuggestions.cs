namespace Winstinct.Core.Launcher;

/// <summary>What the user reaches for, offered while the search field is empty.</summary>
public static class LauncherSuggestions
{
    public const int Limit = 5;
    /// <summary>A just-installed app is offered before it has ever been opened.</summary>
    public const int RecentInstallLimit = 2;
    public static readonly TimeSpan RecentInstallWindow = TimeSpan.FromMinutes(5);

    public sealed record Traits(LauncherOrder.Signals Signals, DateTimeOffset? InstalledAt, int? Priority);

    /// <param name="items">Only what may be suggested: no favorites and not Winstinct itself.</param>
    public static List<T> Select<T>(IReadOnlyList<T> items, DateTimeOffset now, Func<T, Traits> traits)
    {
        var all = items.Select(traits).ToList();
        var indices = Enumerable.Range(0, all.Count).ToList();
        LauncherOrder.Signals SignalsAt(int i) => all[i].Signals;

        var fresh = LauncherOrder.ByUsage(indices.Where(i => IsFreshInstall(all[i], now)).ToList(), SignalsAt)
            .Take(RecentInstallLimit).ToList();
        var taken = new HashSet<int>(fresh);
        var used = LauncherOrder.ByUsage(
            indices.Where(i => !taken.Contains(i) && all[i].Signals.Usage.Frecency > 1).ToList(), SignalsAt);
        var picked = fresh.Concat(used).ToList();
        if (picked.Count < Limit)
        {
            taken.UnionWith(used);
            picked.AddRange(indices
                .Where(i => !taken.Contains(i) && all[i].Signals.Alias is null && all[i].Priority is not null)
                .OrderByDescending(i => all[i].Priority!.Value).ThenBy(i => i));
        }
        return picked.Take(Limit).Select(i => items[i]).ToList();
    }

    private static bool IsFreshInstall(Traits traits, DateTimeOffset now) =>
        traits.Signals.Usage.Frecency <= 1 && traits.InstalledAt is { } installed && now - installed < RecentInstallWindow;
}
