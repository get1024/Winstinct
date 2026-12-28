using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spotright.Core.Launcher;

namespace Spotright.Core.DeepLinks;

/// <summary>
/// Persistent atomic JSON store tracking user-approved "Always Allow" rules for risky <c>spotright://</c> deep links.
/// </summary>
public sealed class DeepLinkConsentStore
{
    private sealed class PersistedDocument
    {
        public int Version { get; set; } = 1;
        public List<DeepLinkConsentRule> AllowedRules { get; set; } = [];
    }

    private readonly record struct RuleKey(DeepLinkTargetKind Kind, string NormalizedTargetId);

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
    private readonly Dictionary<RuleKey, DeepLinkConsentRule> _rules = [];

    /// <summary>Increments on every mutation.</summary>
    public int Revision { get; private set; }

    /// <summary>All persisted "Always Allow" rules in deterministic order.</summary>
    public IReadOnlyList<DeepLinkConsentRule> AllowedRules
    {
        get
        {
            lock (_gate)
            {
                return BuildSortedRulesUnsafe();
            }
        }
    }

    public DeepLinkConsentStore(string? filePath = null, Func<DateTimeOffset>? clock = null)
    {
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        try
        {
            var doc = JsonSerializer.Deserialize<PersistedDocument>(File.ReadAllText(filePath), JsonOptions);
            if (doc?.AllowedRules is null) return;

            foreach (var rule in doc.AllowedRules)
            {
                if (!Enum.IsDefined(rule.Kind) || string.IsNullOrWhiteSpace(rule.TargetId)) continue;
                var key = MakeKey(rule.Kind, rule.TargetId);
                _rules[key] = rule with
                {
                    TargetId = rule.TargetId.Trim(),
                    GrantedAtUtc = rule.GrantedAtUtc == default ? DateTimeOffset.UnixEpoch : rule.GrantedAtUtc.ToUniversalTime(),
                };
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _rules.Clear();
        }
    }

    /// <summary>Returns true if an "Always Allow" rule has been saved for (<paramref name="kind"/>, <paramref name="targetId"/>).</summary>
    public bool IsAllowed(DeepLinkTargetKind kind, string targetId)
    {
        if (!Enum.IsDefined(kind) || string.IsNullOrWhiteSpace(targetId)) return false;
        lock (_gate)
        {
            return _rules.ContainsKey(MakeKey(kind, targetId));
        }
    }

    /// <summary>Returns true if an "Always Allow" rule has been saved for <paramref name="request"/>.</summary>
    public bool IsAllowed(DeepLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return IsAllowed(request.Kind, request.TargetId);
    }

    /// <summary>Grants persistent "Always Allow" permission for (<paramref name="kind"/>, <paramref name="targetId"/>).</summary>
    public bool AllowAlways(DeepLinkTargetKind kind, string targetId)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported deep-link target kind.");
        }
        if (string.IsNullOrWhiteSpace(targetId))
        {
            throw new ArgumentException("TargetId cannot be empty when granting persistent consent.", nameof(targetId));
        }

        lock (_gate)
        {
            var key = MakeKey(kind, targetId);
            if (_rules.ContainsKey(key)) return false;

            _rules[key] = new DeepLinkConsentRule(kind, targetId.Trim(), _clock().ToUniversalTime());
            CommitUnsafe();
            return true;
        }
    }

    /// <summary>Grants persistent "Always Allow" permission for <paramref name="request"/>.</summary>
    public bool AllowAlways(DeepLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return AllowAlways(request.Kind, request.TargetId);
    }

    /// <summary>Revokes a previously granted "Always Allow" rule.</summary>
    public bool Revoke(DeepLinkTargetKind kind, string targetId)
    {
        if (!Enum.IsDefined(kind) || string.IsNullOrWhiteSpace(targetId)) return false;
        lock (_gate)
        {
            if (!_rules.Remove(MakeKey(kind, targetId))) return false;
            CommitUnsafe();
            return true;
        }
    }

    /// <summary>Revokes a previously granted "Always Allow" rule for <paramref name="request"/>.</summary>
    public bool Revoke(DeepLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Revoke(request.Kind, request.TargetId);
    }

    /// <summary>Revokes all persisted "Always Allow" rules.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (_rules.Count == 0) return;
            _rules.Clear();
            CommitUnsafe();
        }
    }

    private static RuleKey MakeKey(DeepLinkTargetKind kind, string targetId) =>
        new(kind, targetId.Trim().ToLowerInvariant());

    private List<DeepLinkConsentRule> BuildSortedRulesUnsafe() =>
        _rules.Values
            .OrderBy(r => r.Kind)
            .ThenBy(r => r.TargetId, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void CommitUnsafe()
    {
        Revision++;
        if (string.IsNullOrWhiteSpace(_filePath)) return;

        var doc = new PersistedDocument
        {
            Version = 1,
            AllowedRules = BuildSortedRulesUnsafe(),
        };
        AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(doc, JsonOptions));
    }
}
