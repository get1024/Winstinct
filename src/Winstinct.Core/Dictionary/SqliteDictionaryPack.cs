using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Winstinct.Core.Dictionary;

/// <summary>
/// Read-only SQLite dictionary pack reader supporting user-installed offline WordNet/Wiktionary <c>.db</c> packs
/// placed in <c>%LOCALAPPDATA%\Winstinct\dictionary\</c>.
/// </summary>
/// <remarks>
/// Automatically detects either:
/// <list type="bullet">
///   <item><description>Single-table schema (<c>entries</c>, <c>dictionary</c>, or <c>words</c>) with <c>word</c>, <c>definition</c>, and optional <c>phonetic</c>, <c>part_of_speech</c>/<c>pos</c>, <c>chinese_gloss</c>, <c>example</c>, <c>synonyms</c>, <c>antonyms</c>.</description></item>
///   <item><description>Two-table normalized schema (<c>words(id, word, phonetic)</c> joined with <c>senses(word_id, part_of_speech, definition, ...)</c>).</description></item>
/// </list>
/// </remarks>
public sealed class SqliteDictionaryPack : IDisposable
{
    private static readonly string[] PosColumnCandidates = ["part_of_speech", "pos"];
    private static readonly string[] ChineseGlossColumnCandidates = ["chinese_gloss", "zh_gloss", "chinese", "translation"];

    private enum SchemaKind
    {
        FlatEntries,
        NormalizedWordsAndSenses,
    }

    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();
    private readonly SchemaKind _schemaKind;
    private readonly string _flatTableName;
    private readonly FlatColumns _flatColumns;
    private bool _disposed;

    public string FilePath { get; }
    public string PackName { get; }

    private sealed record FlatColumns(
        string Word,
        string? Phonetic,
        string? PartOfSpeech,
        string Definition,
        string? ChineseGloss,
        string? Example,
        string? Synonyms,
        string? Antonyms);

    private SqliteDictionaryPack(
        string filePath,
        SqliteConnection connection,
        SchemaKind schemaKind,
        string flatTableName,
        FlatColumns flatColumns)
    {
        FilePath = Path.GetFullPath(filePath);
        PackName = Path.GetFileNameWithoutExtension(FilePath);
        _connection = connection;
        _schemaKind = schemaKind;
        _flatTableName = flatTableName;
        _flatColumns = flatColumns;
    }

    /// <summary>Opens an existing SQLite dictionary pack in read-only mode.</summary>
    public static SqliteDictionaryPack Open(string dbPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        var fullPath = Path.GetFullPath(dbPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Dictionary pack not found: '{fullPath}'.", fullPath);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };

        var connection = new SqliteConnection(builder.ToString());
        try
        {
            connection.Open();
            var tables = ReadTables(connection);

            if (tables.Contains("words") && tables.Contains("senses"))
            {
                var wordCols = ReadColumns(connection, "words");
                var senseCols = ReadColumns(connection, "senses");
                if (wordCols.Contains("id") && wordCols.Contains("word")
                    && senseCols.Contains("word_id") && senseCols.Contains("definition"))
                {
                    var cols = new FlatColumns(
                        Word: "w.word",
                        Phonetic: wordCols.Contains("phonetic") ? "w.phonetic" : null,
                        PartOfSpeech: PickFirst(senseCols, PosColumnCandidates) is { } pos ? $"s.{pos}" : null,
                        Definition: "s.definition",
                        ChineseGloss: PickFirst(senseCols, ChineseGlossColumnCandidates) is { } zh ? $"s.{zh}" : null,
                        Example: senseCols.Contains("example") ? "s.example" : null,
                        Synonyms: senseCols.Contains("synonyms") ? "s.synonyms" : null,
                        Antonyms: senseCols.Contains("antonyms") ? "s.antonyms" : null);
                    return new SqliteDictionaryPack(fullPath, connection, SchemaKind.NormalizedWordsAndSenses, "words", cols);
                }
            }

            foreach (var candidateTable in new[] { "entries", "dictionary", "lexicon", "words" })
            {
                if (!tables.Contains(candidateTable)) continue;
                var cols = ReadColumns(connection, candidateTable);
                var wordCol = PickFirst(cols, "word", "headword", "term");
                var defCol = PickFirst(cols, "definition", "gloss", "meaning");
                if (wordCol is null || defCol is null) continue;

                var flat = new FlatColumns(
                    Word: wordCol,
                    Phonetic: PickFirst(cols, "phonetic", "ipa", "pronunciation"),
                    PartOfSpeech: PickFirst(cols, PosColumnCandidates),
                    Definition: defCol,
                    ChineseGloss: PickFirst(cols, ChineseGlossColumnCandidates),
                    Example: PickFirst(cols, "example", "example_sentence"),
                    Synonyms: PickFirst(cols, "synonyms"),
                    Antonyms: PickFirst(cols, "antonyms"));
                return new SqliteDictionaryPack(fullPath, connection, SchemaKind.FlatEntries, candidateTable, flat);
            }

            throw new InvalidDataException(
                $"SQLite file '{Path.GetFileName(fullPath)}' does not contain a recognized dictionary table schema.");
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Creates a canonical Winstinct SQLite dictionary pack at <paramref name="dbPath"/>.</summary>
    public static void CreatePack(string dbPath, IEnumerable<DictionaryEntry> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentNullException.ThrowIfNull(entries);

        var fullPath = Path.GetFullPath(dbPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };

        using var conn = new SqliteConnection(builder.ToString());
        conn.Open();

        using var tx = conn.BeginTransaction();
        using (var ddl = conn.CreateCommand())
        {
            ddl.Transaction = tx;
            ddl.CommandText = """
                CREATE TABLE entries (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    word TEXT NOT NULL,
                    phonetic TEXT,
                    part_of_speech TEXT NOT NULL,
                    definition TEXT NOT NULL,
                    chinese_gloss TEXT,
                    example TEXT,
                    synonyms TEXT,
                    antonyms TEXT
                );
                CREATE INDEX idx_entries_word ON entries(word COLLATE NOCASE);
                """;
            ddl.ExecuteNonQuery();
        }

        using (var insert = conn.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO entries (word, phonetic, part_of_speech, definition, chinese_gloss, example, synonyms, antonyms)
                VALUES ($word, $phonetic, $pos, $def, $zh, $ex, $syn, $ant);
                """;

            var pWord = insert.Parameters.Add("$word", SqliteType.Text);
            var pPhonetic = insert.Parameters.Add("$phonetic", SqliteType.Text);
            var pPos = insert.Parameters.Add("$pos", SqliteType.Text);
            var pDef = insert.Parameters.Add("$def", SqliteType.Text);
            var pZh = insert.Parameters.Add("$zh", SqliteType.Text);
            var pEx = insert.Parameters.Add("$ex", SqliteType.Text);
            var pSyn = insert.Parameters.Add("$syn", SqliteType.Text);
            var pAnt = insert.Parameters.Add("$ant", SqliteType.Text);

            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Word)) continue;
                foreach (var sense in entry.Senses)
                {
                    if (string.IsNullOrWhiteSpace(sense.Definition)) continue;
                    pWord.Value = entry.Word.Trim();
                    pPhonetic.Value = (object?)entry.Phonetic ?? DBNull.Value;
                    pPos.Value = string.IsNullOrWhiteSpace(sense.PartOfSpeech) ? "noun" : sense.PartOfSpeech.Trim();
                    pDef.Value = sense.Definition.Trim();
                    pZh.Value = (object?)sense.ChineseGloss ?? DBNull.Value;
                    pEx.Value = (object?)sense.Example ?? DBNull.Value;
                    pSyn.Value = sense.Synonyms.Count > 0 ? JsonSerializer.Serialize(sense.Synonyms) : DBNull.Value;
                    pAnt.Value = sense.Antonyms.Count > 0 ? JsonSerializer.Serialize(sense.Antonyms) : DBNull.Value;
                    insert.ExecuteNonQuery();
                }
            }
        }

        tx.Commit();
    }

    /// <summary>Counts distinct headwords stored in this pack.</summary>
    public int CountWords()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = _schemaKind == SchemaKind.NormalizedWordsAndSenses
                ? "SELECT COUNT(DISTINCT word COLLATE NOCASE) FROM words;"
                : $"SELECT COUNT(DISTINCT {_flatColumns.Word} COLLATE NOCASE) FROM {_flatTableName};";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    /// <summary>Looks up a single headword case-insensitively.</summary>
    public DictionaryEntry? Lookup(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return null;
        var needle = word.Trim();

        lock (_gate)
        {
            ThrowIfDisposed();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = BuildSelectSql(isPrefix: false);
            cmd.Parameters.AddWithValue("$word", needle);

            var entries = ReadEntries(cmd);
            return entries.Count > 0 ? entries[0] : null;
        }
    }

    /// <summary>Finds headwords starting with <paramref name="prefix"/> (case-insensitive).</summary>
    public IReadOnlyList<DictionaryEntry> PrefixSearch(string prefix, int limit = 20)
    {
        if (string.IsNullOrWhiteSpace(prefix) || limit <= 0) return [];
        var escaped = EscapeLike(prefix.Trim()) + "%";

        lock (_gate)
        {
            ThrowIfDisposed();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = BuildSelectSql(isPrefix: true);
            cmd.Parameters.AddWithValue("$prefix", escaped);
            cmd.Parameters.AddWithValue("$rowLimit", Math.Max(limit * 6, limit));

            var entries = ReadEntries(cmd);
            return entries.Count > limit ? entries.GetRange(0, limit) : entries;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _connection.Close();
            _connection.Dispose();
        }
    }

    private string BuildSelectSql(bool isPrefix)
    {
        var phoneticExpr = _flatColumns.Phonetic ?? "NULL";
        var posExpr = _flatColumns.PartOfSpeech ?? "'noun'";
        var zhExpr = _flatColumns.ChineseGloss ?? "NULL";
        var exExpr = _flatColumns.Example ?? "NULL";
        var synExpr = _flatColumns.Synonyms ?? "NULL";
        var antExpr = _flatColumns.Antonyms ?? "NULL";

        var fromClause = _schemaKind == SchemaKind.NormalizedWordsAndSenses
            ? "FROM words w JOIN senses s ON s.word_id = w.id"
            : $"FROM {_flatTableName}";

        var whereClause = isPrefix
            ? $"WHERE {_flatColumns.Word} LIKE $prefix ESCAPE '\\' COLLATE NOCASE ORDER BY LENGTH({_flatColumns.Word}) ASC, {_flatColumns.Word} COLLATE NOCASE ASC LIMIT $rowLimit;"
            : $"WHERE {_flatColumns.Word} = $word COLLATE NOCASE;";

        return $"""
            SELECT {_flatColumns.Word}, {phoneticExpr}, {posExpr}, {_flatColumns.Definition}, {zhExpr}, {exExpr}, {synExpr}, {antExpr}
            {fromClause}
            {whereClause}
            """;
    }

    private static List<DictionaryEntry> ReadEntries(SqliteCommand cmd)
    {
        var order = new List<string>();
        var grouped = new Dictionary<string, (string Word, string? Phonetic, List<DictionarySense> Senses)>(StringComparer.OrdinalIgnoreCase);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var word = reader.GetString(0).Trim();
            if (word.Length == 0) continue;

            var phonetic = reader.IsDBNull(1) ? null : NormalizeOptional(reader.GetString(1));
            var pos = reader.IsDBNull(2) ? "noun" : (NormalizeOptional(reader.GetString(2)) ?? "noun");
            var def = reader.IsDBNull(3) ? string.Empty : reader.GetString(3).Trim();
            if (def.Length == 0) continue;

            var zh = reader.IsDBNull(4) ? null : NormalizeOptional(reader.GetString(4));
            var example = reader.IsDBNull(5) ? null : NormalizeOptional(reader.GetString(5));
            var synonyms = reader.IsDBNull(6) ? [] : ParseWordList(reader.GetString(6));
            var antonyms = reader.IsDBNull(7) ? [] : ParseWordList(reader.GetString(7));

            if (!grouped.TryGetValue(word, out var bucket))
            {
                order.Add(word);
                bucket = (word, phonetic, []);
                grouped[word] = bucket;
            }
            else if (bucket.Phonetic is null && phonetic is not null)
            {
                grouped[word] = (bucket.Word, phonetic, bucket.Senses);
            }

            grouped[word].Senses.Add(new DictionarySense(pos, def, zh, example, synonyms, antonyms));
        }

        var result = new List<DictionaryEntry>(order.Count);
        foreach (var key in order)
        {
            var item = grouped[key];
            result.Add(new DictionaryEntry(item.Word, item.Phonetic, item.Senses));
        }
        return result;
    }

    private static IReadOnlyList<string> ParseWordList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<string>>(trimmed);
                if (parsed is not null)
                {
                    return parsed
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Select(s => s.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
            }
            catch (JsonException)
            {
                // Fall back to delimiter splitting below.
            }
        }

        return trimmed
            .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string EscapeLike(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static HashSet<string> ReadTables(SqliteConnection conn)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table', 'view');";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }
        return tables;
    }

    private static HashSet<string> ReadColumns(SqliteConnection conn, string tableName)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cols.Add(reader.GetString(1));
        }
        return cols;
    }

    private static string? PickFirst(HashSet<string> available, params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (available.Contains(candidate)) return candidate;
        }
        return null;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
