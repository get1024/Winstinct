using Spotright.Core.Launcher;
using Spotright.Core.Search;
using Spotright.Services;

namespace Spotright.Launcher;

/// <summary>The only thing that says what an entry is; sections, priority and labels follow from it.</summary>
public enum EntryKind { Application, Command }

public enum CommandId { SearchFiles, ReloadApplications, Settings, Quit, OpenInBrowser, OpenInEverything }

/// <summary>One launcher row's subject: an installed app or a built-in command.</summary>
public sealed class AppEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Subtitle { get; init; }
    public required EntryKind Kind { get; init; }
    public AppRecord? App { get; init; }
    public CommandId? Command { get; init; }
    /// <summary>A command's Segoe Fluent glyph and its tile tint.</summary>
    public string? Glyph { get; init; }
    public IconTint Tint { get; init; }
    /// <summary>A contextual row's payload, such as the URL Open in Browser opens.</summary>
    public string? Argument { get; init; }
    public SearchProfile Profile { get; init; } = SearchProfile.Unnamed;

    /// <summary>Favorites, ranking and aliases key on this.</summary>
    public string PreferenceKey => Id;

    /// <summary>Apps win the ties: a first-party app is never shadowed by a command named after it.</summary>
    public int RankPriority => Kind == EntryKind.Application ? 4 : 3;

    public string KindLabel => Kind == EntryKind.Application ? L.Application : L.Command;
}

/// <summary>The thirteen tile tints of Tinycast's icon pack; values live in <see cref="UI.Theme"/>.</summary>
public enum IconTint { Red, Orange, Yellow, Green, Mint, Teal, Cyan, Blue, Indigo, Purple, Pink, Brown, Gray }

/// <summary>Built-in commands. Contextual and fallback rows are built per keystroke, never indexed.</summary>
public static class CommandCatalog
{
    public static IReadOnlyList<AppEntry> All { get; } =
    [
        Make(CommandId.SearchFiles, L.SearchFiles, "\uE721", IconTint.Blue, ["Search Files", "Everything", "find"]),
        Make(CommandId.ReloadApplications, L.ReloadApplications, "\uE72C", IconTint.Gray, ["Reload Applications"]),
        Make(CommandId.Settings, L.SpotrightSettings, "\uE713", IconTint.Gray, ["Spotright Settings", "preferences"]),
        Make(CommandId.Quit, L.QuitSpotright, "\uE7E8", IconTint.Red, ["Quit Spotright", "exit"]),
    ];

    /// <summary>A built-in command keeps its English source as an alternate title, so it is found in every language.</summary>
    private static AppEntry Make(CommandId id, string name, string glyph, IconTint tint, string[] english) => new()
    {
        Id = "command:" + id,
        Name = name,
        Kind = EntryKind.Command,
        Command = id,
        Glyph = glyph,
        Tint = tint,
        Profile = EntryNaming.Profile(new EntryNaming.Sources(name) { AlternateTitles = english }),
    };

    public static AppEntry OpenInBrowser(Uri url) => new()
    {
        Id = "contextual:browser",
        Name = L.OpenInBrowser,
        Subtitle = url.ToString(),
        Kind = EntryKind.Command,
        Command = CommandId.OpenInBrowser,
        Glyph = "\uE774",
        Tint = IconTint.Blue,
        Argument = url.ToString(),
    };

    public static AppEntry SearchFilesFallback(string query) => new()
    {
        Id = "fallback:searchFiles",
        Name = L.SearchFiles,
        Kind = EntryKind.Command,
        Command = CommandId.SearchFiles,
        Glyph = "\uE721",
        Tint = IconTint.Blue,
        Argument = query,
    };

    public static AppEntry OpenInEverythingFallback(string query) => new()
    {
        Id = "fallback:everything",
        Name = L.OpenInEverything,
        Kind = EntryKind.Command,
        Command = CommandId.OpenInEverything,
        Glyph = "\uE8B7",
        Tint = IconTint.Orange,
        Argument = query,
    };

    public static AppEntry FromApp(AppRecord app) => new()
    {
        Id = app.Id,
        Name = app.Name,
        Kind = EntryKind.Application,
        App = app,
        Profile = EntryNaming.Profile(new EntryNaming.Sources(app.Name)
        {
            AlternateTitles = app.AlternateTitles,
            Keywords = app.Keywords,
        }),
    };
}
