using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Winstinct.Core.Launcher;

namespace Winstinct.Core.MCP;

/// <summary>Three-way authorization decision for an MCP tool invocation.</summary>
public enum MCPTrustDecision
{
    AlwaysAllow,
    AllowOnce,
    Deny,
}

/// <summary>Persisted trust rule for a specific (<see cref="ServerHandle"/>, <see cref="ToolName"/>) pair.</summary>
public sealed record MCPTrustRule(
    string ServerHandle,
    string ToolName,
    MCPTrustDecision Decision,
    DateTimeOffset GrantedAtUtc);

/// <summary>
/// Atomic JSON 3-way trust store for MCP tool invocations.
/// <see cref="MCPTrustDecision.AlwaysAllow"/> rules are persisted atomically to disk,
/// <see cref="MCPTrustDecision.AllowOnce"/> grants remain strictly ephemeral in memory,
/// and unknown or revoked tools safely default to <see cref="MCPTrustDecision.Deny"/>.
/// </summary>
public sealed class MCPTrustStore
{
    private sealed class PersistedDocument
    {
        public int Version { get; set; } = 1;
        public List<MCPTrustRule> Rules { get; set; } = [];
    }

    private readonly record struct ToolKey(string ServerHandle, string NormalizedToolName);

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

    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<ToolKey, MCPTrustRule> _persistedAlwaysAllow = [];
    private readonly HashSet<ToolKey> _ephemeralAllowOnce = [];

    /// <summary>Increments on every trust store mutation.</summary>
    public int Revision { get; private set; }

    public MCPTrustStore(string? filePath = null, Func<DateTimeOffset>? clock = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        if (_filePath is null || !File.Exists(_filePath)) return;

        try
        {
            var doc = JsonSerializer.Deserialize<PersistedDocument>(File.ReadAllText(_filePath), JsonOptions);
            if (doc?.Rules is null) return;

            foreach (var rule in doc.Rules)
            {
                if (rule.Decision != MCPTrustDecision.AlwaysAllow) continue;

                var normalizedHandle = MCPSlug.NormalizeHandle(rule.ServerHandle);
                var cleanTool = rule.ToolName?.Trim();
                if (!MCPSlug.IsValidHandle(normalizedHandle) || string.IsNullOrEmpty(cleanTool)) continue;

                var key = MakeKey(normalizedHandle, cleanTool);
                _persistedAlwaysAllow[key] = new MCPTrustRule(
                    ServerHandle: normalizedHandle,
                    ToolName: cleanTool,
                    Decision: MCPTrustDecision.AlwaysAllow,
                    GrantedAtUtc: rule.GrantedAtUtc == default
                        ? DateTimeOffset.UnixEpoch
                        : rule.GrantedAtUtc.ToUniversalTime());
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _persistedAlwaysAllow.Clear();
        }
    }

    /// <summary>
    /// Returns the effective trust decision for (<paramref name="serverHandle"/>, <paramref name="toolName"/>):
    /// <see cref="MCPTrustDecision.AlwaysAllow"/> if persisted, <see cref="MCPTrustDecision.AllowOnce"/> if granted
    /// for a single invocation in this process, otherwise <see cref="MCPTrustDecision.Deny"/>.
    /// </summary>
    public MCPTrustDecision GetDecision(string serverHandle, string toolName)
    {
        if (!TryBuildKey(serverHandle, toolName, out var key, out _, out _))
        {
            return MCPTrustDecision.Deny;
        }

        lock (_gate)
        {
            if (_persistedAlwaysAllow.ContainsKey(key)) return MCPTrustDecision.AlwaysAllow;
            if (_ephemeralAllowOnce.Contains(key)) return MCPTrustDecision.AllowOnce;
            return MCPTrustDecision.Deny;
        }
    }

    /// <summary>Persists an <see cref="MCPTrustDecision.AlwaysAllow"/> grant for the specified tool.</summary>
    public bool SetAlwaysAllow(string serverHandle, string toolName)
    {
        var (key, normalizedHandle, cleanTool) = BuildRequiredKey(serverHandle, toolName);

        lock (_gate)
        {
            _ephemeralAllowOnce.Remove(key);
            if (_persistedAlwaysAllow.ContainsKey(key)) return false;

            _persistedAlwaysAllow[key] = new MCPTrustRule(
                ServerHandle: normalizedHandle,
                ToolName: cleanTool,
                Decision: MCPTrustDecision.AlwaysAllow,
                GrantedAtUtc: _clock().ToUniversalTime());

            CommitUnsafe();
            return true;
        }
    }

    /// <summary>Grants a non-persisted single-use <see cref="MCPTrustDecision.AllowOnce"/> allowance in memory.</summary>
    public void SetAllowOnce(string serverHandle, string toolName)
    {
        var (key, _, _) = BuildRequiredKey(serverHandle, toolName);

        lock (_gate)
        {
            if (_persistedAlwaysAllow.ContainsKey(key)) return;
            if (_ephemeralAllowOnce.Add(key))
            {
                Revision++;
            }
        }
    }

    /// <summary>Consumes a pending <see cref="MCPTrustDecision.AllowOnce"/> token, returning true if one was active.</summary>
    public bool ConsumeAllowOnce(string serverHandle, string toolName)
    {
        if (!TryBuildKey(serverHandle, toolName, out var key, out _, out _)) return false;

        lock (_gate)
        {
            if (!_ephemeralAllowOnce.Remove(key)) return false;
            Revision++;
            return true;
        }
    }

    /// <summary>Applies any of the 3 trust decisions for the specified tool.</summary>
    public void SetDecision(string serverHandle, string toolName, MCPTrustDecision decision)
    {
        if (!Enum.IsDefined(decision))
        {
            throw new ArgumentOutOfRangeException(nameof(decision), decision, "Unsupported MCP trust decision.");
        }

        switch (decision)
        {
            case MCPTrustDecision.AlwaysAllow:
                SetAlwaysAllow(serverHandle, toolName);
                break;
            case MCPTrustDecision.AllowOnce:
                Revoke(serverHandle, toolName);
                SetAllowOnce(serverHandle, toolName);
                break;
            case MCPTrustDecision.Deny:
                Revoke(serverHandle, toolName);
                break;
        }
    }

    /// <summary>Revokes both persisted <c>AlwaysAllow</c> and ephemeral <c>AllowOnce</c> grants for a tool.</summary>
    public bool Revoke(string serverHandle, string toolName)
    {
        if (!TryBuildKey(serverHandle, toolName, out var key, out _, out _)) return false;

        lock (_gate)
        {
            var removedEphemeral = _ephemeralAllowOnce.Remove(key);
            var removedPersisted = _persistedAlwaysAllow.Remove(key);

            if (removedPersisted)
            {
                CommitUnsafe();
                return true;
            }

            if (removedEphemeral)
            {
                Revision++;
                return true;
            }

            return false;
        }
    }

    /// <summary>Revokes all grants associated with <paramref name="serverHandle"/> and returns the count removed.</summary>
    public int RevokeServer(string serverHandle)
    {
        var normalizedHandle = MCPSlug.NormalizeHandle(serverHandle);
        if (!MCPSlug.IsValidHandle(normalizedHandle)) return 0;

        lock (_gate)
        {
            var persistedKeys = _persistedAlwaysAllow.Keys
                .Where(k => string.Equals(k.ServerHandle, normalizedHandle, StringComparison.Ordinal))
                .ToList();
            foreach (var k in persistedKeys)
            {
                _persistedAlwaysAllow.Remove(k);
            }

            var ephemeralKeys = _ephemeralAllowOnce
                .Where(k => string.Equals(k.ServerHandle, normalizedHandle, StringComparison.Ordinal))
                .ToList();
            foreach (var k in ephemeralKeys)
            {
                _ephemeralAllowOnce.Remove(k);
            }

            if (persistedKeys.Count > 0)
            {
                CommitUnsafe();
            }
            else if (ephemeralKeys.Count > 0)
            {
                Revision++;
            }

            return persistedKeys.Count + ephemeralKeys.Count;
        }
    }

    /// <summary>Lists all persisted <see cref="MCPTrustDecision.AlwaysAllow"/> rules in deterministic order.</summary>
    public IReadOnlyList<MCPTrustRule> ListAllowed()
    {
        lock (_gate)
        {
            return BuildSortedRulesUnsafe();
        }
    }

    /// <summary>Clears all persisted and ephemeral tool grants.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            var hadPersisted = _persistedAlwaysAllow.Count > 0;
            var hadEphemeral = _ephemeralAllowOnce.Count > 0;
            if (!hadPersisted && !hadEphemeral) return;

            _persistedAlwaysAllow.Clear();
            _ephemeralAllowOnce.Clear();

            if (hadPersisted)
            {
                CommitUnsafe();
            }
            else
            {
                Revision++;
            }
        }
    }

    private static (ToolKey Key, string Handle, string ToolName) BuildRequiredKey(string serverHandle, string toolName)
    {
        var normalizedHandle = MCPSlug.NormalizeHandle(serverHandle);
        if (!MCPSlug.IsValidHandle(normalizedHandle))
        {
            throw new ArgumentException($"Invalid MCP server handle '{serverHandle}'.", nameof(serverHandle));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        var cleanTool = toolName.Trim();
        return (MakeKey(normalizedHandle, cleanTool), normalizedHandle, cleanTool);
    }

    private static bool TryBuildKey(
        string? serverHandle,
        string? toolName,
        out ToolKey key,
        out string normalizedHandle,
        out string cleanTool)
    {
        normalizedHandle = MCPSlug.NormalizeHandle(serverHandle);
        cleanTool = toolName?.Trim() ?? string.Empty;
        if (!MCPSlug.IsValidHandle(normalizedHandle) || cleanTool.Length == 0)
        {
            key = default;
            return false;
        }

        key = MakeKey(normalizedHandle, cleanTool);
        return true;
    }

    private static ToolKey MakeKey(string normalizedHandle, string cleanTool) =>
        new(normalizedHandle, cleanTool.ToLowerInvariant());

    private List<MCPTrustRule> BuildSortedRulesUnsafe() =>
        _persistedAlwaysAllow.Values
            .OrderBy(r => r.ServerHandle, StringComparer.Ordinal)
            .ThenBy(r => r.ToolName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void CommitUnsafe()
    {
        Revision++;
        if (_filePath is null) return;

        var doc = new PersistedDocument
        {
            Version = 1,
            Rules = BuildSortedRulesUnsafe(),
        };
        AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(doc, JsonOptions));
    }
}
