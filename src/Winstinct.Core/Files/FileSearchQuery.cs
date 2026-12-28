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

    public static bool FilterAdmits(FileSearchFilter filter, string path, bool isFolder)
    {
        if (filter == FileSearchFilter.All) return true;
        if (filter == FileSearchFilter.Folders) return isFolder;
        if (isFolder) return false;
        var ext = System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return filter switch
        {
            FileSearchFilter.Documents => DocumentExtensions.Contains(ext),
            FileSearchFilter.Images => ImageExtensions.Contains(ext),
            FileSearchFilter.Audio => AudioExtensions.Contains(ext),
            FileSearchFilter.Videos => VideoExtensions.Contains(ext),
            FileSearchFilter.Archives => ArchiveExtensions.Contains(ext),
            _ => true,
        };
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

    public static string TypeClause(FileSearchFilter filter) => filter switch
    {
        FileSearchFilter.Folders => "folder:",
        FileSearchFilter.Documents => "file: ext:" + string.Join(';', DocumentExtensions),
        FileSearchFilter.Images => "file: ext:" + string.Join(';', ImageExtensions),
        FileSearchFilter.Audio => "file: ext:" + string.Join(';', AudioExtensions),
        FileSearchFilter.Videos => "file: ext:" + string.Join(';', VideoExtensions),
        FileSearchFilter.Archives => "file: ext:" + string.Join(';', ArchiveExtensions),
        _ => "",
    };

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
    public static int Prior(string path, FileSearchEnvironment environment)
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
    public static int Score(FileSearchResult result, IReadOnlyList<string> terms, FileSearchEnvironment environment)
    {
        var rawName = result.Name;
        var name = SearchNormalization.Fold(rawName);
        var score = Prior(result.Path, environment) * 1500 - 4 * Encoding.UTF8.GetByteCount(rawName);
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
        IEnumerable<FileSearchResult> results, string raw, FileSearchEnvironment environment, int limit)
    {
        var terms = Terms(raw);
        return results
            .Select(r => (Result: r, Score: Score(r, terms, environment)))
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
