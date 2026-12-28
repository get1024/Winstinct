using Microsoft.Data.Sqlite;
using Spotright.Core.Dictionary;
using Spotright.Core.Search;

namespace Spotright.Core.Tests.Dictionary;

public class DictionaryTests
{
    [Fact]
    public void BuiltInLexiconHasAtLeast250UniqueRichBilingualEntries()
    {
        var entries = DictionaryEngine.BuiltInEntries;
        Assert.True(entries.Count >= 250, $"Expected at least 250 built-in words, found {entries.Count}.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Word));
            Assert.True(seen.Add(entry.Word), $"Duplicate built-in word '{entry.Word}'.");
            Assert.False(string.IsNullOrWhiteSpace(entry.Phonetic), $"Missing phonetic for '{entry.Word}'.");
            Assert.NotEmpty(entry.Senses);
            foreach (var sense in entry.Senses)
            {
                Assert.False(string.IsNullOrWhiteSpace(sense.PartOfSpeech));
                Assert.False(string.IsNullOrWhiteSpace(sense.Definition));
                Assert.False(string.IsNullOrWhiteSpace(sense.ChineseGloss));
                Assert.False(string.IsNullOrWhiteSpace(sense.Example));
            }
        }
    }

    [Fact]
    public void ExactLookupNormalizesCaseAndPunctuation()
    {
        using var engine = new DictionaryEngine();

        var hit = engine.Lookup("  Algorithm. ");
        Assert.NotNull(hit);
        Assert.Equal("algorithm", hit.Entry.Word);
        Assert.False(hit.IsStemmed);
        Assert.Equal("built-in", hit.Source);
        Assert.NotNull(hit.Entry.Phonetic);
        Assert.Contains(hit.Entry.Senses, s => s.ChineseGloss is not null && s.ChineseGloss.Contains("算法"));

        Assert.Null(engine.Lookup(""));
        Assert.Null(engine.Lookup("   "));
        Assert.Null(engine.Lookup("xyzzyplughnonexistent"));
    }

    [Theory]
    [InlineData("running", "run")]
    [InlineData("studies", "study")]
    [InlineData("boxes", "box")]
    [InlineData("quickly", "quick")]
    [InlineData("deployed", "deploy")]
    [InlineData("stopping", "stop")]
    [InlineData("stopped", "stop")]
    [InlineData("creating", "create")]
    [InlineData("caching", "cache")]
    [InlineData("caches", "cache")]
    [InlineData("happiest", "happy")]
    [InlineData("happily", "happy")]
    [InlineData("dynamically", "dynamic")]
    [InlineData("reliably", "reliable")]
    [InlineData("simpler", "simple")]
    [InlineData("faster", "fast")]
    [InlineData("validation", "validate")]
    [InlineData("ran", "run")]
    [InlineData("better", "good")]
    [InlineData("written", "write")]
    [InlineData("built", "build")]
    [InlineData("indices", "index")]
    [InlineData("matrices", "matrix")]
    public void MorphologicalStemmerResolvesInflectedAndIrregularForms(string query, string expectedHeadword)
    {
        using var engine = new DictionaryEngine();

        var result = engine.Lookup(query);
        Assert.NotNull(result);
        Assert.Equal(expectedHeadword, result.Entry.Word);
        Assert.True(result.IsStemmed);
        Assert.Equal(query.ToLowerInvariant(), result.StemmedFrom);
    }

    [Fact]
    public void SuggestUsesLauncherOrderRankedForPrefixFuzzyChineseAndInflectedQueries()
    {
        using var engine = new DictionaryEngine();

        var prefix = engine.Suggest("alg", limit: 5);
        Assert.NotEmpty(prefix);
        Assert.Equal("algorithm", prefix[0].Word);

        var fuzzy = engine.Suggest("agthm", limit: 10, sensitivity: SearchSensitivity.Low);
        Assert.Contains(fuzzy, e => e.Word == "algorithm");

        var zhSuggest = engine.Suggest("算法", limit: 5);
        Assert.Contains(zhSuggest, e => e.Word == "algorithm");

        var pinyinSuggest = engine.Suggest("suanfa", limit: 5);
        Assert.Contains(pinyinSuggest, e => e.Word == "algorithm");

        var stemmedSuggest = engine.Suggest("deployed", limit: 5);
        Assert.NotEmpty(stemmedSuggest);
        Assert.Equal("deploy", stemmedSuggest[0].Word);
    }

    [Fact]
    public void ExternalSqlitePackIntegratesSeamlesslyWithBuiltInLexiconAndHandlesCorruptPacks()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"spotright-dict-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. Canonical flat-table SQLite pack with a new word, a thesaurus-less word, and an extra sense for "algorithm".
            var packPath = Path.Combine(tempDir, "wordnet-mini.db");
            SqliteDictionaryPack.CreatePack(packPath,
            [
                new DictionaryEntry(
                    "quixotic",
                    "/kwɪkˈsɒtɪk/",
                    [
                        new DictionarySense(
                            "adjective",
                            "Exceedingly idealistic, unrealistic, and impractical.",
                            "堂吉诃德式的；不切实际的",
                            "A quixotic quest to rewrite every compiler overnight.",
                            ["idealistic", "romantic", "visionary"],
                            ["pragmatic", "practical"]),
                    ]),
                new DictionaryEntry(
                    "obfuscate",
                    "/ˈɒbfʌskeɪt/",
                    [
                        new DictionarySense(
                            "verb",
                            "Deliberately make code or meaning unclear and difficult to understand.",
                            "混淆；使晦涩",
                            "Never obfuscate error paths in security-critical code.",
                            ["obscure", "muddle"],
                            ["clarify", "illuminate"]),
                    ]),
                new DictionaryEntry(
                    "monad",
                    "/ˈmɒnæd/",
                    [
                        new DictionarySense(
                            "noun",
                            "A functional programming abstraction sequencing computations with context.",
                            "单子",
                            "Result types behave like an error-propagating monad.",
                            [],
                            []),
                    ]),
                new DictionaryEntry(
                    "algorithm",
                    null,
                    [
                        new DictionarySense(
                            "noun",
                            "A mathematical decision procedure guaranteed to terminate.",
                            "计算过程",
                            "Euclid's algorithm computes greatest common divisors.",
                            ["computation"],
                            []),
                    ]),
            ]);

            // 2. Normalized two-table SQLite pack (words + senses).
            var normalizedPackPath = Path.Combine(tempDir, "wiktionary-two-table.db");
            CreateNormalizedPack(normalizedPackPath);

            // 3. Corrupt file that must be skipped safely with a warning.
            File.WriteAllText(Path.Combine(tempDir, "corrupt.db"), "not a sqlite database");

            using var engine = new DictionaryEngine(tempDir);
            Assert.Equal(2, engine.LoadedPackCount);
            Assert.Single(engine.PackLoadWarnings);

            // External-only word resolves directly.
            var quixotic = engine.Lookup("quixotic");
            Assert.NotNull(quixotic);
            Assert.Equal("quixotic", quixotic.Entry.Word);
            Assert.Equal("wordnet-mini", quixotic.Source);
            Assert.False(quixotic.IsStemmed);

            // Stemmer also resolves external pack words ("obfuscated" -> "obfuscate").
            var stemmedExternal = engine.Lookup("obfuscated");
            Assert.NotNull(stemmedExternal);
            Assert.Equal("obfuscate", stemmedExternal.Entry.Word);
            Assert.True(stemmedExternal.IsStemmed);

            // Normalized two-table pack works seamlessly.
            var epistemology = engine.Lookup("epistemology");
            Assert.NotNull(epistemology);
            Assert.Equal("epistemology", epistemology.Entry.Word);
            Assert.Equal("wiktionary-two-table", epistemology.Source);

            // Merged entry combines built-in + external pack senses without losing phonetics.
            var merged = engine.Lookup("algorithm");
            Assert.NotNull(merged);
            Assert.Equal("built-in+wordnet-mini", merged.Source);
            Assert.Equal(2, merged.Entry.Senses.Count);
            Assert.NotNull(merged.Entry.Phonetic);

            // DictionaryScope.Thesaurus excludes entries lacking synonyms/antonyms.
            Assert.NotNull(engine.Lookup("monad", DictionaryScope.Dictionary));
            Assert.Null(engine.Lookup("monad", DictionaryScope.Thesaurus));
            Assert.NotNull(engine.Lookup("quixotic", DictionaryScope.Thesaurus));

            // Prefix suggestions combine external packs and built-in words.
            var suggestions = engine.Suggest("quix", limit: 5);
            Assert.Contains(suggestions, e => e.Word == "quixotic");

            // SqliteDictionaryPack.CountWords and LIKE wildcard escaping.
            using var directPack = SqliteDictionaryPack.Open(packPath);
            Assert.Equal(4, directPack.CountWords());
            Assert.Empty(directPack.PrefixSearch("%"));
            Assert.Empty(directPack.PrefixSearch("_"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DefaultPackDirectoryPointsToLocalAppDataSpotrightDictionary()
    {
        var dir = DictionaryEngine.GetDefaultPackDirectory();
        Assert.EndsWith(Path.Combine("Spotright", "dictionary"), dir, StringComparison.OrdinalIgnoreCase);
    }

    private static void CreateNormalizedPack(string dbPath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        using var conn = new SqliteConnection(builder.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE words (id INTEGER PRIMARY KEY, word TEXT NOT NULL, phonetic TEXT);
            CREATE TABLE senses (
                id INTEGER PRIMARY KEY,
                word_id INTEGER NOT NULL,
                pos TEXT,
                definition TEXT NOT NULL,
                chinese_gloss TEXT,
                example TEXT,
                synonyms TEXT,
                antonyms TEXT
            );
            INSERT INTO words (id, word, phonetic) VALUES (1, 'epistemology', '/ɪˌpɪstəˈmɒlədʒi/');
            INSERT INTO senses (word_id, pos, definition, chinese_gloss, example, synonyms, antonyms)
            VALUES (1, 'noun', 'The branch of philosophy studying the nature and limits of knowledge.', '认识论', 'Epistemology examines how beliefs are justified.', 'theory of knowledge', '');
            """;
        cmd.ExecuteNonQuery();
    }
}
