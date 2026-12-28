using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.CustomCommands;

/// <summary>Versioned JSON archive envelope for persisted custom commands.</summary>
public sealed record CustomCommandArchive(int Version, IReadOnlyList<CustomCommandEntry> Commands);

/// <summary>Thrown when a custom command store cannot be mutated because its backing file could not be loaded safely.</summary>
public sealed class CustomCommandStorageException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

/// <summary>
/// Atomic JSON file-backed store for Spotright custom commands.
/// A corrupt backing file is surfaced via <see cref="IsAvailable"/> and never overwritten or deleted.
/// </summary>
public sealed class CustomCommandStore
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
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) },
    };

    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<CustomCommandEntry> _entries = [];
    private readonly Dictionary<string, SearchProfile> _profiles = new(StringComparer.Ordinal);

    /// <summary>False when an existing backing file failed to read or parse; mutations are refused to protect user data.</summary>
    public bool IsAvailable { get; private set; } = true;

    /// <summary>Non-null diagnostic when <see cref="IsAvailable"/> is false.</summary>
    public string? LoadError { get; private set; }

    /// <summary>Increments on every load or mutation so launcher caches can invalidate cleanly.</summary>
    public int Revision { get; private set; }

    /// <summary>All stored custom commands in canonical display order.</summary>
    public IReadOnlyList<CustomCommandEntry> All => _entries;

    public CustomCommandStore(string? filePath = null, Func<DateTimeOffset>? clock = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Load();
    }

    /// <summary>Creates and loads a <see cref="CustomCommandStore"/> from <paramref name="filePath"/>.</summary>
    public static CustomCommandStore Load(string filePath, Func<DateTimeOffset>? clock = null) =>
        new(filePath, clock);

    /// <summary>Reloads entries from disk (when a backing path is configured) and returns all loaded commands.</summary>
    public IReadOnlyList<CustomCommandEntry> Load()
    {
        if (_filePath is null)
        {
            IsAvailable = true;
            LoadError = null;
            return _entries;
        }

        _entries.Clear();
        _profiles.Clear();
        IsAvailable = true;
        LoadError = null;

        if (!File.Exists(_filePath))
        {
            Revision++;
            return _entries;
        }

        try
        {
            var raw = File.ReadAllText(_filePath);
            var decoded = DecodeEntries(raw);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in decoded)
            {
                if (string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.Command))
                {
                    continue;
                }

                var normalized = NormalizeEntry(entry, isNew: string.IsNullOrWhiteSpace(entry.Id), clampArguments: true);
                if (!seenIds.Add(normalized.Id)) continue;
                _entries.Add(normalized);
            }

            SortAndRebuildProfiles();
            Revision++;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            IsAvailable = false;
            LoadError = ex.Message;
            _entries.Clear();
            _profiles.Clear();
        }

        return _entries;
    }

    public CustomCommandEntry? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public CustomCommandEntry? FindByAlias(string alias)
    {
        var needle = alias?.Trim() ?? string.Empty;
        if (needle.Length == 0) return null;
        return _entries.FirstOrDefault(e =>
            e.IsEnabled && string.Equals(e.EffectiveAlias, needle, StringComparison.OrdinalIgnoreCase));
    }

    public CustomCommandEntry Add(CustomCommandEntry entry)
    {
        EnsureAvailable();
        ValidateEntry(entry);

        var now = _clock();
        var id = string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id.Trim();
        if (Find(id) is not null)
        {
            throw new InvalidOperationException($"A custom command with id '{id}' already exists.");
        }

        var created = NormalizeEntry(entry with
        {
            Id = id,
            CreatedAt = entry.CreatedAt == default ? now : entry.CreatedAt,
            UpdatedAt = now,
        }, isNew: false, clampArguments: false);

        _entries.Add(created);
        Commit();
        return created;
    }

    public CustomCommandEntry Update(CustomCommandEntry entry)
    {
        EnsureAvailable();
        ValidateEntry(entry);

        var index = _entries.FindIndex(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw new KeyNotFoundException($"Custom command '{entry.Id}' does not exist.");
        }

        var existing = _entries[index];
        var updated = NormalizeEntry(entry with
        {
            Id = existing.Id,
            CreatedAt = existing.CreatedAt,
            UpdatedAt = _clock(),
        }, isNew: false, clampArguments: false);

        _entries[index] = updated;
        Commit();
        return updated;
    }

    public bool Delete(string id)
    {
        EnsureAvailable();
        if (string.IsNullOrWhiteSpace(id)) return false;

        var removed = _entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Commit();
        return removed;
    }

    public CustomCommandEntry Duplicate(string id)
    {
        EnsureAvailable();
        var existing = Find(id) ?? throw new KeyNotFoundException($"Custom command '{id}' does not exist.");
        var now = _clock();
        var copy = existing with
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = $"{existing.Name} Copy",
            IsPinned = false,
            CreatedAt = now,
            UpdatedAt = now,
        };

        _entries.Add(copy);
        Commit();
        return copy;
    }

    public CustomCommandEntry TogglePin(string id)
    {
        EnsureAvailable();
        var existing = Find(id) ?? throw new KeyNotFoundException($"Custom command '{id}' does not exist.");
        return Update(existing with { IsPinned = !existing.IsPinned });
    }

    /// <summary>Opt-in helper that populates <see cref="BuiltInExamples"/> only when the store is empty.</summary>
    public IReadOnlyList<CustomCommandEntry> SeedExamplesIfEmpty()
    {
        EnsureAvailable();
        if (_entries.Count > 0) return [];
        var examples = BuiltInExamples(_clock());
        _entries.AddRange(examples);
        Commit();
        return examples;
    }

    /// <summary>Serializes all stored commands to a versioned, hand-editable JSON document.</summary>
    public string ExportJson()
    {
        var archive = new CustomCommandArchive(1, _entries);
        return JsonSerializer.Serialize(archive, JsonOptions);
    }

    /// <summary>Searches custom commands using <see cref="Spotright.Core.Search"/> fuzzy + Pinyin ranking and alias matching.</summary>
    public IReadOnlyList<CustomCommandEntry> Search(
        string query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        bool includeDisabled = false,
        int limit = 50)
    {
        if (limit <= 0) return [];

        var eligible = includeDisabled
            ? _entries.ToList()
            : _entries.Where(e => e.IsEnabled).ToList();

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

    /// <summary>Curated opt-in starter custom command examples for Spotright.</summary>
    public static IReadOnlyList<CustomCommandEntry> BuiltInExamples(DateTimeOffset? timestamp = null)
    {
        var now = timestamp ?? DateTimeOffset.UtcNow;
        return
        [
            new CustomCommandEntry(
                Id: "example-flush-dns",
                Name: "Flush DNS Cache",
                Command: "ipconfig /flushdns",
                Shell: CustomCommandShell.Cmd,
                OutputMode: CustomCommandOutputMode.Toast,
                WorkingDirectory: null,
                Arguments: [],
                RequiresConfirmation: false,
                Alias: "dns",
                IconGlyph: "\uE774",
                IconTint: "#3B82F6",
                IsEnabled: true,
                IsPinned: false,
                CreatedAt: now,
                UpdatedAt: now),
            new CustomCommandEntry(
                Id: "example-local-ip",
                Name: "Show Local IP Addresses",
                Command: "Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -ne '127.0.0.1' } | Format-Table InterfaceAlias, IPAddress -AutoSize",
                Shell: CustomCommandShell.PowerShell,
                OutputMode: CustomCommandOutputMode.FullOutput,
                WorkingDirectory: null,
                Arguments: [],
                RequiresConfirmation: false,
                Alias: "ip",
                IconGlyph: "\uE968",
                IconTint: "#10B981",
                IsEnabled: true,
                IsPinned: false,
                CreatedAt: now,
                UpdatedAt: now),
            new CustomCommandEntry(
                Id: "example-ping-host",
                Name: "Ping Host",
                Command: "ping -n 4",
                Shell: CustomCommandShell.Executable,
                OutputMode: CustomCommandOutputMode.FullOutput,
                WorkingDirectory: null,
                Arguments: [new CustomCommandArgument("Host", "1.1.1.1 or hostname", "1.1.1.1", Optional: false)],
                RequiresConfirmation: false,
                Alias: "ping",
                IconGlyph: "\uE9D9",
                IconTint: "#06B6D4",
                IsEnabled: true,
                IsPinned: false,
                CreatedAt: now,
                UpdatedAt: now),
            new CustomCommandEntry(
                Id: "example-git-status",
                Name: "Git Short Status",
                Command: "git status -sb",
                Shell: CustomCommandShell.Executable,
                OutputMode: CustomCommandOutputMode.FullOutput,
                WorkingDirectory: null,
                Arguments: [],
                RequiresConfirmation: false,
                Alias: "gs",
                IconGlyph: "\uE943",
                IconTint: "#F97316",
                IsEnabled: true,
                IsPinned: false,
                CreatedAt: now,
                UpdatedAt: now),
            new CustomCommandEntry(
                Id: "example-stop-process",
                Name: "Stop Process by Name",
                Command: "Stop-Process -Name $env:SPOTRIGHT_ARG_1 -Force",
                Shell: CustomCommandShell.PowerShell,
                OutputMode: CustomCommandOutputMode.Toast,
                WorkingDirectory: null,
                Arguments: [new CustomCommandArgument("Process", "e.g. notepad", null, Optional: false)],
                RequiresConfirmation: true,
                Alias: "killp",
                IconGlyph: "\uE711",
                IconTint: "#EF4444",
                IsEnabled: true,
                IsPinned: false,
                CreatedAt: now,
                UpdatedAt: now),
            new CustomCommandEntry(
                Id: "example-wsl-disk",
                Name: "WSL Disk Usage",
                Command: "df -h",
                Shell: CustomCommandShell.Wsl,
                OutputMode: CustomCommandOutputMode.FullOutput,
                WorkingDirectory: null,
                Arguments: [],
                RequiresConfirmation: false,
                Alias: "df",
                IconGlyph: "\uE756",
                IconTint: "#8B5CF6",
                IsEnabled: true,
                IsPinned: false,
                CreatedAt: now,
                UpdatedAt: now),
        ];
    }

    private void EnsureAvailable()
    {
        if (!IsAvailable)
        {
            throw new CustomCommandStorageException(
                $"Custom commands storage at '{_filePath}' is unavailable: {LoadError}");
        }
    }

    private static void ValidateEntry(CustomCommandEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            throw new ArgumentException("Custom command name cannot be empty.", nameof(entry));
        }
        if (string.IsNullOrWhiteSpace(entry.Command))
        {
            throw new ArgumentException("Custom command text cannot be empty.", nameof(entry));
        }
        if (entry.Arguments is { Count: > CustomCommandEntry.MaxArguments })
        {
            throw new ArgumentException(
                $"Custom commands support at most {CustomCommandEntry.MaxArguments} arguments.",
                nameof(entry));
        }
        if (entry.Arguments is not null)
        {
            foreach (var arg in entry.Arguments)
            {
                if (arg is null || string.IsNullOrWhiteSpace(arg.Name))
                {
                    throw new ArgumentException("Custom command argument name cannot be empty.", nameof(entry));
                }
            }
        }
    }

    private CustomCommandEntry NormalizeEntry(CustomCommandEntry entry, bool isNew, bool clampArguments)
    {
        var now = _clock();
        var rawArgs = entry.Arguments ?? [];
        var normalizedArgs = new List<CustomCommandArgument>(Math.Min(rawArgs.Count, CustomCommandEntry.MaxArguments));

        foreach (var arg in rawArgs)
        {
            if (arg is null || string.IsNullOrWhiteSpace(arg.Name)) continue;
            if (clampArguments && normalizedArgs.Count >= CustomCommandEntry.MaxArguments) break;

            normalizedArgs.Add(new CustomCommandArgument(
                Name: arg.Name.Trim(),
                Placeholder: string.IsNullOrWhiteSpace(arg.Placeholder) ? null : arg.Placeholder.Trim(),
                DefaultValue: string.IsNullOrWhiteSpace(arg.DefaultValue) ? null : arg.DefaultValue,
                Optional: arg.Optional));
        }

        return entry with
        {
            Id = isNew || string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id.Trim(),
            Name = entry.Name.Trim(),
            Command = entry.Command.Trim(),
            WorkingDirectory = string.IsNullOrWhiteSpace(entry.WorkingDirectory) ? null : entry.WorkingDirectory.Trim(),
            Arguments = normalizedArgs,
            Alias = string.IsNullOrWhiteSpace(entry.Alias) ? null : entry.Alias.Trim(),
            IconGlyph = string.IsNullOrWhiteSpace(entry.IconGlyph) ? null : entry.IconGlyph.Trim(),
            IconTint = string.IsNullOrWhiteSpace(entry.IconTint) ? null : entry.IconTint.Trim(),
            CreatedAt = entry.CreatedAt == default ? now : entry.CreatedAt,
            UpdatedAt = entry.UpdatedAt == default ? now : entry.UpdatedAt,
        };
    }

    private static IReadOnlyList<CustomCommandEntry> DecodeEntries(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            return doc.RootElement.Deserialize<List<CustomCommandEntry>>(JsonOptions) ?? [];
        }

        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            if (doc.RootElement.TryGetProperty("commands", out var prop)
                || doc.RootElement.TryGetProperty("Commands", out prop))
            {
                return prop.Deserialize<List<CustomCommandEntry>>(JsonOptions) ?? [];
            }

            throw new JsonException("Expected a JSON array or an object with a 'commands' property.");
        }

        throw new JsonException("Expected a JSON object or array for custom commands.");
    }

    private void Commit()
    {
        SortAndRebuildProfiles();
        Revision++;
        if (_filePath is not null)
        {
            AtomicFile.WriteAllText(_filePath, ExportJson());
        }
    }

    private void SortAndRebuildProfiles()
    {
        _entries.Sort(CustomCommandEntry.CompareDisplayOrder);
        _profiles.Clear();
        foreach (var entry in _entries)
        {
            _profiles[entry.Id] = BuildProfile(entry);
        }
    }

    private static SearchProfile BuildProfile(CustomCommandEntry entry)
    {
        var alternates = new List<string>();
        if (!string.IsNullOrWhiteSpace(entry.Alias)) alternates.Add(entry.Alias);

        var keywords = new List<string>
        {
            entry.Shell.ToString(),
        };

        var profile = EntryNaming.Profile(new EntryNaming.Sources(entry.Name)
        {
            AlternateTitles = alternates,
            Keywords = keywords,
        });

        // Also keep direct (non-transliterated) folded name so direct CJK queries match alongside Pinyin.
        var directName = new SearchText(entry.Name, transliterated: false);
        if (!directName.IsEmpty && !directName.Equals(profile.Title))
        {
            var expandedAlternates = new List<SearchText>(profile.AlternateTitles.Count + 1) { directName };
            expandedAlternates.AddRange(profile.AlternateTitles);
            return profile with { AlternateTitles = expandedAlternates };
        }

        return profile;
    }
}
