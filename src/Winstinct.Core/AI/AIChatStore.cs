using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Winstinct.Core.Search;

namespace Winstinct.Core.AI;

/// <summary>
/// SQLite-backed persistent store for Winstinct AI chat sessions, messages, presets, and token/cost usage events.
/// </summary>
public sealed class AIChatStore : IDisposable
{
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly SqliteConnection _connection;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _gate = new();
    private bool _disposed;

    public string DatabasePath { get; }

    public AIChatStore(string dbPath, Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);

        DatabasePath = dbPath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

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
    }

    /// <summary>Creates and persists a new empty chat session.</summary>
    public AIChatSession CreateSession(string title, string model, string? presetId = null, string? id = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        var sessionId = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id.Trim();
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? "New Chat" : title.Trim();
        var cleanModel = model.Trim();
        var cleanPreset = string.IsNullOrWhiteSpace(presetId) ? null : presetId.Trim();
        var now = _clock().ToUniversalTime();
        var nowMs = now.ToUnixTimeMilliseconds();

        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO sessions (id, title, preset_id, model, created_at_ms, updated_at_ms)
                VALUES ($id, $title, $presetId, $model, $createdAt, $updatedAt);
                """;
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.Parameters.AddWithValue("$title", cleanTitle);
            cmd.Parameters.AddWithValue("$presetId", (object?)cleanPreset ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$model", cleanModel);
            cmd.Parameters.AddWithValue("$createdAt", nowMs);
            cmd.Parameters.AddWithValue("$updatedAt", nowMs);
            cmd.ExecuteNonQuery();

            var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(nowMs);
            return new AIChatSession(sessionId, cleanTitle, cleanPreset, cleanModel, timestamp, timestamp, []);
        }
    }

    /// <summary>Loads a chat session and all of its messages in chronological order, or null if not found.</summary>
    public AIChatSession? GetSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return null;

        lock (_gate)
        {
            ThrowIfDisposed();
            return GetSessionUnsafe(sessionId.Trim());
        }
    }

    /// <summary>Lists persisted chat sessions ordered by most recently updated first.</summary>
    public IReadOnlyList<AIChatSession> ListSessions(int limit = 100, int offset = 0)
    {
        if (limit <= 0) return [];
        if (offset < 0) offset = 0;

        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, title, preset_id, model, created_at_ms, updated_at_ms
                FROM sessions
                ORDER BY updated_at_ms DESC, created_at_ms DESC, rowid DESC
                LIMIT $limit OFFSET $offset;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);
            cmd.Parameters.AddWithValue("$offset", offset);

            var headers = new List<(string Id, string Title, string? PresetId, string Model, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    headers.Add(ReadSessionHeader(reader));
                }
            }

            var sessions = new List<AIChatSession>(headers.Count);
            foreach (var h in headers)
            {
                var messages = LoadMessagesUnsafe(h.Id);
                sessions.Add(new AIChatSession(h.Id, h.Title, h.PresetId, h.Model, h.CreatedAt, h.UpdatedAt, messages));
            }
            return sessions;
        }
    }

    /// <summary>Searches sessions across titles, models, and message contents using Unicode-folded token matching.</summary>
    public IReadOnlyList<AIChatSession> SearchSessions(string query, int limit = 50)
    {
        if (limit <= 0) return [];
        if (string.IsNullOrWhiteSpace(query))
        {
            return ListSessions(limit);
        }

        var foldedTokens = SearchNormalization.Fold(query)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (foldedTokens.Length == 0)
        {
            return ListSessions(limit);
        }

        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, title, preset_id, model, created_at_ms, updated_at_ms
                FROM sessions
                ORDER BY updated_at_ms DESC, created_at_ms DESC, rowid DESC;
                """;

            var headers = new List<(string Id, string Title, string? PresetId, string Model, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    headers.Add(ReadSessionHeader(reader));
                }
            }

            var results = new List<AIChatSession>();
            foreach (var h in headers)
            {
                var messages = LoadMessagesUnsafe(h.Id);
                var session = new AIChatSession(h.Id, h.Title, h.PresetId, h.Model, h.CreatedAt, h.UpdatedAt, messages);
                if (MatchesTokens(session, foldedTokens))
                {
                    results.Add(session);
                    if (results.Count >= limit) break;
                }
            }

            return results;
        }
    }

    /// <summary>Appends a message to an existing session and updates the session's <c>UpdatedAtUtc</c>.</summary>
    public AIChatMessage AppendMessage(string sessionId, AIChatMessage message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(message);

        var cleanSessionId = sessionId.Trim();
        var messageId = string.IsNullOrWhiteSpace(message.Id) ? Guid.NewGuid().ToString("N") : message.Id.Trim();
        var createdAt = message.CreatedAtUtc == default ? _clock().ToUniversalTime() : message.CreatedAtUtc.ToUniversalTime();
        var createdAtMs = createdAt.ToUnixTimeMilliseconds();
        var citations = message.Citations ?? [];
        var replies = message.SuggestedReplies ?? [];
        var citationsJson = JsonSerializer.Serialize(citations, JsonOptions);
        var repliesJson = JsonSerializer.Serialize(replies, JsonOptions);

        lock (_gate)
        {
            ThrowIfDisposed();

            using var tx = _connection.BeginTransaction();

            long existingUpdatedMs;
            using (var check = _connection.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "SELECT updated_at_ms FROM sessions WHERE id = $id LIMIT 1;";
                check.Parameters.AddWithValue("$id", cleanSessionId);
                var scalar = check.ExecuteScalar();
                if (scalar is null || scalar is DBNull)
                {
                    throw new KeyNotFoundException($"Chat session '{cleanSessionId}' does not exist.");
                }
                existingUpdatedMs = Convert.ToInt64(scalar);
            }

            long nextSeq;
            using (var seqCmd = _connection.CreateCommand())
            {
                seqCmd.Transaction = tx;
                seqCmd.CommandText = "SELECT COALESCE(MAX(seq), 0) + 1 FROM messages WHERE session_id = $sessionId;";
                seqCmd.Parameters.AddWithValue("$sessionId", cleanSessionId);
                nextSeq = Convert.ToInt64(seqCmd.ExecuteScalar());
            }

            using (var insert = _connection.CreateCommand())
            {
                insert.Transaction = tx;
                insert.CommandText = """
                    INSERT INTO messages (
                        id, session_id, seq, role, content, thinking_content,
                        citations_json, suggested_replies_json, model,
                        tokens_in, tokens_out, created_at_ms
                    )
                    VALUES (
                        $id, $sessionId, $seq, $role, $content, $thinkingContent,
                        $citationsJson, $repliesJson, $model,
                        $tokensIn, $tokensOut, $createdAt
                    );
                    """;
                insert.Parameters.AddWithValue("$id", messageId);
                insert.Parameters.AddWithValue("$sessionId", cleanSessionId);
                insert.Parameters.AddWithValue("$seq", nextSeq);
                insert.Parameters.AddWithValue("$role", (int)message.Role);
                insert.Parameters.AddWithValue("$content", message.Content ?? string.Empty);
                insert.Parameters.AddWithValue("$thinkingContent", (object?)message.ThinkingContent ?? DBNull.Value);
                insert.Parameters.AddWithValue("$citationsJson", citationsJson);
                insert.Parameters.AddWithValue("$repliesJson", repliesJson);
                insert.Parameters.AddWithValue("$model", (object?)message.Model ?? DBNull.Value);
                insert.Parameters.AddWithValue("$tokensIn", Math.Max(0, message.TokensIn));
                insert.Parameters.AddWithValue("$tokensOut", Math.Max(0, message.TokensOut));
                insert.Parameters.AddWithValue("$createdAt", createdAtMs);
                insert.ExecuteNonQuery();
            }

            var newUpdatedMs = Math.Max(existingUpdatedMs, Math.Max(createdAtMs, _clock().ToUniversalTime().ToUnixTimeMilliseconds()));
            using (var update = _connection.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = "UPDATE sessions SET updated_at_ms = $updatedAt WHERE id = $id;";
                update.Parameters.AddWithValue("$updatedAt", newUpdatedMs);
                update.Parameters.AddWithValue("$id", cleanSessionId);
                update.ExecuteNonQuery();
            }

            tx.Commit();

            return message with
            {
                Id = messageId,
                Content = message.Content ?? string.Empty,
                Citations = citations,
                SuggestedReplies = replies,
                TokensIn = Math.Max(0, message.TokensIn),
                TokensOut = Math.Max(0, message.TokensOut),
                CreatedAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(createdAtMs),
            };
        }
    }

    /// <summary>Deletes a session and cascades deletion to all of its messages.</summary>
    public bool DeleteSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return false;

        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM sessions WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", sessionId.Trim());
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Inserts or updates a reusable AI chat preset.</summary>
    public AIChatPreset SavePreset(AIChatPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentException.ThrowIfNullOrWhiteSpace(preset.Name);

        var id = string.IsNullOrWhiteSpace(preset.Id) ? Guid.NewGuid().ToString("N") : preset.Id.Trim();
        var cleanName = preset.Name.Trim();
        var cleanModel = string.IsNullOrWhiteSpace(preset.Model) ? null : preset.Model.Trim();
        var clampedTemp = Math.Clamp(preset.Temperature, 0.0, 2.0);
        var nowMs = _clock().ToUniversalTime().ToUnixTimeMilliseconds();

        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO presets (id, name, system_prompt, model, temperature, web_search_enabled, updated_at_ms)
                VALUES ($id, $name, $systemPrompt, $model, $temperature, $webSearch, $updatedAt)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    system_prompt = excluded.system_prompt,
                    model = excluded.model,
                    temperature = excluded.temperature,
                    web_search_enabled = excluded.web_search_enabled,
                    updated_at_ms = excluded.updated_at_ms;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$name", cleanName);
            cmd.Parameters.AddWithValue("$systemPrompt", preset.SystemPrompt ?? string.Empty);
            cmd.Parameters.AddWithValue("$model", (object?)cleanModel ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$temperature", clampedTemp);
            cmd.Parameters.AddWithValue("$webSearch", preset.WebSearchEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$updatedAt", nowMs);
            cmd.ExecuteNonQuery();

            return preset with
            {
                Id = id,
                Name = cleanName,
                SystemPrompt = preset.SystemPrompt ?? string.Empty,
                Model = cleanModel,
                Temperature = clampedTemp,
            };
        }
    }

    /// <summary>Loads a single saved preset by ID, or null if not found.</summary>
    public AIChatPreset? GetPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId)) return null;

        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, system_prompt, model, temperature, web_search_enabled
                FROM presets
                WHERE id = $id
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$id", presetId.Trim());
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadPreset(reader) : null;
        }
    }

    /// <summary>Lists all persisted presets ordered deterministically by name and ID.</summary>
    public IReadOnlyList<AIChatPreset> ListPresets()
    {
        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, system_prompt, model, temperature, web_search_enabled
                FROM presets
                ORDER BY name COLLATE NOCASE ASC, id ASC;
                """;

            var list = new List<AIChatPreset>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadPreset(reader));
            }
            return list;
        }
    }

    /// <summary>Deletes a saved preset by ID.</summary>
    public bool DeletePreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId)) return false;

        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM presets WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", presetId.Trim());
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Records a single provider/model token and estimated cost usage event.</summary>
    public void RecordUsage(
        string providerId,
        string model,
        int tokensIn,
        int tokensOut,
        double estimatedCostUsd = 0,
        string? sessionId = null,
        DateTimeOffset? timestampUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        var createdAtMs = (timestampUtc ?? _clock()).ToUniversalTime().ToUnixTimeMilliseconds();
        var cleanSessionId = string.IsNullOrWhiteSpace(sessionId) ? null : sessionId.Trim();

        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO usage_events (provider_id, model, session_id, tokens_in, tokens_out, estimated_cost_usd, created_at_ms)
                VALUES ($providerId, $model, $sessionId, $tokensIn, $tokensOut, $cost, $createdAt);
                """;
            cmd.Parameters.AddWithValue("$providerId", providerId.Trim());
            cmd.Parameters.AddWithValue("$model", model.Trim());
            cmd.Parameters.AddWithValue("$sessionId", (object?)cleanSessionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tokensIn", Math.Max(0, tokensIn));
            cmd.Parameters.AddWithValue("$tokensOut", Math.Max(0, tokensOut));
            cmd.Parameters.AddWithValue("$cost", Math.Max(0.0, estimatedCostUsd));
            cmd.Parameters.AddWithValue("$createdAt", createdAtMs);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Aggregates recorded usage events on or after <paramref name="sinceUtc"/>.</summary>
    public AIUsageSummary GetUsageSummary(DateTimeOffset sinceUtc)
    {
        var utcSince = sinceUtc.ToUniversalTime();
        var sinceMs = utcSince.ToUnixTimeMilliseconds();

        lock (_gate)
        {
            ThrowIfDisposed();

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT provider_id, model, COUNT(*), COALESCE(SUM(tokens_in), 0), COALESCE(SUM(tokens_out), 0), COALESCE(SUM(estimated_cost_usd), 0.0)
                FROM usage_events
                WHERE created_at_ms >= $sinceMs
                GROUP BY provider_id, model
                ORDER BY provider_id COLLATE NOCASE ASC, model COLLATE NOCASE ASC;
                """;
            cmd.Parameters.AddWithValue("$sinceMs", sinceMs);

            var byModel = new List<AIModelUsage>();
            var totalRequests = 0;
            long totalIn = 0;
            long totalOut = 0;
            var totalCost = 0.0;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var providerId = reader.GetString(0);
                var model = reader.GetString(1);
                var reqCount = reader.GetInt32(2);
                var tokIn = reader.GetInt64(3);
                var tokOut = reader.GetInt64(4);
                var cost = reader.GetDouble(5);

                byModel.Add(new AIModelUsage(providerId, model, reqCount, tokIn, tokOut, cost));
                totalRequests += reqCount;
                totalIn += tokIn;
                totalOut += tokOut;
                totalCost += cost;
            }

            return new AIUsageSummary(utcSince, totalRequests, totalIn, totalOut, totalCost, byModel);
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
            ? "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;"
            : "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();

        using var versionCmd = _connection.CreateCommand();
        versionCmd.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(versionCmd.ExecuteScalar());

        if (version >= CurrentSchemaVersion) return;

        using var tx = _connection.BeginTransaction();
        using var migrate = _connection.CreateCommand();
        migrate.Transaction = tx;
        migrate.CommandText = $"""
            CREATE TABLE IF NOT EXISTS sessions (
                id TEXT PRIMARY KEY NOT NULL,
                title TEXT NOT NULL,
                preset_id TEXT,
                model TEXT NOT NULL,
                created_at_ms INTEGER NOT NULL,
                updated_at_ms INTEGER NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_sessions_updated ON sessions(updated_at_ms DESC, created_at_ms DESC);

            CREATE TABLE IF NOT EXISTS messages (
                id TEXT PRIMARY KEY NOT NULL,
                session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                seq INTEGER NOT NULL,
                role INTEGER NOT NULL,
                content TEXT NOT NULL,
                thinking_content TEXT,
                citations_json TEXT NOT NULL DEFAULT '[]',
                suggested_replies_json TEXT NOT NULL DEFAULT '[]',
                model TEXT,
                tokens_in INTEGER NOT NULL DEFAULT 0,
                tokens_out INTEGER NOT NULL DEFAULT 0,
                created_at_ms INTEGER NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_messages_session_seq ON messages(session_id, seq ASC);

            CREATE TABLE IF NOT EXISTS presets (
                id TEXT PRIMARY KEY NOT NULL,
                name TEXT NOT NULL,
                system_prompt TEXT NOT NULL,
                model TEXT,
                temperature REAL NOT NULL DEFAULT 0.7,
                web_search_enabled INTEGER NOT NULL DEFAULT 0,
                updated_at_ms INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS usage_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                provider_id TEXT NOT NULL,
                model TEXT NOT NULL,
                session_id TEXT,
                tokens_in INTEGER NOT NULL DEFAULT 0,
                tokens_out INTEGER NOT NULL DEFAULT 0,
                estimated_cost_usd REAL NOT NULL DEFAULT 0.0,
                created_at_ms INTEGER NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_usage_events_time ON usage_events(created_at_ms DESC);
            CREATE INDEX IF NOT EXISTS idx_usage_events_provider_model ON usage_events(provider_id, model);

            PRAGMA user_version = {CurrentSchemaVersion};
            """;
        migrate.ExecuteNonQuery();
        tx.Commit();
    }

    private AIChatSession? GetSessionUnsafe(string sessionId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, preset_id, model, created_at_ms, updated_at_ms
            FROM sessions
            WHERE id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", sessionId);

        (string Id, string Title, string? PresetId, string Model, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt) header;
        using (var reader = cmd.ExecuteReader())
        {
            if (!reader.Read()) return null;
            header = ReadSessionHeader(reader);
        }

        var messages = LoadMessagesUnsafe(header.Id);
        return new AIChatSession(header.Id, header.Title, header.PresetId, header.Model, header.CreatedAt, header.UpdatedAt, messages);
    }

    private List<AIChatMessage> LoadMessagesUnsafe(string sessionId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, role, content, thinking_content, citations_json, suggested_replies_json,
                   model, tokens_in, tokens_out, created_at_ms
            FROM messages
            WHERE session_id = $sessionId
            ORDER BY seq ASC, created_at_ms ASC;
            """;
        cmd.Parameters.AddWithValue("$sessionId", sessionId);

        var messages = new List<AIChatMessage>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var citations = DeserializeOrEmpty<List<AICitation>>(reader.GetString(4));
            var replies = DeserializeOrEmpty<List<string>>(reader.GetString(5));
            messages.Add(new AIChatMessage(
                Id: reader.GetString(0),
                Role: (AIRole)reader.GetInt32(1),
                Content: reader.GetString(2),
                ThinkingContent: reader.IsDBNull(3) ? null : reader.GetString(3),
                Citations: citations,
                SuggestedReplies: replies,
                Model: reader.IsDBNull(6) ? null : reader.GetString(6),
                TokensIn: reader.GetInt32(7),
                TokensOut: reader.GetInt32(8),
                CreatedAtUtc: DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9))));
        }

        return messages;
    }

    private static (string Id, string Title, string? PresetId, string Model, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
        ReadSessionHeader(SqliteDataReader reader) =>
    (
        Id: reader.GetString(0),
        Title: reader.GetString(1),
        PresetId: reader.IsDBNull(2) ? null : reader.GetString(2),
        Model: reader.GetString(3),
        CreatedAt: DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
        UpdatedAt: DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5))
    );

    private static AIChatPreset ReadPreset(SqliteDataReader reader) =>
        new(
            Id: reader.GetString(0),
            Name: reader.GetString(1),
            SystemPrompt: reader.GetString(2),
            Model: reader.IsDBNull(3) ? null : reader.GetString(3),
            Temperature: reader.GetDouble(4),
            WebSearchEnabled: reader.GetInt32(5) != 0);

    private static bool MatchesTokens(AIChatSession session, string[] foldedTokens)
    {
        var title = SearchNormalization.Fold(session.Title);
        var model = SearchNormalization.Fold(session.Model);

        foreach (var token in foldedTokens)
        {
            if (title.Contains(token, StringComparison.Ordinal)
                || model.Contains(token, StringComparison.Ordinal))
            {
                continue;
            }

            var matchedMessage = false;
            foreach (var msg in session.Messages)
            {
                if (SearchNormalization.Fold(msg.Content).Contains(token, StringComparison.Ordinal))
                {
                    matchedMessage = true;
                    break;
                }
                if (msg.ThinkingContent is { Length: > 0 } thinking
                    && SearchNormalization.Fold(thinking).Contains(token, StringComparison.Ordinal))
                {
                    matchedMessage = true;
                    break;
                }
            }

            if (!matchedMessage) return false;
        }

        return true;
    }

    private static T DeserializeOrEmpty<T>(string json) where T : new()
    {
        if (string.IsNullOrWhiteSpace(json)) return new T();
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? new T();
        }
        catch (JsonException)
        {
            return new T();
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
