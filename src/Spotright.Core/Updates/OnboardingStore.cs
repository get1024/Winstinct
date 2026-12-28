using System.Text.Encodings.Web;
using System.Text.Json;
using Spotright.Core.Launcher;

namespace Spotright.Core.Updates;

/// <summary>Immutable snapshot of persisted onboarding and update-check state.</summary>
public sealed record OnboardingState(
    string? CompletedVersion,
    bool HasCompletedOnboarding,
    DateTimeOffset? LastUpdateCheckUtc,
    string? DismissedUpdateVersion,
    int SupportPromptCount);

/// <summary>
/// Atomic JSON store tracking first-run onboarding completion, update check timestamps,
/// dismissed update versions, and support prompt impressions.
/// </summary>
public sealed class OnboardingStore
{
    private sealed class PersistedDocument
    {
        public string? CompletedVersion { get; set; }
        public bool HasCompletedOnboarding { get; set; }
        public DateTimeOffset? LastUpdateCheckUtc { get; set; }
        public string? DismissedUpdateVersion { get; set; }
        public int SupportPromptCount { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string? _filePath;
    private readonly Lock _gate = new();

    private string? _completedVersion;
    private bool _hasCompletedOnboarding;
    private DateTimeOffset? _lastUpdateCheckUtc;
    private string? _dismissedUpdateVersion;
    private int _supportPromptCount;

    /// <summary>Increments on every persisted mutation.</summary>
    public int Revision { get; private set; }

    public string? CompletedVersion { get { lock (_gate) return _completedVersion; } }
    public bool HasCompletedOnboarding { get { lock (_gate) return _hasCompletedOnboarding; } }
    public DateTimeOffset? LastUpdateCheckUtc { get { lock (_gate) return _lastUpdateCheckUtc; } }
    public string? DismissedUpdateVersion { get { lock (_gate) return _dismissedUpdateVersion; } }
    public int SupportPromptCount { get { lock (_gate) return _supportPromptCount; } }

    public OnboardingStore(string? filePath = null)
    {
        _filePath = filePath;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        try
        {
            var doc = JsonSerializer.Deserialize<PersistedDocument>(File.ReadAllText(filePath), JsonOptions);
            if (doc is null) return;

            _completedVersion = string.IsNullOrWhiteSpace(doc.CompletedVersion) ? null : doc.CompletedVersion.Trim();
            _hasCompletedOnboarding = doc.HasCompletedOnboarding || _completedVersion is not null;
            _lastUpdateCheckUtc = doc.LastUpdateCheckUtc?.ToUniversalTime();
            _dismissedUpdateVersion = string.IsNullOrWhiteSpace(doc.DismissedUpdateVersion) ? null : doc.DismissedUpdateVersion.Trim();
            _supportPromptCount = Math.Max(0, doc.SupportPromptCount);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _completedVersion = null;
            _hasCompletedOnboarding = false;
            _lastUpdateCheckUtc = null;
            _dismissedUpdateVersion = null;
            _supportPromptCount = 0;
        }
    }

    /// <summary>Returns an immutable snapshot of all tracked fields.</summary>
    public OnboardingState Snapshot()
    {
        lock (_gate)
        {
            return new OnboardingState(
                _completedVersion,
                _hasCompletedOnboarding,
                _lastUpdateCheckUtc,
                _dismissedUpdateVersion,
                _supportPromptCount);
        }
    }

    /// <summary>Marks first-run onboarding complete for <paramref name="version"/> and persists atomically.</summary>
    public void MarkOnboardingCompleted(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var trimmed = version.Trim();
        lock (_gate)
        {
            if (_hasCompletedOnboarding && string.Equals(_completedVersion, trimmed, StringComparison.Ordinal))
            {
                return;
            }
            _completedVersion = trimmed;
            _hasCompletedOnboarding = true;
            CommitUnsafe();
        }
    }

    /// <summary>Resets onboarding completion state so the welcome flow can run again.</summary>
    public void ResetOnboarding()
    {
        lock (_gate)
        {
            if (!_hasCompletedOnboarding && _completedVersion is null) return;
            _completedVersion = null;
            _hasCompletedOnboarding = false;
            CommitUnsafe();
        }
    }

    /// <summary>Records the UTC timestamp of the most recent update check.</summary>
    public void RecordUpdateCheck(DateTimeOffset checkedAtUtc)
    {
        var utc = checkedAtUtc.ToUniversalTime();
        lock (_gate)
        {
            if (_lastUpdateCheckUtc == utc) return;
            _lastUpdateCheckUtc = utc;
            CommitUnsafe();
        }
    }

    /// <summary>Records or clears the update version the user chose to skip/dismiss.</summary>
    public void DismissUpdateVersion(string? version)
    {
        var normalized = string.IsNullOrWhiteSpace(version) ? null : version.Trim();
        lock (_gate)
        {
            if (string.Equals(_dismissedUpdateVersion, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            _dismissedUpdateVersion = normalized;
            CommitUnsafe();
        }
    }

    /// <summary>Returns true when <paramref name="version"/> matches the stored dismissed update version.</summary>
    public bool IsUpdateDismissed(AppVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(_dismissedUpdateVersion)) return false;
            if (AppVersion.TryParse(_dismissedUpdateVersion, out var dismissed) && dismissed is not null)
            {
                return dismissed.Equals(version);
            }
            return string.Equals(_dismissedUpdateVersion.TrimStart('v', 'V'), version.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Increments <see cref="SupportPromptCount"/> by 1 and persists atomically.</summary>
    public int IncrementSupportPromptCount()
    {
        lock (_gate)
        {
            _supportPromptCount = checked(_supportPromptCount + 1);
            CommitUnsafe();
            return _supportPromptCount;
        }
    }

    /// <summary>Resets <see cref="SupportPromptCount"/> to 0.</summary>
    public void ResetSupportPromptCount()
    {
        lock (_gate)
        {
            if (_supportPromptCount == 0) return;
            _supportPromptCount = 0;
            CommitUnsafe();
        }
    }

    private void CommitUnsafe()
    {
        Revision++;
        if (string.IsNullOrWhiteSpace(_filePath)) return;

        var doc = new PersistedDocument
        {
            CompletedVersion = _completedVersion,
            HasCompletedOnboarding = _hasCompletedOnboarding,
            LastUpdateCheckUtc = _lastUpdateCheckUtc,
            DismissedUpdateVersion = _dismissedUpdateVersion,
            SupportPromptCount = _supportPromptCount,
        };
        AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(doc, JsonOptions));
    }
}
