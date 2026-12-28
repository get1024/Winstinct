using Winstinct.Core.Launcher;
using Winstinct.Core.Search;

namespace Winstinct.Core.Extensions;

/// <summary>Root presentation kind rendered by Winstinct's palette for an extension view.</summary>
public enum ExtViewKind
{
    List,
    Grid,
    Detail,
    Form,
}

/// <summary>Declarative action presented in an extension's action panel or item context menu.</summary>
public sealed record ExtAction(
    string Id,
    string Title,
    string? Glyph,
    string? Shortcut,
    bool IsDestructive = false);

/// <summary>Single selectable item inside an extension <see cref="ExtViewKind.List"/> or <see cref="ExtViewKind.Grid"/> view.</summary>
public sealed record ExtListItem(
    string Id,
    string Title,
    string? Subtitle,
    string? Accessory,
    string? Glyph,
    string? DetailMarkdown,
    IReadOnlyList<ExtAction> Actions);

/// <summary>Declarative input field rendered inside an extension <see cref="ExtViewKind.Form"/> view.</summary>
public sealed record ExtFormField(
    string Id,
    string Label,
    string Kind,
    string? DefaultValue,
    string? Placeholder,
    IReadOnlyList<string>? Options);

/// <summary>
/// Declarative UI tree returned by an out-of-process Winstinct extension and rendered natively by the palette.
/// </summary>
public sealed record ExtViewTree(
    ExtViewKind Kind,
    string? Title,
    string? Placeholder,
    IReadOnlyList<ExtListItem> Items,
    string? DetailMarkdown,
    IReadOnlyList<ExtFormField> Fields,
    IReadOnlyList<ExtAction> Actions)
{
    /// <summary>Creates an empty view tree of the specified <paramref name="kind"/>.</summary>
    public static ExtViewTree Empty(ExtViewKind kind = ExtViewKind.List, string? title = null, string? placeholder = null) =>
        new(kind, title, placeholder, [], null, [], []);

    /// <summary>
    /// Filters and ranks <see cref="Items"/> locally using Winstinct's fuzzy + transliteration search engine.
    /// </summary>
    public IReadOnlyList<ExtListItem> SearchItems(
        string query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 100)
    {
        if (limit <= 0 || Items.Count == 0) return [];
        var parsed = new LauncherOrder.Query(query ?? string.Empty);
        if (parsed.IsEmpty) return Items.Take(limit).ToList();

        return LauncherOrder.Ranked(
            Items,
            parsed,
            sensitivity,
            limit,
            BuildItemProfile,
            item => new LauncherOrder.Signals(null, LauncherUsage.Unused, 1, item.Title));
    }

    private static SearchProfile BuildItemProfile(ExtListItem item)
    {
        var keywords = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.Accessory)) keywords.Add(item.Accessory);

        var profile = EntryNaming.Profile(new EntryNaming.Sources(item.Title)
        {
            Subtitle = item.Subtitle,
            Keywords = keywords,
        });

        var directTitle = new SearchText(item.Title, transliterated: false);
        if (!directTitle.IsEmpty && !directTitle.Equals(profile.Title))
        {
            var expanded = new List<SearchText>(profile.AlternateTitles.Count + 1) { directTitle };
            expanded.AddRange(profile.AlternateTitles);
            return profile with { AlternateTitles = expanded };
        }

        return profile;
    }
}
