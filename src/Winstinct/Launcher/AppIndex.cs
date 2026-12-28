using Winstinct.Core.Launcher;
using Winstinct.Core.Search;
using Winstinct.Core.Settings;
using Winstinct.Core.SystemActions;
using Winstinct.Core.WindowManagement;
using Winstinct.Services;

namespace Winstinct.Launcher;

/// <summary>What the launcher shows for one query, in visible order.</summary>
public sealed record LauncherResults(
    IReadOnlyList<AppEntry> Suggestions,
    IReadOnlyList<AppEntry> Matches,
    IReadOnlyList<(string Title, IReadOnlyList<AppEntry> Entries)> Sections);

/// <summary>
/// Owns the indexed entries (Apps, Commands, Window Commands, System Actions, Windows Settings)
/// and ranks them per keystroke through <see cref="LauncherOrder"/>, honoring user aliases and hidden entries.
/// </summary>
public sealed class AppIndex
{
    public const int ResultLimit = 50;

    private readonly LauncherRankingStore _ranking;
    private readonly FavoritesStore _favorites;
    private readonly LauncherCustomizationStore _customization;
    private WinstinctSettings _settings;

    private IReadOnlyList<AppEntry> _apps = [];
    private IReadOnlyList<AppEntry> _commands = [];
    private IReadOnlyList<AppEntry> _winSettings = [];
    private IReadOnlyList<AppEntry> _windowCommands = [];
    private IReadOnlyList<AppEntry> _systemActions = [];
    private Dictionary<string, AppEntry> _byId = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AppEntry> _all = [];
    private int _scanGeneration;

    public AppIndex(
        LauncherRankingStore ranking,
        FavoritesStore favorites,
        WinstinctSettings settings,
        LauncherCustomizationStore customization)
    {
        _ranking = ranking;
        _favorites = favorites;
        _settings = settings;
        _customization = customization;
        LoadLocalizedCatalogs();
        RebuildCore();
    }

    public IReadOnlyList<AppEntry> Applications => _apps;
    public IReadOnlyList<AppEntry> Commands => _commands;
    public IReadOnlyList<AppEntry> WindowsSettings => _winSettings;
    public IReadOnlyList<AppEntry> WindowCommands => _windowCommands;
    public IReadOnlyList<AppEntry> SystemActions => _systemActions;
    public IReadOnlyList<AppEntry> All => _all;
    public bool IsLoaded { get; private set; }
    public event Action? Changed;

    public void UpdateSettings(WinstinctSettings settings, bool rebuildLocale = false)
    {
        _settings = settings;
        if (rebuildLocale) LoadLocalizedCatalogs();
        Rebuild();
    }

    private void LoadLocalizedCatalogs()
    {
        _commands = CommandCatalog.BuildAll();
        _winSettings = WindowsSettingsCatalog.All.Select(CommandCatalog.FromWindowsSetting).ToList();
        _windowCommands = WindowCommandCatalog.All.Select(CommandCatalog.FromWindowCommand).ToList();
        _systemActions = SystemActionCatalog.All.Select(CommandCatalog.FromSystemAction).ToList();
    }

    public void InvalidateCustomization() => Rebuild();

    /// <summary>Overlapping refreshes collapse: only the newest scan publishes.</summary>
    public async Task RefreshAsync()
    {
        var generation = ++_scanGeneration;
        var records = await AppCatalog.ScanAsync();
        // Transliterating a CJK index is ICU work; it stays off the UI thread.
        var entries = await Task.Run(() => records.Select(CommandCatalog.FromApp).ToList());
        if (generation != _scanGeneration) return;
        _apps = entries;
        IsLoaded = true;
        Rebuild();
    }

    private void Rebuild()
    {
        RebuildCore();
        Changed?.Invoke();
    }

    private void RebuildCore()
    {
        var byId = new Dictionary<string, AppEntry>(_apps.Count + _commands.Count + _windowCommands.Count + _systemActions.Count + _winSettings.Count, StringComparer.OrdinalIgnoreCase);
        void Index(IReadOnlyList<AppEntry> entries)
        {
            foreach (var e in entries) byId.TryAdd(e.Id, e);
        }
        Index(_apps);
        Index(_commands);
        Index(_windowCommands);
        Index(_systemActions);
        Index(_winSettings);
        _byId = byId;
        _all = RebuildVisibleList();
    }

    private List<AppEntry> RebuildVisibleList()
    {
        var list = new List<AppEntry>(_apps.Count + _commands.Count + _windowCommands.Count + _systemActions.Count + _winSettings.Count);
        void AddVisible(IReadOnlyList<AppEntry> entries)
        {
            foreach (var e in entries)
            {
                if (!_customization.IsHidden(e.PreferenceKey)) list.Add(e);
            }
        }

        AddVisible(_apps);
        foreach (var e in _commands)
        {
            if (!_customization.IsHidden(e.PreferenceKey) && IsCommandEnabled(e.Command)) list.Add(e);
        }
        if (_settings.WindowManagement.Enabled && _settings.WindowManagement.ShowInLauncher) AddVisible(_windowCommands);
        if (_settings.SystemActions.Enabled && _settings.SystemActions.ShowInLauncher && _settings.ShowSystemActions) AddVisible(_systemActions);
        if (_settings.ShowWindowsSettings) AddVisible(_winSettings);
        return list;
    }

    private bool IsCommandEnabled(CommandId? command) => command switch
    {
        CommandId.SearchFiles => _settings.FileSearch.Enabled,
        CommandId.ClipboardHistory or CommandId.PasteSequentially => _settings.Clipboard.Enabled,
        CommandId.SearchQuicklinks or CommandId.CreateQuicklink => _settings.Quicklinks.Enabled,
        CommandId.SearchEmoji => _settings.Emoji.Enabled,
        CommandId.CalculatorHistory => _settings.Calculator.Enabled,
        CommandId.SwitchWindows or CommandId.SwitchWindowsBackwards or CommandId.WindowLayouts or CommandId.WindowRooms
            => _settings.WindowManagement.Enabled,
        CommandId.SearchMenuItems => _settings.MenuSearch.Enabled,
        CommandId.ShowNotes or CommandId.CreateNote or CommandId.SearchNotes => _settings.Notes.Enabled,
        CommandId.DefineWord => _settings.Dictionary.Enabled,
        CommandId.SearchCustomCommands or CommandId.CreateCustomCommand or CommandId.RunShellCommand or CommandId.WindowsAutomations
            => _settings.CustomCommands.Enabled,
        CommandId.QuickAI or CommandId.AIChat or CommandId.McpServers => _settings.AI.Enabled,
        CommandId.QuickActions or CommandId.FixGrammar or CommandId.RewriteText or CommandId.TranslateText or CommandId.SummarizeText
            => _settings.AI.Enabled && _settings.AI.QuickActionsEnabled,
        CommandId.MySchedule or CommandId.JoinNextMeeting or CommandId.CreateEvent => _settings.Calendar.Enabled,
        CommandId.ManageWidgets => _settings.Widgets.Enabled,
        CommandId.SearchExtensions => _settings.Extensions.Enabled,
        _ => true,
    };

    public AppEntry? Find(string id) => _byId.GetValueOrDefault(id);

    public LauncherResults Results(string rawQuery)
    {
        var snapshot = _ranking.TakeSnapshot();
        var customSnap = _customization.TakeSnapshot();
        LauncherOrder.Signals Signals(AppEntry e) =>
            new(null, snapshot.UsageFor(e.PreferenceKey), e.RankPriority, e.Name);

        var query = new LauncherOrder.Query(rawQuery);
        if (!query.IsEmpty)
        {
            SearchProfile ProfileFor(AppEntry e)
            {
                var alias = customSnap.GetAlias(e.PreferenceKey);
                if (string.IsNullOrWhiteSpace(alias)) return e.Profile;
                return EntryNaming.Profile(new EntryNaming.Sources(e.Name)
                {
                    AlternateTitles = [alias, e.Name],
                    Subtitle = e.Subtitle,
                    Keywords = e.App?.Keywords ?? [],
                });
            }

            var matches = LauncherOrder.Ranked(_all, query, _settings.SearchSensitivity, ResultLimit, ProfileFor, Signals);
            return new LauncherResults([], matches, []);
        }

        var favoriteIds = _favorites.Keys.Select(Find).OfType<AppEntry>()
            .Where(e => !customSnap.IsHidden(e.PreferenceKey))
            .Select(e => e.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = _all.Where(e =>
            !favoriteIds.Contains(e.Id)
            && e.Command != CommandId.Quit
            && e.Kind is EntryKind.Application or EntryKind.Command).ToList();
        var suggestions = _settings.ShowSuggestions
            ? LauncherSuggestions.Select(candidates, snapshot.Now, e => new LauncherSuggestions.Traits(
                Signals(e), null, e.Command == CommandId.SearchFiles ? 1 : null))
            : [];
        var shown = favoriteIds.Concat(suggestions.Select(s => s.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sections = new List<(string, IReadOnlyList<AppEntry>)>();
        var apps = LauncherOrder.ByUsage(_apps.Where(e => !shown.Contains(e.Id) && !customSnap.IsHidden(e.PreferenceKey)).ToList(), Signals);
        if (apps.Count > 0) sections.Add((L.Applications, apps));
        var commands = LauncherOrder.ByUsage(_commands.Where(e => !shown.Contains(e.Id) && !customSnap.IsHidden(e.PreferenceKey) && IsCommandEnabled(e.Command)).ToList(), Signals);
        if (commands.Count > 0) sections.Add((L.Commands, commands));
        return new LauncherResults(suggestions, [], sections);
    }
}
