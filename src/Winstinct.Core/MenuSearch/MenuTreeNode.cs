namespace Winstinct.Core.MenuSearch;

/// <summary>Hierarchical node representing a menu bar item or submenu scraped from an application's menu tree.</summary>
public sealed record MenuTreeNode(
    string Title,
    string? Shortcut = null,
    bool IsEnabled = true,
    bool IsSeparator = false,
    object? RuntimeToken = null,
    IReadOnlyList<MenuTreeNode>? Children = null);

/// <summary>Flattened, searchable menu command extracted from an application's menu hierarchy.</summary>
public sealed record MenuItemRecord(
    string Id,
    string Title,
    IReadOnlyList<string> Path,
    string? Shortcut,
    bool IsEnabled,
    object? RuntimeToken)
{
    /// <summary>Breadcrumb arrow separator used in <see cref="FullPath"/> and <see cref="ParentPath"/>.</summary>
    public const string BreadcrumbSeparator = " \u2192 ";

    /// <summary>Full human-readable breadcrumb path (for example, <c>File → Export → PDF</c>).</summary>
    public string FullPath
    {
        get
        {
            if (Path.Count == 0) return Title;
            if (string.Equals(Path[^1], Title, StringComparison.Ordinal))
            {
                return string.Join(BreadcrumbSeparator, Path);
            }
            return string.Join(BreadcrumbSeparator, Path.Append(Title));
        }
    }

    /// <summary>Parent menu breadcrumb excluding the leaf title (for example, <c>File → Export</c>).</summary>
    public string ParentPath
    {
        get
        {
            if (Path.Count == 0) return string.Empty;
            var endsWithTitle = string.Equals(Path[^1], Title, StringComparison.Ordinal);
            if (endsWithTitle)
            {
                return Path.Count <= 1 ? string.Empty : string.Join(BreadcrumbSeparator, Path.Take(Path.Count - 1));
            }
            return string.Join(BreadcrumbSeparator, Path);
        }
    }
}
