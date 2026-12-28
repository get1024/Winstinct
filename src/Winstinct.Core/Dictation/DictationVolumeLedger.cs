using System.Text.Encodings.Web;
using System.Text.Json;
using Winstinct.Core.Launcher;
using Winstinct.Core.SystemActions;

namespace Winstinct.Core.Dictation;

/// <summary>
/// Crash-safe atomic JSON ledger recording the system audio output level and mute state
/// before Winstinct dictation ducks audio, ensuring crashed sessions restore volume on next startup.
/// </summary>
public sealed class DictationVolumeLedger
{
    private sealed class LedgerDocument
    {
        public int Version { get; set; } = 1;
        public bool PendingRestore { get; set; }
        public double VolumeLevel { get; set; }
        public bool WasMuted { get; set; }
        public DateTimeOffset SavedAtUtc { get; set; }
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

    private readonly string _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _gate = new();

    /// <summary>Full path of the backing atomic ledger JSON file.</summary>
    public string FilePath => _filePath;

    /// <summary>True when a persisted un-cleared pre-duck volume snapshot awaits restoration.</summary>
    public bool HasPendingRestore => TryGetPendingRestore(out _, out _);

    public DictationVolumeLedger(string filePath, Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Atomically persists the pre-ducking normalized volume <paramref name="level"/> (<c>[0, 1]</c>)
    /// and <paramref name="wasMuted"/> flag prior to attenuating system audio.
    /// </summary>
    public void SavePreDuckVolume(double level, bool wasMuted)
    {
        var clamped = VolumeLevel.Clamp(level);
        var doc = new LedgerDocument
        {
            Version = 1,
            PendingRestore = true,
            VolumeLevel = clamped,
            WasMuted = wasMuted,
            SavedAtUtc = _clock().ToUniversalTime(),
        };

        lock (_gate)
        {
            AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(doc, JsonOptions));
        }
    }

    /// <summary>
    /// Reads any pending pre-duck volume snapshot persisted by an active or crashed session.
    /// Returns <c>false</c> when no restore is pending or the ledger file is missing or corrupt.
    /// </summary>
    public bool TryGetPendingRestore(out double level, out bool wasMuted)
    {
        level = 0.0;
        wasMuted = false;

        lock (_gate)
        {
            if (!File.Exists(_filePath)) return false;

            try
            {
                var doc = JsonSerializer.Deserialize<LedgerDocument>(File.ReadAllText(_filePath), JsonOptions);
                if (doc is null || !doc.PendingRestore || !double.IsFinite(doc.VolumeLevel))
                {
                    return false;
                }

                level = VolumeLevel.Clamp(doc.VolumeLevel);
                wasMuted = doc.WasMuted;
                return true;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Clears the pending restore ledger after system output volume has been restored cleanly.
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath)) return;

            try
            {
                File.Delete(_filePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fallback to atomic cleared state if deletion is temporarily blocked.
                var cleared = new LedgerDocument
                {
                    Version = 1,
                    PendingRestore = false,
                    VolumeLevel = 0.0,
                    WasMuted = false,
                    SavedAtUtc = _clock().ToUniversalTime(),
                };
                AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(cleared, JsonOptions));
            }
        }
    }
}
