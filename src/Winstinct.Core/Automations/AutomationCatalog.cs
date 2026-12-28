using System.Globalization;
using Winstinct.Core.Launcher;
using Winstinct.Core.Search;

namespace Winstinct.Core.Automations;

/// <summary>Pure discovery helpers converting script files, scheduled tasks, and flows into <see cref="AutomationEntry"/> items.</summary>
public static class AutomationDiscovery
{
    private const int MaxHeaderScanLines = 30;

    /// <summary>
    /// Discovers PowerShell (<c>.ps1</c>) and batch (<c>.bat</c>, <c>.cmd</c>) automations from file paths.
    /// Unsupported extensions and hidden dot-files are ignored.
    /// </summary>
    public static IReadOnlyList<AutomationEntry> FromFiles(
        IEnumerable<string> filePaths,
        Func<string, DateTimeOffset?>? getLastModified = null,
        Func<string, string?>? readHeader = null)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var descriptors = new List<DiscoveredScriptFile>();
        foreach (var rawPath in filePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            var path = rawPath.Trim();
            if (!TryClassifyScriptExtension(path, out _)) continue;
            if (Path.GetFileName(path).StartsWith('.')) continue;

            DateTimeOffset? lastModified;
            if (getLastModified is not null)
            {
                lastModified = getLastModified(path);
            }
            else
            {
                lastModified = TryReadLastWriteTimeUtc(path);
            }

            var header = readHeader?.Invoke(path);
            descriptors.Add(new DiscoveredScriptFile(path, lastModified, header));
        }

        return FromFiles(descriptors);
    }

    /// <summary>Pure overload discovering script automations from pre-collected file descriptors without touching disk.</summary>
    public static IReadOnlyList<AutomationEntry> FromFiles(IEnumerable<DiscoveredScriptFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var results = new List<AutomationEntry>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            if (file is null || string.IsNullOrWhiteSpace(file.FullPath)) continue;
            var target = file.FullPath.Trim();
            if (!TryClassifyScriptExtension(target, out var kind)) continue;

            var fileName = Path.GetFileName(target);
            if (string.IsNullOrEmpty(fileName) || fileName.StartsWith('.')) continue;
            if (!seenTargets.Add(target)) continue;

            var (headerTitle, headerDescription) = ExtractHeaderMetadata(file.HeaderContent, kind == AutomationKind.BatchScript);
            var name = !string.IsNullOrWhiteSpace(headerTitle)
                ? headerTitle
                : Path.GetFileNameWithoutExtension(target);

            var id = BuildScriptId(target);
            results.Add(new AutomationEntry(
                Id: id,
                Name: name,
                Kind: kind,
                Target: target,
                Description: headerDescription,
                Arguments: null,
                LastModified: file.LastModified));
        }

        results.Sort(AutomationCatalog.CompareDisplayOrder);
        return results;
    }

    /// <summary>Scans a directory on disk for <c>.ps1</c>, <c>.bat</c>, and <c>.cmd</c> automation scripts.</summary>
    public static IReadOnlyList<AutomationEntry> FromDirectory(string directoryPath, bool recursive = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        if (!Directory.Exists(directoryPath)) return [];

        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var paths = Directory.EnumerateFiles(directoryPath, "*.*", option);
        return FromFiles(paths, TryReadLastWriteTimeUtc, TryReadFileHeader);
    }

    /// <summary>Converts discovered Windows Task Scheduler entries into <see cref="AutomationEntry"/> items.</summary>
    public static IReadOnlyList<AutomationEntry> FromScheduledTasks(
        IEnumerable<DiscoveredScheduledTask> tasks,
        bool includeDisabled = false)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        var results = new List<AutomationEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var task in tasks)
        {
            if (task is null) continue;
            if (!includeDisabled && !task.IsEnabled) continue;

            var target = task.TaskPath?.Trim() ?? string.Empty;
            var name = task.Name?.Trim() ?? string.Empty;
            if (target.Length == 0 || name.Length == 0) continue;

            var id = $"task:{target.ToLowerInvariant()}";
            if (!seen.Add(id)) continue;

            results.Add(new AutomationEntry(
                Id: id,
                Name: name,
                Kind: AutomationKind.ScheduledTask,
                Target: target,
                Description: string.IsNullOrWhiteSpace(task.Description) ? null : task.Description.Trim(),
                Arguments: string.IsNullOrWhiteSpace(task.Arguments) ? null : task.Arguments.Trim(),
                LastModified: task.LastModified));
        }

        results.Sort(AutomationCatalog.CompareDisplayOrder);
        return results;
    }

    /// <summary>Converts discovered Power Automate flows into <see cref="AutomationEntry"/> items.</summary>
    public static IReadOnlyList<AutomationEntry> FromPowerAutomateFlows(
        IEnumerable<DiscoveredPowerAutomateFlow> flows)
    {
        ArgumentNullException.ThrowIfNull(flows);

        var results = new List<AutomationEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var flow in flows)
        {
            if (flow is null) continue;
            var flowId = flow.FlowId?.Trim() ?? string.Empty;
            var name = flow.Name?.Trim() ?? string.Empty;
            var uri = flow.LaunchUri?.Trim() ?? string.Empty;
            if (flowId.Length == 0 || name.Length == 0 || uri.Length == 0) continue;

            var id = $"powerautomate:{flowId.ToLowerInvariant()}";
            if (!seen.Add(id)) continue;

            results.Add(new AutomationEntry(
                Id: id,
                Name: name,
                Kind: AutomationKind.PowerAutomate,
                Target: uri,
                Description: string.IsNullOrWhiteSpace(flow.Description) ? null : flow.Description.Trim(),
                Arguments: null,
                LastModified: flow.LastModified));
        }

        results.Sort(AutomationCatalog.CompareDisplayOrder);
        return results;
    }

    public static bool TryClassifyScriptExtension(string path, out AutomationKind kind)
    {
        var ext = Path.GetExtension(path);
        if (ext.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            kind = AutomationKind.PowerShellScript;
            return true;
        }

        if (ext.Equals(".bat", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            kind = AutomationKind.BatchScript;
            return true;
        }

        kind = default;
        return false;
    }

    private static string BuildScriptId(string target) =>
        $"script:{target.Replace('/', '\\').ToLowerInvariant()}";

    private static DateTimeOffset? TryReadLastWriteTimeUtc(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static string? TryReadFileHeader(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var reader = new StreamReader(path);
            var lines = new List<string>(MaxHeaderScanLines);
            for (var i = 0; i < MaxHeaderScanLines && reader.ReadLine() is { } line; i++)
            {
                lines.Add(line);
            }
            return string.Join('\n', lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static (string? Title, string? Description) ExtractHeaderMetadata(string? headerContent, bool isBatch)
    {
        if (string.IsNullOrWhiteSpace(headerContent)) return (null, null);

        string? title = null;
        string? description = null;
        var inSynopsis = false;

        using var reader = new StringReader(headerContent);
        var lineCount = 0;
        while (lineCount < MaxHeaderScanLines && reader.ReadLine() is { } rawLine)
        {
            lineCount++;
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                inSynopsis = false;
                continue;
            }

            if (trimmed.Equals(".SYNOPSIS", StringComparison.OrdinalIgnoreCase))
            {
                inSynopsis = true;
                continue;
            }

            if (inSynopsis)
            {
                if (trimmed.StartsWith('.') || trimmed.StartsWith("#>", StringComparison.Ordinal))
                {
                    inSynopsis = false;
                }
                else if (description is null)
                {
                    description = trimmed.TrimStart('#').Trim();
                    inSynopsis = false;
                    continue;
                }
            }

            if (isBatch && trimmed.Equals("@echo off", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? comment = null;
            if (trimmed.StartsWith('#'))
            {
                comment = trimmed[1..].Trim();
            }
            else if (isBatch && trimmed.StartsWith("::", StringComparison.Ordinal))
            {
                comment = trimmed[2..].Trim();
            }
            else if (isBatch && trimmed.StartsWith("REM", StringComparison.OrdinalIgnoreCase)
                && (trimmed.Length == 3 || char.IsWhiteSpace(trimmed[3])))
            {
                comment = trimmed.Length > 3 ? trimmed[3..].Trim() : string.Empty;
            }

            if (comment is null) continue;

            if (title is null && TryStripPrefix(comment, "@winstinct.title", out var parsedTitle))
            {
                title = parsedTitle;
            }
            else if (description is null && (TryStripPrefix(comment, "@winstinct.description", out var parsedDesc)
                || TryStripPrefix(comment, "Description:", out parsedDesc)))
            {
                description = parsedDesc;
            }
        }

        return (title, description);
    }

    private static bool TryStripPrefix(string text, string prefix, out string value)
    {
        value = string.Empty;
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        var rest = text[prefix.Length..];
        if (rest.Length > 0 && !char.IsWhiteSpace(rest[0]) && rest[0] is not (':' or '='))
        {
            return false;
        }

        var cleaned = rest.Trim().TrimStart(':', '=').Trim();
        if (cleaned.Length == 0) return false;
        value = cleaned;
        return true;
    }
}

/// <summary>
/// Indexed in-memory catalog of Winstinct automations supporting fuzzy + Pinyin search
/// via <see cref="Winstinct.Core.Search"/> and stale-entry sweeping.
/// </summary>
public sealed class AutomationCatalog
{
    private static readonly CompareInfo Collation = CultureInfo.InvariantCulture.CompareInfo;

    private readonly List<AutomationEntry> _entries = [];
    private readonly Dictionary<string, SearchProfile> _profiles = new(StringComparer.Ordinal);

    /// <summary>All catalog entries in deterministic display order.</summary>
    public IReadOnlyList<AutomationEntry> All => _entries;

    public int Count => _entries.Count;

    /// <summary>Increments whenever entries change or stale entries are swept.</summary>
    public int Revision { get; private set; }

    public AutomationCatalog(IEnumerable<AutomationEntry>? initialEntries = null)
    {
        if (initialEntries is not null)
        {
            UpsertRange(initialEntries);
        }
    }

    public AutomationEntry? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public void Upsert(AutomationEntry entry)
    {
        ValidateEntry(entry);
        UpsertCore(entry);
        RebuildIndex();
    }

    public void UpsertRange(IEnumerable<AutomationEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var changed = false;
        foreach (var entry in entries)
        {
            ValidateEntry(entry);
            UpsertCore(entry);
            changed = true;
        }
        if (changed) RebuildIndex();
    }

    public bool Remove(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var removed = _entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) RebuildIndex();
        return removed;
    }

    /// <summary>Replaces all entries of <paramref name="kind"/> atomically without affecting other kinds.</summary>
    public void ReplaceKind(AutomationKind kind, IEnumerable<AutomationEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries.RemoveAll(e => e.Kind == kind);
        foreach (var entry in entries)
        {
            ValidateEntry(entry);
            if (entry.Kind != kind)
            {
                throw new ArgumentException($"Expected automation kind '{kind}', got '{entry.Kind}'.", nameof(entries));
            }
            UpsertCore(entry);
        }
        RebuildIndex();
    }

    public void Clear()
    {
        if (_entries.Count == 0) return;
        _entries.Clear();
        _profiles.Clear();
        Revision++;
    }

    /// <summary>Sweeps all entries for which <paramref name="isAlive"/> returns <see langword="false"/>.</summary>
    public StaleSweepResult SweepStale(Func<AutomationEntry, bool> isAlive)
    {
        ArgumentNullException.ThrowIfNull(isAlive);

        var removedIds = new List<string>();
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var entry = _entries[i];
            if (!isAlive(entry))
            {
                removedIds.Add(entry.Id);
                _entries.RemoveAt(i);
            }
        }

        if (removedIds.Count > 0)
        {
            removedIds.Reverse();
            RebuildIndex();
        }

        return new StaleSweepResult(removedIds.Count, removedIds);
    }

    /// <summary>
    /// Sweeps file-backed automations (<see cref="AutomationKind.PowerShellScript"/> and
    /// <see cref="AutomationKind.BatchScript"/>) whose target files no longer exist, while preserving non-file kinds.
    /// </summary>
    public StaleSweepResult SweepStaleFiles(Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        return SweepStale(entry => !entry.IsFileBacked || exists(entry.Target));
    }

    /// <summary>Sweeps entries of <paramref name="kind"/> whose IDs are absent from <paramref name="observedIds"/>.</summary>
    public StaleSweepResult SweepByObservedIds(AutomationKind kind, IReadOnlySet<string> observedIds)
    {
        ArgumentNullException.ThrowIfNull(observedIds);
        return SweepStale(entry => entry.Kind != kind || observedIds.Contains(entry.Id));
    }

    /// <summary>
    /// Searches automations using <see cref="Winstinct.Core.Search"/> fuzzy + Pinyin matching
    /// and <see cref="LauncherOrder.Ranked{T}"/> ranking.
    /// </summary>
    public IReadOnlyList<AutomationEntry> Search(
        string query,
        AutomationKind? kindFilter = null,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        int limit = 50)
    {
        if (limit <= 0) return [];

        var pool = kindFilter is { } kind
            ? _entries.Where(e => e.Kind == kind).ToList()
            : _entries;

        var parsedQuery = new LauncherOrder.Query(query ?? string.Empty);
        if (parsedQuery.IsEmpty)
        {
            return pool.Take(limit).ToList();
        }

        return LauncherOrder.Ranked(
            pool,
            parsedQuery,
            sensitivity,
            limit,
            e => _profiles.TryGetValue(e.Id, out var profile) ? profile : BuildProfile(e),
            e => new LauncherOrder.Signals(
                Alias: null,
                Usage: LauncherUsage.Unused,
                Priority: 0,
                Title: e.Name));
    }

    internal static int CompareDisplayOrder(AutomationEntry left, AutomationEntry right)
    {
        var nameCmp = Collation.Compare(
            left.Name, right.Name, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        if (nameCmp != 0) return Math.Sign(nameCmp);

        var kindCmp = left.Kind.CompareTo(right.Kind);
        if (kindCmp != 0) return kindCmp;

        return string.Compare(left.Id, right.Id, StringComparison.Ordinal);
    }

    private void UpsertCore(AutomationEntry entry)
    {
        var normalized = entry with
        {
            Id = entry.Id.Trim(),
            Name = entry.Name.Trim(),
            Target = entry.Target.Trim(),
            Description = string.IsNullOrWhiteSpace(entry.Description) ? null : entry.Description.Trim(),
            Arguments = string.IsNullOrWhiteSpace(entry.Arguments) ? null : entry.Arguments.Trim(),
        };

        var index = _entries.FindIndex(e => string.Equals(e.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            _entries[index] = normalized;
        }
        else
        {
            _entries.Add(normalized);
        }
    }

    private void RebuildIndex()
    {
        _entries.Sort(CompareDisplayOrder);
        _profiles.Clear();
        foreach (var entry in _entries)
        {
            _profiles[entry.Id] = BuildProfile(entry);
        }
        Revision++;
    }

    private static void ValidateEntry(AutomationEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Id))
        {
            throw new ArgumentException("Automation id cannot be empty.", nameof(entry));
        }
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            throw new ArgumentException("Automation name cannot be empty.", nameof(entry));
        }
        if (string.IsNullOrWhiteSpace(entry.Target))
        {
            throw new ArgumentException("Automation target cannot be empty.", nameof(entry));
        }
    }

    private static SearchProfile BuildProfile(AutomationEntry entry)
    {
        var alternates = new List<string>();
        var keywords = new List<string>
        {
            entry.KindLabel,
            entry.Kind.ToString(),
        };

        if (entry.IsFileBacked)
        {
            var fileStem = Path.GetFileNameWithoutExtension(entry.Target);
            if (!string.IsNullOrWhiteSpace(fileStem)) alternates.Add(fileStem);

            var ext = Path.GetExtension(entry.Target).TrimStart('.');
            if (!string.IsNullOrWhiteSpace(ext)) keywords.Add(ext);
        }
        else if (entry.Kind == AutomationKind.ScheduledTask)
        {
            keywords.Add("task scheduler");
        }
        else if (entry.Kind == AutomationKind.PowerAutomate)
        {
            keywords.Add("flow");
        }

        var profile = EntryNaming.Profile(new EntryNaming.Sources(entry.Name)
        {
            AlternateTitles = alternates,
            Subtitle = entry.Description ?? entry.KindLabel,
            Keywords = keywords,
        });

        // Keep direct (non-transliterated) folded name so direct CJK queries match alongside Pinyin.
        var directName = new SearchText(entry.Name, transliterated: false);
        if (!directName.IsEmpty && !directName.Equals(profile.Title))
        {
            var expanded = new List<SearchText>(profile.AlternateTitles.Count + 1) { directName };
            expanded.AddRange(profile.AlternateTitles);
            return profile with { AlternateTitles = expanded };
        }

        return profile;
    }
}
