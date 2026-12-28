using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.Dictionary;

/// <summary>
/// Zero-network bilingual English-Chinese dictionary and thesaurus engine with built-in curated lexicon,
/// English morphological stemmer fallback, <see cref="LauncherOrder.Ranked"/> prefix/fuzzy suggestions,
/// and optional external SQLite dictionary packs (<c>%LOCALAPPDATA%\Spotright\dictionary\*.db</c>).
/// </summary>
public sealed class DictionaryEngine : IDisposable
{
    private static readonly Lazy<IReadOnlyList<DictionaryEntry>> BuiltInListLazy =
        new(BuiltInLexicon.BuildAll);

    private static readonly Lazy<Dictionary<string, DictionaryEntry>> BuiltInByWordLazy =
        new(() => BuiltInListLazy.Value.ToDictionary(e => e.Word, StringComparer.OrdinalIgnoreCase));

    private static readonly Lazy<Dictionary<string, SearchProfile>> BuiltInProfilesLazy =
        new(() => BuiltInListLazy.Value.ToDictionary(e => e.Word, BuildSearchProfile, StringComparer.OrdinalIgnoreCase));

    private static readonly Dictionary<string, string[]> IrregularForms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ran"] = ["run"],
        ["went"] = ["go"],
        ["gone"] = ["go"],
        ["better"] = ["good"],
        ["best"] = ["good"],
        ["worse"] = ["bad"],
        ["worst"] = ["bad"],
        ["written"] = ["write"],
        ["wrote"] = ["write"],
        ["built"] = ["build"],
        ["made"] = ["make"],
        ["found"] = ["find"],
        ["kept"] = ["keep"],
        ["sent"] = ["send"],
        ["spent"] = ["spend"],
        ["thought"] = ["think"],
        ["began"] = ["begin"],
        ["begun"] = ["begin"],
        ["took"] = ["take"],
        ["taken"] = ["take"],
        ["gave"] = ["give"],
        ["given"] = ["give"],
        ["knew"] = ["know"],
        ["known"] = ["know"],
        ["saw"] = ["see"],
        ["seen"] = ["see"],
        ["chose"] = ["choose"],
        ["chosen"] = ["choose"],
        ["broke"] = ["break"],
        ["broken"] = ["break"],
        ["spoke"] = ["speak"],
        ["spoken"] = ["speak"],
        ["drove"] = ["drive"],
        ["driven"] = ["drive"],
        ["held"] = ["hold"],
        ["led"] = ["lead"],
        ["said"] = ["say"],
        ["paid"] = ["pay"],
        ["met"] = ["meet"],
        ["indices"] = ["index"],
        ["matrices"] = ["matrix"],
        ["criteria"] = ["criterion"],
        ["analyses"] = ["analysis"],
        ["axes"] = ["axis"],
        ["leaves"] = ["leaf"],
        ["lives"] = ["life"],
        ["children"] = ["child"],
        ["people"] = ["person"],
        ["schemas"] = ["schema"],
        ["schemata"] = ["schema"],
        ["aliases"] = ["alias"],
        ["caches"] = ["cache"],
    };

    private readonly List<SqliteDictionaryPack> _packs = [];
    private readonly List<string> _packWarnings = [];
    private bool _disposed;

    /// <summary>Creates a purely in-memory dictionary engine backed by the built-in curated lexicon.</summary>
    public DictionaryEngine()
    {
    }

    /// <summary>
    /// Creates a dictionary engine combining the built-in lexicon with all valid <c>.db</c>/<c>.sqlite</c> packs
    /// found under <paramref name="packDirectory"/>.
    /// </summary>
    public DictionaryEngine(string? packDirectory)
    {
        if (string.IsNullOrWhiteSpace(packDirectory) || !Directory.Exists(packDirectory))
        {
            return;
        }

        var files = Directory.EnumerateFiles(packDirectory, "*.db", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(packDirectory, "*.sqlite", SearchOption.TopDirectoryOnly))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

        LoadPacks(files);
    }

    /// <summary>Creates a dictionary engine loading specific external SQLite pack file paths.</summary>
    public DictionaryEngine(IEnumerable<string> packPaths)
    {
        ArgumentNullException.ThrowIfNull(packPaths);
        LoadPacks(packPaths);
    }

    /// <summary>Returns the standard per-user folder for optional external SQLite dictionary packs.</summary>
    public static string GetDefaultPackDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spotright", "dictionary");

    /// <summary>All built-in curated bilingual lexicon entries.</summary>
    public static IReadOnlyList<DictionaryEntry> BuiltInEntries => BuiltInListLazy.Value;

    /// <summary>Number of successfully opened external SQLite dictionary packs.</summary>
    public int LoadedPackCount => _packs.Count;

    /// <summary>Non-fatal diagnostics recorded while opening external SQLite packs.</summary>
    public IReadOnlyList<string> PackLoadWarnings => _packWarnings;

    /// <summary>
    /// Looks up <paramref name="word"/> across external SQLite packs and the built-in lexicon.
    /// Falls back to English morphological stemming (for example, <c>running -&gt; run</c>, <c>studies -&gt; study</c>,
    /// <c>boxes -&gt; box</c>, <c>quickly -&gt; quick</c>, <c>deployed -&gt; deploy</c>) when no exact headword matches.
    /// </summary>
    public DictionaryLookupResult? Lookup(string? word, DictionaryScope scope = DictionaryScope.All)
    {
        ThrowIfDisposed();
        var normalized = NormalizeWord(word);
        if (normalized.Length == 0) return null;

        if (TryLookupExact(normalized, scope, out var exactEntry, out var exactSource))
        {
            return new DictionaryLookupResult(exactEntry, normalized, StemmedFrom: null, exactSource);
        }

        foreach (var stem in GenerateStemCandidates(normalized))
        {
            if (TryLookupExact(stem, scope, out var stemmedEntry, out var stemmedSource))
            {
                return new DictionaryLookupResult(stemmedEntry, normalized, StemmedFrom: normalized, stemmedSource);
            }
        }

        return null;
    }

    /// <summary>
    /// Returns ranked prefix and fuzzy suggestions across both external SQLite packs and the built-in lexicon
    /// using <see cref="LauncherOrder.Ranked"/>.
    /// </summary>
    public IReadOnlyList<DictionaryEntry> Suggest(
        string? query,
        DictionaryScope scope = DictionaryScope.All,
        int limit = 15,
        SearchSensitivity sensitivity = SearchSensitivity.Medium)
    {
        ThrowIfDisposed();
        if (limit <= 0) return [];

        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return BuiltInEntries
                .Select(e => FilterByScope(e, scope))
                .Where(e => e is not null)
                .Take(limit)
                .Cast<DictionaryEntry>()
                .ToList();
        }

        var parsed = new LauncherOrder.Query(trimmed);
        if (parsed.IsEmpty) return [];

        var candidateMap = new Dictionary<string, DictionaryEntry>(StringComparer.OrdinalIgnoreCase);

        // Include exact or stemmed match first so inflected queries (e.g. "deployed") surface their base headword cleanly.
        var directHit = Lookup(trimmed, scope);
        if (directHit is not null)
        {
            candidateMap[directHit.Entry.Word] = directHit.Entry;
        }

        // Pull prefix candidates from external SQLite packs.
        var normalizedPrefix = NormalizeWord(trimmed);
        if (normalizedPrefix.Length > 0 && _packs.Count > 0)
        {
            foreach (var pack in _packs)
            {
                foreach (var packEntry in pack.PrefixSearch(normalizedPrefix, Math.Max(limit * 2, 20)))
                {
                    var scoped = FilterByScope(packEntry, scope);
                    if (scoped is null) continue;
                    candidateMap[scoped.Word] = candidateMap.TryGetValue(scoped.Word, out var existing)
                        ? MergeEntries(existing, scoped)
                        : scoped;
                }
            }
        }

        // Rank built-in lexicon candidates via LauncherOrder.Ranked.
        var builtInRanked = LauncherOrder.Ranked(
            BuiltInEntries,
            parsed,
            sensitivity,
            Math.Max(limit * 2, 30),
            e => BuiltInProfilesLazy.Value.TryGetValue(e.Word, out var p) ? p : BuildSearchProfile(e),
            e => new LauncherOrder.Signals(null, LauncherUsage.Unused, 1, e.Word));

        foreach (var entry in builtInRanked)
        {
            var scoped = FilterByScope(entry, scope);
            if (scoped is null) continue;
            candidateMap[scoped.Word] = candidateMap.TryGetValue(scoped.Word, out var existing)
                ? MergeEntries(existing, scoped)
                : scoped;
        }

        if (candidateMap.Count == 0) return [];

        // Re-rank merged external + built-in pool via LauncherOrder.Ranked, pinning any direct/stemmed hit at index 0.
        var pool = candidateMap.Values.ToList();
        var finalRanked = LauncherOrder.Ranked(
            pool,
            parsed,
            sensitivity,
            limit,
            e => BuiltInProfilesLazy.Value.TryGetValue(e.Word, out var p) ? p : BuildSearchProfile(e),
            e => new LauncherOrder.Signals(null, LauncherUsage.Unused, 1, e.Word));

        if (directHit is not null)
        {
            var existingIdx = finalRanked.FindIndex(e => string.Equals(e.Word, directHit.Entry.Word, StringComparison.OrdinalIgnoreCase));
            if (existingIdx > 0)
            {
                var item = finalRanked[existingIdx];
                finalRanked.RemoveAt(existingIdx);
                finalRanked.Insert(0, item);
            }
            else if (existingIdx < 0)
            {
                finalRanked.Insert(0, directHit.Entry);
                if (finalRanked.Count > limit) finalRanked.RemoveAt(finalRanked.Count - 1);
            }
        }

        return finalRanked;
    }

    /// <summary>
    /// Generates ordered English base-word stem candidates for an inflected word
    /// (for example: <c>running -&gt; run</c>, <c>studies -&gt; study</c>, <c>boxes -&gt; box</c>,
    /// <c>quickly -&gt; quick</c>, <c>deployed -&gt; deploy</c>).
    /// </summary>
    public static IReadOnlyList<string> GenerateStemCandidates(string rawWord)
    {
        var word = NormalizeWord(rawWord);
        if (word.Length < 3) return [];

        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { word };

        void Add(string candidate)
        {
            if (candidate.Length >= 2 && seen.Add(candidate))
            {
                candidates.Add(candidate);
            }
        }

        // 1. Irregular English inflections.
        if (IrregularForms.TryGetValue(word, out var irregulars))
        {
            foreach (var form in irregulars) Add(form);
        }

        // 2. -ies -> -y (studies -> study, queries -> query).
        if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal))
        {
            Add(word[..^3] + "y");
        }

        // 3. -ied -> -y (studied -> study, verified -> verify).
        if (word.Length > 4 && word.EndsWith("ied", StringComparison.Ordinal))
        {
            Add(word[..^3] + "y");
        }

        // 4. -ier / -iest -> -y (happier -> happy, easiest -> easy).
        if (word.Length > 5 && word.EndsWith("iest", StringComparison.Ordinal))
        {
            Add(word[..^4] + "y");
        }
        if (word.Length > 4 && word.EndsWith("ier", StringComparison.Ordinal))
        {
            Add(word[..^3] + "y");
        }

        // 5. -ily -> -y (happily -> happy, easily -> easy).
        if (word.Length > 4 && word.EndsWith("ily", StringComparison.Ordinal))
        {
            Add(word[..^3] + "y");
        }

        // 6. -ing (running -> run, creating -> create, deploying -> deploy, tying -> tie).
        if (word.Length > 4 && word.EndsWith("ing", StringComparison.Ordinal))
        {
            var stem = word[..^3];
            if (stem.Length >= 3 && IsDoubledConsonant(stem))
            {
                Add(stem[..^1]);
            }
            Add(stem);
            Add(stem + "e");
            if (stem.EndsWith('y') && stem.Length >= 2)
            {
                Add(stem[..^1] + "ie");
            }
        }

        // 7. -ed (deployed -> deploy, stopped -> stop, created -> create, cached -> cache).
        if (word.Length > 3 && word.EndsWith("ed", StringComparison.Ordinal))
        {
            var stem = word[..^2];
            if (stem.Length >= 3 && IsDoubledConsonant(stem))
            {
                Add(stem[..^1]);
            }
            Add(stem);
            Add(stem + "e");
        }

        // 8. -es (boxes -> box, patches -> patch, processes -> process, caches -> cache).
        if (word.Length > 3 && word.EndsWith("es", StringComparison.Ordinal))
        {
            var stem = word[..^2];
            if (stem.EndsWith('s') || stem.EndsWith('x') || stem.EndsWith('z')
                || stem.EndsWith("ch", StringComparison.Ordinal) || stem.EndsWith("sh", StringComparison.Ordinal))
            {
                Add(stem);
            }
            Add(word[..^1]); // caches -> cache, notes -> note
            Add(stem);
        }

        // 9. -s plural / 3rd-person singular (runs -> run, deploys -> deploy).
        if (word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal))
        {
            Add(word[..^1]);
        }

        // 10. -er / -est (faster -> fast, simpler -> simple, bigger -> big).
        if (word.Length > 4 && word.EndsWith("est", StringComparison.Ordinal))
        {
            var stem = word[..^3];
            if (stem.Length >= 3 && IsDoubledConsonant(stem))
            {
                Add(stem[..^1]);
            }
            Add(stem);
            Add(stem + "e");
        }
        if (word.Length > 3 && word.EndsWith("er", StringComparison.Ordinal))
        {
            var stem = word[..^2];
            if (stem.Length >= 3 && IsDoubledConsonant(stem))
            {
                Add(stem[..^1]);
            }
            Add(stem);
            Add(stem + "e");
        }

        // 11. -ly adverbs (quickly -> quick, dynamically -> dynamic, reliably -> reliable).
        if (word.Length > 4 && word.EndsWith("ically", StringComparison.Ordinal))
        {
            Add(word[..^4]); // dynamically -> dynamic
        }
        if (word.Length > 4 && word.EndsWith("bly", StringComparison.Ordinal))
        {
            Add(word[..^1] + "e"); // reliably -> reliable
        }
        if (word.Length > 3 && word.EndsWith("ly", StringComparison.Ordinal))
        {
            Add(word[..^2]); // quickly -> quick
        }

        // 12. Common derivational suffixes (-ness, -ment, -ation, -tion).
        if (word.Length > 5 && word.EndsWith("ness", StringComparison.Ordinal))
        {
            var stem = word[..^4];
            Add(stem);
            if (stem.EndsWith('i')) Add(stem[..^1] + "y");
        }
        if (word.Length > 5 && word.EndsWith("ment", StringComparison.Ordinal))
        {
            Add(word[..^4]);
        }
        if (word.Length > 6 && word.EndsWith("ation", StringComparison.Ordinal))
        {
            var stem = word[..^5];
            Add(stem);
            Add(stem + "e");
        }
        if (word.Length > 5 && word.EndsWith("ion", StringComparison.Ordinal))
        {
            var stem = word[..^3];
            Add(stem);
            Add(stem + "e");
        }
        if (word.Length > 5 && word.EndsWith("tion", StringComparison.Ordinal))
        {
            var stem = word[..^4];
            Add(stem + "t");
            Add(stem + "te");
        }

        return candidates;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var pack in _packs)
        {
            pack.Dispose();
        }
        _packs.Clear();
    }

    private void LoadPacks(IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) continue;
            try
            {
                _packs.Add(SqliteDictionaryPack.Open(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
            {
                _packWarnings.Add($"Skipped dictionary pack '{Path.GetFileName(file)}': {ex.Message}");
            }
        }
    }

    private bool TryLookupExact(string normalizedWord, DictionaryScope scope, out DictionaryEntry entry, out string source)
    {
        DictionaryEntry? combined = null;
        var hasBuiltIn = false;
        var packSources = new List<string>();

        if (BuiltInByWordLazy.Value.TryGetValue(normalizedWord, out var builtIn))
        {
            combined = builtIn;
            hasBuiltIn = true;
        }

        foreach (var pack in _packs)
        {
            var external = pack.Lookup(normalizedWord);
            if (external is null) continue;
            packSources.Add(pack.PackName);
            combined = combined is null ? external : MergeEntries(combined, external);
        }

        if (combined is null)
        {
            entry = null!;
            source = string.Empty;
            return false;
        }

        var filtered = FilterByScope(combined, scope);
        if (filtered is null)
        {
            entry = null!;
            source = string.Empty;
            return false;
        }

        entry = filtered;
        source = (hasBuiltIn, packSources.Count) switch
        {
            (true, 0) => "built-in",
            (false, > 0) => string.Join('+', packSources),
            _ => "built-in+" + string.Join('+', packSources),
        };
        return true;
    }

    private static DictionaryEntry? FilterByScope(DictionaryEntry entry, DictionaryScope scope)
    {
        if (scope == DictionaryScope.All) return entry;

        if (scope == DictionaryScope.Dictionary)
        {
            var defSenses = entry.Senses.Where(s => !string.IsNullOrWhiteSpace(s.Definition)).ToList();
            return defSenses.Count > 0 ? entry with { Senses = defSenses } : null;
        }

        // DictionaryScope.Thesaurus
        var thesaurusSenses = entry.Senses
            .Where(s => s.Synonyms.Count > 0 || s.Antonyms.Count > 0)
            .ToList();
        return thesaurusSenses.Count > 0 ? entry with { Senses = thesaurusSenses } : null;
    }

    private static DictionaryEntry MergeEntries(DictionaryEntry primary, DictionaryEntry secondary)
    {
        var phonetic = !string.IsNullOrWhiteSpace(primary.Phonetic) ? primary.Phonetic : secondary.Phonetic;
        var senses = new List<DictionarySense>(primary.Senses);
        var seenDefs = new HashSet<string>(
            primary.Senses.Select(s => $"{s.PartOfSpeech}|{s.Definition}"),
            StringComparer.OrdinalIgnoreCase);

        foreach (var sense in secondary.Senses)
        {
            if (seenDefs.Add($"{sense.PartOfSpeech}|{sense.Definition}"))
            {
                senses.Add(sense);
            }
        }

        return new DictionaryEntry(primary.Word, phonetic, senses);
    }

    private static SearchProfile BuildSearchProfile(DictionaryEntry entry)
    {
        var alternates = new List<string>();
        var keywords = new List<string>();

        foreach (var sense in entry.Senses)
        {
            if (!string.IsNullOrWhiteSpace(sense.ChineseGloss))
            {
                alternates.Add(sense.ChineseGloss);
                keywords.Add(sense.ChineseGloss);
            }
            foreach (var syn in sense.Synonyms)
            {
                if (!string.IsNullOrWhiteSpace(syn)) keywords.Add(syn);
            }
        }

        return EntryNaming.Profile(new EntryNaming.Sources(entry.Word)
        {
            AlternateTitles = alternates,
            Subtitle = entry.Senses.Count > 0 ? entry.Senses[0].ChineseGloss : null,
            Keywords = keywords,
        });
    }

    private static string NormalizeWord(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var trimmed = raw.Trim().Trim('"', '\'', '.', ',', '!', '?', ';', ':', '(', ')', '[', ']');
        return trimmed.ToLowerInvariant();
    }

    private static bool IsDoubledConsonant(string stem)
    {
        var last = stem[^1];
        if (last != stem[^2]) return false;
        return last is >= 'b' and <= 'z' && last is not ('a' or 'e' or 'i' or 'o' or 'u' or 'l' or 's' or 'z');
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
