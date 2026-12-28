using System.Text.Encodings.Web;
using System.Text.Json;
using Winstinct.Core.Launcher;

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

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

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
    {
        _filePath = filePath;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        try
        {
            var doc = JsonSerializer.Deserialize<PersistedDocument>(File.ReadAllText(filePath), JsonOptions);
            if (doc is null) return;

            foreach (var (k, v) in doc.Aliases)
            {
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                {
                    _aliases[k.Trim()] = v.Trim();
                }
            }
            foreach (var id in doc.HiddenEntries)
            {
                if (!string.IsNullOrWhiteSpace(id)) _hidden.Add(id.Trim());
            }
            foreach (var (k, v) in doc.EntryHotkeys)
            {
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                {
                    _hotkeys[k.Trim()] = v.Trim();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _aliases.Clear();
            _hidden.Clear();
            _hotkeys.Clear();
        }
    }

    public string? GetAlias(string entryId) =>
        !string.IsNullOrWhiteSpace(entryId) && _aliases.TryGetValue(entryId.Trim(), out var alias) ? alias : null;

    public void SetAlias(string entryId, string? alias)
    {
        if (string.IsNullOrWhiteSpace(entryId)) return;
        var key = entryId.Trim();
        var trimmed = alias?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            if (_aliases.Remove(key)) Commit();
            return;
        }

        if (_aliases.TryGetValue(key, out var existing) && string.Equals(existing, trimmed, StringComparison.Ordinal))
        {
            return;
        }

        _aliases[key] = trimmed;
        Commit();
    }

    public bool IsHidden(string entryId) =>
        !string.IsNullOrWhiteSpace(entryId) && _hidden.Contains(entryId.Trim());

    public void SetHidden(string entryId, bool hidden)
    {
        if (string.IsNullOrWhiteSpace(entryId)) return;
        var key = entryId.Trim();
        var changed = hidden ? _hidden.Add(key) : _hidden.Remove(key);
        if (changed) Commit();
    }

    public bool ToggleHidden(string entryId)
    {
        var next = !IsHidden(entryId);
        SetHidden(entryId, next);
        return next;
    }

    public string? GetHotkey(string entryId) =>
        !string.IsNullOrWhiteSpace(entryId) && _hotkeys.TryGetValue(entryId.Trim(), out var chord) ? chord : null;

    public void SetHotkey(string entryId, string? chord)
    {
        if (string.IsNullOrWhiteSpace(entryId)) return;
        var key = entryId.Trim();
        var trimmed = chord?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            if (_hotkeys.Remove(key)) Commit();
            return;
        }

        if (_hotkeys.TryGetValue(key, out var existing) && string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _hotkeys[key] = trimmed;
        Commit();
    }

    /// <summary>Returns the entry ID that currently holds <paramref name="chord"/>, if any.</summary>
    public string? FindEntryByHotkey(string chord) => FindHotkeyConflict(chord, excludingEntryId: null);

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

    private static string NormalizeChord(string chord)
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

    private void Commit()
    {
        Revision++;
        if (string.IsNullOrWhiteSpace(_filePath)) return;

        var doc = new PersistedDocument
        {
            Aliases = new Dictionary<string, string>(_aliases, StringComparer.OrdinalIgnoreCase),
            HiddenEntries = _hidden.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            EntryHotkeys = new Dictionary<string, string>(_hotkeys, StringComparer.OrdinalIgnoreCase),
        };
        AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(doc, JsonOptions));
    }
}
