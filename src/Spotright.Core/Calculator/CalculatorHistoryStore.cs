using System.Text.Json;
using System.Text.Json.Serialization;
using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.Calculator;

/// <summary>A persisted calculation entry stored by <see cref="CalculatorHistoryStore"/>.</summary>
public sealed record CalculatorHistoryEntry(
    string Id,
    string Expression,
    string FormattedAnswer,
    CalculatorResultKind Kind,
    DateTimeOffset Timestamp,
    bool Pinned = false,
    string? CopyText = null)
{
    [JsonIgnore]
    public string EffectiveCopyText => string.IsNullOrEmpty(CopyText) ? FormattedAnswer : CopyText;
}

/// <summary>
/// Persistent, crash-safe JSON store for calculation history with deduplication,
/// pinning, fuzzy search, and bounded capacity.
/// </summary>
public sealed class CalculatorHistoryStore
{
    public const int DefaultMaxCapacity = 200;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly int _maxCapacity;
    private List<CalculatorHistoryEntry> _entries;

    public int MaxCapacity => _maxCapacity;
    public int Count => _entries.Count;

    /// <summary>All entries ordered pinned-first, then newest-first.</summary>
    public IReadOnlyList<CalculatorHistoryEntry> Entries => _entries;

    public CalculatorHistoryStore(
        string? filePath,
        Func<DateTimeOffset> clock,
        int maxCapacity = DefaultMaxCapacity)
    {
        if (maxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCapacity), "Capacity must be positive.");
        }

        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _maxCapacity = maxCapacity;
        _entries = NormalizeAndCap(LoadFromDisk(_filePath));
    }

    /// <summary>Records an actionable <see cref="CalculatorResult"/>; ignores errors and deduplicates identical rows.</summary>
    public CalculatorHistoryEntry? Record(CalculatorResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.IsActionable) return null;
        return Record(result.Expression, result.FormattedAnswer, result.Kind, result.CopyText);
    }

    /// <summary>Records an expression/answer pair, deduplicating by expression + formatted answer.</summary>
    public CalculatorHistoryEntry Record(
        string expression,
        string formattedAnswer,
        CalculatorResultKind kind,
        string? copyText = null)
    {
        var now = _clock();
        var effectiveCopy = string.IsNullOrEmpty(copyText) ? formattedAnswer : copyText;

        var existingIdx = _entries.FindIndex(e =>
            string.Equals(e.Expression, expression, StringComparison.Ordinal)
            && string.Equals(e.FormattedAnswer, formattedAnswer, StringComparison.Ordinal));

        CalculatorHistoryEntry entry;
        if (existingIdx >= 0)
        {
            var existing = _entries[existingIdx];
            entry = existing with
            {
                Kind = kind,
                Timestamp = now,
                CopyText = effectiveCopy,
            };
            _entries.RemoveAt(existingIdx);
        }
        else
        {
            entry = new CalculatorHistoryEntry(
                Id: Guid.NewGuid().ToString("N"),
                Expression: expression,
                FormattedAnswer: formattedAnswer,
                Kind: kind,
                Timestamp: now,
                Pinned: false,
                CopyText: effectiveCopy);
        }

        _entries.Insert(0, entry);
        _entries = NormalizeAndCap(_entries);
        Persist();
        return entry;
    }

    /// <summary>Sets the pin flag on the entry matching <paramref name="id"/>.</summary>
    public bool SetPinned(string id, bool pinned)
    {
        var idx = _entries.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
        if (idx < 0) return false;
        if (_entries[idx].Pinned == pinned) return true;

        _entries[idx] = _entries[idx] with { Pinned = pinned };
        _entries = NormalizeAndCap(_entries);
        Persist();
        return true;
    }

    /// <summary>Toggles the pin flag on the entry matching <paramref name="id"/>.</summary>
    public bool TogglePin(string id)
    {
        var idx = _entries.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
        if (idx < 0) return false;
        return SetPinned(id, !_entries[idx].Pinned);
    }

    /// <summary>Deletes a single entry by ID.</summary>
    public bool Delete(string id)
    {
        var removed = _entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.Ordinal));
        if (removed == 0) return false;
        Persist();
        return true;
    }

    /// <summary>Clears all unpinned entries while keeping pinned entries intact.</summary>
    public void ClearUnpinned()
    {
        if (_entries.RemoveAll(e => !e.Pinned) == 0) return;
        Persist();
    }

    /// <summary>Clears history entries. Pass <c>keepPinned: true</c> to retain pinned entries.</summary>
    public void Clear(bool keepPinned = false)
    {
        if (keepPinned)
        {
            ClearUnpinned();
            return;
        }

        if (_entries.Count == 0) return;
        _entries.Clear();
        Persist();
    }

    /// <summary>Reloads entries from disk, discarding in-memory state if the backing file changed.</summary>
    public void Reload()
    {
        if (_filePath is null) return;
        _entries = NormalizeAndCap(LoadFromDisk(_filePath));
    }

    /// <summary>
    /// Fuzzy-searches history entries across expression, formatted answer, and copy text,
    /// combining <see cref="LauncherMatch"/> scoring with case-insensitive substring fallback.
    /// </summary>
    public IReadOnlyList<CalculatorHistoryEntry> Search(string? query)
    {
        var trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return _entries;

        var searchQuery = new SearchText(trimmed, transliterated: true);
        var scored = new List<(CalculatorHistoryEntry Entry, int Score)>();

        foreach (var entry in _entries)
        {
            var bestScore = int.MinValue;

            ScoreField(entry.Expression, searchQuery, trimmed, ref bestScore);
            ScoreField(entry.FormattedAnswer, searchQuery, trimmed, ref bestScore);
            if (!string.IsNullOrEmpty(entry.CopyText) && entry.CopyText != entry.FormattedAnswer)
            {
                ScoreField(entry.CopyText, searchQuery, trimmed, ref bestScore);
            }

            if (bestScore != int.MinValue)
            {
                scored.Add((entry, bestScore));
            }
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Entry.Pinned)
            .ThenByDescending(x => x.Entry.Timestamp)
            .Select(x => x.Entry)
            .ToList();
    }

    private static void ScoreField(string field, SearchText searchQuery, string rawQuery, ref int bestScore)
    {
        if (string.IsNullOrEmpty(field)) return;

        if (field.Contains(rawQuery, StringComparison.OrdinalIgnoreCase))
        {
            var substringScore = field.Equals(rawQuery, StringComparison.OrdinalIgnoreCase)
                ? int.MaxValue
                : field.StartsWith(rawQuery, StringComparison.OrdinalIgnoreCase)
                    ? 1_000_000
                    : 500_000;
            bestScore = Math.Max(bestScore, substringScore);
        }

        if (!searchQuery.IsEmpty)
        {
            var target = new SearchText(field, transliterated: true);
            var outcome = LauncherMatch.Match(searchQuery, target);
            if (outcome.HasValue && SearchSensitivity.Medium.Accepts(outcome.Value, searchQuery.Units.Length))
            {
                bestScore = Math.Max(bestScore, outcome.Value.Value);
            }
        }
    }

    private List<CalculatorHistoryEntry> NormalizeAndCap(IEnumerable<CalculatorHistoryEntry> items)
    {
        var ordered = items
            .OrderByDescending(e => e.Pinned)
            .ThenByDescending(e => e.Timestamp)
            .ToList();

        if (ordered.Count <= _maxCapacity) return ordered;

        // Evict oldest unpinned entries first; only trim pinned if pinned entries alone exceed capacity.
        while (ordered.Count > _maxCapacity)
        {
            var unpinnedIdx = ordered.FindLastIndex(e => !e.Pinned);
            if (unpinnedIdx >= 0)
            {
                ordered.RemoveAt(unpinnedIdx);
            }
            else
            {
                ordered.RemoveAt(ordered.Count - 1);
            }
        }

        return ordered;
    }

    private static List<CalculatorHistoryEntry> LoadFromDisk(string? path)
    {
        if (path is null || !File.Exists(path)) return [];
        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<CalculatorHistoryEntry>>(json, JsonOptions) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Persist()
    {
        if (_filePath is null) return;
        var json = JsonSerializer.Serialize(_entries, JsonOptions);
        AtomicFile.WriteAllText(_filePath, json);
    }
}
