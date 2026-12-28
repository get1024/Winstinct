using System.Text;
using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.Snippets;

/// <summary>File-backed snippet store persisting Markdown files with YAML frontmatter in a user-inspectable folder.</summary>
public sealed class SnippetStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _gate = new();

    public string DirectoryPath { get; }

    public SnippetStore(string directoryPath)
        : this(directoryPath, () => DateTimeOffset.UtcNow)
    {
    }

    public SnippetStore(string directoryPath, Func<DateTimeOffset> clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        ArgumentNullException.ThrowIfNull(clock);

        DirectoryPath = Path.GetFullPath(directoryPath);
        _clock = clock;
    }

    /// <summary>Loads all valid Markdown snippet files from <see cref="DirectoryPath"/>.</summary>
    public IReadOnlyList<SnippetEntry> LoadAll() => LoadAllWithIssues().Snippets;

    /// <summary>Loads all valid snippets and collects per-file parse issues without aborting the load.</summary>
    public (IReadOnlyList<SnippetEntry> Snippets, IReadOnlyList<SnippetLoadIssue> Issues) LoadAllWithIssues()
    {
        lock (_gate)
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return ([], []);
            }

            var snippets = new List<SnippetEntry>();
            var issues = new List<SnippetLoadIssue>();

            foreach (var file in EnumerateMarkdownFilesUnsafe())
            {
                try
                {
                    var text = File.ReadAllText(file, Encoding.UTF8);
                    var fallbackTime = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                    snippets.Add(SnippetMarkdownCodec.Parse(text, file, fallbackTime));
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
                {
                    issues.Add(new SnippetLoadIssue(file, ex.Message));
                }
            }

            snippets.Sort(CompareByName);
            issues.Sort((a, b) => string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase));
            return (snippets, issues);
        }
    }

    /// <summary>
    /// Saves a snippet atomically to disk. Updates its existing file in place when editing, or allocates
    /// a unique slugified <c>.md</c> filename when creating a new snippet.
    /// </summary>
    public SnippetEntry Save(SnippetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var now = _clock();

        lock (_gate)
        {
            Directory.CreateDirectory(DirectoryPath);

            var id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id.Trim();
            var existingPath = ResolveExistingFilePathUnsafe(id, entry.FilePath);
            var targetPath = existingPath ?? AllocateUniqueFilePathUnsafe(entry.Name);

            var saved = entry with
            {
                Id = id,
                CreatedAt = entry.CreatedAt == default ? now : entry.CreatedAt,
                UpdatedAt = now,
                FilePath = targetPath,
            };

            var serialized = SnippetMarkdownCodec.Serialize(saved);
            WriteAtomically(targetPath, serialized);
            return saved;
        }
    }

    /// <summary>Deletes the snippet file with the given <paramref name="id"/> (or file path inside <see cref="DirectoryPath"/>).</summary>
    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;

        lock (_gate)
        {
            if (!Directory.Exists(DirectoryPath)) return false;

            var path = ResolveExistingFilePathUnsafe(id, null);
            if (path is null && IsOwnedMarkdownFile(id) && File.Exists(id))
            {
                path = Path.GetFullPath(id);
            }

            if (path is null || !File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
    }

    /// <summary>Searches snippets on disk using <see cref="Spotright.Core.Search"/> fuzzy and Pinyin ranking.</summary>
    public IReadOnlyList<SnippetEntry> Search(
        string query,
        bool includeDisabled = false,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 100) =>
        Search(LoadAll(), query, includeDisabled, sensitivity, limit);

    /// <summary>Pure ranked search over an in-memory snippet collection using <see cref="Spotright.Core.Search"/>.</summary>
    public static IReadOnlyList<SnippetEntry> Search(
        IReadOnlyList<SnippetEntry> snippets,
        string query,
        bool includeDisabled = false,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 100)
    {
        ArgumentNullException.ThrowIfNull(snippets);
        if (limit <= 0) return [];

        var pool = includeDisabled
            ? snippets
            : snippets.Where(s => s.Enabled).ToList();

        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            var ordered = pool.ToList();
            ordered.Sort(CompareByName);
            return ordered.Count > limit ? ordered.GetRange(0, limit) : ordered;
        }

        var parsedQuery = new LauncherOrder.Query(trimmed);
        return LauncherOrder.Ranked(
            pool,
            parsedQuery,
            sensitivity,
            limit,
            BuildSearchProfile,
            s => new LauncherOrder.Signals(
                Alias: string.IsNullOrWhiteSpace(s.Keyword) ? null : new SearchText(s.Keyword.Trim(), transliterated: false),
                Usage: LauncherUsage.Unused,
                Priority: 0,
                Title: s.Name));
    }

    private static SearchProfile BuildSearchProfile(SnippetEntry snippet)
    {
        var title = new SearchText(snippet.Name, transliterated: true);
        var alternates = new List<SearchText>();

        // Preserve direct (non-transliterated) folded name so direct CJK queries also match alongside Pinyin.
        var directName = new SearchText(snippet.Name, transliterated: false);
        if (!directName.IsEmpty)
        {
            alternates.Add(directName);
        }

        SearchText? subtitle = null;
        if (!string.IsNullOrWhiteSpace(snippet.Keyword))
        {
            var keywordText = new SearchText(snippet.Keyword.Trim(), transliterated: false);
            if (!keywordText.IsEmpty)
            {
                alternates.Add(keywordText);
                subtitle = new SearchText(snippet.Keyword.Trim(), transliterated: true);
            }
        }

        var keywords = new List<SearchText>();
        foreach (var tag in snippet.Tags)
        {
            if (string.IsNullOrWhiteSpace(tag)) continue;
            var transliteratedTag = new SearchText(tag.Trim(), transliterated: true);
            if (!transliteratedTag.IsEmpty) keywords.Add(transliteratedTag);
            var directTag = new SearchText(tag.Trim(), transliterated: false);
            if (!directTag.IsEmpty && !directTag.Equals(transliteratedTag)) keywords.Add(directTag);
        }

        return new SearchProfile(title, alternates, subtitle, keywords);
    }

    private IEnumerable<string> EnumerateMarkdownFilesUnsafe() =>
        Directory.EnumerateFiles(DirectoryPath, "*.md", SearchOption.TopDirectoryOnly)
            .Where(path => !Path.GetFileName(path).StartsWith('.'))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

    private string? ResolveExistingFilePathUnsafe(string id, string? preferredPath)
    {
        if (!string.IsNullOrWhiteSpace(preferredPath) && IsOwnedMarkdownFile(preferredPath) && File.Exists(preferredPath))
        {
            return Path.GetFullPath(preferredPath);
        }

        if (!Directory.Exists(DirectoryPath)) return null;

        foreach (var file in EnumerateMarkdownFilesUnsafe())
        {
            try
            {
                var content = File.ReadAllText(file, Encoding.UTF8);
                var parsed = SnippetMarkdownCodec.Parse(content, file);
                if (string.Equals(parsed.Id, id, StringComparison.Ordinal))
                {
                    return file;
                }
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                // Skip unreadable or malformed files while scanning for an id match.
            }
        }

        return null;
    }

    private string AllocateUniqueFilePathUnsafe(string name)
    {
        var slug = SnippetMarkdownCodec.Slugify(name);
        var suffix = 1;
        while (true)
        {
            var fileName = suffix == 1 ? $"{slug}.md" : $"{slug}-{suffix}.md";
            var candidate = Path.Combine(DirectoryPath, fileName);
            if (!File.Exists(candidate))
            {
                return candidate;
            }
            suffix++;
        }
    }

    private bool IsOwnedMarkdownFile(string candidatePath)
    {
        try
        {
            var full = Path.GetFullPath(candidatePath);
            var parent = Path.GetDirectoryName(full);
            return parent is not null
                && string.Equals(
                    parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    DirectoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetExtension(full), ".md", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void WriteAtomically(string targetPath, string content)
    {
        var directory = Path.GetDirectoryName(targetPath)!;
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // Best-effort cleanup of temp file.
            }
            throw;
        }
    }

    private static int CompareByName(SnippetEntry a, SnippetEntry b)
    {
        var nameCmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        return nameCmp != 0 ? nameCmp : string.Compare(a.Id, b.Id, StringComparison.Ordinal);
    }
}
