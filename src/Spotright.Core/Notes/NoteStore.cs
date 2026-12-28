using System.Text;
using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.Notes;

/// <summary>
/// Plain <c>.md</c> file-backed note store (no database, no YAML frontmatter).
/// Each note lives directly as a user-inspectable UTF-8 Markdown file under <see cref="DirectoryPath"/>.
/// </summary>
public sealed class NoteStore
{
    private const int MaxIndexedContentLines = 64;
    private const int MaxIndexedLineLength = 256;

    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _gate = new();

    public string DirectoryPath { get; }

    public NoteStore(string directoryPath)
        : this(directoryPath, () => DateTimeOffset.UtcNow)
    {
    }

    public NoteStore(string directoryPath, Func<DateTimeOffset> clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        ArgumentNullException.ThrowIfNull(clock);

        DirectoryPath = Path.GetFullPath(directoryPath);
        _clock = clock;
    }

    /// <summary>Loads all <c>.md</c> notes in <see cref="DirectoryPath"/>, newest-updated first.</summary>
    public IReadOnlyList<NoteEntry> LoadAll()
    {
        lock (_gate)
        {
            if (!Directory.Exists(DirectoryPath))
            {
                return [];
            }

            var notes = new List<NoteEntry>();
            foreach (var file in EnumerateMarkdownFilesUnsafe())
            {
                try
                {
                    notes.Add(ReadNoteFromFileUnsafe(file));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable files rather than failing the whole notebook.
                }
            }

            notes.Sort(CompareByUpdatedDesc);
            return notes;
        }
    }

    /// <summary>Loads a single note by its <paramref name="id"/>, or <see langword="null"/> if not found.</summary>
    public NoteEntry? GetById(string id)
    {
        if (!TryResolveOwnedPath(id, out var path)) return null;

        lock (_gate)
        {
            if (!File.Exists(path)) return null;
            try
            {
                return ReadNoteFromFileUnsafe(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>Creates a new plain <c>.md</c> note on disk using atomic file write.</summary>
    public NoteEntry Create(string initialContent = "")
    {
        var content = initialContent ?? string.Empty;
        var now = _clock();

        lock (_gate)
        {
            Directory.CreateDirectory(DirectoryPath);
            var (id, targetPath) = AllocateUniqueNoteUnsafe(now);

            AtomicFile.WriteAllText(targetPath, content);
            TryApplyTimestamps(targetPath, now, setCreationTime: true);

            return BuildEntry(id, content, now, now, targetPath);
        }
    }

    /// <summary>Saves a note atomically to its backing <c>.md</c> file, updating derived title, metrics, and timestamp.</summary>
    public NoteEntry Save(NoteEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var content = entry.Content ?? string.Empty;
        var now = _clock();

        lock (_gate)
        {
            Directory.CreateDirectory(DirectoryPath);

            string id;
            string targetPath;
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                (id, targetPath) = AllocateUniqueNoteUnsafe(now);
            }
            else
            {
                id = entry.Id.Trim();
                if (!TryResolveOwnedPath(id, out targetPath))
                {
                    throw new ArgumentException($"Invalid note identifier '{entry.Id}'.", nameof(entry));
                }
            }

            var existed = File.Exists(targetPath);
            var createdAt = entry.CreatedAt != default
                ? entry.CreatedAt
                : (existed ? ReadCreationTimeUtc(targetPath, now) : now);

            AtomicFile.WriteAllText(targetPath, content);
            TryApplyTimestamps(targetPath, now, setCreationTime: !existed, createdAtOverride: createdAt);

            return BuildEntry(id, content, createdAt, now, targetPath);
        }
    }

    /// <summary>Deletes the note with the given <paramref name="id"/> from disk.</summary>
    public bool Delete(string id)
    {
        if (!TryResolveOwnedPath(id, out var path)) return false;

        lock (_gate)
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
    }

    /// <summary>Searches notes on disk using <see cref="LauncherOrder.Ranked"/> across titles, previews, and Markdown body lines.</summary>
    public IReadOnlyList<NoteEntry> Search(
        string query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 50) =>
        Search(LoadAll(), query, sensitivity, limit);

    /// <summary>Pure ranked search over an in-memory list of notes.</summary>
    public static IReadOnlyList<NoteEntry> Search(
        IReadOnlyList<NoteEntry> notes,
        string query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 50)
    {
        ArgumentNullException.ThrowIfNull(notes);
        if (limit <= 0) return [];

        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            var ordered = notes.ToList();
            ordered.Sort(CompareByUpdatedDesc);
            return ordered.Count > limit ? ordered.GetRange(0, limit) : ordered;
        }

        var parsedQuery = new LauncherOrder.Query(trimmed);
        if (parsedQuery.IsEmpty) return [];

        var ranked = LauncherOrder.Ranked(
            notes,
            parsedQuery,
            sensitivity,
            limit,
            BuildSearchProfile,
            n => new LauncherOrder.Signals(null, LauncherUsage.Unused, 0, n.Title));

        if (ranked.Count >= limit) return ranked;

        // Folded body-substring fallback for deep content beyond the indexed prefix window.
        var seen = new HashSet<string>(ranked.Select(n => n.Id), StringComparer.OrdinalIgnoreCase);
        var foldedQuery = parsedQuery.Typed.String;
        var extra = new List<NoteEntry>();
        foreach (var note in notes)
        {
            if (seen.Contains(note.Id)) continue;
            if (foldedQuery.Length > 0
                && SearchNormalization.Fold(note.Content).Contains(foldedQuery, StringComparison.Ordinal))
            {
                extra.Add(note);
            }
        }

        if (extra.Count == 0) return ranked;
        extra.Sort(CompareByUpdatedDesc);
        foreach (var note in extra)
        {
            if (ranked.Count >= limit) break;
            ranked.Add(note);
        }

        return ranked;
    }

    private static SearchProfile BuildSearchProfile(NoteEntry note)
    {
        var title = new SearchText(note.Title, transliterated: true);
        var alternates = new List<SearchText>();
        var directTitle = new SearchText(note.Title, transliterated: false);
        if (!directTitle.IsEmpty)
        {
            alternates.Add(directTitle);
        }

        SearchText? subtitle = null;
        var preview = note.Preview;
        if (!string.IsNullOrWhiteSpace(preview))
        {
            var sub = new SearchText(preview, transliterated: true);
            if (!sub.IsEmpty && !sub.Equals(title))
            {
                subtitle = sub;
            }
        }

        var keywords = new List<SearchText>();
        var seenKeywords = new HashSet<string>(StringComparer.Ordinal);
        var indexedLines = 0;

        foreach (var rawLine in EnumerateContentLines(note.Content))
        {
            if (indexedLines >= MaxIndexedContentLines) break;
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0) continue;

            var clipped = trimmed.Length <= MaxIndexedLineLength ? trimmed : trimmed[..MaxIndexedLineLength];
            var transliterated = new SearchText(clipped, transliterated: true);
            if (!transliterated.IsEmpty && seenKeywords.Add(transliterated.String))
            {
                keywords.Add(transliterated);
            }

            // Include direct non-transliterated lines in alternates if they carry non-ASCII scripts so Han queries match body lines too.
            if (!SearchNormalization.IsPlainAscii(clipped))
            {
                var directLine = new SearchText(clipped, transliterated: false);
                if (!directLine.IsEmpty && !directLine.Equals(directTitle))
                {
                    alternates.Add(directLine);
                }
            }

            indexedLines++;
        }

        return new SearchProfile(title, alternates, subtitle, keywords);
    }

    private static IEnumerable<string> EnumerateContentLines(string content)
    {
        if (string.IsNullOrEmpty(content)) yield break;
        var start = 0;
        while (start < content.Length)
        {
            var end = content.IndexOfAny(['\r', '\n'], start);
            if (end < 0)
            {
                yield return content[start..];
                yield break;
            }
            yield return content[start..end];
            start = end + 1;
            if (content[end] == '\r' && start < content.Length && content[start] == '\n') start++;
        }
    }

    private IEnumerable<string> EnumerateMarkdownFilesUnsafe() =>
        Directory.EnumerateFiles(DirectoryPath, "*.md", SearchOption.TopDirectoryOnly)
            .Where(path => !Path.GetFileName(path).StartsWith('.'));

    private static NoteEntry ReadNoteFromFileUnsafe(string filePath)
    {
        var content = File.ReadAllText(filePath, Encoding.UTF8);
        var id = Path.GetFileNameWithoutExtension(filePath);
        var updatedAt = new DateTimeOffset(File.GetLastWriteTimeUtc(filePath), TimeSpan.Zero);
        var createdAt = ReadCreationTimeUtc(filePath, updatedAt);
        if (createdAt > updatedAt) createdAt = updatedAt;

        return BuildEntry(id, content, createdAt, updatedAt, filePath);
    }

    private static DateTimeOffset ReadCreationTimeUtc(string filePath, DateTimeOffset fallback)
    {
        try
        {
            var utc = File.GetCreationTimeUtc(filePath);
            return utc.Year >= 1980 ? new DateTimeOffset(utc, TimeSpan.Zero) : fallback;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return fallback;
        }
    }

    private static void TryApplyTimestamps(
        string filePath,
        DateTimeOffset updatedAt,
        bool setCreationTime,
        DateTimeOffset? createdAtOverride = null)
    {
        try
        {
            if (setCreationTime)
            {
                File.SetCreationTimeUtc(filePath, (createdAtOverride ?? updatedAt).UtcDateTime);
            }
            File.SetLastWriteTimeUtc(filePath, updatedAt.UtcDateTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            // Best-effort timestamp alignment for deterministic ordering.
        }
    }

    private static NoteEntry BuildEntry(
        string id,
        string content,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        string filePath) =>
        new()
        {
            Id = id,
            Title = NoteMarkdown.DeriveTitle(content),
            Content = content,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            FilePath = filePath,
            WordCount = NoteMarkdown.CountWords(content),
            CharacterCount = NoteMarkdown.CountCharacters(content),
        };

    private (string Id, string Path) AllocateUniqueNoteUnsafe(DateTimeOffset now)
    {
        var stamp = now.UtcDateTime.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        while (true)
        {
            var id = $"note-{stamp}-{Guid.NewGuid().ToString("N")[..8]}";
            var path = Path.Combine(DirectoryPath, $"{id}.md");
            if (!File.Exists(path))
            {
                return (id, path);
            }
        }
    }

    private bool TryResolveOwnedPath(string? id, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(id)) return false;

        var trimmed = id.Trim();
        if (trimmed.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^3];
        }

        if (trimmed.Length == 0
            || trimmed.StartsWith('.')
            || trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.IndexOfAny(['/', '\\', ':']) >= 0
            || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        try
        {
            var candidate = Path.GetFullPath(Path.Combine(DirectoryPath, $"{trimmed}.md"));
            var parent = Path.GetDirectoryName(candidate);
            if (parent is null
                || !string.Equals(
                    parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    DirectoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            fullPath = candidate;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static int CompareByUpdatedDesc(NoteEntry a, NoteEntry b)
    {
        var timeCmp = b.UpdatedAt.CompareTo(a.UpdatedAt);
        if (timeCmp != 0) return timeCmp;
        var titleCmp = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
        return titleCmp != 0 ? titleCmp : string.Compare(a.Id, b.Id, StringComparison.Ordinal);
    }
}
