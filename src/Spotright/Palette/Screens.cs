using Spotright.Core.Files;
using Spotright.Core.Launcher;
using Spotright.Launcher;
using Spotright.Services;

namespace Spotright.Palette;

/// <summary>What a screen asks of the palette that hosts it.</summary>
public interface IPaletteHost
{
    /// <summary>Hides the palette; a launch leaves focus with what it opened.</summary>
    void Dismiss();
    void OpenFileSearch(string query);
    void ShowNotice(string text, bool isError = false);
    void Rerender();
}

/// <summary>One palette mode: its rows in visible order, its primary action and its Actions menu.</summary>
public interface IPaletteScreen
{
    string Placeholder { get; }
    bool IsRoot { get; }
    IReadOnlyList<Row> Rows { get; }
    /// <summary>Raised when rows change without a keystroke, such as file hits arriving.</summary>
    event Action? RowsChanged;
    void Update(string query);
    string PrimaryTitle(Row row);
    void Activate(Row row);
    IReadOnlyList<MenuItem> Actions(Row row);
    void Deactivate();
}

/// <summary>Activation and Actions menus for entries and files, shared by every screen that lists them.</summary>
public sealed class RowActions(AppCore core, IPaletteHost host)
{
    public string PrimaryTitle(Row row) => row switch
    {
        EntryRow { Entry.Kind: EntryKind.Application } => L.OpenApplication,
        EntryRow { Entry.Command: CommandId.OpenInBrowser } => L.OpenInBrowser,
        EntryRow { Entry.Command: CommandId.SearchFiles } => L.SearchFiles,
        EntryRow => L.RunCommand,
        FileRow { File.IsFolder: true } => L.OpenFolder,
        FileRow => L.OpenFile,
        MessageRow { ActionTitle: { } title } => title,
        _ => "",
    };

    public void Activate(Row row, string query)
    {
        try
        {
            switch (row)
            {
                case EntryRow entry: ActivateEntry(entry, query); break;
                case FileRow file: OpenFile(file.File); break;
                case MessageRow { Perform: { } perform }: perform(); break;
            }
        }
        catch (Exception e)
        {
            host.ShowNotice(e.Message, isError: true);
        }
    }

    private void ActivateEntry(EntryRow row, string query)
    {
        var entry = row.Entry;
        // Fallbacks and contextual rows are query-driven: nothing learns from them.
        if (row.Role is EntryRole.Result or EntryRole.Favorite)
        {
            core.Ranking.Visit(entry.PreferenceKey, row.Role == EntryRole.Result && query.Length > 0 ? query : null);
        }
        if (entry.App is { } app)
        {
            AppLauncher.Launch(app);
            host.Dismiss();
            return;
        }
        switch (entry.Command)
        {
            case CommandId.SearchFiles:
                host.OpenFileSearch(entry.Argument ?? "");
                break;
            case CommandId.OpenInBrowser:
                AppLauncher.Open(entry.Argument!);
                host.Dismiss();
                break;
            case CommandId.OpenInEverything:
                core.OpenEverything(entry.Argument ?? query);
                host.Dismiss();
                break;
            case CommandId.ReloadApplications:
                _ = core.Index.RefreshAsync();
                host.ShowNotice(L.ReloadApplications);
                break;
            case CommandId.Settings:
                core.OpenSettingsFile();
                host.Dismiss();
                break;
            case CommandId.Quit:
                core.Quit();
                break;
        }
    }

    public void OpenFile(FileSearchResult file)
    {
        AppLauncher.Open(file.Path);
        core.Everything.RecordRun(file.Path);
        host.Dismiss();
    }

    public IReadOnlyList<MenuItem> Actions(Row row, string query) => row switch
    {
        EntryRow entry => EntryActions(entry, query),
        FileRow file => FileActions(file.File),
        MessageRow { Perform: { } perform, ActionTitle: { } title } => [new MenuItem(title, "\uE768", perform)],
        _ => [],
    };

    private List<MenuItem> EntryActions(EntryRow row, string query)
    {
        var entry = row.Entry;
        var items = new List<MenuItem>
        {
            new(PrimaryTitle(row), entry.App is null ? "\uE768" : "\uE8A7", () => Activate(row, query))
            {
                Shortcut = new Chord(Windows.System.VirtualKey.Enter),
            },
        };
        if (row.Role is EntryRole.Fallback or EntryRole.Contextual) return items;
        if (entry.App is { } app)
        {
            if (app.IsExecutable)
            {
                items.Add(new MenuItem(L.RunAsAdministrator, "\uE7EF", () => Guard(() =>
                {
                    AppLauncher.LaunchAsAdministrator(app);
                    core.Ranking.Visit(entry.PreferenceKey, null);
                    host.Dismiss();
                }))
                { Shortcut = new Chord(Windows.System.VirtualKey.Enter, Control: true, Shift: true) });
                items.Add(new MenuItem(L.OpenFileLocation, "\uED43", () => Guard(() =>
                {
                    AppLauncher.Reveal(app.TargetPath!);
                    host.Dismiss();
                }))
                { Shortcut = new Chord(Windows.System.VirtualKey.Enter, Control: true) });
                items.Add(new MenuItem(L.CopyPath, "\uE8C8", () => Guard(() =>
                {
                    FileEffects.CopyText(app.TargetPath!);
                    host.ShowNotice(L.CopyPath);
                }))
                { Shortcut = new Chord(Windows.System.VirtualKey.C, Control: true, Shift: true), StartsSection = true });
            }
        }
        items.AddRange(FavoriteItems(entry.PreferenceKey, row.Role == EntryRole.Favorite));
        if (core.Ranking.HasRanking(entry.PreferenceKey))
        {
            items.Add(new MenuItem(L.ResetRanking, "\uE777", () =>
            {
                core.Ranking.Reset(entry.PreferenceKey);
                host.Rerender();
            }));
        }
        return items;
    }

    private List<MenuItem> FileActions(FileSearchResult file)
    {
        var key = "file:" + file.Path;
        var items = new List<MenuItem>
        {
            new(file.IsFolder ? L.OpenFolder : L.OpenFile, "\uE8E5", () => Guard(() => OpenFile(file)))
            {
                Shortcut = new Chord(Windows.System.VirtualKey.Enter),
            },
            new(L.ShowInExplorer, "\uED43", () => Guard(() =>
            {
                AppLauncher.Reveal(file.Path);
                host.Dismiss();
            }))
            { Shortcut = new Chord(Windows.System.VirtualKey.Enter, Control: true) },
        };
        if (!file.IsFolder)
        {
            items.Add(new MenuItem(L.OpenWith, "\uE7AC", () => Guard(() =>
            {
                AppLauncher.OpenWith(file.Path);
                host.Dismiss();
            })));
        }
        items.Add(new MenuItem(L.Properties, "\uE946", () => Guard(() => AppLauncher.ShowProperties(file.Path)))
        {
            Shortcut = new Chord(Windows.System.VirtualKey.Enter, Alt: true),
        });
        items.Add(new MenuItem(L.CopyFile, "\uE8C8", () => Guard(async () =>
        {
            await FileEffects.CopyFileAsync(file.Path, file.IsFolder);
            host.ShowNotice(L.CopyFile);
        }))
        { Shortcut = new Chord(Windows.System.VirtualKey.C, Control: true, Shift: true), StartsSection = true });
        items.Add(new MenuItem(L.CopyName, "\uE8AC", () => Guard(() =>
        {
            FileEffects.CopyText(file.Name);
            host.ShowNotice(L.CopyName);
        }))
        { Shortcut = new Chord(Windows.System.VirtualKey.C, Control: true, Alt: true) });
        items.Add(new MenuItem(L.CopyPath, "\uE71B", () => Guard(() =>
        {
            FileEffects.CopyText(file.Path);
            host.ShowNotice(L.CopyPath);
        }))
        { Shortcut = new Chord(Windows.System.VirtualKey.C, Control: true, Alt: true, Shift: true) });
        items.AddRange(FavoriteItems(key, core.Favorites.Contains(key)));
        items.Add(new MenuItem(L.MoveToRecycleBin, "\uE74D", () =>
        {
            if (FileEffects.Recycle(file.Path))
            {
                core.Files.Cancel();
                host.Rerender();
            }
            else
            {
                host.ShowNotice(L.MoveToRecycleBin, isError: true);
            }
        })
        { Shortcut = new Chord(Windows.System.VirtualKey.Delete, Control: true), IsDestructive = true, StartsSection = true });
        return items;
    }

    private IEnumerable<MenuItem> FavoriteItems(string key, bool isFavorite)
    {
        var favorite = isFavorite || core.Favorites.Contains(key);
        yield return new MenuItem(favorite ? L.RemoveFromFavorites : L.AddToFavorites, favorite ? "\uE8D9" : "\uE734", () =>
        {
            core.Favorites.Toggle(key);
            host.Rerender();
        })
        { Shortcut = new Chord(Windows.System.VirtualKey.F, Control: true, Shift: true), StartsSection = true };
        if (!favorite) yield break;
        yield return new MenuItem(L.MoveFavoriteUp, "\uE74A", () =>
        {
            core.Favorites.Move(key, -1);
            host.Rerender();
        })
        { Shortcut = new Chord(Windows.System.VirtualKey.Up, Control: true, Alt: true) };
        yield return new MenuItem(L.MoveFavoriteDown, "\uE74B", () =>
        {
            core.Favorites.Move(key, 1);
            host.Rerender();
        })
        { Shortcut = new Chord(Windows.System.VirtualKey.Down, Control: true, Alt: true) };
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { host.ShowNotice(e.Message, isError: true); }
    }

    private async void Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) { host.ShowNotice(e.Message, isError: true); }
    }
}

/// <summary>Root search: favorites, suggestions and every entry, or ranked results, files and fallbacks.</summary>
public sealed class LauncherScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    private readonly RowActions _actions = new(core, host);
    private string _query = "";
    private IReadOnlyList<FileSearchResult> _files = [];
    private string _filesQuery = "";

    public string Placeholder => L.SearchPlaceholder;
    public bool IsRoot => true;
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged;

    public void Update(string query)
    {
        _query = query;
        Rows = Build();
        RequestFiles();
    }

    public string PrimaryTitle(Row row) => _actions.PrimaryTitle(row);
    public void Activate(Row row) => _actions.Activate(row, _query);
    public IReadOnlyList<MenuItem> Actions(Row row) => _actions.Actions(row, _query);
    public void Deactivate() => core.Files.Cancel();

    /// <summary>Files join at three characters, between ranked results and the fallbacks.</summary>
    private async void RequestFiles()
    {
        var trimmed = _query.Trim();
        if (!core.Settings.FileResultsInLauncher || trimmed.Length < FileSearchQuery.LauncherMinimumLength)
        {
            _files = [];
            _filesQuery = "";
            return;
        }
        if (trimmed == _filesQuery) return;
        var outcome = await core.Files.SearchAsync(trimmed, FileSearchFilter.All, FileSearchQuery.LauncherLimit);
        if (outcome is null || _query.Trim() != trimmed) return;
        _files = outcome.Status == EverythingStatus.Ready ? outcome.Results : [];
        _filesQuery = trimmed;
        Rows = Build();
        RowsChanged?.Invoke();
    }

    private List<Row> Build()
    {
        var rows = new List<Row>();
        void Header(string title) => rows.Add(new HeaderRow(title, rows.Count == 0));

        var trimmed = _query.Trim();
        var results = core.Index.Results(trimmed);
        if (trimmed.Length == 0)
        {
            var favorites = FavoriteRows().ToList();
            if (favorites.Count > 0)
            {
                Header(L.Favorites);
                rows.AddRange(favorites);
            }
            if (results.Suggestions.Count > 0)
            {
                Header(L.Suggestions);
                rows.AddRange(results.Suggestions.Select(e => new EntryRow(e, EntryRole.Result)));
            }
            foreach (var (title, entries) in results.Sections)
            {
                Header(title);
                rows.AddRange(entries.Select(e => new EntryRow(e, EntryRole.Result)));
            }
            return rows;
        }

        var contextual = WebAddress.Detect(trimmed) is { } url ? CommandCatalog.OpenInBrowser(url) : null;
        if (contextual is not null || results.Matches.Count > 0)
        {
            Header(L.Results);
            if (contextual is not null) rows.Add(new EntryRow(contextual, EntryRole.Contextual));
            rows.AddRange(results.Matches.Select(e => new EntryRow(e, EntryRole.Result)));
        }

        var files = MatchingFileFavorites(trimmed)
            .Concat(_filesQuery == trimmed ? _files : [])
            .DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Take(FileSearchQuery.LauncherLimit)
            .ToList();
        if (files.Count > 0)
        {
            Header(L.Files);
            rows.AddRange(files.Select(f => new FileRow(f, ShowsLocation: true)));
        }

        Header(L.UseWith(trimmed));
        rows.Add(new EntryRow(CommandCatalog.SearchFilesFallback(trimmed), EntryRole.Fallback));
        if (core.EverythingInstallation is not null)
        {
            rows.Add(new EntryRow(CommandCatalog.OpenInEverythingFallback(trimmed), EntryRole.Fallback));
        }
        return rows;
    }

    /// <summary>Favorites keep their order and take the Ctrl+1…9 slots.</summary>
    private IEnumerable<Row> FavoriteRows()
    {
        var slot = 0;
        foreach (var key in core.Favorites.Keys)
        {
            var digit = ++slot <= 9 ? slot.ToString() : null;
            if (key.StartsWith("file:", StringComparison.Ordinal))
            {
                var path = key[5..];
                var isFolder = Directory.Exists(path);
                if (!isFolder && !File.Exists(path)) continue;
                yield return new FileRow(new FileSearchResult(path, isFolder, null, null), ShowsLocation: true, digit, IsFavorite: true);
            }
            else if (core.Index.Find(key) is { } entry)
            {
                yield return new EntryRow(entry, EntryRole.Favorite, digit);
            }
        }
    }

    /// <summary>Explicit file favorites answer by filename at any query length.</summary>
    private IEnumerable<FileSearchResult> MatchingFileFavorites(string query)
    {
        var terms = FileSearchQuery.Terms(query);
        foreach (var key in core.Favorites.Keys.Where(k => k.StartsWith("file:", StringComparison.Ordinal)))
        {
            var path = key[5..];
            var name = Spotright.Core.Search.SearchNormalization.Fold(Path.GetFileName(path));
            if (terms.Count > 0 && terms.All(t => name.Contains(t, StringComparison.Ordinal)))
            {
                yield return new FileSearchResult(path, Directory.Exists(path), null, null);
            }
        }
    }
}

/// <summary>Search Files: Everything's hits in a list beside a preview of the selection.</summary>
public sealed class FileSearchScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    private readonly RowActions _actions = new(core, host);
    private string _query = "";
    private bool _hasOutcome;

    public FileSearchFilter Filter { get; set; } = FileSearchFilter.All;
    public string Placeholder => L.SearchFilesPlaceholder;
    public bool IsRoot { get; init; }
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged;

    public void Update(string query)
    {
        _query = query;
        Search();
    }

    public string PrimaryTitle(Row row) => _actions.PrimaryTitle(row);
    public void Activate(Row row) => _actions.Activate(row, _query);
    public IReadOnlyList<MenuItem> Actions(Row row) => _actions.Actions(row, _query);
    public void Deactivate() => core.Files.Cancel();

    private async void Search()
    {
        var query = _query;
        var filter = Filter;
        var outcome = await core.Files.SearchAsync(query, filter, FileSearchQuery.ScreenLimit);
        if (outcome is null || query != _query || filter != Filter) return;
        _hasOutcome = true;
        Rows = Build(outcome);
        RowsChanged?.Invoke();
    }

    private List<Row> Build(FileSearchOutcome outcome)
    {
        switch (outcome.Status)
        {
            case EverythingStatus.NotRunning:
                var installed = core.EverythingInstallation;
                return installed is not null
                    ? [new MessageRow(L.EverythingNotRunning, L.StartEverything, () => core.StartEverything(installed))]
                    : [new MessageRow(L.EverythingNotRunning, L.DownloadEverything, () => AppLauncher.Open("https://www.voidtools.com/downloads/"))];
            case EverythingStatus.Indexing:
                return [new MessageRow(L.EverythingIndexing, null, null)];
            case EverythingStatus.Failed:
                return [new MessageRow(L.EverythingFailed, null, null)];
        }
        var isRecent = FileSearchQuery.Terms(outcome.Query).Count == 0;
        if (outcome.Results.Count == 0)
        {
            return [new MessageRow(isRecent ? L.TypeToSearchFiles : L.NoFilesFound, null, null)];
        }
        var rows = new List<Row> { new HeaderRow(isRecent ? L.Recent : L.Results, true) };
        rows.AddRange(outcome.Results.Select(r => new FileRow(r, ShowsLocation: false)));
        return rows;
    }

    /// <summary>The first in-flight query says nothing, so the rows it replaces never flash a message.</summary>
    public bool HasOutcome => _hasOutcome;
}
