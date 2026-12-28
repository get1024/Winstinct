using System.Text;
using Microsoft.Data.Sqlite;
using Spotright.Core.Search;

namespace Spotright.Core.Clipboard;

/// <summary>SQLite + FTS5 persistent store for clipboard history with deduplication, pinning, OCR indexing, and retention pruning.</summary>
public sealed class ClipboardStore : IDisposable
{
    private const int CurrentSchemaVersion = 1;

    private readonly SqliteConnection _connection;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _gate = new();
    private long _nextBumpSeq;
    private bool _disposed;

    public string DatabasePath { get; }

    public ClipboardStore(string dbPath)
        : this(dbPath, () => DateTimeOffset.UtcNow)
    {
    }

    public ClipboardStore(string dbPath, Func<DateTimeOffset> clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentNullException.ThrowIfNull(clock);

        DatabasePath = dbPath;
        _clock = clock;

        var isMemory = dbPath.Equals(":memory:", StringComparison.OrdinalIgnoreCase);
        if (!isMemory)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(dbPath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };

        _connection = new SqliteConnection(builder.ToString());
        _connection.Open();

        InitializeSchema(isMemory);
        _nextBumpSeq = ReadMaxBumpSeq() + 1;
    }

    /// <summary>Total number of stored clipboard entries.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM entries;";
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }
    }

    /// <summary>
    /// Inserts a new capture or bumps an existing entry matching its SHA-256 content hash,
    /// preserving <see cref="ClipboardEntry.IsPinned"/> and <see cref="ClipboardEntry.OcrText"/>.
    /// </summary>
    public ClipboardEntry AddOrBump(ClipboardCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);

        var classification = ClipboardClassifier.Classify(capture);
        var contentHash = ClipboardClassifier.ComputeHash(capture, classification.Kind);
        var now = _clock();
        var nowMs = now.ToUnixTimeMilliseconds();

        lock (_gate)
        {
            ThrowIfDisposed();

            var existing = FindByHashUnsafe(contentHash);
            if (existing is not null)
            {
                var bumpSeq = _nextBumpSeq++;
                var updatedSourceApp = string.IsNullOrWhiteSpace(capture.SourceApp)
                    ? existing.SourceApp
                    : capture.SourceApp;
                var preservedOcr = !string.IsNullOrEmpty(existing.OcrText)
                    ? existing.OcrText
                    : capture.OcrText;

                using var update = _connection.CreateCommand();
                update.CommandText = """
                    UPDATE entries
                    SET last_copied_at = $now,
                        copy_count = copy_count + 1,
                        bump_seq = $bumpSeq,
                        source_app = $sourceApp,
                        ocr_text = $ocrText
                    WHERE id = $id;
                    """;
                update.Parameters.AddWithValue("$now", nowMs);
                update.Parameters.AddWithValue("$bumpSeq", bumpSeq);
                update.Parameters.AddWithValue("$sourceApp", (object?)updatedSourceApp ?? DBNull.Value);
                update.Parameters.AddWithValue("$ocrText", (object?)preservedOcr ?? DBNull.Value);
                update.Parameters.AddWithValue("$id", existing.Id);
                update.ExecuteNonQuery();

                return existing with
                {
                    LastCopiedAt = DateTimeOffset.FromUnixTimeMilliseconds(nowMs),
                    CopyCount = existing.CopyCount + 1,
                    SourceApp = updatedSourceApp,
                    OcrText = preservedOcr,
                };
            }

            var filePaths = capture.FilePaths is { Count: > 0 }
                ? capture.FilePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray()
                : [];
            var serializedFiles = filePaths.Length > 0 ? string.Join('\n', filePaths) : string.Empty;
            var text = classification.Kind == ClipboardContentKind.Files && string.IsNullOrEmpty(capture.Text)
                ? (filePaths.Length > 0 ? serializedFiles : null)
                : capture.Text;
            var title = !string.IsNullOrWhiteSpace(capture.Title)
                ? capture.Title.Trim()
                : ClipboardClassifier.DeriveTitle(classification.Kind, text, filePaths, capture.ImageWidth, capture.ImageHeight);
            var (charCount, wordCount, lineCount) = ClipboardClassifier.ComputeTextMetrics(text);

            var id = Guid.NewGuid().ToString("N");
            var seq = _nextBumpSeq++;

            using var insert = _connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO entries (
                    id, kind, text, title, content_hash, source_app,
                    image_relative_path, image_width, image_height, file_paths,
                    color_argb, ocr_text, char_count, word_count, line_count,
                    is_pinned, created_at, last_copied_at, copy_count, bump_seq
                )
                VALUES (
                    $id, $kind, $text, $title, $contentHash, $sourceApp,
                    $imagePath, $imageWidth, $imageHeight, $filePaths,
                    $colorArgb, $ocrText, $charCount, $wordCount, $lineCount,
                    0, $createdAt, $lastCopiedAt, 1, $bumpSeq
                );
                """;
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$kind", (int)classification.Kind);
            insert.Parameters.AddWithValue("$text", (object?)text ?? DBNull.Value);
            insert.Parameters.AddWithValue("$title", title);
            insert.Parameters.AddWithValue("$contentHash", contentHash);
            insert.Parameters.AddWithValue("$sourceApp", (object?)capture.SourceApp ?? DBNull.Value);
            insert.Parameters.AddWithValue("$imagePath", (object?)capture.ImageRelativePath ?? DBNull.Value);
            insert.Parameters.AddWithValue("$imageWidth", (object?)capture.ImageWidth ?? DBNull.Value);
            insert.Parameters.AddWithValue("$imageHeight", (object?)capture.ImageHeight ?? DBNull.Value);
            insert.Parameters.AddWithValue("$filePaths", serializedFiles);
            insert.Parameters.AddWithValue("$colorArgb", classification.ColorArgb.HasValue ? (long)classification.ColorArgb.Value : DBNull.Value);
            insert.Parameters.AddWithValue("$ocrText", (object?)capture.OcrText ?? DBNull.Value);
            insert.Parameters.AddWithValue("$charCount", charCount);
            insert.Parameters.AddWithValue("$wordCount", wordCount);
            insert.Parameters.AddWithValue("$lineCount", lineCount);
            insert.Parameters.AddWithValue("$createdAt", nowMs);
            insert.Parameters.AddWithValue("$lastCopiedAt", nowMs);
            insert.Parameters.AddWithValue("$bumpSeq", seq);
            insert.ExecuteNonQuery();

            var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(nowMs);
            return new ClipboardEntry
            {
                Id = id,
                Kind = classification.Kind,
                Text = text,
                Title = title,
                ContentHash = contentHash,
                SourceApp = capture.SourceApp,
                ImageRelativePath = capture.ImageRelativePath,
                ImageWidth = capture.ImageWidth,
                ImageHeight = capture.ImageHeight,
                FilePaths = filePaths,
                ColorArgb = classification.ColorArgb,
                OcrText = capture.OcrText,
                CharCount = charCount,
                WordCount = wordCount,
                LineCount = lineCount,
                IsPinned = false,
                CreatedAt = timestamp,
                LastCopiedAt = timestamp,
                CopyCount = 1,
            };
        }
    }

    /// <summary>Looks up a single entry by its identifier.</summary>
    public ClipboardEntry? GetById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate)
        {
            ThrowIfDisposed();
            return FindByIdUnsafe(id);
        }
    }

    /// <summary>
    /// Searches clipboard entries. Empty queries order by <c>IsPinned DESC, LastCopiedAt DESC</c>.
    /// Non-empty queries combine FTS5 prefix search with folded substring fallback for reliable CJK and symbol matching.
    /// </summary>
    public IReadOnlyList<ClipboardEntry> Search(
        string query,
        ClipboardFilter filter = ClipboardFilter.All,
        int limit = 200)
    {
        if (limit <= 0) return [];
        var trimmed = (query ?? string.Empty).Trim();
        var kindFilter = filter.ToContentKind();

        lock (_gate)
        {
            ThrowIfDisposed();

            if (trimmed.Length == 0)
            {
                return QueryOrderedUnsafe(kindFilter, limit);
            }

            var foldedTokens = TokenizeFolded(trimmed);
            if (foldedTokens.Length == 0)
            {
                return QueryOrderedUnsafe(kindFilter, limit);
            }

            var requiresExactSymbolCheck = ContainsNonWordSymbols(trimmed);
            var results = new List<(ClipboardEntry Entry, long BumpSeq)>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);

            // Pass 1: FTS5 prefix match across title, text, ocr_text, source_app, and file_paths.
            var ftsQuery = BuildFtsPrefixQuery(trimmed);
            if (ftsQuery is not null)
            {
                foreach (var hit in QueryFtsUnsafe(ftsQuery, kindFilter, requiresExactSymbolCheck ? limit * 4 : limit))
                {
                    if (requiresExactSymbolCheck && !MatchesFoldedTokens(hit.Entry, foldedTokens))
                    {
                        continue;
                    }
                    if (seenIds.Add(hit.Entry.Id))
                    {
                        results.Add(hit);
                    }
                }
            }

            // Pass 2: Folded substring fallback so CJK infix/substrings, symbols, and full-width text always match.
            if (results.Count < limit || requiresExactSymbolCheck || ContainsNonAscii(trimmed))
            {
                foreach (var candidate in QueryAllForFallbackUnsafe(kindFilter))
                {
                    if (seenIds.Contains(candidate.Entry.Id)) continue;
                    if (!MatchesFoldedTokens(candidate.Entry, foldedTokens)) continue;
                    seenIds.Add(candidate.Entry.Id);
                    results.Add(candidate);
                }
            }

            results.Sort(CompareOrdered);
            if (results.Count > limit)
            {
                results.RemoveRange(limit, results.Count - limit);
            }

            return results.Select(r => r.Entry).ToList();
        }
    }

    /// <summary>Toggles <see cref="ClipboardEntry.IsPinned"/> on an entry and returns the updated entry, or <see langword="null"/> if not found.</summary>
    public ClipboardEntry? TogglePin(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate)
        {
            ThrowIfDisposed();
            var existing = FindByIdUnsafe(id);
            if (existing is null) return null;

            var nextPinned = !existing.IsPinned;
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE entries SET is_pinned = $pinned WHERE id = $id;";
            cmd.Parameters.AddWithValue("$pinned", nextPinned ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();

            return existing with { IsPinned = nextPinned };
        }
    }

    /// <summary>Rewrites the text of a text/link/color entry in place, updating classification, metrics, hash, and FTS5 index.</summary>
    public ClipboardEntry? UpdateText(string id, string newText)
    {
        ArgumentNullException.ThrowIfNull(newText);
        if (string.IsNullOrWhiteSpace(id)) return null;

        lock (_gate)
        {
            ThrowIfDisposed();
            var existing = FindByIdUnsafe(id);
            if (existing is null || existing.Kind is ClipboardContentKind.Image or ClipboardContentKind.Files)
            {
                return null;
            }

            var classification = ClipboardClassifier.ClassifyText(newText);
            var newHash = ClipboardClassifier.ComputeHash(newText);
            var newTitle = ClipboardClassifier.DeriveTitle(classification.Kind, newText, null, null, null);
            var (charCount, wordCount, lineCount) = ClipboardClassifier.ComputeTextMetrics(newText);

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                UPDATE entries
                SET kind = $kind,
                    text = $text,
                    title = $title,
                    content_hash = $hash,
                    color_argb = $colorArgb,
                    char_count = $charCount,
                    word_count = $wordCount,
                    line_count = $lineCount
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$kind", (int)classification.Kind);
            cmd.Parameters.AddWithValue("$text", newText);
            cmd.Parameters.AddWithValue("$title", newTitle);
            cmd.Parameters.AddWithValue("$hash", newHash);
            cmd.Parameters.AddWithValue("$colorArgb", classification.ColorArgb.HasValue ? (long)classification.ColorArgb.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$charCount", charCount);
            cmd.Parameters.AddWithValue("$wordCount", wordCount);
            cmd.Parameters.AddWithValue("$lineCount", lineCount);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();

            return existing with
            {
                Kind = classification.Kind,
                Text = newText,
                Title = newTitle,
                ContentHash = newHash,
                ColorArgb = classification.ColorArgb,
                CharCount = charCount,
                WordCount = wordCount,
                LineCount = lineCount,
            };
        }
    }

    /// <summary>Updates OCR search text on an entry and refreshes the FTS5 index.</summary>
    public ClipboardEntry? UpdateOcrText(string id, string? ocrText)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate)
        {
            ThrowIfDisposed();
            var existing = FindByIdUnsafe(id);
            if (existing is null) return null;

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE entries SET ocr_text = $ocr WHERE id = $id;";
            cmd.Parameters.AddWithValue("$ocr", (object?)ocrText ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();

            return existing with { OcrText = ocrText };
        }
    }

    /// <summary>Deletes an entry by id (including pinned entries).</summary>
    public bool Delete(string id) => Delete(id, out _);

    /// <summary>Deletes an entry by id and outputs its orphaned image relative path if no remaining entry references it.</summary>
    public bool Delete(string id, out string? orphanedImagePath)
    {
        orphanedImagePath = null;
        if (string.IsNullOrWhiteSpace(id)) return false;

        lock (_gate)
        {
            ThrowIfDisposed();
            var existing = FindByIdUnsafe(id);
            if (existing is null) return false;

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM entries WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            var deleted = cmd.ExecuteNonQuery() > 0;

            if (deleted && !string.IsNullOrWhiteSpace(existing.ImageRelativePath)
                && !IsImagePathReferencedUnsafe(existing.ImageRelativePath))
            {
                orphanedImagePath = existing.ImageRelativePath;
            }
            return deleted;
        }
    }

    /// <summary>Deletes all unpinned entries, returning any orphaned image relative paths for disk cleanup.</summary>
    public IReadOnlyList<string> ClearUnpinned()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return DeleteWhereReturningOrphanedImagesUnsafe("is_pinned = 0", null);
        }
    }

    /// <summary>Deletes all entries including pinned entries, returning all orphaned image relative paths.</summary>
    public IReadOnlyList<string> ClearAll()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return DeleteWhereReturningOrphanedImagesUnsafe("1 = 1", null);
        }
    }

    /// <summary>
    /// Removes unpinned entries whose <see cref="ClipboardEntry.LastCopiedAt"/> is older than the retention window.
    /// Pinned entries are never deleted. Returns orphaned image relative paths for cleanup.
    /// </summary>
    public IReadOnlyList<string> PruneExpired(ClipboardRetention retention)
    {
        var maxAge = retention.MaxAge();
        if (maxAge is null) return [];

        var cutoffMs = (_clock() - maxAge.Value).ToUnixTimeMilliseconds();
        lock (_gate)
        {
            ThrowIfDisposed();
            return DeleteWhereReturningOrphanedImagesUnsafe(
                "is_pinned = 0 AND last_copied_at < $cutoff",
                cmd => cmd.Parameters.AddWithValue("$cutoff", cutoffMs));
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

    private void InitializeSchema(bool isMemory)
    {
        using var pragma = _connection.CreateCommand();
        pragma.CommandText = isMemory
            ? "PRAGMA busy_timeout = 5000;"
            : "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();

        using var versionCmd = _connection.CreateCommand();
        versionCmd.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(versionCmd.ExecuteScalar());

        if (version >= CurrentSchemaVersion) return;

        using var tx = _connection.BeginTransaction();
        using var migrate = _connection.CreateCommand();
        migrate.Transaction = tx;
        migrate.CommandText = $"""
            CREATE TABLE IF NOT EXISTS entries (
                id TEXT PRIMARY KEY NOT NULL,
                kind INTEGER NOT NULL,
                text TEXT,
                title TEXT NOT NULL,
                content_hash TEXT NOT NULL,
                source_app TEXT,
                image_relative_path TEXT,
                image_width INTEGER,
                image_height INTEGER,
                file_paths TEXT NOT NULL DEFAULT '',
                color_argb INTEGER,
                ocr_text TEXT,
                char_count INTEGER NOT NULL DEFAULT 0,
                word_count INTEGER NOT NULL DEFAULT 0,
                line_count INTEGER NOT NULL DEFAULT 0,
                is_pinned INTEGER NOT NULL DEFAULT 0,
                created_at INTEGER NOT NULL,
                last_copied_at INTEGER NOT NULL,
                copy_count INTEGER NOT NULL DEFAULT 1,
                bump_seq INTEGER NOT NULL DEFAULT 0
            );

            CREATE INDEX IF NOT EXISTS idx_entries_content_hash ON entries(content_hash);
            CREATE INDEX IF NOT EXISTS idx_entries_order ON entries(is_pinned DESC, last_copied_at DESC, bump_seq DESC);
            CREATE INDEX IF NOT EXISTS idx_entries_kind_order ON entries(kind, is_pinned DESC, last_copied_at DESC, bump_seq DESC);
            CREATE INDEX IF NOT EXISTS idx_entries_image_path ON entries(image_relative_path) WHERE image_relative_path IS NOT NULL;

            CREATE VIRTUAL TABLE IF NOT EXISTS entries_fts USING fts5(
                title,
                text,
                ocr_text,
                source_app,
                file_paths,
                content='entries',
                content_rowid='rowid',
                tokenize='unicode61 remove_diacritics 2'
            );

            CREATE TRIGGER IF NOT EXISTS entries_ai AFTER INSERT ON entries BEGIN
                INSERT INTO entries_fts(rowid, title, text, ocr_text, source_app, file_paths)
                VALUES (new.rowid, new.title, new.text, new.ocr_text, new.source_app, new.file_paths);
            END;

            CREATE TRIGGER IF NOT EXISTS entries_ad AFTER DELETE ON entries BEGIN
                INSERT INTO entries_fts(entries_fts, rowid, title, text, ocr_text, source_app, file_paths)
                VALUES ('delete', old.rowid, old.title, old.text, old.ocr_text, old.source_app, old.file_paths);
            END;

            CREATE TRIGGER IF NOT EXISTS entries_au AFTER UPDATE OF title, text, ocr_text, source_app, file_paths ON entries BEGIN
                INSERT INTO entries_fts(entries_fts, rowid, title, text, ocr_text, source_app, file_paths)
                VALUES ('delete', old.rowid, old.title, old.text, old.ocr_text, old.source_app, old.file_paths);
                INSERT INTO entries_fts(rowid, title, text, ocr_text, source_app, file_paths)
                VALUES (new.rowid, new.title, new.text, new.ocr_text, new.source_app, new.file_paths);
            END;

            PRAGMA user_version = {CurrentSchemaVersion};
            """;
        migrate.ExecuteNonQuery();
        tx.Commit();
    }

    private long ReadMaxBumpSeq()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(bump_seq), 0) FROM entries;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private const string SelectColumns = """
        e.id, e.kind, e.text, e.title, e.content_hash, e.source_app,
        e.image_relative_path, e.image_width, e.image_height, e.file_paths,
        e.color_argb, e.ocr_text, e.char_count, e.word_count, e.line_count,
        e.is_pinned, e.created_at, e.last_copied_at, e.copy_count, e.bump_seq
        """;

    private ClipboardEntry? FindByHashUnsafe(string contentHash)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM entries e
            WHERE e.content_hash = $hash
            ORDER BY e.is_pinned DESC, e.last_copied_at DESC, e.bump_seq DESC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$hash", contentHash);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadEntry(reader).Entry : null;
    }

    private ClipboardEntry? FindByIdUnsafe(string id)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM entries e WHERE e.id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadEntry(reader).Entry : null;
    }

    private List<ClipboardEntry> QueryOrderedUnsafe(ClipboardContentKind? kindFilter, int limit)
    {
        using var cmd = _connection.CreateCommand();
        if (kindFilter.HasValue)
        {
            cmd.CommandText = $"""
                SELECT {SelectColumns}
                FROM entries e
                WHERE e.kind = $kind
                ORDER BY e.is_pinned DESC, e.last_copied_at DESC, e.bump_seq DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$kind", (int)kindFilter.Value);
        }
        else
        {
            cmd.CommandText = $"""
                SELECT {SelectColumns}
                FROM entries e
                ORDER BY e.is_pinned DESC, e.last_copied_at DESC, e.bump_seq DESC
                LIMIT $limit;
                """;
        }
        cmd.Parameters.AddWithValue("$limit", limit);

        var list = new List<ClipboardEntry>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadEntry(reader).Entry);
        }
        return list;
    }

    private List<(ClipboardEntry Entry, long BumpSeq)> QueryFtsUnsafe(
        string ftsQuery, ClipboardContentKind? kindFilter, int limit)
    {
        using var cmd = _connection.CreateCommand();
        var kindClause = kindFilter.HasValue ? "AND e.kind = $kind" : string.Empty;
        cmd.CommandText = $"""
            SELECT {SelectColumns}
            FROM entries_fts f
            JOIN entries e ON e.rowid = f.rowid
            WHERE entries_fts MATCH $query {kindClause}
            ORDER BY e.is_pinned DESC, e.last_copied_at DESC, e.bump_seq DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$query", ftsQuery);
        if (kindFilter.HasValue)
        {
            cmd.Parameters.AddWithValue("$kind", (int)kindFilter.Value);
        }
        cmd.Parameters.AddWithValue("$limit", limit);

        var list = new List<(ClipboardEntry, long)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadEntry(reader));
        }
        return list;
    }

    private List<(ClipboardEntry Entry, long BumpSeq)> QueryAllForFallbackUnsafe(ClipboardContentKind? kindFilter)
    {
        using var cmd = _connection.CreateCommand();
        if (kindFilter.HasValue)
        {
            cmd.CommandText = $"""
                SELECT {SelectColumns}
                FROM entries e
                WHERE e.kind = $kind
                ORDER BY e.is_pinned DESC, e.last_copied_at DESC, e.bump_seq DESC;
                """;
            cmd.Parameters.AddWithValue("$kind", (int)kindFilter.Value);
        }
        else
        {
            cmd.CommandText = $"""
                SELECT {SelectColumns}
                FROM entries e
                ORDER BY e.is_pinned DESC, e.last_copied_at DESC, e.bump_seq DESC;
                """;
        }

        var list = new List<(ClipboardEntry, long)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadEntry(reader));
        }
        return list;
    }

    private IReadOnlyList<string> DeleteWhereReturningOrphanedImagesUnsafe(
        string whereClause,
        Action<SqliteCommand>? bindParameters)
    {
        using var tx = _connection.BeginTransaction();

        var candidatePaths = new HashSet<string>(StringComparer.Ordinal);
        using (var select = _connection.CreateCommand())
        {
            select.Transaction = tx;
            select.CommandText = $"""
                SELECT DISTINCT image_relative_path
                FROM entries
                WHERE ({whereClause})
                  AND image_relative_path IS NOT NULL
                  AND image_relative_path <> '';
                """;
            bindParameters?.Invoke(select);
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                candidatePaths.Add(reader.GetString(0));
            }
        }

        using (var delete = _connection.CreateCommand())
        {
            delete.Transaction = tx;
            delete.CommandText = $"DELETE FROM entries WHERE {whereClause};";
            bindParameters?.Invoke(delete);
            delete.ExecuteNonQuery();
        }

        var orphaned = new List<string>(candidatePaths.Count);
        foreach (var path in candidatePaths)
        {
            if (!IsImagePathReferencedUnsafe(path, tx))
            {
                orphaned.Add(path);
            }
        }

        tx.Commit();
        return orphaned;
    }

    private bool IsImagePathReferencedUnsafe(string imagePath, SqliteTransaction? tx = null)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM entries WHERE image_relative_path = $path LIMIT 1;";
        cmd.Parameters.AddWithValue("$path", imagePath);
        return cmd.ExecuteScalar() is not null;
    }

    private static (ClipboardEntry Entry, long BumpSeq) ReadEntry(SqliteDataReader reader)
    {
        var rawFilePaths = reader.GetString(9);
        IReadOnlyList<string> filePaths = rawFilePaths.Length == 0
            ? []
            : rawFilePaths.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var entry = new ClipboardEntry
        {
            Id = reader.GetString(0),
            Kind = (ClipboardContentKind)reader.GetInt32(1),
            Text = reader.IsDBNull(2) ? null : reader.GetString(2),
            Title = reader.GetString(3),
            ContentHash = reader.GetString(4),
            SourceApp = reader.IsDBNull(5) ? null : reader.GetString(5),
            ImageRelativePath = reader.IsDBNull(6) ? null : reader.GetString(6),
            ImageWidth = reader.IsDBNull(7) ? null : reader.GetInt32(7),
            ImageHeight = reader.IsDBNull(8) ? null : reader.GetInt32(8),
            FilePaths = filePaths,
            ColorArgb = reader.IsDBNull(10) ? null : unchecked((uint)reader.GetInt64(10)),
            OcrText = reader.IsDBNull(11) ? null : reader.GetString(11),
            CharCount = reader.GetInt32(12),
            WordCount = reader.GetInt32(13),
            LineCount = reader.GetInt32(14),
            IsPinned = reader.GetInt32(15) != 0,
            CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(16)),
            LastCopiedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(17)),
            CopyCount = reader.GetInt32(18),
        };
        var bumpSeq = reader.GetInt64(19);
        return (entry, bumpSeq);
    }

    private static int CompareOrdered((ClipboardEntry Entry, long BumpSeq) left, (ClipboardEntry Entry, long BumpSeq) right)
    {
        var pinCmp = right.Entry.IsPinned.CompareTo(left.Entry.IsPinned);
        if (pinCmp != 0) return pinCmp;
        var timeCmp = right.Entry.LastCopiedAt.CompareTo(left.Entry.LastCopiedAt);
        if (timeCmp != 0) return timeCmp;
        return right.BumpSeq.CompareTo(left.BumpSeq);
    }

    private static string? BuildFtsPrefixQuery(string rawQuery)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();

        foreach (var c in rawQuery)
        {
            if (char.IsLetterOrDigit(c))
            {
                current.Append(c);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        if (tokens.Count == 0) return null;

        var builder = new StringBuilder();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (i > 0) builder.Append(' ');
            builder.Append('"');
            builder.Append(tokens[i].Replace("\"", "\"\""));
            builder.Append("\"*");
        }
        return builder.ToString();
    }

    private static string[] TokenizeFolded(string query) =>
        SearchNormalization.Fold(query)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool MatchesFoldedTokens(ClipboardEntry entry, string[] foldedTokens)
    {
        var title = SearchNormalization.Fold(entry.Title);
        var text = entry.Text is { Length: > 0 } t ? SearchNormalization.Fold(t) : string.Empty;
        var ocr = entry.OcrText is { Length: > 0 } o ? SearchNormalization.Fold(o) : string.Empty;
        var app = entry.SourceApp is { Length: > 0 } a ? SearchNormalization.Fold(a) : string.Empty;
        var files = entry.FilePaths.Count > 0
            ? SearchNormalization.Fold(string.Join('\n', entry.FilePaths))
            : string.Empty;

        foreach (var token in foldedTokens)
        {
            var matched = title.Contains(token, StringComparison.Ordinal)
                || text.Contains(token, StringComparison.Ordinal)
                || ocr.Contains(token, StringComparison.Ordinal)
                || app.Contains(token, StringComparison.Ordinal)
                || files.Contains(token, StringComparison.Ordinal);
            if (!matched) return false;
        }
        return true;
    }

    private static bool ContainsNonWordSymbols(string text)
    {
        foreach (var c in text)
        {
            if (!char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c)) return true;
        }
        return false;
    }

    private static bool ContainsNonAscii(string text)
    {
        foreach (var c in text)
        {
            if (c >= 0x80) return true;
        }
        return false;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
