using System.Text;
using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.MenuSearch;

/// <summary>
/// Pure engine for flattening hierarchical application menu trees, deduplicating items,
/// enforcing excluded-app rules, and ranking fuzzy menu searches via <see cref="LauncherOrder.Ranked"/>.
/// </summary>
public static class MenuSearchEngine
{
    private const int MaxMenuDepth = 16;

    /// <summary>Default process names excluded from menu bar inspection (Spotright itself and sensitive password vaults).</summary>
    public static readonly IReadOnlyList<string> DefaultExcludedApps =
    [
        "Spotright",
        "KeePass",
        "KeePassXC",
        "1Password",
        "Bitwarden",
    ];

    /// <summary>
    /// Flattens a hierarchical <see cref="MenuTreeNode"/> forest into deduplicated leaf <see cref="MenuItemRecord"/>s.
    /// Separators and empty titles are skipped; Win32 <c>&amp;</c> mnemonics and embedded <c>\t</c> shortcuts are normalized.
    /// </summary>
    public static IReadOnlyList<MenuItemRecord> Flatten(
        IEnumerable<MenuTreeNode> roots,
        bool includeDisabled = false)
    {
        ArgumentNullException.ThrowIfNull(roots);

        var rawItems = new List<MenuItemRecord>();
        var visited = new HashSet<MenuTreeNode>(ReferenceEqualityComparer.Instance);
        var pathBuffer = new List<string>(8);

        foreach (var root in roots)
        {
            if (root is null) continue;
            Walk(root, pathBuffer, visited, rawItems, depth: 0, parentEnabled: true, includeDisabled);
        }

        return Deduplicate(rawItems);
    }

    /// <summary>
    /// Deduplicates menu records with the same case-insensitive full breadcrumb path,
    /// preferring an enabled item over a disabled one and an item carrying a shortcut over one without.
    /// </summary>
    public static IReadOnlyList<MenuItemRecord> Deduplicate(IEnumerable<MenuItemRecord> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var order = new List<string>();
        var winners = new Dictionary<string, MenuItemRecord>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Title)) continue;

            var key = NormalizeDedupeKey(item);
            if (!winners.TryGetValue(key, out var existing))
            {
                order.Add(key);
                winners[key] = item;
                continue;
            }

            if (ShouldReplace(existing, item))
            {
                winners[key] = item;
            }
        }

        var result = new List<MenuItemRecord>(order.Count);
        foreach (var key in order)
        {
            result.Add(winners[key]);
        }
        return result;
    }

    /// <summary>
    /// Returns true if <paramref name="processNameOrPath"/> matches any entry in <paramref name="excludedApps"/>
    /// (defaults to <see cref="DefaultExcludedApps"/> when <see langword="null"/>).
    /// Handles full executable paths, <c>.exe</c> extensions, and case differences.
    /// </summary>
    public static bool IsAppExcluded(string? processNameOrPath, IEnumerable<string>? excludedApps = null)
    {
        var normalizedTarget = NormalizeAppName(processNameOrPath);
        if (normalizedTarget.Length == 0) return false;

        var list = excludedApps ?? DefaultExcludedApps;
        foreach (var candidate in list)
        {
            var normalizedCandidate = NormalizeAppName(candidate);
            if (normalizedCandidate.Length > 0
                && string.Equals(normalizedTarget, normalizedCandidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Searches flattened menu items using <see cref="LauncherOrder.Ranked"/>, matching both leaf titles
    /// and breadcrumb paths (for example, <c>"export pdf"</c>, <c>"file pdf"</c>, or <c>"pdf"</c>).
    /// </summary>
    public static IReadOnlyList<MenuItemRecord> Search(
        IReadOnlyList<MenuItemRecord> items,
        string? query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 50,
        bool includeDisabled = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (limit <= 0) return [];

        var eligible = includeDisabled
            ? items
            : items.Where(i => i.IsEnabled).ToList();

        var parsed = new LauncherOrder.Query(query ?? string.Empty);
        if (parsed.IsEmpty)
        {
            return eligible.Take(limit).ToList();
        }

        return LauncherOrder.Ranked(
            eligible,
            parsed,
            sensitivity,
            limit,
            BuildSearchProfile,
            item => new LauncherOrder.Signals(
                Alias: null,
                Usage: LauncherUsage.Unused,
                Priority: item.IsEnabled ? 1 : 0,
                Title: item.Title));
    }

    /// <summary>Convenience overload that flattens <paramref name="roots"/> and searches them directly.</summary>
    public static IReadOnlyList<MenuItemRecord> Search(
        IEnumerable<MenuTreeNode> roots,
        string? query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 50,
        bool includeDisabled = false) =>
        Search(Flatten(roots, includeDisabled), query, sensitivity, limit, includeDisabled);

    /// <summary>Builds a <see cref="SearchProfile"/> indexing both leaf title and full breadcrumb path.</summary>
    public static SearchProfile BuildSearchProfile(MenuItemRecord item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var fullSpacePath = string.Join(' ', FullSegmentsOf(item));
        var parentSpacePath = item.Path.Count > 1
            ? string.Join(' ', ParentSegmentsOf(item))
            : null;

        var alternates = new List<string>();
        if (!string.Equals(fullSpacePath, item.Title, StringComparison.OrdinalIgnoreCase))
        {
            alternates.Add(fullSpacePath);
        }

        var keywords = new List<string> { fullSpacePath, item.FullPath };
        if (!string.IsNullOrWhiteSpace(parentSpacePath))
        {
            keywords.Add(parentSpacePath);
        }
        if (!string.IsNullOrWhiteSpace(item.Shortcut))
        {
            keywords.Add(item.Shortcut.Trim());
        }

        // Preserve direct non-transliterated title for CJK menu matching alongside Pinyin.
        var profile = EntryNaming.Profile(new EntryNaming.Sources(item.Title)
        {
            AlternateTitles = alternates,
            Subtitle = string.Equals(fullSpacePath, item.Title, StringComparison.OrdinalIgnoreCase) ? null : fullSpacePath,
            Keywords = keywords,
        });

        if (!SearchNormalization.IsPlainAscii(item.Title))
        {
            var directTitle = new SearchText(item.Title, transliterated: false);
            if (!directTitle.IsEmpty && !profile.AlternateTitles.Contains(directTitle))
            {
                var updatedAlternates = new List<SearchText>(profile.AlternateTitles.Count + 1) { directTitle };
                updatedAlternates.AddRange(profile.AlternateTitles);
                return profile with { AlternateTitles = updatedAlternates };
            }
        }

        return profile;
    }

    /// <summary>
    /// Cleans a Win32/UIA menu title by splitting any embedded <c>\t</c> shortcut and stripping mnemonic <c>&amp;</c> markers
    /// (preserving escaped <c>&amp;&amp;</c> as a literal <c>&amp;</c>).
    /// </summary>
    public static (string Title, string? Shortcut) NormalizeTitleAndShortcut(string? rawTitle, string? explicitShortcut)
    {
        var shortcut = string.IsNullOrWhiteSpace(explicitShortcut) ? null : explicitShortcut.Trim();
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return (string.Empty, shortcut);
        }

        var text = rawTitle;
        var tabIndex = text.IndexOf('\t');
        if (tabIndex >= 0)
        {
            if (shortcut is null)
            {
                var embedded = text[(tabIndex + 1)..].Trim();
                if (embedded.Length > 0) shortcut = embedded;
            }
            text = text[..tabIndex];
        }

        var cleaned = StripAccessKeyMnemonic(text).Trim();
        return (cleaned, shortcut);
    }

    private static void Walk(
        MenuTreeNode node,
        List<string> pathBuffer,
        HashSet<MenuTreeNode> visited,
        List<MenuItemRecord> output,
        int depth,
        bool parentEnabled,
        bool includeDisabled)
    {
        if (depth >= MaxMenuDepth || node.IsSeparator || !visited.Add(node))
        {
            return;
        }

        try
        {
            var (title, shortcut) = NormalizeTitleAndShortcut(node.Title, node.Shortcut);
            if (title.Length == 0 || IsSeparatorText(title))
            {
                return;
            }

            var effectiveEnabled = parentEnabled && node.IsEnabled;
            var hasChildren = node.Children is { Count: > 0 };

            pathBuffer.Add(title);
            try
            {
                if (hasChildren)
                {
                    foreach (var child in node.Children!)
                    {
                        if (child is null) continue;
                        Walk(child, pathBuffer, visited, output, depth + 1, effectiveEnabled, includeDisabled);
                    }
                }
                else if (effectiveEnabled || includeDisabled)
                {
                    var pathCopy = pathBuffer.ToArray();
                    var id = BuildId(pathCopy);
                    output.Add(new MenuItemRecord(id, title, pathCopy, shortcut, effectiveEnabled, node.RuntimeToken));
                }
            }
            finally
            {
                pathBuffer.RemoveAt(pathBuffer.Count - 1);
            }
        }
        finally
        {
            visited.Remove(node);
        }
    }

    private static bool ShouldReplace(MenuItemRecord existing, MenuItemRecord candidate)
    {
        if (candidate.IsEnabled != existing.IsEnabled)
        {
            return candidate.IsEnabled;
        }

        var existingHasShortcut = !string.IsNullOrWhiteSpace(existing.Shortcut);
        var candidateHasShortcut = !string.IsNullOrWhiteSpace(candidate.Shortcut);
        if (candidateHasShortcut != existingHasShortcut)
        {
            return candidateHasShortcut;
        }

        return existing.RuntimeToken is null && candidate.RuntimeToken is not null;
    }

    private static string NormalizeDedupeKey(MenuItemRecord item) =>
        string.Join('\u001F', FullSegmentsOf(item).Select(s => s.Trim()));

    private static IReadOnlyList<string> FullSegmentsOf(MenuItemRecord item)
    {
        if (item.Path.Count == 0) return [item.Title];
        if (string.Equals(item.Path[^1], item.Title, StringComparison.Ordinal)) return item.Path;
        return [.. item.Path, item.Title];
    }

    private static IEnumerable<string> ParentSegmentsOf(MenuItemRecord item)
    {
        var full = FullSegmentsOf(item);
        return full.Count <= 1 ? [] : full.Take(full.Count - 1);
    }

    private static string BuildId(IReadOnlyList<string> path)
    {
        var builder = new StringBuilder("menu:");
        for (var i = 0; i < path.Count; i++)
        {
            if (i > 0) builder.Append('/');
            builder.Append(SearchNormalization.Fold(path[i]));
        }
        return builder.ToString();
    }

    private static string StripAccessKeyMnemonic(string text)
    {
        if (!text.Contains('&')) return text;

        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '&')
            {
                if (i + 1 < text.Length && text[i + 1] == '&')
                {
                    builder.Append('&');
                    i++;
                }
                continue;
            }
            builder.Append(text[i]);
        }
        return builder.ToString();
    }

    private static bool IsSeparatorText(string title)
    {
        foreach (var c in title)
        {
            if (c is not ('-' or '\u2014' or '\u2500' or '_')) return false;
        }
        return title.Length > 0;
    }

    private static string NormalizeAppName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var trimmed = raw.Trim().Trim('"').TrimEnd('\\', '/');
        var sep = trimmed.LastIndexOfAny(['\\', '/']);
        var fileName = sep >= 0 ? trimmed[(sep + 1)..] : trimmed;
        return EntryNaming.StrippingExecutableExtension(fileName).Trim();
    }
}
