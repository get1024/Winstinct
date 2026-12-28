using System.Security.Cryptography;

namespace Winstinct.Core.CloudSync;

/// <summary>Supported Cloud Sync transport backends.</summary>
public enum SyncTransportKind
{
    Disabled,
    Folder,
    WebDav,
}

/// <summary>Selectable Winstinct data categories that may participate in Cloud Sync.</summary>
[Flags]
public enum SyncCategory
{
    None = 0,
    Settings = 1 << 0,
    Customization = 1 << 1,
    Snippets = 1 << 2,
    Quicklinks = 1 << 3,
    WindowLayouts = 1 << 4,
    CustomCommands = 1 << 5,
    Notes = 1 << 6,
    Widgets = 1 << 7,
    ClipboardText = 1 << 8,
    ClipboardImages = 1 << 9,
    DefaultSafe = Settings | Customization | Snippets | Quicklinks | WindowLayouts | CustomCommands | Notes | Widgets,
    All = DefaultSafe | ClipboardText | ClipboardImages,
}

/// <summary>Metadata describing one Winstinct installation participating in a sync vault.</summary>
public sealed record SyncDeviceInfo(
    string DeviceId,
    string MachineName,
    DateTimeOffset LastSeenUtc,
    string AppVersion);

/// <summary>
/// One versioned syncable item (or tombstone when <see cref="IsDeleted"/> is <see langword="true"/>)
/// identified by (<see cref="Category"/>, <see cref="Key"/>).
/// </summary>
public sealed record SyncRecord(
    string Key,
    SyncCategory Category,
    long Revision,
    DateTimeOffset ModifiedUtc,
    string DeviceId,
    bool IsDeleted,
    string ContentSha256,
    byte[]? Payload)
{
    /// <summary>Canonical authenticated associated data string (<c>Key|Category</c>) bound into E2EE envelopes.</summary>
    public string AssociatedData => BuildAssociatedData(Key, Category);

    /// <summary>Formats canonical authenticated associated data (<c>Key|Category</c>) for AEAD context binding.</summary>
    public static string BuildAssociatedData(string key, SyncCategory category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return $"{key.Trim()}|{category}";
    }

    /// <summary>Computes the lowercase 64-character SHA-256 hex digest of <paramref name="payload"/>.</summary>
    public static string ComputeContentSha256(ReadOnlySpan<byte> payload) =>
        Convert.ToHexStringLower(SHA256.HashData(payload));
}

/// <summary>Winning side chosen by the deterministic Last-Write-Wins conflict resolver.</summary>
public enum SyncConflictWinner
{
    Local,
    Remote,
}

/// <summary>Deterministic tie-break stage that resolved a conflict between local and remote records.</summary>
public enum SyncConflictReason
{
    NewerTimestamp,
    HigherRevision,
    DeviceIdTieBreaker,
    TombstonePrecedence,
    ContentHashTieBreaker,
}

/// <summary>Record of one resolved LWW conflict between local and remote versions of the same key.</summary>
public sealed record SyncConflict(
    string Key,
    SyncCategory Category,
    SyncRecord Local,
    SyncRecord Remote,
    SyncConflictWinner Winner,
    SyncConflictReason Reason);

/// <summary>Deterministic push/pull plan produced by <see cref="SyncLedger.Reconcile"/>.</summary>
public sealed record SyncPlan(
    IReadOnlyList<SyncRecord> ToPush,
    IReadOnlyList<SyncRecord> ToPull,
    IReadOnlyList<SyncConflict> ResolvedConflicts)
{
    /// <summary>Returns <see langword="true"/> when at least one record needs to be pushed or pulled.</summary>
    public bool HasChanges => ToPush.Count > 0 || ToPull.Count > 0;
}

/// <summary>Persisted per-key sync watermark tracking the last synced revision and content digest.</summary>
public sealed record SyncedKeyState(
    string Key,
    SyncCategory Category,
    long LastSyncedRevision,
    string ContentSha256,
    DateTimeOffset ModifiedUtc,
    bool IsDeleted);

/// <summary>Immutable snapshot of <see cref="SyncStateStore"/> persisted state.</summary>
public sealed record SyncStateSnapshot(
    string DeviceId,
    DateTimeOffset? LastSyncUtc,
    IReadOnlyList<SyncDeviceInfo> KnownDevices,
    IReadOnlyList<SyncedKeyState> SyncedKeys);
