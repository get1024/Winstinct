using System.Text.Json;

namespace Winstinct.Core.Settings;

/// <summary>Immutable snapshot of launcher per-entry customizations for lock-free search ranking.</summary>
public sealed class LauncherCustomizationSnapshot
{
    public IReadOnlyDictionary<string, string> Aliases { get; }
    public IReadOnlySet<string> HiddenEntries { get; }
    public IReadOnlyDictionary<string, string> EntryHotkeys { get; }

    public LauncherCustomizationSnapshot(
        IReadOnlyDictionary<string, string> aliases,
        IReadOnlySet<string> hiddenEntries,
        IReadOnlyDictionary<string, string> entryHotkeys)
    {
        Aliases = aliases;
        HiddenEntries = hiddenEntries;
        EntryHotkeys = entryHotkeys;
    }

    public string? GetAlias(string entryId) =>
        Aliases.TryGetValue(entryId, out var alias) ? alias : null;

    public bool IsHidden(string entryId) => HiddenEntries.Contains(entryId);

    public string? GetHotkey(string entryId) =>
        EntryHotkeys.TryGetValue(entryId, out var chord) ? chord : null;
}

/// <summary>
/// Persistent JSON store for per-entry launcher customizations:
/// user Aliases, Hidden/Disabled entries, and Per-Entry Hotkeys.
/// </summary>
public sealed class LauncherCustomizationStore
{
    private sealed class PersistedDocument
    {
        public Dictionary<string, string> Aliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> HiddenEntries { get; set; } = [];
        public Dictionary<string, string> EntryHotkeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly string? _filePath;
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _hotkeys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Increments on every mutation so launcher result memos invalidate cleanly.</summary>
    public int Revision { get; private set; }

    public IReadOnlyDictionary<string, string> Aliases => _aliases;
    public IReadOnlySet<string> HiddenEntries => _hidden;
    public IReadOnlyDictionary<string, string> EntryHotkeys => _hotkeys;

    public LauncherCustomizationStore(string? filePath = null)
        : this(filePath, JsonFile.ReadOrDefault<PersistedDocument>(filePath, CoreJsonOptions.Indented)) { }

    internal static LauncherCustomizationStore ReadRequired(string path) =>
        new(path, JsonFile.ReadRequired<PersistedDocument>(path, CoreJsonOptions.Indented));

    private LauncherCustomizationStore(string? filePath, PersistedDocument? doc)
    {
        _filePath = filePath;
        if (doc is null) return;

        LoadTrimmedMap(doc.Aliases, _aliases);
        if (doc.HiddenEntries is not null)
        {
            foreach (var id in doc.HiddenEntries)
            {
                if (!string.IsNullOrWhiteSpace(id)) _hidden.Add(id.Trim());
            }
        }
        LoadTrimmedMap(doc.EntryHotkeys, _hotkeys);
    }

    public string? GetAlias(string entryId) =>
        !string.IsNullOrWhiteSpace(entryId) && _aliases.TryGetValue(entryId.Trim(), out var alias) ? alias : null;

    public void SetAlias(string entryId, string? alias) =>
        SetMapValue(_aliases, entryId, alias, StringComparison.Ordinal);

    public bool IsHidden(string entryId) =>
        !string.IsNullOrWhiteSpace(entryId) && _hidden.Contains(entryId.Trim());

    public void SetHidden(string entryId, bool hidden)
    {
        if (string.IsNullOrWhiteSpace(entryId)) return;
        var key = entryId.Trim();
        var changed = hidden ? _hidden.Add(key) : _hidden.Remove(key);
        if (changed) Commit();
    }

    public string? GetHotkey(string entryId) =>
        !string.IsNullOrWhiteSpace(entryId) && _hotkeys.TryGetValue(entryId.Trim(), out var chord) ? chord : null;

    public void SetHotkey(string entryId, string? chord) =>
        SetMapValue(_hotkeys, entryId, chord, StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns another entry ID already bound to <paramref name="chord"/>, or null when free.</summary>
    public string? FindHotkeyConflict(string chord, string? excludingEntryId = null)
    {
        if (string.IsNullOrWhiteSpace(chord)) return null;
        var normalized = NormalizeChord(chord);
        foreach (var (id, bound) in _hotkeys)
        {
            if (!string.IsNullOrWhiteSpace(excludingEntryId)
                && string.Equals(id, excludingEntryId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (string.Equals(NormalizeChord(bound), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return id;
            }
        }
        return null;
    }

    /// <summary>Removes all customization metadata attached to a deleted or uninstalled entry.</summary>
    public void RemoveEntry(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId)) return;
        var key = entryId.Trim();
        var changed = _aliases.Remove(key);
        changed |= _hidden.Remove(key);
        changed |= _hotkeys.Remove(key);
        if (changed) Commit();
    }

    public void ResetAll()
    {
        if (_aliases.Count == 0 && _hidden.Count == 0 && _hotkeys.Count == 0) return;
        _aliases.Clear();
        _hidden.Clear();
        _hotkeys.Clear();
        Commit();
    }

    public LauncherCustomizationSnapshot TakeSnapshot() => new(
        new Dictionary<string, string>(_aliases, StringComparer.OrdinalIgnoreCase),
        new HashSet<string>(_hidden, StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, string>(_hotkeys, StringComparer.OrdinalIgnoreCase));

    private static void LoadTrimmedMap(Dictionary<string, string>? source, Dictionary<string, string> target)
    {
        if (source is null) return;
        foreach (var (k, v) in source)
        {
            if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
            {
                target[k.Trim()] = v.Trim();
            }
        }
    }

    private void SetMapValue(Dictionary<string, string> map, string entryId, string? value, StringComparison comparison)
    {
        if (string.IsNullOrWhiteSpace(entryId)) return;
        var key = entryId.Trim();
        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            if (map.Remove(key)) Commit();
            return;
        }

        if (map.TryGetValue(key, out var existing) && string.Equals(existing, trimmed, comparison))
        {
            return;
        }

        map[key] = trimmed;
        Commit();
    }

    public static string NormalizeChord(string chord)
    {
        var tokens = chord
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant() switch
            {
                "control" => "ctrl",
                "option" or "opt" => "alt",
                "windows" or "super" or "meta" => "win",
                var other => other,
            })
            .ToList();

        if (tokens.Count <= 1) return tokens.FirstOrDefault() ?? string.Empty;
        var key = tokens[^1];
        var mods = tokens.Take(tokens.Count - 1).Distinct().OrderBy(m => m, StringComparer.Ordinal);
        return string.Join('+', mods.Append(key));
    }

    // Write one complete document during migration. An I/O failure must reach the
    // migration runner so it can retry without marking the operation complete.
    internal void ImportMissing(LauncherCustomizationStore source, Func<string, string> mapId)
    {
        var changed = false;
        foreach (var (id, alias) in source.Aliases) changed |= _aliases.TryAdd(mapId(id), alias);
        foreach (var id in source.HiddenEntries) changed |= _hidden.Add(mapId(id));
        foreach (var (id, chord) in source.EntryHotkeys) changed |= _hotkeys.TryAdd(mapId(id), chord);
        if (!changed) return;

        Revision++;
        if (!string.IsNullOrWhiteSpace(_filePath))
            FileSystemSafety.WriteTextAtomically(_filePath, JsonSerializer.Serialize(Document(), CoreJsonOptions.Indented));
    }

    private PersistedDocument Document() => new()
    {
        Aliases = new Dictionary<string, string>(_aliases, StringComparer.OrdinalIgnoreCase),
        HiddenEntries = _hidden.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
        EntryHotkeys = new Dictionary<string, string>(_hotkeys, StringComparer.OrdinalIgnoreCase),
    };

    private void Commit()
    {
        Revision++;
        if (string.IsNullOrWhiteSpace(_filePath)) return;

        JsonFile.TryWrite(_filePath, Document(), CoreJsonOptions.Indented);
    }
}
