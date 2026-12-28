using Spotright.Core.Launcher;
using Spotright.Core.Search;
using Spotright.Services;

namespace Spotright.Launcher;

/// <summary>What the launcher shows for one query, in visible order.</summary>
public sealed record LauncherResults(
    IReadOnlyList<AppEntry> Favorites,
    IReadOnlyList<AppEntry> Suggestions,
    IReadOnlyList<AppEntry> Matches,
    IReadOnlyList<(string Title, IReadOnlyList<AppEntry> Entries)> Sections);

/// <summary>
/// Owns the indexed entries and ranks them per keystroke through the pure <see cref="LauncherOrder"/>.
/// Profiles are built once per index change, off the UI thread, never per keystroke.
/// </summary>
public sealed class AppIndex(LauncherRankingStore ranking, FavoritesStore favorites, AppSettings settings)
{
    public const int ResultLimit = 50;

    private IReadOnlyList<AppEntry> _apps = [];
    private IReadOnlyList<AppEntry> _all = CommandCatalog.All;
    private int _scanGeneration;

    public IReadOnlyList<AppEntry> All => _all;
    public bool IsLoaded { get; private set; }
    public event Action? Changed;

    /// <summary>Overlapping refreshes collapse: only the newest scan publishes.</summary>
    public async Task RefreshAsync()
    {
        var generation = ++_scanGeneration;
        var records = await AppCatalog.ScanAsync();
        // Transliterating a CJK index is ICU work; it stays off the UI thread.
        var entries = await Task.Run(() => records.Select(CommandCatalog.FromApp).ToList());
        if (generation != _scanGeneration) return;
        _apps = entries;
        _all = [.. entries, .. CommandCatalog.All];
        IsLoaded = true;
        Changed?.Invoke();
    }

    public AppEntry? Find(string id) => _all.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    public LauncherResults Results(string rawQuery)
    {
        var snapshot = ranking.TakeSnapshot();
        LauncherOrder.Signals Signals(AppEntry e) =>
            new(null, snapshot.UsageFor(e.PreferenceKey), e.RankPriority, e.Name);

        var query = new LauncherOrder.Query(rawQuery);
        if (!query.IsEmpty)
        {
            var matches = LauncherOrder.Ranked(_all, query, settings.SearchSensitivity, ResultLimit, e => e.Profile, Signals);
            return new LauncherResults([], [], matches, []);
        }

        var favoriteEntries = favorites.Keys.Select(Find).OfType<AppEntry>().ToList();
        var favoriteIds = favoriteEntries.Select(e => e.Id).ToHashSet();
        var candidates = _all.Where(e => !favoriteIds.Contains(e.Id) && e.Command != CommandId.Quit).ToList();
        var suggestions = settings.ShowSuggestions
            ? LauncherSuggestions.Select(candidates, snapshot.Now, e => new LauncherSuggestions.Traits(
                Signals(e), null, e.Command == CommandId.SearchFiles ? 1 : null))
            : [];
        var shown = favoriteIds.Concat(suggestions.Select(s => s.Id)).ToHashSet();
        var sections = new List<(string, IReadOnlyList<AppEntry>)>();
        var apps = LauncherOrder.ByUsage(_apps.Where(e => !shown.Contains(e.Id)).ToList(), Signals);
        if (apps.Count > 0) sections.Add((L.Applications, apps));
        var commands = LauncherOrder.ByUsage(CommandCatalog.All.Where(e => !shown.Contains(e.Id)).ToList(), Signals);
        if (commands.Count > 0) sections.Add((L.Commands, commands));
        return new LauncherResults(favoriteEntries, suggestions, [], sections);
    }
}
