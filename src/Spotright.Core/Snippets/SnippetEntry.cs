namespace Spotright.Core.Snippets;

/// <summary>A reusable text template snippet persisted as a Markdown file with YAML frontmatter.</summary>
public sealed record SnippetEntry
{
    public string Id { get; init; } = string.Empty;
    public required string Name { get; init; }
    public string Content { get; init; } = string.Empty;
    public string? Keyword { get; init; }
    public bool Enabled { get; init; } = true;
    public bool AutoExpand { get; init; } = true;
    public string? Shortcut { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string? FilePath { get; init; }
}

/// <summary>A non-fatal parse issue recorded while loading a malformed snippet file from disk.</summary>
public sealed record SnippetLoadIssue(string FilePath, string Reason);
