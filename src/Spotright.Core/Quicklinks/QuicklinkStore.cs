using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.Quicklinks;

/// <summary>Versioned JSON archive envelope for quicklinks import and export.</summary>
public sealed record QuicklinkArchive(int Version, IReadOnlyList<QuicklinkEntry> Quicklinks);

/// <summary>Summary returned after importing quicklinks from JSON.</summary>
public sealed record QuicklinkImportResult(
    int ImportedCount,
    int SkippedDuplicates,
    int SkippedInvalid,
    IReadOnlyList<QuicklinkEntry> Imported);

/// <summary>Thrown when a quicklinks store cannot be mutated because its backing file could not be loaded safely.</summary>
public sealed class QuicklinkStorageException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

/// <summary>
/// JSON file-backed store for authored quicklinks.
/// A corrupt backing file is reported via <see cref="IsAvailable"/> and never overwritten or deleted.
/// </summary>
public sealed class QuicklinkStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<QuicklinkEntry> _entries = [];
    private readonly Dictionary<string, SearchProfile> _profiles = new(StringComparer.Ordinal);

    /// <summary>False when an existing file failed to read or parse; mutations are refused to protect authored data.</summary>
    public bool IsAvailable { get; } = true;

    /// <summary>Non-null diagnostic when <see cref="IsAvailable"/> is false.</summary>
    public string? LoadError { get; }

    /// <summary>Increments on every mutation so launcher search caches can invalidate cleanly.</summary>
    public int Revision { get; private set; }

    /// <summary>All quicklinks in canonical display order.</summary>
    public IReadOnlyList<QuicklinkEntry> All => _entries;

    public QuicklinkStore(string? filePath = null, Func<DateTimeOffset>? clock = null)
    {
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        try
        {
            var raw = File.ReadAllText(filePath);
            var loaded = DecodeEntries(raw);
            foreach (var entry in loaded)
            {
                if (string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.Link)) continue;
                var normalized = NormalizeEntry(entry, isNew: string.IsNullOrWhiteSpace(entry.Id));
                _entries.Add(normalized);
            }
            SortAndRebuildProfiles();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            IsAvailable = false;
            LoadError = ex.Message;
            _entries.Clear();
            _profiles.Clear();
        }
    }

    public QuicklinkEntry? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public QuicklinkEntry? FindByKeyword(string keyword)
    {
        var needle = keyword.Trim();
        if (needle.Length == 0) return null;
        return _entries.FirstOrDefault(e =>
            e.IsEnabled &&
            (string.Equals(e.Alias, needle, StringComparison.OrdinalIgnoreCase)
             || string.Equals(e.Keyword, needle, StringComparison.OrdinalIgnoreCase)));
    }

    public QuicklinkEntry Add(QuicklinkEntry entry)
    {
        EnsureAvailable();
        ValidateRequiredFields(entry);

        var now = _clock();
        var id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id.Trim();
        if (Find(id) is not null)
        {
            throw new InvalidOperationException($"A quicklink with id '{id}' already exists.");
        }

        var created = NormalizeEntry(entry with
        {
            Id = id,
            CreatedAt = entry.CreatedAt == default ? now : entry.CreatedAt,
            UpdatedAt = now,
            PinnedAt = entry.IsPinned ? (entry.PinnedAt ?? now) : null,
        }, isNew: false);

        _entries.Add(created);
        Commit();
        return created;
    }

    public QuicklinkEntry Update(QuicklinkEntry entry)
    {
        EnsureAvailable();
        ValidateRequiredFields(entry);

        var index = _entries.FindIndex(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw new KeyNotFoundException($"Quicklink '{entry.Id}' does not exist.");
        }

        var existing = _entries[index];
        var now = _clock();
        var updated = NormalizeEntry(entry with
        {
            Id = existing.Id,
            CreatedAt = existing.CreatedAt,
            UpdatedAt = now,
            PinnedAt = entry.IsPinned ? (existing.PinnedAt ?? entry.PinnedAt ?? now) : null,
        }, isNew: false);

        _entries[index] = updated;
        Commit();
        return updated;
    }

    public bool Delete(string id)
    {
        EnsureAvailable();
        var removed = _entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Commit();
        return removed;
    }

    public QuicklinkEntry Duplicate(string id)
    {
        EnsureAvailable();
        var existing = Find(id) ?? throw new KeyNotFoundException($"Quicklink '{id}' does not exist.");
        var now = _clock();
        var copy = existing with
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"{existing.Name} Copy",
            IsPinned = false,
            PinnedAt = null,
            CreatedAt = now,
            UpdatedAt = now,
        };
        _entries.Add(copy);
        Commit();
        return copy;
    }

    public QuicklinkEntry TogglePin(string id)
    {
        EnsureAvailable();
        var existing = Find(id) ?? throw new KeyNotFoundException($"Quicklink '{id}' does not exist.");
        var nextPinned = !existing.IsPinned;
        return Update(existing with
        {
            IsPinned = nextPinned,
            PinnedAt = nextPinned ? _clock() : null,
        });
    }

    /// <summary>Opt-in helper that adds <see cref="BuiltInDefaults"/> only when the library is currently empty.</summary>
    public IReadOnlyList<QuicklinkEntry> SeedDefaultsIfEmpty()
    {
        EnsureAvailable();
        if (_entries.Count > 0) return [];
        var defaults = BuiltInDefaults(_clock());
        _entries.AddRange(defaults);
        Commit();
        return defaults;
    }

    /// <summary>Serializes all stored quicklinks to a versioned, hand-editable JSON document.</summary>
    public string ExportJson()
    {
        var archive = new QuicklinkArchive(1, _entries);
        return JsonSerializer.Serialize(archive, JsonOptions);
    }

    /// <summary>
    /// Imports quicklinks from either a versioned archive (<c>{"version":1,"quicklinks":[...]}</c>) or a bare JSON array.
    /// Deduplicates by name or link against both existing entries and earlier items in the same import,
    /// assigning fresh IDs to every imported entry.
    /// </summary>
    public QuicklinkImportResult ImportJson(string json)
    {
        EnsureAvailable();
        if (string.IsNullOrWhiteSpace(json))
        {
            return new QuicklinkImportResult(0, 0, 1, []);
        }

        IReadOnlyList<QuicklinkEntry> incoming;
        try
        {
            incoming = DecodeEntries(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid quicklinks JSON: {ex.Message}", ex);
        }

        var existingNames = new HashSet<string>(_entries.Select(e => e.Name.Trim()), StringComparer.OrdinalIgnoreCase);
        var existingLinks = new HashSet<string>(_entries.Select(e => e.Link.Trim()), StringComparer.OrdinalIgnoreCase);

        var imported = new List<QuicklinkEntry>();
        var skippedDuplicates = 0;
        var skippedInvalid = 0;
        var now = _clock();

        foreach (var raw in incoming)
        {
            var name = raw.Name?.Trim() ?? string.Empty;
            var link = raw.Link?.Trim() ?? string.Empty;
            if (name.Length == 0 || link.Length == 0)
            {
                skippedInvalid++;
                continue;
            }

            if (existingNames.Contains(name) || existingLinks.Contains(link))
            {
                skippedDuplicates++;
                continue;
            }

            existingNames.Add(name);
            existingLinks.Add(link);

            var entry = NormalizeEntry(raw with
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                Link = link,
                CreatedAt = raw.CreatedAt == default ? now : raw.CreatedAt,
                UpdatedAt = now,
                PinnedAt = raw.IsPinned ? (raw.PinnedAt ?? now) : null,
            }, isNew: false);

            _entries.Add(entry);
            imported.Add(entry);
        }

        if (imported.Count > 0) Commit();
        return new QuicklinkImportResult(imported.Count, skippedDuplicates, skippedInvalid, imported);
    }

    /// <summary>Searches quicklinks using <see cref="Spotright.Core.Search"/> ranking and alias matching.</summary>
    public IReadOnlyList<QuicklinkEntry> Search(
        string query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        bool launcherOnly = false,
        int limit = 50)
    {
        var eligible = _entries
            .Where(e => e.IsEnabled && (!launcherOnly || e.ShowInLauncher))
            .ToList();

        var parsedQuery = new LauncherOrder.Query(query ?? string.Empty);
        if (parsedQuery.IsEmpty)
        {
            return eligible.Take(limit).ToList();
        }

        return LauncherOrder.Ranked(
            eligible,
            parsedQuery,
            sensitivity,
            limit,
            e => _profiles.TryGetValue(e.Id, out var profile) ? profile : BuildProfile(e),
            e => new LauncherOrder.Signals(
                e.EffectiveAlias is { } alias ? new SearchText(alias, transliterated: false) : null,
                LauncherUsage.Unused,
                e.IsPinned ? 3 : 2,
                e.Name));
    }

    /// <summary>Curated opt-in starter quicklinks for new installations.</summary>
    public static IReadOnlyList<QuicklinkEntry> BuiltInDefaults(DateTimeOffset? timestamp = null)
    {
        var now = timestamp ?? DateTimeOffset.UtcNow;
        return
        [
            new QuicklinkEntry
            {
                Id = "builtin-google",
                Name = "Google Search",
                Link = "https://www.google.com/search?q={argument name=\"Query\"}",
                IconGlyph = "\uE721",
                IconTint = "#4285F4",
                Keyword = "g",
                ShowInLauncher = true,
                CreatedAt = now,
                UpdatedAt = now,
            },
            new QuicklinkEntry
            {
                Id = "builtin-github",
                Name = "GitHub Search",
                Link = "https://github.com/search?q={argument name=\"Query\"}",
                IconGlyph = "\uE943",
                IconTint = "#8B949E",
                Keyword = "gh",
                ShowInLauncher = true,
                CreatedAt = now,
                UpdatedAt = now,
            },
            new QuicklinkEntry
            {
                Id = "builtin-bing",
                Name = "Bing Search",
                Link = "https://www.bing.com/search?q={argument name=\"Query\"}",
                IconGlyph = "\uE721",
                IconTint = "#008373",
                Keyword = "b",
                ShowInLauncher = true,
                CreatedAt = now,
                UpdatedAt = now,
            },
            new QuicklinkEntry
            {
                Id = "builtin-youtube",
                Name = "YouTube Search",
                Link = "https://www.youtube.com/results?search_query={argument name=\"Query\"}",
                IconGlyph = "\uE714",
                IconTint = "#FF0000",
                Keyword = "yt",
                ShowInLauncher = true,
                CreatedAt = now,
                UpdatedAt = now,
            },
            new QuicklinkEntry
            {
                Id = "builtin-wikipedia",
                Name = "Wikipedia",
                Link = "https://en.wikipedia.org/wiki/Special:Search?search={argument name=\"Topic\"}",
                IconGlyph = "\uE736",
                IconTint = "#A0AEC0",
                Keyword = "wiki",
                ShowInLauncher = true,
                CreatedAt = now,
                UpdatedAt = now,
            },
            new QuicklinkEntry
            {
                Id = "builtin-translate",
                Name = "Google Translate",
                Link = "https://translate.google.com/?sl=auto&tl=zh-CN&text={argument name=\"Text\"}",
                IconGlyph = "\uE8C1",
                IconTint = "#4285F4",
                Keyword = "tr",
                ShowInLauncher = true,
                CreatedAt = now,
                UpdatedAt = now,
            },
            new QuicklinkEntry
            {
                Id = "builtin-mdn",
                Name = "MDN Web Docs",
                Link = "https://developer.mozilla.org/en-US/search?q={argument name=\"Query\"}",
                IconGlyph = "\uE943",
                IconTint = "#83D0F2",
                Keyword = "mdn",
                ShowInLauncher = true,
                CreatedAt = now,
                UpdatedAt = now,
            },
            new QuicklinkEntry
            {
                Id = "builtin-stackoverflow",
                Name = "Stack Overflow",
                Link = "https://stackoverflow.com/search?q={argument name=\"Query\"}",
                IconGlyph = "\uE897",
                IconTint = "#F48024",
                Keyword = "so",
                ShowInLauncher = true,
                CreatedAt = now,
                UpdatedAt = now,
            },
        ];
    }

    private void EnsureAvailable()
    {
        if (!IsAvailable)
        {
            throw new QuicklinkStorageException(
                $"Quicklinks storage at '{_filePath}' is unavailable: {LoadError}");
        }
    }

    private static void ValidateRequiredFields(QuicklinkEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            throw new ArgumentException("Quicklink name cannot be empty.", nameof(entry));
        }
        if (string.IsNullOrWhiteSpace(entry.Link))
        {
            throw new ArgumentException("Quicklink link cannot be empty.", nameof(entry));
        }
    }

    private QuicklinkEntry NormalizeEntry(QuicklinkEntry entry, bool isNew)
    {
        var now = _clock();
        return entry with
        {
            Id = isNew || string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id.Trim(),
            Name = entry.Name.Trim(),
            Link = entry.Link.Trim(),
            OpenWith = string.IsNullOrWhiteSpace(entry.OpenWith) ? null : entry.OpenWith.Trim(),
            IconGlyph = string.IsNullOrWhiteSpace(entry.IconGlyph) ? null : entry.IconGlyph.Trim(),
            IconTint = string.IsNullOrWhiteSpace(entry.IconTint) ? null : entry.IconTint.Trim(),
            Keyword = string.IsNullOrWhiteSpace(entry.Keyword) ? null : entry.Keyword.Trim(),
            Alias = string.IsNullOrWhiteSpace(entry.Alias) ? null : entry.Alias.Trim(),
            CreatedAt = entry.CreatedAt == default ? now : entry.CreatedAt,
            UpdatedAt = entry.UpdatedAt == default ? now : entry.UpdatedAt,
        };
    }

    private static IReadOnlyList<QuicklinkEntry> DecodeEntries(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            return doc.RootElement.Deserialize<List<QuicklinkEntry>>(JsonOptions) ?? [];
        }

        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            if (doc.RootElement.TryGetProperty("quicklinks", out var prop)
                || doc.RootElement.TryGetProperty("Quicklinks", out prop))
            {
                return prop.Deserialize<List<QuicklinkEntry>>(JsonOptions) ?? [];
            }

            throw new JsonException("Expected a JSON array or an object with a 'quicklinks' property.");
        }

        throw new JsonException("Expected a JSON object or array for quicklinks.");
    }

    private void Commit()
    {
        SortAndRebuildProfiles();
        Revision++;
        if (!string.IsNullOrWhiteSpace(_filePath))
        {
            AtomicFile.WriteAllText(_filePath, ExportJson());
        }
    }

    private void SortAndRebuildProfiles()
    {
        _entries.Sort(QuicklinkEntry.CompareDisplayOrder);
        _profiles.Clear();
        foreach (var entry in _entries)
        {
            _profiles[entry.Id] = BuildProfile(entry);
        }
    }

    private static SearchProfile BuildProfile(QuicklinkEntry entry)
    {
        var alternates = new List<string>();
        if (!string.IsNullOrWhiteSpace(entry.Alias)) alternates.Add(entry.Alias);
        if (!string.IsNullOrWhiteSpace(entry.Keyword)) alternates.Add(entry.Keyword);

        // Intentionally index Name + Alias/Keyword only (not raw URL, to prevent noisy URL subsequence hits).
        return EntryNaming.Profile(new EntryNaming.Sources(entry.Name)
        {
            AlternateTitles = alternates,
        });
    }
}
