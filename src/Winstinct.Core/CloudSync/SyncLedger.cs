using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Winstinct.Core.Launcher;

namespace Winstinct.Core.CloudSync;

/// <summary>
/// Pure Last-Write-Wins (LWW) reconciliation engine computing deterministic push/pull sync plans
/// with tombstone propagation and category filtering.
/// </summary>
public static class SyncLedger
{
    private readonly record struct RecordKey(SyncCategory Category, string Key);

    /// <summary>
    /// Reconciles local and remote sync record snapshots for <paramref name="enabledCategories"/> using
    /// deterministic Last-Write-Wins ordering: newer <see cref="SyncRecord.ModifiedUtc"/>, tie-breaking by
    /// higher <see cref="SyncRecord.Revision"/>, then lexicographical <see cref="SyncRecord.DeviceId"/>.
    /// Tombstones (<see cref="SyncRecord.IsDeleted"/>) are propagated without resurrection.
    /// </summary>
    public static SyncPlan Reconcile(
        IReadOnlyList<SyncRecord> local,
        IReadOnlyList<SyncRecord> remote,
        SyncCategory enabledCategories)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(remote);

        if (enabledCategories == SyncCategory.None)
        {
            return new SyncPlan([], [], []);
        }

        var localMap = IndexLatestRecords(local, enabledCategories);
        var remoteMap = IndexLatestRecords(remote, enabledCategories);

        var allKeys = new SortedSet<RecordKey>(RecordKeyComparer.Instance);
        allKeys.UnionWith(localMap.Keys);
        allKeys.UnionWith(remoteMap.Keys);

        var toPush = new List<SyncRecord>();
        var toPull = new List<SyncRecord>();
        var conflicts = new List<SyncConflict>();

        foreach (var key in allKeys)
        {
            var hasLocal = localMap.TryGetValue(key, out var localRec);
            var hasRemote = remoteMap.TryGetValue(key, out var remoteRec);

            if (hasLocal && !hasRemote)
            {
                toPush.Add(localRec!);
                continue;
            }

            if (!hasLocal && hasRemote)
            {
                toPull.Add(remoteRec!);
                continue;
            }

            if (AreConverged(localRec!, remoteRec!))
            {
                continue;
            }

            var (winner, reason) = ResolveConflict(localRec!, remoteRec!);
            conflicts.Add(new SyncConflict(
                Key: key.Key,
                Category: key.Category,
                Local: localRec!,
                Remote: remoteRec!,
                Winner: winner,
                Reason: reason));

            if (winner == SyncConflictWinner.Local)
            {
                toPush.Add(localRec!);
            }
            else
            {
                toPull.Add(remoteRec!);
            }
        }

        return new SyncPlan(toPush, toPull, conflicts);
    }

    /// <summary>
    /// Deterministically picks the winning side between two conflicting versions of the same key:
    /// newer <see cref="SyncRecord.ModifiedUtc"/> &gt; higher <see cref="SyncRecord.Revision"/>
    /// &gt; lexicographical <see cref="SyncRecord.DeviceId"/> (Ordinal).
    /// </summary>
    public static (SyncConflictWinner Winner, SyncConflictReason Reason) ResolveConflict(
        SyncRecord local,
        SyncRecord remote)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(remote);

        var timeCmp = local.ModifiedUtc.ToUniversalTime().CompareTo(remote.ModifiedUtc.ToUniversalTime());
        if (timeCmp != 0)
        {
            return (timeCmp > 0 ? SyncConflictWinner.Local : SyncConflictWinner.Remote, SyncConflictReason.NewerTimestamp);
        }

        var revCmp = local.Revision.CompareTo(remote.Revision);
        if (revCmp != 0)
        {
            return (revCmp > 0 ? SyncConflictWinner.Local : SyncConflictWinner.Remote, SyncConflictReason.HigherRevision);
        }

        var deviceCmp = string.Compare(local.DeviceId ?? string.Empty, remote.DeviceId ?? string.Empty, StringComparison.Ordinal);
        if (deviceCmp != 0)
        {
            return (deviceCmp > 0 ? SyncConflictWinner.Local : SyncConflictWinner.Remote, SyncConflictReason.DeviceIdTieBreaker);
        }

        // Degenerate exact-tie fallback: prefer tombstones so deletions are never silently resurrected.
        if (local.IsDeleted != remote.IsDeleted)
        {
            return (local.IsDeleted ? SyncConflictWinner.Local : SyncConflictWinner.Remote, SyncConflictReason.TombstonePrecedence);
        }

        var hashCmp = string.Compare(local.ContentSha256 ?? string.Empty, remote.ContentSha256 ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        return (hashCmp >= 0 ? SyncConflictWinner.Local : SyncConflictWinner.Remote, SyncConflictReason.ContentHashTieBreaker);
    }

    private static Dictionary<RecordKey, SyncRecord> IndexLatestRecords(
        IReadOnlyList<SyncRecord> records,
        SyncCategory enabledCategories)
    {
        var map = new Dictionary<RecordKey, SyncRecord>();

        foreach (var record in records)
        {
            if (record is null || string.IsNullOrWhiteSpace(record.Key))
            {
                continue;
            }

            if (!IsCategoryEnabled(record.Category, enabledCategories))
            {
                continue;
            }

            var normalized = record with
            {
                Key = record.Key.Trim(),
                ModifiedUtc = record.ModifiedUtc.ToUniversalTime(),
                DeviceId = (record.DeviceId ?? string.Empty).Trim(),
                ContentSha256 = (record.ContentSha256 ?? string.Empty).Trim(),
            };

            var key = new RecordKey(normalized.Category, normalized.Key);
            if (!map.TryGetValue(key, out var existing))
            {
                map[key] = normalized;
                continue;
            }

            var (winner, _) = ResolveConflict(existing, normalized);
            if (winner == SyncConflictWinner.Remote)
            {
                map[key] = normalized;
            }
        }

        return map;
    }

    private static bool IsCategoryEnabled(SyncCategory recordCategory, SyncCategory enabledCategories) =>
        recordCategory != SyncCategory.None && (enabledCategories & recordCategory) == recordCategory;

    private static bool AreConverged(SyncRecord local, SyncRecord remote)
    {
        if (local.IsDeleted && remote.IsDeleted)
        {
            return true;
        }

        if (local.IsDeleted != remote.IsDeleted)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(local.ContentSha256)
            && string.Equals(local.ContentSha256, remote.ContentSha256, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return local.ModifiedUtc.ToUniversalTime() == remote.ModifiedUtc.ToUniversalTime()
            && local.Revision == remote.Revision
            && string.Equals(local.DeviceId, remote.DeviceId, StringComparison.Ordinal)
            && PayloadsEqual(local.Payload, remote.Payload);
    }

    private static bool PayloadsEqual(byte[]? left, byte[]? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;
        return left.AsSpan().SequenceEqual(right);
    }

    private sealed class RecordKeyComparer : IComparer<RecordKey>
    {
        public static RecordKeyComparer Instance { get; } = new();

        public int Compare(RecordKey x, RecordKey y)
        {
            var catCmp = x.Category.CompareTo(y.Category);
            if (catCmp != 0) return catCmp;
            return string.Compare(x.Key, y.Key, StringComparison.Ordinal);
        }
    }
}

/// <summary>
/// Atomic JSON state store persisting this machine's generated <see cref="DeviceId"/>,
/// <see cref="LastSyncUtc"/>, <see cref="KnownDevices"/>, and per-key sync watermarks
/// (<c>LastSyncedRevision</c> and <c>ContentSha256</c>).
/// </summary>
public sealed class SyncStateStore
{
    private sealed class PersistedDocument
    {
        public int Version { get; set; } = 1;
        public string? DeviceId { get; set; }
        public DateTimeOffset? LastSyncUtc { get; set; }
        public List<SyncDeviceInfo> KnownDevices { get; set; } = [];
        public List<SyncedKeyState> SyncedKeys { get; set; } = [];
    }

    private readonly record struct StoreKey(SyncCategory Category, string Key);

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
    private readonly Lock _gate = new();
    private readonly Dictionary<string, SyncDeviceInfo> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<StoreKey, SyncedKeyState> _keyStates = [];

    private string _deviceId;
    private DateTimeOffset? _lastSyncUtc;

    /// <summary>Increments on every persisted mutation.</summary>
    public int Revision { get; private set; }

    /// <summary>Stable device identifier generated once per machine and persisted atomically.</summary>
    public string DeviceId { get { lock (_gate) return _deviceId; } }

    /// <summary>UTC timestamp of the last completed sync cycle, or <see langword="null"/> if never synced.</summary>
    public DateTimeOffset? LastSyncUtc { get { lock (_gate) return _lastSyncUtc; } }

    /// <summary>Known peer and local devices ordered by most recently seen.</summary>
    public IReadOnlyList<SyncDeviceInfo> KnownDevices
    {
        get
        {
            lock (_gate)
            {
                return BuildSortedDevicesUnsafe();
            }
        }
    }

    /// <summary>All persisted per-key sync watermarks in deterministic order.</summary>
    public IReadOnlyList<SyncedKeyState> SyncedKeys
    {
        get
        {
            lock (_gate)
            {
                return BuildSortedKeysUnsafe();
            }
        }
    }

    /// <summary>Per-key sync watermarks indexed by canonical <c>Key|Category</c> associated data string.</summary>
    public IReadOnlyDictionary<string, SyncedKeyState> KeyStates
    {
        get
        {
            lock (_gate)
            {
                return _keyStates.Values.ToDictionary(
                    k => SyncRecord.BuildAssociatedData(k.Key, k.Category),
                    k => k,
                    StringComparer.Ordinal);
            }
        }
    }

    public SyncStateStore(string? filePath = null, string? initialDeviceId = null)
    {
        _filePath = filePath;
        _deviceId = string.Empty;

        var loadedFromDisk = false;
        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            try
            {
                var doc = JsonSerializer.Deserialize<PersistedDocument>(File.ReadAllText(filePath), JsonOptions);
                if (doc is not null)
                {
                    if (!string.IsNullOrWhiteSpace(doc.DeviceId))
                    {
                        _deviceId = doc.DeviceId.Trim();
                        loadedFromDisk = true;
                    }

                    _lastSyncUtc = doc.LastSyncUtc?.ToUniversalTime();

                    if (doc.KnownDevices is not null)
                    {
                        foreach (var device in doc.KnownDevices)
                        {
                            if (device is null || string.IsNullOrWhiteSpace(device.DeviceId)) continue;
                            var normalized = NormalizeDevice(device);
                            _devices[normalized.DeviceId] = normalized;
                        }
                    }

                    if (doc.SyncedKeys is not null)
                    {
                        foreach (var entry in doc.SyncedKeys)
                        {
                            if (entry is null || string.IsNullOrWhiteSpace(entry.Key) || entry.Category == SyncCategory.None) continue;
                            var normalized = NormalizeKeyState(entry);
                            _keyStates[new StoreKey(normalized.Category, normalized.Key)] = normalized;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _deviceId = string.Empty;
                _lastSyncUtc = null;
                _devices.Clear();
                _keyStates.Clear();
            }
        }

        if (string.IsNullOrWhiteSpace(_deviceId))
        {
            _deviceId = !string.IsNullOrWhiteSpace(initialDeviceId)
                ? initialDeviceId.Trim()
                : Guid.NewGuid().ToString("N");

            // Persist newly generated DeviceId immediately so restarts reuse the exact same identity.
            if (!loadedFromDisk && !string.IsNullOrWhiteSpace(_filePath))
            {
                CommitUnsafe();
            }
        }
    }

    /// <summary>Returns an immutable point-in-time snapshot of all persisted sync state.</summary>
    public SyncStateSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new SyncStateSnapshot(
                _deviceId,
                _lastSyncUtc,
                BuildSortedDevicesUnsafe(),
                BuildSortedKeysUnsafe());
        }
    }

    /// <summary>Looks up the persisted sync watermark for (<paramref name="key"/>, <paramref name="category"/>).</summary>
    public SyncedKeyState? FindKeyState(string key, SyncCategory category)
    {
        if (string.IsNullOrWhiteSpace(key) || category == SyncCategory.None) return null;
        lock (_gate)
        {
            return _keyStates.TryGetValue(new StoreKey(category, key.Trim()), out var state) ? state : null;
        }
    }

    /// <summary>Records a completed sync cycle, updating <see cref="LastSyncUtc"/>, synced key watermarks, and optional device metadata atomically.</summary>
    public void RecordSyncCompleted(
        DateTimeOffset syncedAtUtc,
        IEnumerable<SyncRecord>? syncedRecords = null,
        SyncDeviceInfo? localDevice = null)
    {
        var utc = syncedAtUtc.ToUniversalTime();
        lock (_gate)
        {
            _lastSyncUtc = utc;

            if (localDevice is not null)
            {
                var normalizedDevice = NormalizeDevice(localDevice);
                _devices[normalizedDevice.DeviceId] = normalizedDevice;
            }

            if (syncedRecords is not null)
            {
                foreach (var record in syncedRecords)
                {
                    if (record is null || string.IsNullOrWhiteSpace(record.Key) || record.Category == SyncCategory.None)
                    {
                        continue;
                    }

                    var keyState = new SyncedKeyState(
                        Key: record.Key.Trim(),
                        Category: record.Category,
                        LastSyncedRevision: record.Revision,
                        ContentSha256: (record.ContentSha256 ?? string.Empty).Trim(),
                        ModifiedUtc: record.ModifiedUtc.ToUniversalTime(),
                        IsDeleted: record.IsDeleted);
                    _keyStates[new StoreKey(keyState.Category, keyState.Key)] = keyState;
                }
            }

            CommitUnsafe();
        }
    }

    /// <summary>Adds or updates metadata for a device participating in the sync vault.</summary>
    public void UpsertDevice(SyncDeviceInfo device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (string.IsNullOrWhiteSpace(device.DeviceId))
        {
            throw new ArgumentException("DeviceId cannot be empty.", nameof(device));
        }

        var normalized = NormalizeDevice(device);
        lock (_gate)
        {
            _devices[normalized.DeviceId] = normalized;
            CommitUnsafe();
        }
    }

    /// <summary>Removes a device entry from <see cref="KnownDevices"/>.</summary>
    public bool RemoveDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        lock (_gate)
        {
            if (!_devices.Remove(deviceId.Trim())) return false;
            CommitUnsafe();
            return true;
        }
    }

    /// <summary>Updates the persisted sync watermark for one <see cref="SyncRecord"/>.</summary>
    public void RecordKeySynced(SyncRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        RecordKeySynced(
            record.Key,
            record.Category,
            record.Revision,
            record.ContentSha256,
            record.ModifiedUtc,
            record.IsDeleted);
    }

    /// <summary>Updates the persisted sync watermark for (<paramref name="key"/>, <paramref name="category"/>).</summary>
    public void RecordKeySynced(
        string key,
        SyncCategory category,
        long lastSyncedRevision,
        string contentSha256,
        DateTimeOffset modifiedUtc,
        bool isDeleted = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (category == SyncCategory.None)
        {
            throw new ArgumentOutOfRangeException(nameof(category), category, "SyncCategory cannot be None.");
        }

        var entry = new SyncedKeyState(
            Key: key.Trim(),
            Category: category,
            LastSyncedRevision: lastSyncedRevision,
            ContentSha256: (contentSha256 ?? string.Empty).Trim(),
            ModifiedUtc: modifiedUtc.ToUniversalTime(),
            IsDeleted: isDeleted);

        lock (_gate)
        {
            _keyStates[new StoreKey(entry.Category, entry.Key)] = entry;
            CommitUnsafe();
        }
    }

    /// <summary>Removes one persisted per-key sync watermark.</summary>
    public bool RemoveKeyState(string key, SyncCategory category)
    {
        if (string.IsNullOrWhiteSpace(key) || category == SyncCategory.None) return false;
        lock (_gate)
        {
            if (!_keyStates.Remove(new StoreKey(category, key.Trim()))) return false;
            CommitUnsafe();
            return true;
        }
    }

    /// <summary>Clears all persisted per-key sync watermarks while preserving <see cref="DeviceId"/>.</summary>
    public void ClearKeyStates()
    {
        lock (_gate)
        {
            if (_keyStates.Count == 0) return;
            _keyStates.Clear();
            CommitUnsafe();
        }
    }

    private static SyncDeviceInfo NormalizeDevice(SyncDeviceInfo device) =>
        new(
            DeviceId: device.DeviceId.Trim(),
            MachineName: (device.MachineName ?? string.Empty).Trim(),
            LastSeenUtc: device.LastSeenUtc.ToUniversalTime(),
            AppVersion: (device.AppVersion ?? string.Empty).Trim());

    private static SyncedKeyState NormalizeKeyState(SyncedKeyState state) =>
        new(
            Key: state.Key.Trim(),
            Category: state.Category,
            LastSyncedRevision: state.LastSyncedRevision,
            ContentSha256: (state.ContentSha256 ?? string.Empty).Trim(),
            ModifiedUtc: state.ModifiedUtc.ToUniversalTime(),
            IsDeleted: state.IsDeleted);

    private List<SyncDeviceInfo> BuildSortedDevicesUnsafe() =>
        _devices.Values
            .OrderByDescending(d => d.LastSeenUtc)
            .ThenBy(d => d.DeviceId, StringComparer.Ordinal)
            .ToList();

    private List<SyncedKeyState> BuildSortedKeysUnsafe() =>
        _keyStates.Values
            .OrderBy(k => k.Category)
            .ThenBy(k => k.Key, StringComparer.Ordinal)
            .ToList();

    private void CommitUnsafe()
    {
        Revision++;
        if (string.IsNullOrWhiteSpace(_filePath)) return;

        var doc = new PersistedDocument
        {
            Version = 1,
            DeviceId = _deviceId,
            LastSyncUtc = _lastSyncUtc,
            KnownDevices = BuildSortedDevicesUnsafe(),
            SyncedKeys = BuildSortedKeysUnsafe(),
        };
        AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(doc, JsonOptions));
    }
}
