using System.Text;
using Winstinct.Core.Search;

namespace Winstinct.Core.Files;

/// <summary>A file or folder the search answered with.</summary>
public sealed record FileSearchResult(string Path, bool IsFolder, long? Size, DateTimeOffset? Modified)
{
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\')) is { Length: > 0 } name ? name : Path;
    public string ParentPath => System.IO.Path.GetDirectoryName(Path.TrimEnd('\\')) ?? "";
    public string ParentName => System.IO.Path.GetFileName(ParentPath) is { Length: > 0 } name ? name : ParentPath;
    public string Id => "file-" + Path.ToLowerInvariant();
}

/// <summary>The header's type filter. Each case maps to Everything's core engine type modifiers.</summary>
public enum FileSearchFilter { All, Folders, Documents, Images, Audio, Videos, Archives }

/// <summary>Where the user's own files live, injected so scoring stays pure.</summary>
public sealed record FileSearchEnvironment(string Home, IReadOnlyList<string> SystemRoots, IReadOnlyList<string> AppRoots);

/// <summary>Folds the query, builds the Everything search string and ranks what comes back.</summary>
public static class FileSearchQuery
{
    /// <summary>The launcher's Files section starts at the length category search does.</summary>
    public const int LauncherMinimumLength = 3;
    public const int LauncherLimit = 5;
    public const int ScreenLimit = 200;
    public const int RecentLimit = 20;

    private const string NoiseExclusions =
        "!\"\\AppData\\\" !\"\\node_modules\\\" !\"\\.git\\\" !\"\\obj\\\" !\"$Recycle.Bin\" !\"\\WinSxS\\\"";

    private static readonly string[] DocumentExtensions =
        ["pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "md", "rtf", "csv", "odt", "ods", "odp", "epub", "json", "yaml", "yml", "toml", "xml"];
    private static readonly string[] ImageExtensions =
        ["png", "jpg", "jpeg", "gif", "bmp", "webp", "svg", "ico", "tif", "tiff", "heic", "heif", "avif", "psd"];
    private static readonly string[] AudioExtensions =
        ["mp3", "wav", "flac", "aac", "m4a", "ogg", "opus", "wma", "aiff"];
    private static readonly string[] VideoExtensions =
        ["mp4", "mkv", "mov", "avi", "webm", "wmv", "flv", "m4v", "mpg", "mpeg"];
    private static readonly string[] ArchiveExtensions =
        ["zip", "rar", "7z", "tar", "gz", "bz2", "xz", "tgz", "zst", "iso", "cab"];

    /// <summary>Terms folded like launcher names. A slash separates terms as a space does.</summary>
    public static IReadOnlyList<string> Terms(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed == "~") return [];
        if (trimmed.StartsWith("~/") || trimmed.StartsWith("~\\")) trimmed = trimmed[2..];
        return SearchNormalization.Fold(trimmed)
            .Split([' ', '/', '\\', '\t'], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Expands a typed local path (<c>~</c>, <c>~\…</c>, <c>C:\…</c>, <c>file://</c>), or null.</summary>
    public static string? ExpandLocalPath(string raw, string home)
    {
        var trimmed = raw.Trim().Trim('"');
        if (trimmed.Length == 0) return null;
        if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            return uri.LocalPath;
        }
        if (trimmed == "~") return home;
        if (trimmed.StartsWith("~/") || trimmed.StartsWith("~\\"))
        {
            return System.IO.Path.Combine(home, trimmed[2..].Replace('/', '\\'));
        }
        if (trimmed.Length >= 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
        {
            var rest = trimmed.Length == 2 ? "\\" : trimmed[2..].Replace('/', '\\');
            return rest.StartsWith('\\') ? trimmed[..2] + rest : null;
        }
        return null;
    }

    private static readonly byte[][] DocumentExtensionsUtf8 = EncodeAscii(DocumentExtensions);
    private static readonly byte[][] ImageExtensionsUtf8 = EncodeAscii(ImageExtensions);
    private static readonly byte[][] AudioExtensionsUtf8 = EncodeAscii(AudioExtensions);
    private static readonly byte[][] VideoExtensionsUtf8 = EncodeAscii(VideoExtensions);
    private static readonly byte[][] ArchiveExtensionsUtf8 = EncodeAscii(ArchiveExtensions);

    private static byte[][] EncodeAscii(string[] values)
    {
        var result = new byte[values.Length][];
        for (var i = 0; i < values.Length; i++) result[i] = Encoding.UTF8.GetBytes(values[i]);
        return result;
    }

    public static bool FilterAdmits(FileSearchFilter filter, string path, bool isFolder)
    {
        if (filter == FileSearchFilter.All) return true;
        if (filter == FileSearchFilter.Folders) return isFolder;
        if (isFolder) return false;
        var ext = System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return ExtensionsFor(filter)?.Contains(ext) ?? true;
    }

    /// <summary>Allocation-free extension filter check against a filename span.</summary>
    public static bool FilterAdmitsName(FileSearchFilter filter, ReadOnlySpan<char> name, bool isFolder)
    {
        if (filter == FileSearchFilter.All) return true;
        if (filter == FileSearchFilter.Folders) return isFolder;
        if (isFolder) return false;
        var dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1) return false;
        var ext = name[(dot + 1)..];
        var allowed = ExtensionsFor(filter);
        if (allowed is null) return true;
        foreach (var candidate in allowed)
        {
            if (ext.Equals(candidate.AsSpan(), StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Allocation-free extension filter check against a folded UTF-8 filename span.</summary>
    public static bool FilterAdmitsUtf8Name(FileSearchFilter filter, ReadOnlySpan<byte> foldedUtf8Name, bool isFolder)
    {
        if (filter == FileSearchFilter.All) return true;
        if (filter == FileSearchFilter.Folders) return isFolder;
        if (isFolder) return false;
        var dot = foldedUtf8Name.LastIndexOf((byte)'.');
        if (dot < 0 || dot == foldedUtf8Name.Length - 1) return false;
        var ext = foldedUtf8Name[(dot + 1)..];
        var allowed = Utf8ExtensionsFor(filter);
        if (allowed is null) return true;
        foreach (var candidate in allowed)
        {
            if (ext.SequenceEqual(candidate)) return true;
        }
        return false;
    }

    /// <summary>True when any path segment starts with a dot (e.g. <c>.git</c>, <c>.env</c>).</summary>
    public static bool IsHiddenPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var span = path.AsSpan();
        var start = 0;
        while (start < span.Length)
        {
            var sep = span[start..].IndexOfAny('\\', '/');
            var seg = sep < 0 ? span[start..] : span.Slice(start, sep);
            if (seg.Length > 1 && seg[0] == '.' && !seg.SequenceEqual(".."))
            {
                return true;
            }
            if (sep < 0) break;
            start += sep + 1;
        }
        return false;
    }

    /// <summary>True when any query term explicitly starts with a dot (e.g. <c>.env</c>, <c>.gitignore</c>).</summary>
    public static bool QueryTargetsHidden(IReadOnlyList<string> terms)
    {
        foreach (var term in terms)
        {
            if (term.Length > 1 && term[0] == '.') return true;
        }
        return false;
    }

    /// <summary>True when the user's query explicitly mentions an ignored segment or wildcard stem.</summary>
    public static bool QueryExplicitlyTargets(IReadOnlyList<string> terms, string pattern)
    {
        var normalized = NormalizePattern(pattern);
        if (normalized.Length == 0 || terms.Count == 0) return false;
        var folded = SearchNormalization.Fold(normalized.Trim('*'));
        if (folded.Length == 0) return false;
        foreach (var term in terms)
        {
            if (term.Contains(folded, StringComparison.Ordinal) || folded.Contains(term, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Checks whether <paramref name="path"/> matches a single user ignore pattern (segment, subpath, or glob).</summary>
    public static bool MatchesIgnorePattern(string path, string pattern)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var normalized = NormalizePattern(pattern);
        if (normalized.Length == 0) return false;

        var hasWildcard = normalized.IndexOfAny(['*', '?']) >= 0;
        var hasSeparator = normalized.Contains('\\');

        if (hasWildcard)
        {
            if (hasSeparator)
            {
                return MatchesGlob(path.Replace('/', '\\').AsSpan(), normalized.AsSpan());
            }

            // Match wildcard against each path segment (including filename).
            var span = path.AsSpan();
            var start = 0;
            while (start < span.Length)
            {
                var sep = span[start..].IndexOfAny('\\', '/');
                var seg = sep < 0 ? span[start..] : span.Slice(start, sep);
                if (seg.Length > 0 && MatchesGlob(seg, normalized.AsSpan())) return true;
                if (sep < 0) break;
                start += sep + 1;
            }
            return false;
        }

        if (hasSeparator)
        {
            var normalizedPath = path.Replace('/', '\\');
            var needle = "\\" + normalized;
            var idx = normalizedPath.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            while (idx >= 0)
            {
                var end = idx + needle.Length;
                if (end == normalizedPath.Length || normalizedPath[end] == '\\') return true;
                idx = normalizedPath.IndexOf(needle, idx + 1, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        // Plain segment match (e.g., "node_modules", ".git", "bin", "obj", "dist").
        var pathSpan = path.AsSpan();
        var patSpan = normalized.AsSpan();
        var pos = 0;
        while (pos < pathSpan.Length)
        {
            var sep = pathSpan[pos..].IndexOfAny('\\', '/');
            var seg = sep < 0 ? pathSpan[pos..] : pathSpan.Slice(pos, sep);
            if (seg.Equals(patSpan, StringComparison.OrdinalIgnoreCase)) return true;
            if (sep < 0) break;
            pos += sep + 1;
        }
        return false;
    }

    /// <summary>True when <paramref name="path"/> matches any configured ignore pattern.</summary>
    public static bool IsIgnoredPath(string path, IReadOnlyList<string>? ignorePatterns)
    {
        if (ignorePatterns is null || ignorePatterns.Count == 0) return false;
        for (var i = 0; i < ignorePatterns.Count; i++)
        {
            if (MatchesIgnorePattern(path, ignorePatterns[i])) return true;
        }
        return false;
    }

    /// <summary>
    /// Enforces per-user privacy scoping on multi-user Windows machines:
    /// when <paramref name="userHomePath"/> is under <c>C:\Users\&lt;user&gt;</c>, sibling user profiles
    /// (other than <c>Public</c> and <c>Default</c>) are hidden while non-profile paths remain visible.
    /// </summary>
    public static bool IsAllowedForUser(string fullPath, string? userHomePath)
    {
        if (string.IsNullOrWhiteSpace(userHomePath) || string.IsNullOrWhiteSpace(fullPath)) return true;
        var trimmedHome = userHomePath.TrimEnd('\\', '/');
        var usersRoot = System.IO.Path.GetDirectoryName(trimmedHome);
        var currentProfile = System.IO.Path.GetFileName(trimmedHome);
        if (string.IsNullOrEmpty(usersRoot) || string.IsNullOrEmpty(currentProfile)) return true;

        var rootPrefix = usersRoot.TrimEnd('\\', '/') + "\\";
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) return true;
        if (fullPath.Length == rootPrefix.Length) return true;

        var remainder = fullPath.AsSpan(rootPrefix.Length);
        var sep = remainder.IndexOfAny('\\', '/');
        var targetProfile = sep < 0 ? remainder : remainder[..sep];
        if (targetProfile.Length == 0) return true;

        return targetProfile.Equals(currentProfile.AsSpan(), StringComparison.OrdinalIgnoreCase)
            || targetProfile.Equals("Public".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || targetProfile.Equals("Default".AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Each term is quoted so Everything never reads it as an operator.</summary>
    public static string EverythingSearch(string raw, FileSearchFilter filter, bool excludeNoise = false)
    {
        var builder = new StringBuilder(TypeClause(filter));
        if (excludeNoise) AppendClause(builder, NoiseExclusions);
        foreach (var term in Terms(raw))
        {
            AppendClause(builder, $"\"{Sanitize(term)}\"");
        }
        return builder.ToString();
    }

    /// <summary>
    /// Builds an Everything search string honoring dynamic <paramref name="includeHidden"/> and
    /// <paramref name="ignorePatterns"/> settings alongside standard noise exclusions.
    /// </summary>
    public static string EverythingSearch(
        string raw,
        FileSearchFilter filter,
        bool excludeNoise,
        bool includeHidden,
        IReadOnlyList<string>? ignorePatterns)
    {
        var terms = Terms(raw);
        var builder = new StringBuilder(TypeClause(filter));
        if (!includeHidden && !QueryTargetsHidden(terms))
        {
            // Avoid !attrib:H because Everything 1.4 defaults to index_attributes=0,
            // which would force synchronous disk GetFileAttributesW calls across millions of matches.
            AppendClause(builder, "!\"\\.\"");
        }
        if (excludeNoise)
        {
            AppendClause(builder, NoiseExclusions);
            if (ignorePatterns is { Count: > 0 })
            {
                foreach (var pattern in ignorePatterns)
                {
                    var norm = NormalizePattern(pattern);
                    if (norm.Length == 0 || QueryExplicitlyTargets(terms, norm)) continue;
                    var sanitized = Sanitize(norm);
                    if (sanitized.IndexOfAny(['*', '?']) >= 0)
                    {
                        AppendClause(builder, $"!\"{sanitized}\"");
                    }
                    else
                    {
                        AppendClause(builder, $"!\"\\{sanitized}\\\"");
                    }
                }
            }
        }
        foreach (var term in terms)
        {
            AppendClause(builder, $"\"{Sanitize(term)}\"");
        }
        return builder.ToString();
    }

    /// <summary>
    /// Matches multi-term queries through parent folders (<c>winstinct palette window</c> reaches
    /// <c>Winstinct\Palette\PaletteWindow.xaml</c>), listed after pure filename hits.
    /// </summary>
    public static string? EverythingThroughFoldersSearch(IReadOnlyList<string> terms, FileSearchFilter filter)
    {
        if (terms.Count < 2) return null;
        var builder = new StringBuilder(TypeClause(filter));
        AppendClause(builder, NoiseExclusions);
        for (var i = 0; i < terms.Count - 1; i++)
        {
            AppendClause(builder, $"path:\"{Sanitize(terms[i])}\"");
        }
        AppendClause(builder, $"\"{Sanitize(terms[^1])}\"");
        return builder.ToString();
    }

    /// <summary>The newest files under home, skipping AppData, hidden dot folders and shell metadata.</summary>
    public static string EverythingRecentSearch(FileSearchEnvironment environment, FileSearchFilter filter)
    {
        var home = environment.Home.TrimEnd('\\') + "\\";
        var clause = filter == FileSearchFilter.All ? "file:" : TypeClause(filter);
        return $"{clause} \"{home}\" !\"{home}AppData\\\" !\"\\.\" !desktop.ini !thumbs.db !ntuser.dat*";
    }

    public static string TypeClause(FileSearchFilter filter) => filter == FileSearchFilter.Folders
        ? "folder:"
        : ExtensionsFor(filter) is { } extensions ? "file: ext:" + string.Join(';', extensions) : "";

    private static string[]? ExtensionsFor(FileSearchFilter filter) => filter switch
    {
        FileSearchFilter.Documents => DocumentExtensions,
        FileSearchFilter.Images => ImageExtensions,
        FileSearchFilter.Audio => AudioExtensions,
        FileSearchFilter.Videos => VideoExtensions,
        FileSearchFilter.Archives => ArchiveExtensions,
        _ => null,
    };

    private static byte[][]? Utf8ExtensionsFor(FileSearchFilter filter) => filter switch
    {
        FileSearchFilter.Documents => DocumentExtensionsUtf8,
        FileSearchFilter.Images => ImageExtensionsUtf8,
        FileSearchFilter.Audio => AudioExtensionsUtf8,
        FileSearchFilter.Videos => VideoExtensionsUtf8,
        FileSearchFilter.Archives => ArchiveExtensionsUtf8,
        _ => null,
    };

    private static string NormalizePattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return string.Empty;
        return pattern.Trim().Replace('/', '\\').Trim('\\');
    }

    /// <summary>Case-insensitive glob matcher supporting <c>*</c> and <c>?</c> without regex allocation.</summary>
    internal static bool MatchesGlob(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
    {
        int ti = 0, pi = 0, starIdx = -1, matchIdx = 0;
        while (ti < text.Length)
        {
            if (pi < pattern.Length && (pattern[pi] == '?' || char.ToLowerInvariant(pattern[pi]) == char.ToLowerInvariant(text[ti])))
            {
                ti++;
                pi++;
            }
            else if (pi < pattern.Length && pattern[pi] == '*')
            {
                starIdx = pi++;
                matchIdx = ti;
            }
            else if (starIdx >= 0)
            {
                pi = starIdx + 1;
                ti = ++matchIdx;
            }
            else
            {
                return false;
            }
        }
        while (pi < pattern.Length && pattern[pi] == '*') pi++;
        return pi == pattern.Length;
    }

    private static void AppendClause(StringBuilder builder, string clause)
    {
        if (clause.Length == 0) return;
        if (builder.Length > 0) builder.Append(' ');
        builder.Append(clause);
    }

    private static string Sanitize(string term) => term.Replace("\"", "");

    /// <summary>
    /// 2 under home and on data drives, 1 for hidden paths and installed programs, 0 for the system,
    /// AppData, caches and shell metadata. Set per path, so a file inherits its folder's.
    /// </summary>
    public static int Prior(string path, FileSearchEnvironment environment) =>
        Prior(path, environment, ignorePatterns: null);

    /// <summary>
    /// Computes path prior while also demoting any path matching dynamic <paramref name="ignorePatterns"/>.
    /// </summary>
    public static int Prior(string path, FileSearchEnvironment environment, IReadOnlyList<string>? ignorePatterns)
    {
        if (environment.SystemRoots.Any(root => IsUnder(path, root))) return 0;
        if (path.Contains("\\AppData\\", StringComparison.OrdinalIgnoreCase)
            || path.Contains("\\$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
            || path.Contains("\\node_modules\\", StringComparison.OrdinalIgnoreCase)
            || path.Contains("\\.git\\", StringComparison.OrdinalIgnoreCase)
            || path.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        if (ignorePatterns is { Count: > 0 } && IsIgnoredPath(path, ignorePatterns))
        {
            return 0;
        }
        var fileName = System.IO.Path.GetFileName(path);
        if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("ntuser.dat", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        if (path.Contains("\\.", StringComparison.Ordinal)) return 1;
        if (environment.AppRoots.Any(root => IsUnder(path, root))) return 1;
        return 2;
    }

    /// <summary>
    /// Exact name +4000, name starts with the first term +2000, first term on a word boundary +1000,
    /// terms in order +1500, first term ending a word +500, the prior × 1500, minus 4 per name byte.
    /// </summary>
    public static int Score(FileSearchResult result, IReadOnlyList<string> terms, FileSearchEnvironment environment) =>
        Score(result, terms, environment, ignorePatterns: null, runCount: 0);

    /// <summary>
    /// Scores a candidate with optional dynamic <paramref name="ignorePatterns"/> and frecency <paramref name="runCount"/> boost.
    /// </summary>
    public static int Score(
        FileSearchResult result,
        IReadOnlyList<string> terms,
        FileSearchEnvironment environment,
        IReadOnlyList<string>? ignorePatterns,
        int runCount = 0)
    {
        var rawName = result.Name;
        var name = SearchNormalization.Fold(rawName);
        var score = Prior(result.Path, environment, ignorePatterns) * 1500 - 4 * Encoding.UTF8.GetByteCount(rawName);
        if (runCount > 0) score += Math.Min(runCount, 20) * 150;
        if (terms.Count == 0) return score;
        if (name == string.Join(' ', terms)) score += 4000;
        var first = terms[0];
        var index = name.IndexOf(first, StringComparison.Ordinal);
        if (index == 0) score += 2000;
        if (index >= 0)
        {
            if (index == 0 || IsWordStart(rawName, name, index)) score += 1000;
            var end = index + first.Length;
            if (end == name.Length || IsBoundary(name[end])) score += 500;
        }
        if (terms.Count > 1 && InOrder(name, terms)) score += 1500;
        return score;
    }

    /// <summary>Highest score first; ties go to the shorter path.</summary>
    public static List<FileSearchResult> Ranked(
        IEnumerable<FileSearchResult> results, string raw, FileSearchEnvironment environment, int limit) =>
        Ranked(results, raw, environment, limit, ignorePatterns: null, runCountLookup: null);

    /// <summary>Highest score first using dynamic ignore patterns and optional run-count lookup.</summary>
    public static List<FileSearchResult> Ranked(
        IEnumerable<FileSearchResult> results,
        string raw,
        FileSearchEnvironment environment,
        int limit,
        IReadOnlyList<string>? ignorePatterns,
        Func<string, int>? runCountLookup = null)
    {
        if (limit <= 0) return [];
        var terms = Terms(raw);
        return results
            .Select(r => (Result: r, Score: Score(r, terms, environment, ignorePatterns, runCountLookup?.Invoke(r.Path) ?? 0)))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Result.Path.Length)
            .ThenBy(x => x.Result.Path, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(x => x.Result)
            .ToList();
    }

    private static bool InOrder(string name, IReadOnlyList<string> terms)
    {
        var position = 0;
        foreach (var term in terms)
        {
            var found = name.IndexOf(term, position, StringComparison.Ordinal);
            if (found < 0) return false;
            position = found + term.Length;
        }
        return true;
    }

    private static bool IsWordStart(string raw, string folded, int index)
    {
        if (IsBoundary(folded[index - 1])) return true;
        // Camel case is read off the raw name when folding kept every index.
        return raw.Length == folded.Length && char.IsLower(raw[index - 1]) && char.IsUpper(raw[index]);
    }

    private static bool IsBoundary(char c) => c is ' ' or '-' or '_' or '.' or '(' or ')' or '[' or ']';

    private static bool IsUnder(string path, string root) =>
        root.Length > 0 && path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
}
