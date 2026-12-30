using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.CustomCommands;
using Winstinct.Core.DeepLinks;
using Winstinct.Core.Files;
using Winstinct.Core.Launcher;
using Winstinct.Core.Quicklinks;
using Winstinct.Core.Snippets;
using Winstinct.Features.Quicklinks;
using Winstinct.Features.Snippets;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.Services.FileIndexing;
using Winstinct.UI;
using Windows.System;

namespace Winstinct.Palette;

/// <summary>What a screen asks of the palette that hosts it.</summary>
public interface IPaletteHost
{
    PaletteTheme CurrentTheme { get; }
    string Query { get; set; }

    /// <summary>Hides the palette; a launch leaves focus with what it opened.</summary>
    void Dismiss();
    void OpenFileSearch(string query);
    void OpenSettings(string? tabId = null);
    void PushScreen(IPaletteScreen screen, string query = "");
    bool PopScreen();
    void PopOrDismiss()
    {
        if (!PopScreen()) Dismiss();
    }
    void ShowNotice(string text, bool isError = false);
    void ShowStatusNotice(string glyph, string title, string? subtitle = null, bool isError = false);
    void ShowVolumeNotice(double level, bool isMuted, bool isMic);
    void Rerender();
    void FocusSearchInput(bool selectAll = false);
    void RequestCustomBodyRefresh();
}

/// <summary>One palette mode: its rows in visible order, optional custom body/banner/preview, and Actions menu.</summary>
public interface IPaletteScreen
{
    string Placeholder { get; }
    IReadOnlyList<Row> Rows { get; }
    /// <summary>Raised when rows change without a keystroke, such as file hits arriving.</summary>
    event Action? RowsChanged;
    void Update(string query);
    string PrimaryTitle(Row row);
    void Activate(Row row);
    IReadOnlyList<MenuItem> Actions(Row row);
    void Deactivate();

    // Optional rich extensions (default-implemented so simple screens stay concise).
    bool UsesSplitPane => false;
    bool ClickSelects => UsesSplitPane;
    bool ShowSearchBox => true;
    string? EmptyMessage => null;
    Control? CustomBody => null;
    Control? TopBanner => null;
    string? FilterButtonTitle => null;
    string? FilterButtonGlyph => null;
    double? FilterMenuWidth => null;
    IReadOnlyList<MenuItem>? FilterMenuItems() => null;
    int ActiveFilterIndex => 0;
    Control? BuildPreview(Row? selectedRow, PaletteTheme theme) => null;
    bool HandleKeyDown(KeyEventArgs e) => false;
    void OnThemeChanged(PaletteTheme theme) { }
    string? TabHintText => null;
    Action? TabHintAction => null;
    string? CustomPrimaryTitle => null;
    void ActivateCustomPrimary() { }
    IReadOnlyList<MenuItem>? CustomActions() => null;
}

/// <summary>Activation and Actions menus for entries and files, shared by every screen that lists them.</summary>
public sealed class RowActions(AppCore core, IPaletteHost host)
{
    public string PrimaryTitle(Row row) => row switch
    {
        EntryRow { Entry.Kind: EntryKind.Application } => L.OpenApplication,
        EntryRow { Entry.Kind: EntryKind.WindowsSetting } => L.OpenSetting,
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
        if (entry.WindowsSetting is { } winSetting)
        {
            AppLauncher.Open(winSetting.Target, winSetting.Arguments);
            host.Dismiss();
            return;
        }
        if (entry.WindowCommand is { } winCmd)
        {
            core.WindowCommandHandler?.Invoke(winCmd.Id, host);
            return;
        }
        if (entry.SystemAction is { } sysAct)
        {
            core.SystemActionHandler?.Invoke(sysAct.Id, host);
            return;
        }
        if (entry.Command is not { } command) return;
        switch (command)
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
                host.OpenSettings();
                break;
            case CommandId.Quit:
                core.Quit();
                break;
            default:
                if (core.CommandHandler is not { } handler || !handler(command, host, entry.Argument ?? ""))
                {
                    host.ShowNotice(entry.Name);
                }
                break;
        }
    }

    public void OpenFile(FileSearchResult file)
    {
        AppLauncher.Open(file.Path);
        core.Files.RecordRun(file.Path);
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
                Shortcut = new Chord(VirtualKey.Enter),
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
                { Shortcut = new Chord(VirtualKey.Enter, Control: true, Shift: true) });
                items.Add(new MenuItem(L.OpenFileLocation, "\uED43", () => Guard(() =>
                {
                    AppLauncher.Reveal(app.TargetPath!);
                    host.Dismiss();
                }))
                { Shortcut = new Chord(VirtualKey.Enter, Control: true) });
                items.Add(new MenuItem(L.CopyPath, "\uE8C8", () => Guard(() =>
                {
                    FileEffects.CopyText(app.TargetPath!);
                    host.ShowNotice(L.CopyPath);
                }))
                { Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true), StartsSection = true });
            }
            if (core.UninstallAppHandler is { } uninstallHandler)
            {
                items.Add(new MenuItem(L.UninstallApplication, "\uE74D", () => uninstallHandler(entry, host))
                { IsDestructive = true, StartsSection = true });
            }
        }
        if (BuildDeeplinkForEntry(entry) is { } deeplink)
        {
            items.Add(new MenuItem(L.CopyDeeplink, "\uE71B", () => Guard(() =>
            {
                FileEffects.CopyText(deeplink);
                host.ShowNotice(L.CopyDeeplink);
            }))
            { Shortcut = new Chord(VirtualKey.L, Control: true, Alt: true) });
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

    private static string? BuildDeeplinkForEntry(AppEntry entry)
    {
        if (entry.WindowCommand is { } wc) return DeepLinkParser.Build(DeepLinkTargetKind.WindowCommand, wc.Slug);
        if (entry.SystemAction is { } sa) return DeepLinkParser.Build(DeepLinkTargetKind.SystemAction, sa.Slug);
        if (entry.Command is { } cmd) return DeepLinkParser.Build(DeepLinkTargetKind.Command, cmd.ToString());
        return null;
    }

    private List<MenuItem> FileActions(FileSearchResult file)
    {
        var key = "file:" + file.Path;
        var items = new List<MenuItem>
        {
            new(file.IsFolder ? L.OpenFolder : L.OpenFile, "\uE8E5", () => Guard(() => OpenFile(file)))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new(L.ShowInExplorer, "\uED43", () => Guard(() =>
            {
                AppLauncher.Reveal(file.Path);
                host.Dismiss();
            }))
            { Shortcut = new Chord(VirtualKey.Enter, Control: true) },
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
            Shortcut = new Chord(VirtualKey.Enter, Alt: true),
        });
        items.Add(new MenuItem(L.CopyFile, "\uE8C8", () => Guard(async () =>
        {
            await FileEffects.CopyFileAsync(file.Path, file.IsFolder);
            host.ShowNotice(L.CopyFile);
        }))
        { Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true), StartsSection = true });
        items.Add(new MenuItem(L.CopyName, "\uE8AC", () => Guard(() =>
        {
            FileEffects.CopyText(file.Name);
            host.ShowNotice(L.CopyName);
        }))
        { Shortcut = new Chord(VirtualKey.C, Control: true, Alt: true) });
        items.Add(new MenuItem(L.CopyPath, "\uE71B", () => Guard(() =>
        {
            FileEffects.CopyText(file.Path);
            host.ShowNotice(L.CopyPath);
        }))
        { Shortcut = new Chord(VirtualKey.C, Control: true, Alt: true, Shift: true) });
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
        { Shortcut = new Chord(VirtualKey.Delete, Control: true), IsDestructive = true, StartsSection = true });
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
        { Shortcut = new Chord(VirtualKey.F, Control: true, Shift: true), StartsSection = true };
        if (!favorite) yield break;
        yield return new MenuItem(L.MoveFavoriteUp, "\uE74A", () =>
        {
            core.Favorites.Move(key, -1);
            host.Rerender();
        })
        { Shortcut = new Chord(VirtualKey.Up, Control: true, Alt: true) };
        yield return new MenuItem(L.MoveFavoriteDown, "\uE74B", () =>
        {
            core.Favorites.Move(key, 1);
            host.Rerender();
        })
        { Shortcut = new Chord(VirtualKey.Down, Control: true, Alt: true) };
    }

    private void Guard(Action action) => host.Guard(action);

    private async void Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) { host.ShowNotice(e.Message, isError: true); }
    }
}

/// <summary>Root search: favorites, suggestions, apps, commands, Windows settings, live inline banner, files and fallbacks.</summary>
public sealed class LauncherScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    private readonly RowActions _actions = new(core, host);
    private string _query = "";
    private IReadOnlyList<FileSearchResult> _files = [];
    private string _filesQuery = "";
    private Control? _topBanner;

    private sealed record QuicklinkHit(QuicklinkEntry Entry, string? InlineArg);
    private sealed record SnippetHit(SnippetEntry Entry);
    private sealed record CustomCommandHit(CustomCommandEntry Entry);

    public string Placeholder => L.SearchPlaceholder;
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public Control? TopBanner => _topBanner;
    public event Action? RowsChanged;

    public void Update(string query)
    {
        _query = query;
        _topBanner = BuildTopBanner(query.Trim(), host.CurrentTheme);
        Rows = Build();
        RequestFiles();
    }

    public void OnThemeChanged(PaletteTheme theme) =>
        _topBanner = BuildTopBanner(_query.Trim(), theme);

    private Control? BuildTopBanner(string trimmed, PaletteTheme theme) =>
        trimmed.Length > 0
            ? (core.Settings.Calculator.Enabled && core.Settings.ShowCalculatorInLauncher
                ? core.InlineBannerProvider?.Invoke(trimmed, theme, host)
                : null)
            : (core.Settings.Widgets.Enabled && core.Settings.Widgets.ShowInRoot
                ? core.RootWidgetRowProvider?.Invoke(theme, host)
                : null);

    public string PrimaryTitle(Row row)
    {
        if (row is CustomRow { Tag: QuicklinkHit }) return L.OpenQuicklink;
        if (row is CustomRow { Tag: CustomCommandHit }) return L.RunCommand;
        if (row is CustomRow { Tag: SnippetHit }) return core.Settings.Snippets.DefaultAction == Core.Settings.SnippetDefaultAction.Paste ? L.Paste : L.Copy;
        if (row is EntryRow { Role: EntryRole.Fallback } && _topBanner is not null) return L.Copy;
        return _actions.PrimaryTitle(row);
    }

    public void Activate(Row row)
    {
        if (row is CustomRow { Tag: QuicklinkHit hit })
        {
            QuicklinksFeature.ExecuteQuicklink(core, host, hit.Entry, hit.InlineArg);
            return;
        }
        if (row is CustomRow { Tag: CustomCommandHit cmdHit })
        {
            core.RunCustomCommandById?.Invoke(cmdHit.Entry.Id, host);
            return;
        }
        if (row is CustomRow { Tag: SnippetHit snippetHit })
        {
            var all = core.Snippets.LoadAll();
            var ctx = SnippetTemplateHelper.BuildContext(core, all);
            var expanded = TemplateEngine.Expand(snippetHit.Entry.Content, ctx);
            if (expanded.UnresolvedArguments.Count > 0)
            {
                host.PushScreen(SnippetsFeature.CreateSearchScreen(core, host), snippetHit.Entry.Name);
                return;
            }
            SnippetTemplateHelper.ExecuteExpanded(core, host, expanded,
                paste: core.Settings.Snippets.DefaultAction == Core.Settings.SnippetDefaultAction.Paste);
            return;
        }
        if (row is EntryRow { Role: EntryRole.Fallback } && _topBanner is not null
            && core.InlineBannerActivator?.Invoke(_query.Trim(), host) == true)
        {
            return;
        }
        _actions.Activate(row, _query);
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        if (row is CustomRow { Tag: QuicklinkHit hit })
        {
            return
            [
                new(L.OpenQuicklink, "\uE71B", () => QuicklinksFeature.ExecuteQuicklink(core, host, hit.Entry, hit.InlineArg))
                { Shortcut = new Chord(VirtualKey.Enter) },
                new(L.Edit, "\uE70F", () => host.PushScreen(QuicklinksFeature.CreateEditorScreen(core, host, hit.Entry)))
                { Shortcut = new Chord(VirtualKey.E, Control: true) },
                new(L.Copy, "\uE8C8", () => { FileEffects.CopyText(hit.Entry.Link); host.ShowNotice(L.Copied); })
                { Shortcut = new Chord(VirtualKey.C, Control: true) },
            ];
        }
        if (row is CustomRow { Tag: SnippetHit snippetHit })
        {
            return
            [
                new(L.Paste, "\uE77F", () => Activate(row)) { Shortcut = new Chord(VirtualKey.Enter) },
                new(L.Edit, "\uE70F", () => host.PushScreen(SnippetsFeature.CreateEditorScreen(core, host, snippetHit.Entry)))
                { Shortcut = new Chord(VirtualKey.E, Control: true) },
            ];
        }
        return _actions.Actions(row, _query);
    }
    public void Deactivate() => core.Files.Cancel();

    /// <summary>Files join at three characters, between ranked results and the fallbacks.</summary>
    private async void RequestFiles()
    {
        var trimmed = _query.Trim();
        if (!core.Settings.FileResultsInLauncher || !core.Settings.FileSearch.Enabled || trimmed.Length < FileSearchQuery.LauncherMinimumLength)
        {
            _files = [];
            _filesQuery = "";
            return;
        }
        if (trimmed == _filesQuery) return;
        var outcome = await core.Files.SearchAsync(trimmed, FileSearchFilter.All, FileSearchQuery.LauncherLimit);
        if (outcome is null || _query.Trim() != trimmed) return;
        _files = outcome.Status.CanServeResults ? outcome.Results : [];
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
        var quicklinkRows = MatchingQuicklinkRows(trimmed);
        var customCmdRows = MatchingCustomCommandRows(trimmed);
        var snippetRows = MatchingSnippetRows(trimmed);

        if (contextual is not null || results.Matches.Count > 0 || quicklinkRows.Count > 0 || customCmdRows.Count > 0 || snippetRows.Count > 0)
        {
            Header(L.Results);
            if (contextual is not null) rows.Add(new EntryRow(contextual, EntryRole.Contextual));
            rows.AddRange(results.Matches.Select(e => new EntryRow(e, EntryRole.Result)));
            rows.AddRange(quicklinkRows);
            rows.AddRange(customCmdRows);
            rows.AddRange(snippetRows);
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
        if (core.Settings.AI.Enabled)
        {
            rows.Add(new EntryRow(CommandCatalog.QuickAIFallback(trimmed), EntryRole.Fallback));
        }
        rows.Add(new EntryRow(CommandCatalog.SearchFilesFallback(trimmed), EntryRole.Fallback));
        if (core.Settings.FileSearch.Backend != FileSearchBackend.Native
            && (core.FileIndexStatus.Engine == FileIndexEngineKind.Everything || core.EverythingInstallation is not null))
        {
            rows.Add(new EntryRow(CommandCatalog.OpenInEverythingFallback(trimmed), EntryRole.Fallback));
        }
        if (core.Settings.Dictionary.Enabled && core.Settings.Dictionary.ShowFallback
            && trimmed.Length >= 2 && trimmed.Length <= 40 && !trimmed.Contains(' ') && trimmed.Any(char.IsLetter))
        {
            rows.Add(new EntryRow(CommandCatalog.DefineWordFallback(trimmed), EntryRole.Fallback));
        }
        if (core.Settings.CustomCommands.Enabled && core.Settings.CustomCommands.ShowShellFallback)
        {
            rows.Add(new EntryRow(CommandCatalog.RunShellFallback(trimmed), EntryRole.Fallback));
        }
        if (core.Settings.Quicklinks.Enabled)
        {
            foreach (var fallbackId in core.Settings.FallbackCommandIds)
            {
                if (core.Quicklinks.Find(fallbackId) is { IsEnabled: true } fallbackLink)
                {
                    rows.Add(BuildQuicklinkRow("fallback-ql-" + fallbackLink.Id, fallbackLink, trimmed, trimmed));
                }
            }
        }
        return rows;
    }

    private static CustomRow BuildQuicklinkRow(string id, QuicklinkEntry entry, string subtitle, string? inlineArg) =>
        new(
            Id: id,
            Title: entry.Name,
            Subtitle: subtitle,
            Trailing: L.Quicklink,
            Glyph: QuicklinksFeature.ResolveGlyph(entry),
            Tint: QuicklinksFeature.ResolveTint(entry),
            Tag: new QuicklinkHit(entry, inlineArg));

    private List<Row> MatchingQuicklinkRows(string trimmed)
    {
        if (!core.Settings.Quicklinks.Enabled || !core.Settings.ShowQuicklinksInLauncher || !core.Quicklinks.IsAvailable)
            return [];

        var list = new List<Row>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Support "<keyword> <arg>" inline quicklink activation (e.g., "g avalonia liquid glass").
        var spaceIdx = trimmed.IndexOf(' ');
        if (spaceIdx > 0)
        {
            var kw = trimmed[..spaceIdx];
            var rest = trimmed[(spaceIdx + 1)..].Trim();
            if (rest.Length > 0 && core.Quicklinks.FindByKeyword(kw) is { } kwEntry && seen.Add(kwEntry.Id))
            {
                list.Add(BuildQuicklinkRow("ql-kw-" + kwEntry.Id, kwEntry, rest, rest));
            }
        }

        foreach (var entry in core.Quicklinks.Search(trimmed, core.Settings.SearchSensitivity, limit: 4))
        {
            if (!entry.IsEnabled || !seen.Add(entry.Id)) continue;
            list.Add(BuildQuicklinkRow("ql-" + entry.Id, entry, entry.Link, null));
        }
        return list;
    }

    private List<Row> MatchingCustomCommandRows(string trimmed)
    {
        if (!core.Settings.CustomCommands.Enabled || !core.Settings.CustomCommands.ShowInLauncher || !core.CustomCommands.IsAvailable)
            return [];

        var list = new List<Row>();
        foreach (var entry in core.CustomCommands.Search(trimmed, core.Settings.SearchSensitivity, limit: 3))
        {
            if (!entry.IsEnabled) continue;
            list.Add(new CustomRow(
                Id: "ccmd-" + entry.Id,
                Title: entry.Name,
                Subtitle: entry.Command,
                Trailing: L.CustomCommand,
                Glyph: string.IsNullOrWhiteSpace(entry.IconGlyph) ? "\uE756" : entry.IconGlyph,
                Tint: IconTint.Orange,
                Tag: new CustomCommandHit(entry)));
        }
        return list;
    }

    private List<Row> MatchingSnippetRows(string trimmed)
    {
        if (!core.Settings.ShowSnippetsInLauncher || trimmed.Length < 2) return [];
        var list = new List<Row>();
        foreach (var entry in core.Snippets.Search(trimmed, includeDisabled: false, sensitivity: core.Settings.SearchSensitivity, limit: 3))
        {
            list.Add(new CustomRow(
                Id: "snip-" + entry.Id,
                Title: entry.Name,
                Subtitle: string.IsNullOrWhiteSpace(entry.Keyword) ? entry.Content.Replace('\n', ' ') : entry.Keyword,
                Trailing: L.Snippet,
                Glyph: "\uE8C1",
                Tint: IconTint.Purple,
                Tag: new SnippetHit(entry)));
        }
        return list;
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
            else if (core.Index.Find(key) is { } entry && !core.Customization.IsHidden(entry.PreferenceKey))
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
            var name = Winstinct.Core.Search.SearchNormalization.Fold(Path.GetFileName(path));
            if (terms.Count > 0 && terms.All(t => name.Contains(t, StringComparison.Ordinal)))
            {
                yield return new FileSearchResult(path, Directory.Exists(path), null, null);
            }
        }
    }
}

/// <summary>Search Files: hybrid native/Everything file hits in a split list beside a live preview.</summary>
public sealed class FileSearchScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    private static bool _upgradeBannerDismissed;

    private readonly RowActions _actions = new(core, host);
    private string _query = "";
    private bool _hasOutcome;
    private bool _subscribed;
    private bool _upgradingService;
    private long _lastLiveRefreshTick;
    private FileIndexStatus _lastStatus = core.FileIndexStatus;
    private Control? _topBanner;

    public FileSearchFilter Filter { get; set; } = FileSearchFilter.All;
    public string Placeholder => L.SearchFilesPlaceholder;
    public bool UsesSplitPane => true;
    public string? EmptyMessage => L.NoFilesFound;
    public Control? TopBanner => _topBanner;
    public string? FilterButtonTitle => FilterTitle(Filter);
    public string? FilterButtonGlyph => FilterGlyph(Filter);
    public double? FilterMenuWidth => PaletteTheme.Size.FileSearchFilterMenuWidth;
    public int ActiveFilterIndex => (int)Filter;
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged;

    public IReadOnlyList<MenuItem> FilterMenuItems() =>
        Enum.GetValues<FileSearchFilter>().Select(filter => new MenuItem(FilterTitle(filter), FilterGlyph(filter), () =>
        {
            Filter = filter;
            Update(_query);
            host.Rerender();
        })).ToList();

    public static string FilterTitle(FileSearchFilter filter) => filter switch
    {
        FileSearchFilter.Folders => L.FilterFolders,
        FileSearchFilter.Documents => L.FilterDocuments,
        FileSearchFilter.Images => L.FilterImages,
        FileSearchFilter.Audio => L.FilterAudio,
        FileSearchFilter.Videos => L.FilterVideos,
        FileSearchFilter.Archives => L.FilterArchives,
        _ => L.FilterAll,
    };

    private static string FilterGlyph(FileSearchFilter filter) => filter switch
    {
        FileSearchFilter.Folders => "\uE8B7",
        FileSearchFilter.Documents => "\uE8A5",
        FileSearchFilter.Images => "\uEB9F",
        FileSearchFilter.Audio => "\uE8D6",
        FileSearchFilter.Videos => "\uE714",
        FileSearchFilter.Archives => "\uE7B8",
        _ => "\uE8FD",
    };

    public void Update(string query)
    {
        EnsureSubscribed();
        _query = query;
        _topBanner = BuildTopBanner(host.CurrentTheme);
        Search();
    }

    public void OnThemeChanged(PaletteTheme theme) => _topBanner = BuildTopBanner(theme);

    public string PrimaryTitle(Row row) => _actions.PrimaryTitle(row);
    public void Activate(Row row) => _actions.Activate(row, _query);
    public IReadOnlyList<MenuItem> Actions(Row row) => _actions.Actions(row, _query);

    public void Deactivate()
    {
        core.Files.Cancel();
        if (_subscribed)
        {
            core.FileIndexStatusChanged -= OnIndexStatusChanged;
            _subscribed = false;
        }
    }

    private void EnsureSubscribed()
    {
        if (_subscribed) return;
        core.FileIndexStatusChanged += OnIndexStatusChanged;
        _subscribed = true;
    }

    private void OnIndexStatusChanged(FileIndexStatus nextStatus)
    {
        var previous = _lastStatus;
        _lastStatus = nextStatus;

        var now = Environment.TickCount64;
        var stateTransition = previous.State != nextStatus.State || previous.Engine != nextStatus.Engine;
        if (!stateTransition && now - _lastLiveRefreshTick < 500)
        {
            return;
        }
        _lastLiveRefreshTick = now;

        Dispatcher.UIThread.Post(() =>
        {
            if (!_subscribed) return;
            _topBanner = BuildTopBanner(host.CurrentTheme);
            Search();
        });
    }

    private async void Search()
    {
        var query = _query;
        var filter = Filter;
        var outcome = await core.Files.SearchAsync(query, filter, FileSearchQuery.ScreenLimit);
        if (outcome is null || query != _query || filter != Filter) return;
        _hasOutcome = true;
        _lastStatus = outcome.Status;
        _topBanner = BuildTopBanner(host.CurrentTheme);
        Rows = Build(outcome);
        RowsChanged?.Invoke();
    }

    private List<Row> Build(FileSearchOutcome outcome)
    {
        var status = outcome.Status;
        if (!status.CanServeResults)
        {
            if (status.Engine == FileIndexEngineKind.Everything)
            {
                var installed = core.EverythingInstallation;
                return installed is not null
                    ?
                    [
                        new MessageRow(L.EverythingNotRunning, L.StartEverything, () => core.StartEverything(installed)),
                        new MessageRow(L.OpenFileSearchSettings, L.OpenFileSearchSettings, () => host.OpenSettings("file-search")),
                    ]
                    :
                    [
                        new MessageRow(L.EverythingNotRunning, L.DownloadEverything, () => AppLauncher.Open("https://www.voidtools.com/downloads/")),
                        new MessageRow(L.OpenFileSearchSettings, L.OpenFileSearchSettings, () => host.OpenSettings("file-search")),
                    ];
            }

            return [new MessageRow(status.Message ?? L.FileSearchUnavailable, L.RebuildIndex, () => _ = core.RebuildFileIndexAsync())];
        }

        var isRecent = FileSearchQuery.Terms(outcome.Query).Count == 0;
        if (outcome.Results.Count == 0)
        {
            if (status.State == FileIndexState.Indexing)
            {
                return [new MessageRow(L.FileIndexingInProgress(status.IndexedCount), null, null)];
            }
            return [new MessageRow(isRecent ? L.TypeToSearchFiles : L.NoFilesFound, null, null)];
        }

        var rows = new List<Row> { new HeaderRow(isRecent ? L.Recent : L.Results, true) };
        rows.AddRange(outcome.Results.Select(r => new FileRow(r, ShowsLocation: false)));
        return rows;
    }

    private Control? BuildTopBanner(PaletteTheme theme)
    {
        var status = _lastStatus;

        if (status.State == FileIndexState.Indexing)
        {
            var indexingRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            indexingRow.Children.Add(new TextBlock
            {
                Text = "\uE895",
                FontFamily = PaletteTheme.GlyphFont,
                FontSize = 11.5,
                Foreground = theme.Accent,
                VerticalAlignment = VerticalAlignment.Center,
            });
            indexingRow.Children.Add(new TextBlock
            {
                Text = L.FileIndexingInProgress(status.IndexedCount),
                FontSize = 11.5,
                Foreground = theme.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });

            return new Border
            {
                Background = theme.CardFill,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(PaletteTheme.Radius.Row),
                Padding = new Thickness(9, 6),
                Child = indexingRow,
            };
        }

        if (status.Engine == FileIndexEngineKind.UserSpace
            && !status.IsServiceInstalled
            && !_upgradeBannerDismissed
            && core.Settings.FileSearch.Backend != FileSearchBackend.Everything)
        {
            var grid = new Grid { ColumnSpacing = 6 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = L.UpgradeNtfsBannerTitle,
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            textStack.Children.Add(new TextBlock
            {
                Text = L.UpgradeNtfsBannerSubtitle,
                FontSize = 10.5,
                Foreground = theme.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            grid.Children.Add(textStack);

            var enableBtn = new Button
            {
                Content = L.UpgradeNtfsAction,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Height = 24,
                MinHeight = 24,
                Padding = new Thickness(9, 0),
                CornerRadius = new CornerRadius(12),
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = !_upgradingService,
            };
            enableBtn.Classes.Add("glass-accent");
            enableBtn.Click += async (_, _) =>
            {
                if (_upgradingService) return;
                _upgradingService = true;
                enableBtn.IsEnabled = false;
                try
                {
                    var result = await core.EnableNtfsServiceAsync();
                    Dispatcher.UIThread.Post(() =>
                    {
                        var isErr = result.Outcome is ServiceOperationOutcome.Failed or ServiceOperationOutcome.BinaryNotFound;
                        if (!string.IsNullOrWhiteSpace(result.Message))
                        {
                            host.ShowNotice(result.Message, isError: isErr);
                        }
                        _lastStatus = core.FileIndexStatus;
                        _topBanner = BuildTopBanner(host.CurrentTheme);
                        Search();
                    });
                }
                finally
                {
                    _upgradingService = false;
                }
            };
            Grid.SetColumn(enableBtn, 1);
            grid.Children.Add(enableBtn);

            var dismissBtn = new Button
            {
                Content = "×",
                FontSize = 11,
                Width = 20,
                Height = 20,
                MinHeight = 20,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(10),
                Foreground = theme.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            dismissBtn.Classes.Add("bar-button");
            dismissBtn.Click += (_, _) =>
            {
                _upgradeBannerDismissed = true;
                _topBanner = null;
                host.RequestCustomBodyRefresh();
            };
            Grid.SetColumn(dismissBtn, 2);
            grid.Children.Add(dismissBtn);

            return new Border
            {
                Background = theme.CardFill,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(PaletteTheme.Radius.Row),
                Padding = new Thickness(9, 6),
                Child = grid,
            };
        }

        return null;
    }

    /// <summary>The first in-flight query says nothing, so the rows it replaces never flash a message.</summary>
    public bool HasOutcome => _hasOutcome;
}
