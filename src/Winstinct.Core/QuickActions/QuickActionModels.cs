using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Winstinct.Core.Launcher;
using Winstinct.Core.Search;

namespace Winstinct.Core.QuickActions;

/// <summary>How a Quick Action applies its AI output to the active selection.</summary>
public enum QuickActionMode
{
    ReplaceSelection,
    PreviewDiff,
}

/// <summary>Definition of a built-in or user-authored AI Quick Action.</summary>
public sealed record QuickActionEntry(
    string Id,
    string Name,
    string ChineseName,
    string PromptTemplate,
    QuickActionMode Mode,
    string? ModelOverride,
    string? Alias,
    string Glyph,
    bool IsBuiltIn,
    bool Enabled);

/// <summary>Thrown when a quick action store cannot be mutated because its backing file could not be loaded safely.</summary>
public sealed class QuickActionStorageException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

/// <summary>
/// Atomic JSON store for Winstinct Quick Actions, pre-seeded with 4 built-in text actions
/// (<c>Fix Grammar</c>, <c>Rewrite</c>, <c>Translate</c>, <c>Summarize</c>) plus custom CRUD and
/// bilingual <see cref="Winstinct.Core.Search"/> ranking.
/// </summary>
public sealed class QuickActionStore
{
    private sealed class PersistedDocument
    {
        public int Version { get; set; } = 1;
        public List<QuickActionEntry> Actions { get; set; } = [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly Dictionary<string, int> BuiltInOrder = new(StringComparer.OrdinalIgnoreCase)
    {
        ["builtin-fix-grammar"] = 0,
        ["builtin-rewrite"] = 1,
        ["builtin-translate"] = 2,
        ["builtin-summarize"] = 3,
    };

    private readonly string? _filePath;
    private readonly Lock _gate = new();
    private readonly List<QuickActionEntry> _entries = [];
    private readonly Dictionary<string, SearchProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>False when an existing backing file failed to read or parse; mutations are refused to protect user data.</summary>
    public bool IsAvailable { get; } = true;

    /// <summary>Non-null diagnostic when <see cref="IsAvailable"/> is false.</summary>
    public string? LoadError { get; }

    /// <summary>Increments on every mutation so launcher caches can invalidate cleanly.</summary>
    public int Revision { get; private set; }

    /// <summary>All quick actions in canonical display order (built-ins first, then custom actions alphabetically).</summary>
    public IReadOnlyList<QuickActionEntry> All
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    /// <summary>The 4 built-in Winstinct Quick Actions.</summary>
    public static IReadOnlyList<QuickActionEntry> BuiltInDefaults() =>
    [
        new(
            Id: "builtin-fix-grammar",
            Name: "Fix Grammar",
            ChineseName: "修正语法",
            PromptTemplate: "Fix grammar, spelling, and punctuation errors in the selected text while keeping the original meaning, tone, and language intact. Return only the corrected text.",
            Mode: QuickActionMode.PreviewDiff,
            ModelOverride: null,
            Alias: "fix",
            Glyph: "\uE70F",
            IsBuiltIn: true,
            Enabled: true),
        new(
            Id: "builtin-rewrite",
            Name: "Rewrite",
            ChineseName: "改写润色",
            PromptTemplate: "Rewrite the selected text so it is clearer, smoother, and more natural while preserving the original meaning and language. Return only the rewritten text.",
            Mode: QuickActionMode.PreviewDiff,
            ModelOverride: null,
            Alias: "rw",
            Glyph: "\uE8AC",
            IsBuiltIn: true,
            Enabled: true),
        new(
            Id: "builtin-translate",
            Name: "Translate",
            ChineseName: "翻译",
            PromptTemplate: "Translate the selected text accurately and naturally into {language}, preserving formatting and technical terminology. Return only the translation.",
            Mode: QuickActionMode.ReplaceSelection,
            ModelOverride: null,
            Alias: "tr",
            Glyph: "\uE8C1",
            IsBuiltIn: true,
            Enabled: true),
        new(
            Id: "builtin-summarize",
            Name: "Summarize",
            ChineseName: "总结摘要",
            PromptTemplate: "Summarize the key points of the selected text concisely in clear bullet points using the same language as the source text.",
            Mode: QuickActionMode.PreviewDiff,
            ModelOverride: null,
            Alias: "sum",
            Glyph: "\uE8FD",
            IsBuiltIn: true,
            Enabled: true),
    ];

    public QuickActionStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);

        if (_filePath is null || !File.Exists(_filePath))
        {
            _entries.AddRange(BuiltInDefaults());
            SortAndRebuildProfilesUnsafe();
            return;
        }

        try
        {
            var raw = File.ReadAllText(_filePath);
            var doc = JsonSerializer.Deserialize<PersistedDocument>(raw, JsonOptions);
            var loadedById = new Dictionary<string, QuickActionEntry>(StringComparer.OrdinalIgnoreCase);

            if (doc?.Actions is not null)
            {
                foreach (var item in doc.Actions)
                {
                    if (string.IsNullOrWhiteSpace(item.Id)
                        || string.IsNullOrWhiteSpace(item.Name)
                        || string.IsNullOrWhiteSpace(item.PromptTemplate))
                    {
                        continue;
                    }

                    var normalized = NormalizeEntry(item, forceBuiltIn: BuiltInOrder.ContainsKey(item.Id.Trim()));
                    loadedById[normalized.Id] = normalized;
                }
            }

            // Ensure all 4 built-ins are always seeded even if missing from an older file.
            foreach (var builtIn in BuiltInDefaults())
            {
                loadedById.TryAdd(builtIn.Id, builtIn);
            }

            _entries.AddRange(loadedById.Values);
            SortAndRebuildProfilesUnsafe();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            IsAvailable = false;
            LoadError = ex.Message;
            _entries.Clear();
            _profiles.Clear();
        }
    }

    /// <summary>Finds a quick action by ID (case-insensitive).</summary>
    public QuickActionEntry? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate)
        {
            return _entries.FirstOrDefault(e => string.Equals(e.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Finds an enabled quick action by its alias (case-insensitive).</summary>
    public QuickActionEntry? FindByAlias(string alias)
    {
        var needle = alias?.Trim() ?? string.Empty;
        if (needle.Length == 0) return null;
        lock (_gate)
        {
            return _entries.FirstOrDefault(e =>
                e.Enabled && !string.IsNullOrEmpty(e.Alias)
                && string.Equals(e.Alias, needle, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Adds a new custom quick action and persists atomically.</summary>
    public QuickActionEntry Add(QuickActionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        EnsureAvailable();
        ValidateRequiredFields(entry);

        lock (_gate)
        {
            var id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id.Trim();
            if (_entries.Any(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"A quick action with id '{id}' already exists.");
            }

            var created = NormalizeEntry(entry with { Id = id }, forceBuiltIn: false);
            _entries.Add(created);
            CommitUnsafe();
            return created;
        }
    }

    /// <summary>Updates an existing built-in or custom quick action and persists atomically.</summary>
    public QuickActionEntry Update(QuickActionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        EnsureAvailable();
        ValidateRequiredFields(entry);

        lock (_gate)
        {
            var index = _entries.FindIndex(e => string.Equals(e.Id, entry.Id?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                throw new KeyNotFoundException($"Quick action '{entry.Id}' does not exist.");
            }

            var existing = _entries[index];
            var updated = NormalizeEntry(entry with { Id = existing.Id }, forceBuiltIn: existing.IsBuiltIn);
            _entries[index] = updated;
            CommitUnsafe();
            return updated;
        }
    }

    /// <summary>
    /// Deletes a custom quick action by ID. Built-in quick actions cannot be deleted (returns false; disable them via <see cref="Update"/> instead).
    /// </summary>
    public bool Delete(string id)
    {
        EnsureAvailable();
        if (string.IsNullOrWhiteSpace(id)) return false;

        lock (_gate)
        {
            var index = _entries.FindIndex(e => string.Equals(e.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (index < 0 || _entries[index].IsBuiltIn)
            {
                return false;
            }

            _entries.RemoveAt(index);
            CommitUnsafe();
            return true;
        }
    }

    /// <summary>Restores the 4 built-in quick actions to their factory defaults while keeping custom actions intact.</summary>
    public void ResetBuiltIns()
    {
        EnsureAvailable();
        lock (_gate)
        {
            var custom = _entries.Where(e => !e.IsBuiltIn).ToList();
            _entries.Clear();
            _entries.AddRange(BuiltInDefaults());
            _entries.AddRange(custom);
            CommitUnsafe();
        }
    }

    /// <summary>
    /// Searches quick actions using <see cref="Winstinct.Core.Search"/> bilingual matching (English, Chinese, Pinyin, and aliases).
    /// </summary>
    public IReadOnlyList<QuickActionEntry> Search(
        string query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        bool includeDisabled = false,
        int limit = 50)
    {
        if (limit <= 0) return [];

        List<QuickActionEntry> eligible;
        Dictionary<string, SearchProfile> profilesSnapshot;
        lock (_gate)
        {
            eligible = _entries.Where(e => includeDisabled || e.Enabled).ToList();
            profilesSnapshot = new Dictionary<string, SearchProfile>(_profiles, StringComparer.OrdinalIgnoreCase);
        }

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
            e => profilesSnapshot.TryGetValue(e.Id, out var profile) ? profile : BuildProfile(e),
            e => new LauncherOrder.Signals(
                !string.IsNullOrWhiteSpace(e.Alias) ? new SearchText(e.Alias, transliterated: false) : null,
                LauncherUsage.Unused,
                e.IsBuiltIn ? 3 : 2,
                e.Name));
    }

    private void EnsureAvailable()
    {
        if (!IsAvailable)
        {
            throw new QuickActionStorageException(
                $"Quick action store '{_filePath}' could not be loaded and is read-only: {LoadError}");
        }
    }

    private static void ValidateRequiredFields(QuickActionEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            throw new ArgumentException("Quick action name cannot be empty.", nameof(entry));
        }
        if (string.IsNullOrWhiteSpace(entry.PromptTemplate))
        {
            throw new ArgumentException("Quick action prompt template cannot be empty.", nameof(entry));
        }
        if (!Enum.IsDefined(entry.Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(entry), entry.Mode, "Unsupported quick action mode.");
        }
    }

    private static QuickActionEntry NormalizeEntry(QuickActionEntry entry, bool forceBuiltIn) =>
        new(
            Id: entry.Id.Trim(),
            Name: entry.Name.Trim(),
            ChineseName: entry.ChineseName?.Trim() ?? string.Empty,
            PromptTemplate: entry.PromptTemplate.Trim(),
            Mode: entry.Mode,
            ModelOverride: string.IsNullOrWhiteSpace(entry.ModelOverride) ? null : entry.ModelOverride.Trim(),
            Alias: string.IsNullOrWhiteSpace(entry.Alias) ? null : entry.Alias.Trim(),
            Glyph: string.IsNullOrWhiteSpace(entry.Glyph) ? "\uE8BD" : entry.Glyph.Trim(),
            IsBuiltIn: forceBuiltIn,
            Enabled: entry.Enabled);

    private void SortAndRebuildProfilesUnsafe()
    {
        _entries.Sort((left, right) =>
        {
            var leftBuiltIn = BuiltInOrder.TryGetValue(left.Id, out var leftRank) ? leftRank : int.MaxValue;
            var rightBuiltIn = BuiltInOrder.TryGetValue(right.Id, out var rightRank) ? rightRank : int.MaxValue;
            var builtInCmp = leftBuiltIn.CompareTo(rightBuiltIn);
            if (builtInCmp != 0) return builtInCmp;

            var nameCmp = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
            if (nameCmp != 0) return nameCmp;

            return StringComparer.OrdinalIgnoreCase.Compare(left.Id, right.Id);
        });

        _profiles.Clear();
        foreach (var entry in _entries)
        {
            _profiles[entry.Id] = BuildProfile(entry);
        }
    }

    private static SearchProfile BuildProfile(QuickActionEntry entry)
    {
        var alternates = new List<string>();
        var keywords = new List<string>();

        if (!string.IsNullOrWhiteSpace(entry.ChineseName))
        {
            alternates.Add(entry.ChineseName);
            // Also index ChineseName as a keyword so Pinyin transliteration matches it via SearchText(transliterated: true).
            keywords.Add(entry.ChineseName);
        }

        if (!string.IsNullOrWhiteSpace(entry.Alias))
        {
            keywords.Add(entry.Alias);
        }

        keywords.Add(entry.Mode == QuickActionMode.ReplaceSelection ? "replace" : "diff");

        return EntryNaming.Profile(new EntryNaming.Sources(entry.Name)
        {
            AlternateTitles = alternates,
            Subtitle = string.IsNullOrWhiteSpace(entry.ChineseName) ? null : entry.ChineseName,
            Keywords = keywords,
        });
    }

    private void CommitUnsafe()
    {
        SortAndRebuildProfilesUnsafe();
        Revision++;

        if (_filePath is null) return;

        var doc = new PersistedDocument
        {
            Version = 1,
            Actions = _entries.ToList(),
        };
        AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(doc, JsonOptions));
    }
}
