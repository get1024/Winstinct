namespace Winstinct.Core.Notes;

/// <summary>One plain Markdown note stored directly as a <c>.md</c> file without frontmatter or a database.</summary>
public sealed record NoteEntry
{
    /// <summary>Stable identifier matching the backing <c>.md</c> file stem.</summary>
    public required string Id { get; init; }

    /// <summary>Title derived from the first non-empty line of <see cref="Content"/>.</summary>
    public required string Title { get; init; }

    /// <summary>Raw Markdown content stored verbatim on disk.</summary>
    public required string Content { get; init; }

    /// <summary>Creation timestamp (UTC).</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Last modification timestamp (UTC).</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Full path to the backing <c>.md</c> file, if persisted.</summary>
    public string? FilePath { get; init; }

    /// <summary>Word count computed across both Latin words and CJK characters.</summary>
    public int WordCount { get; init; }

    /// <summary>Character count (normalized Unicode scalar values).</summary>
    public int CharacterCount { get; init; }

    /// <summary>Short single-line excerpt suitable for list previews and search subtitles.</summary>
    public string Preview => NoteMarkdown.DerivePreview(Content);
}
