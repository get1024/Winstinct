using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spotright.Core.Launcher;

namespace Spotright.Core.Emoji;

/// <summary>Persisted usage statistics for a single emoji or symbol.</summary>
public sealed record EmojiUsageRecord(string Glyph, int Count, DateTimeOffset LastUsedAt);

/// <summary>Tracks emoji usage counts and recency, persisted as JSON via atomic writes.</summary>
public sealed class FrequentEmojiStore
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly int _maxEntries;
    private readonly Dictionary<string, EmojiUsageRecord> _records = new(StringComparer.Ordinal);
    private readonly Action? _onMutated;

    public int Revision { get; private set; }

    public int Count => _records.Count;

    public FrequentEmojiStore(
        string? filePath = null,
        Func<DateTimeOffset>? clock = null,
        int maxEntries = 100)
        : this(filePath, clock, maxEntries, onMutated: null, loadFromFile: true)
    {
    }

    internal FrequentEmojiStore(
        string? filePath,
        Func<DateTimeOffset>? clock,
        int maxEntries,
        Action? onMutated,
        bool loadFromFile)
    {
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _maxEntries = Math.Max(1, maxEntries);
        _onMutated = onMutated;

        if (!loadFromFile || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        try
        {
            var loaded = JsonSerializer.Deserialize<List<EmojiUsageRecord>>(File.ReadAllText(filePath), JsonOptions);
            if (loaded is not null) LoadRecords(loaded);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _records.Clear();
        }
    }

    public EmojiUsageRecord RecordUse(string glyph)
    {
        if (string.IsNullOrWhiteSpace(glyph))
        {
            throw new ArgumentException("Glyph cannot be empty.", nameof(glyph));
        }

        var normalized = NormalizeKey(glyph);
        var now = _clock();
        var next = _records.TryGetValue(normalized, out var existing)
            ? existing with { Count = existing.Count + 1, LastUsedAt = now }
            : new EmojiUsageRecord(normalized, 1, now);

        _records[normalized] = next;
        TrimToCapacity();
        Commit();
        return next;
    }

    public int GetCount(string glyph)
    {
        if (string.IsNullOrWhiteSpace(glyph)) return 0;
        return _records.TryGetValue(NormalizeKey(glyph), out var rec) ? rec.Count : 0;
    }

    public EmojiUsageRecord? GetRecord(string glyph)
    {
        if (string.IsNullOrWhiteSpace(glyph)) return null;
        return _records.TryGetValue(NormalizeKey(glyph), out var rec) ? rec : null;
    }

    /// <summary>Ordered by highest usage count first, then most recently used.</summary>
    public IReadOnlyList<EmojiUsageRecord> MostFrequent(int limit = 24) =>
        _records.Values
            .OrderByDescending(r => r.Count)
            .ThenByDescending(r => r.LastUsedAt)
            .Take(Math.Max(0, limit))
            .ToList();

    /// <summary>Ordered by most recently used first, regardless of count.</summary>
    public IReadOnlyList<EmojiUsageRecord> MostRecent(int limit = 24) =>
        _records.Values
            .OrderByDescending(r => r.LastUsedAt)
            .ThenByDescending(r => r.Count)
            .Take(Math.Max(0, limit))
            .ToList();

    /// <summary>Top glyphs for breaking search ties.</summary>
    public IReadOnlyList<string> TopGlyphs(int limit = 100) =>
        MostFrequent(limit).Select(r => r.Glyph).ToList();

    public void Clear()
    {
        if (_records.Count == 0) return;
        _records.Clear();
        Commit();
    }

    internal List<EmojiUsageRecord> SnapshotRecords() => MostRecent(_maxEntries).ToList();

    internal void LoadRecords(IEnumerable<EmojiUsageRecord> records)
    {
        _records.Clear();
        foreach (var rec in records)
        {
            if (string.IsNullOrWhiteSpace(rec.Glyph) || rec.Count <= 0) continue;
            var key = NormalizeKey(rec.Glyph);
            _records[key] = rec with { Glyph = key };
        }
        TrimToCapacity();
    }

    private static string NormalizeKey(string glyph)
    {
        var trimmed = glyph.Trim();
        return EmojiSkinTones.SupportsSkinTone(trimmed) ? EmojiSkinTones.StripSkinTone(trimmed) : trimmed;
    }

    private void TrimToCapacity()
    {
        if (_records.Count <= _maxEntries) return;
        var drop = _records.Values
            .OrderBy(r => r.LastUsedAt)
            .ThenBy(r => r.Count)
            .Take(_records.Count - _maxEntries)
            .Select(r => r.Glyph)
            .ToList();
        foreach (var key in drop) _records.Remove(key);
    }

    private void Commit()
    {
        Revision++;
        if (_onMutated is not null)
        {
            _onMutated();
        }
        else if (!string.IsNullOrWhiteSpace(_filePath))
        {
            AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(SnapshotRecords(), JsonOptions));
        }
    }
}

/// <summary>Tracks user-pinned emoji in explicit user-chosen order, persisted as JSON.</summary>
public sealed class PinnedEmojiStore
{
    private readonly string? _filePath;
    private readonly List<string> _pinned = [];
    private readonly Action? _onMutated;

    public int Revision { get; private set; }

    public IReadOnlyList<string> PinnedGlyphs => _pinned;

    public PinnedEmojiStore(string? filePath = null)
        : this(filePath, onMutated: null, loadFromFile: true)
    {
    }

    internal PinnedEmojiStore(string? filePath, Action? onMutated, bool loadFromFile)
    {
        _filePath = filePath;
        _onMutated = onMutated;

        if (!loadFromFile || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        try
        {
            var loaded = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(filePath), FrequentEmojiStore.JsonOptions);
            if (loaded is not null) LoadGlyphs(loaded);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _pinned.Clear();
        }
    }

    public bool IsPinned(string glyph)
    {
        if (string.IsNullOrWhiteSpace(glyph)) return false;
        var key = NormalizeKey(glyph);
        return _pinned.Contains(key, StringComparer.Ordinal);
    }

    public bool Pin(string glyph)
    {
        if (string.IsNullOrWhiteSpace(glyph)) return false;
        var key = NormalizeKey(glyph);
        if (_pinned.Contains(key, StringComparer.Ordinal)) return false;
        _pinned.Add(key);
        Commit();
        return true;
    }

    public bool Unpin(string glyph)
    {
        if (string.IsNullOrWhiteSpace(glyph)) return false;
        var key = NormalizeKey(glyph);
        var removed = _pinned.Remove(key);
        if (removed) Commit();
        return removed;
    }

    public bool TogglePin(string glyph) => IsPinned(glyph) ? !Unpin(glyph) : Pin(glyph);

    /// <summary>Moves a pinned glyph by <paramref name="offset"/> (e.g. -1 up, +1 down).</summary>
    public bool Move(string glyph, int offset)
    {
        if (string.IsNullOrWhiteSpace(glyph) || offset == 0) return false;
        var key = NormalizeKey(glyph);
        var index = _pinned.IndexOf(key);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= _pinned.Count) return false;
        (_pinned[index], _pinned[target]) = (_pinned[target], _pinned[index]);
        Commit();
        return true;
    }

    public void Clear()
    {
        if (_pinned.Count == 0) return;
        _pinned.Clear();
        Commit();
    }

    internal List<string> SnapshotGlyphs() => [.. _pinned];

    internal void LoadGlyphs(IEnumerable<string> glyphs)
    {
        _pinned.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in glyphs)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var key = NormalizeKey(raw);
            if (seen.Add(key)) _pinned.Add(key);
        }
    }

    private static string NormalizeKey(string glyph)
    {
        var trimmed = glyph.Trim();
        return EmojiSkinTones.SupportsSkinTone(trimmed) ? EmojiSkinTones.StripSkinTone(trimmed) : trimmed;
    }

    private void Commit()
    {
        Revision++;
        if (_onMutated is not null)
        {
            _onMutated();
        }
        else if (!string.IsNullOrWhiteSpace(_filePath))
        {
            AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(_pinned, FrequentEmojiStore.JsonOptions));
        }
    }
}

/// <summary>
/// Combined persistent JSON store tracking emoji frequency, recency, pinned order, and skin-tone preference.
/// </summary>
public sealed class EmojiUsageStore
{
    private sealed class PersistedState
    {
        public EmojiSkinTone SkinTone { get; set; } = EmojiSkinTone.Default;
        public List<string> Pinned { get; set; } = [];
        public List<EmojiUsageRecord> Frequent { get; set; } = [];
    }

    private readonly string? _filePath;
    private EmojiSkinTone _skinTone = EmojiSkinTone.Default;

    public FrequentEmojiStore Frequent { get; }
    public PinnedEmojiStore Pinned { get; }

    public EmojiSkinTone PreferredSkinTone => _skinTone;

    public int Revision { get; private set; }

    /// <summary>
    /// Creates a store backed by a single JSON file containing skin tone, pins, and usage history
    /// (or an in-memory store when <paramref name="filePath"/> is null).
    /// </summary>
    public EmojiUsageStore(string? filePath = null, Func<DateTimeOffset>? clock = null, int maxFrequent = 100)
    {
        _filePath = filePath;
        Frequent = new FrequentEmojiStore(null, clock, maxFrequent, OnChildMutated, loadFromFile: false);
        Pinned = new PinnedEmojiStore(null, OnChildMutated, loadFromFile: false);

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        try
        {
            var state = JsonSerializer.Deserialize<PersistedState>(File.ReadAllText(filePath), FrequentEmojiStore.JsonOptions);
            if (state is null) return;
            _skinTone = state.SkinTone;
            Pinned.LoadGlyphs(state.Pinned);
            Frequent.LoadRecords(state.Frequent);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _skinTone = EmojiSkinTone.Default;
        }
    }

    public void SetSkinTone(EmojiSkinTone tone)
    {
        if (_skinTone == tone) return;
        _skinTone = tone;
        OnChildMutated();
    }

    public EmojiUsageRecord RecordUse(string glyph) => Frequent.RecordUse(glyph);

    public bool IsPinned(string glyph) => Pinned.IsPinned(glyph);

    public bool Pin(string glyph) => Pinned.Pin(glyph);

    public bool Unpin(string glyph) => Pinned.Unpin(glyph);

    public bool TogglePin(string glyph) => Pinned.TogglePin(glyph);

    public bool MovePin(string glyph, int offset) => Pinned.Move(glyph, offset);

    public IReadOnlyList<EmojiUsageRecord> MostFrequent(int limit = 24) => Frequent.MostFrequent(limit);

    public IReadOnlyList<EmojiUsageRecord> MostRecent(int limit = 24) => Frequent.MostRecent(limit);

    public IReadOnlyList<string> PinnedGlyphs => Pinned.PinnedGlyphs;

    /// <summary>
    /// Returns a 1..100 tie-break bonus for top-used emojis (0 if unused).
    /// Breaks ties within the same match tier without overriding stronger relevance tiers.
    /// </summary>
    public int GetUsageBonus(string glyph)
    {
        if (string.IsNullOrWhiteSpace(glyph)) return 0;
        var key = EmojiSkinTones.SupportsSkinTone(glyph) ? EmojiSkinTones.StripSkinTone(glyph) : glyph;
        var top = Frequent.TopGlyphs(100);
        for (var i = 0; i < top.Count; i++)
        {
            if (string.Equals(top[i], key, StringComparison.Ordinal))
            {
                return 100 - i;
            }
        }
        return 0;
    }

    private void OnChildMutated()
    {
        Revision++;
        if (string.IsNullOrWhiteSpace(_filePath)) return;

        var state = new PersistedState
        {
            SkinTone = _skinTone,
            Pinned = Pinned.SnapshotGlyphs(),
            Frequent = Frequent.SnapshotRecords(),
        };
        AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(state, FrequentEmojiStore.JsonOptions));
    }
}
