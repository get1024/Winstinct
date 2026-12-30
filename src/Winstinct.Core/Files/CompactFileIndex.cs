using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Winstinct.Core.Search;

namespace Winstinct.Core.Files;

/// <summary>
/// Slab-backed in-memory file index engineered for low GC pressure and sub-10ms searches across
/// hundreds of thousands to millions of entries. Stores filenames in a contiguous UTF-8 byte slab
/// and node metadata in a flat struct array, with thread-safe concurrent reads via
/// <see cref="ReaderWriterLockSlim"/>.
/// </summary>
public sealed class CompactFileIndex : IDisposable
{
    private const int MaxPathDepth = 128;
    private const int MaxRunHistoryEntries = 2048;
    private const int MaxVolumes = 255;

    /// <summary>Sentinel <c>ParentIndex</c> for genuine direct children of a volume root.</summary>
    internal const int VolumeRootParentIndex = -1;

    /// <summary>Sentinel <c>ParentIndex</c> for entries whose parent FRN is unresolved or deleted.</summary>
    internal const int UnresolvedParentIndex = -2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct EntryRecord
    {
        public int ParentIndex;
        public int NameOffset;
        public int FoldedOffset;
        public ushort NameLength;
        public ushort FoldedLength;
        public byte VolumeIndex;
        public FileEntryFlags Flags;
        public ulong Frn;
        public long LastWriteUtcTicks;
    }

    internal sealed class VolumeSlot
    {
        public VolumeSlot(byte index, VolumeIndexCursor cursor, string rootPrefix)
        {
            Index = index;
            Cursor = cursor;
            RootPrefix = rootPrefix;
            Active = true;
        }

        public byte Index { get; }
        public VolumeIndexCursor Cursor { get; set; }
        public string RootPrefix { get; set; }
        public bool Active { get; set; }
        public Dictionary<ulong, int> FrnToIndex { get; } = [];
        public Dictionary<ulong, List<int>> PendingChildren { get; } = [];
        public Dictionary<int, ulong> ChildPendingParent { get; } = [];
        public Dictionary<(int ParentIndex, string FoldedName), int>? FolderLookup { get; set; }
    }

    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private readonly List<VolumeSlot> _volumes = [];
    private readonly ConcurrentDictionary<string, (int Count, long LastRunUtcTicks)> _runHistory =
        new(StringComparer.OrdinalIgnoreCase);

    private EntryRecord[] _entries;
    private int _entryCount;
    private int _liveCount;
    private int _deletedCount;

    private byte[] _nameSlab;
    private int _slabLength;
    private long _lastUpdatedUtcTicks;
    private bool _disposed;

    public CompactFileIndex(int initialEntryCapacity = 4096, int initialSlabBytes = 128 * 1024)
    {
        _entries = new EntryRecord[Math.Max(64, initialEntryCapacity)];
        _nameSlab = new byte[Math.Max(4096, initialSlabBytes)];
    }

    /// <summary>Number of non-deleted entries currently indexed.</summary>
    public int LiveCount
    {
        get
        {
            _lock.EnterReadLock();
            try { return _liveCount; }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>Total allocated entry slots (including tombstoned deletions prior to <see cref="Compact"/>).</summary>
    public int TotalSlotCount
    {
        get
        {
            _lock.EnterReadLock();
            try { return _entryCount; }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>Number of deleted tombstones awaiting compaction.</summary>
    public int DeletedCount
    {
        get
        {
            _lock.EnterReadLock();
            try { return _deletedCount; }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>Number of active registered volumes or roots.</summary>
    public int VolumeCount
    {
        get
        {
            _lock.EnterReadLock();
            try
            {
                var count = 0;
                for (var i = 0; i < _volumes.Count; i++)
                {
                    if (_volumes[i].Active) count++;
                }
                return count;
            }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>Current UTF-8 name slab consumption in bytes.</summary>
    public int SlabBytesUsed
    {
        get
        {
            _lock.EnterReadLock();
            try { return _slabLength; }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>Timestamp of the most recent mutation, or null if untouched.</summary>
    public DateTimeOffset? LastUpdatedUtc
    {
        get
        {
            _lock.EnterReadLock();
            try { return _lastUpdatedUtcTicks > 0 ? new DateTimeOffset(_lastUpdatedUtcTicks, TimeSpan.Zero) : null; }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>True when tombstones represent a meaningful fraction of allocated slots.</summary>
    public bool NeedsCompaction
    {
        get
        {
            _lock.EnterReadLock();
            try { return _deletedCount >= 10_000 && _deletedCount * 4 >= _entryCount; }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>Registers or updates a volume/root cursor and returns its compact <see cref="byte"/> volume index.</summary>
    public byte SetVolume(VolumeIndexCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var rootPrefix = NormalizeRootPrefix(cursor.RootPath);
        var normalizedCursor = cursor with { RootPath = rootPrefix };

        _lock.EnterWriteLock();
        try
        {
            for (var i = 0; i < _volumes.Count; i++)
            {
                var slot = _volumes[i];
                if (slot.Active && string.Equals(slot.RootPrefix, rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    slot.Cursor = normalizedCursor;
                    TouchUnsafe();
                    return slot.Index;
                }
            }

            // Reuse any previously cleared inactive slot if available.
            for (var i = 0; i < _volumes.Count; i++)
            {
                var slot = _volumes[i];
                if (!slot.Active)
                {
                    slot.Cursor = normalizedCursor;
                    slot.RootPrefix = rootPrefix;
                    slot.Active = true;
                    slot.FrnToIndex.Clear();
                    slot.PendingChildren.Clear();
                    slot.ChildPendingParent.Clear();
                    slot.FolderLookup = null;
                    TouchUnsafe();
                    return slot.Index;
                }
            }

            if (_volumes.Count >= MaxVolumes)
            {
                throw new InvalidOperationException($"CompactFileIndex supports at most {MaxVolumes} volumes.");
            }

            var index = (byte)_volumes.Count;
            _volumes.Add(new VolumeSlot(index, normalizedCursor, rootPrefix));
            TouchUnsafe();
            return index;
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Updates the USN/serial cursor for an already-registered volume.</summary>
    public void UpdateVolumeCursor(byte volumeIndex, VolumeIndexCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        _lock.EnterWriteLock();
        try
        {
            var slot = GetActiveVolumeOrThrow(volumeIndex);
            var rootPrefix = NormalizeRootPrefix(cursor.RootPath);
            slot.RootPrefix = rootPrefix;
            slot.Cursor = cursor with { RootPath = rootPrefix };
            TouchUnsafe();
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Returns a thread-safe snapshot of all active volume cursors.</summary>
    public IReadOnlyList<VolumeIndexCursor> GetVolumes()
    {
        _lock.EnterReadLock();
        try
        {
            var list = new List<VolumeIndexCursor>(_volumes.Count);
            for (var i = 0; i < _volumes.Count; i++)
            {
                if (_volumes[i].Active) list.Add(_volumes[i].Cursor);
            }
            return list;
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>Tries to resolve a registered volume index by root path.</summary>
    public bool TryGetVolumeIndex(string rootPath, out byte volumeIndex)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            volumeIndex = 0;
            return false;
        }
        var rootPrefix = NormalizeRootPrefix(rootPath);
        _lock.EnterReadLock();
        try
        {
            for (var i = 0; i < _volumes.Count; i++)
            {
                if (_volumes[i].Active && string.Equals(_volumes[i].RootPrefix, rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    volumeIndex = _volumes[i].Index;
                    return true;
                }
            }
            volumeIndex = 0;
            return false;
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>Tries to fetch the active cursor for <paramref name="volumeIndex"/>.</summary>
    public bool TryGetVolumeCursor(byte volumeIndex, out VolumeIndexCursor? cursor)
    {
        _lock.EnterReadLock();
        try
        {
            if (volumeIndex < _volumes.Count && _volumes[volumeIndex].Active)
            {
                cursor = _volumes[volumeIndex].Cursor;
                return true;
            }
            cursor = null;
            return false;
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>Marks all entries belonging to <paramref name="volumeIndex"/> as deleted and clears its lookup maps.</summary>
    public int ClearVolume(byte volumeIndex, bool deactivateVolume = false)
    {
        _lock.EnterWriteLock();
        try
        {
            if (volumeIndex >= _volumes.Count || !_volumes[volumeIndex].Active) return 0;
            var slot = _volumes[volumeIndex];
            var removed = 0;
            for (var i = 0; i < _entryCount; i++)
            {
                ref var entry = ref _entries[i];
                if (entry.VolumeIndex == volumeIndex && (entry.Flags & FileEntryFlags.Deleted) == 0)
                {
                    entry.Flags |= FileEntryFlags.Deleted;
                    _liveCount--;
                    _deletedCount++;
                    removed++;
                }
            }
            slot.FrnToIndex.Clear();
            slot.PendingChildren.Clear();
            slot.ChildPendingParent.Clear();
            slot.FolderLookup = null;
            if (deactivateVolume) slot.Active = false;
            TouchUnsafe();
            return removed;
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Clears all entries belonging to the volume identified by <paramref name="rootPath"/>.</summary>
    public int ClearVolume(string rootPath, bool deactivateVolume = false)
    {
        if (!TryGetVolumeIndex(rootPath, out var volIdx)) return 0;
        return ClearVolume(volIdx, deactivateVolume);
    }

    /// <summary>
    /// Inserts or updates an entry by NTFS File Reference Number (<paramref name="frn"/>).
    /// Supports out-of-order MFT enumeration via automatic deferred parent linking.
    /// </summary>
    public int Upsert(
        byte volumeIndex,
        ulong frn,
        ulong parentFrn,
        string name,
        FileEntryFlags flags,
        long lastWriteUtcTicks = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        flags &= ~FileEntryFlags.Deleted;

        _lock.EnterWriteLock();
        try
        {
            var slot = GetActiveVolumeOrThrow(volumeIndex);
            var parentIndex = ResolveParentIndexUnsafe(slot, parentFrn, out var pendingParentFrn);

            if (frn != 0 && slot.FrnToIndex.TryGetValue(frn, out var existingIdx))
            {
                ref var existing = ref _entries[existingIdx];
                var wasDeleted = (existing.Flags & FileEntryFlags.Deleted) != 0;
                var wasFolder = !wasDeleted && (existing.Flags & FileEntryFlags.Folder) != 0;
                var oldParent = existing.ParentIndex;
                var oldFolded = wasFolder && slot.FolderLookup is not null ? ReadFoldedStringUnsafe(in existing) : null;

                if (wasDeleted)
                {
                    _liveCount++;
                    _deletedCount = Math.Max(0, _deletedCount - 1);
                }

                if (!NameMatchesUnsafe(in existing, name))
                {
                    AppendNameUnsafe(name, out existing.NameOffset, out existing.NameLength, out existing.FoldedOffset, out existing.FoldedLength);
                }

                existing.ParentIndex = parentIndex;
                existing.Flags = flags;
                if (lastWriteUtcTicks > 0) existing.LastWriteUtcTicks = lastWriteUtcTicks;

                UpdatePendingParentUnsafe(slot, existingIdx, pendingParentFrn);
                ResolvePendingChildrenUnsafe(slot, frn, existingIdx);

                if (slot.FolderLookup is not null)
                {
                    if (wasFolder && oldFolded is not null) slot.FolderLookup.Remove((oldParent, oldFolded));
                    if ((flags & FileEntryFlags.Folder) != 0 && existing.ParentIndex >= VolumeRootParentIndex)
                    {
                        slot.FolderLookup[(existing.ParentIndex, ReadFoldedStringUnsafe(in existing))] = existingIdx;
                    }
                }

                TouchUnsafe();
                return existingIdx;
            }

            var idx = AllocateEntryUnsafe(volumeIndex, parentIndex, name, flags, frn, lastWriteUtcTicks);
            UpdatePendingParentUnsafe(slot, idx, pendingParentFrn);
            if (frn != 0)
            {
                slot.FrnToIndex[frn] = idx;
                ResolvePendingChildrenUnsafe(slot, frn, idx);
            }
            if (slot.FolderLookup is not null && (flags & FileEntryFlags.Folder) != 0 && parentIndex >= VolumeRootParentIndex)
            {
                slot.FolderLookup[(parentIndex, ReadFoldedStringUnsafe(in _entries[idx]))] = idx;
            }

            TouchUnsafe();
            return idx;
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>
    /// Fast O(1) insertion using a known <paramref name="parentIndex"/> (ideal for top-down directory crawlers).
    /// </summary>
    public int UpsertByParentIndex(
        byte volumeIndex,
        int parentIndex,
        string name,
        FileEntryFlags flags,
        ulong frn = 0,
        long lastWriteUtcTicks = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        flags &= ~FileEntryFlags.Deleted;

        _lock.EnterWriteLock();
        try
        {
            var slot = GetActiveVolumeOrThrow(volumeIndex);
            if (parentIndex < -1 || parentIndex >= _entryCount)
            {
                throw new ArgumentOutOfRangeException(nameof(parentIndex));
            }

            if (frn != 0 && slot.FrnToIndex.TryGetValue(frn, out var existingIdx))
            {
                ref var existing = ref _entries[existingIdx];
                if ((existing.Flags & FileEntryFlags.Deleted) != 0)
                {
                    _liveCount++;
                    _deletedCount = Math.Max(0, _deletedCount - 1);
                }
                if (!NameMatchesUnsafe(in existing, name))
                {
                    AppendNameUnsafe(name, out existing.NameOffset, out existing.NameLength, out existing.FoldedOffset, out existing.FoldedLength);
                }
                existing.ParentIndex = parentIndex;
                existing.Flags = flags;
                if (lastWriteUtcTicks > 0) existing.LastWriteUtcTicks = lastWriteUtcTicks;
                slot.ChildPendingParent.Remove(existingIdx);
                ResolvePendingChildrenUnsafe(slot, frn, existingIdx);
                if (slot.FolderLookup is not null && (flags & FileEntryFlags.Folder) != 0)
                {
                    slot.FolderLookup[(parentIndex, ReadFoldedStringUnsafe(in existing))] = existingIdx;
                }
                TouchUnsafe();
                return existingIdx;
            }

            var idx = AllocateEntryUnsafe(volumeIndex, parentIndex, name, flags, frn, lastWriteUtcTicks);
            if (frn != 0)
            {
                slot.FrnToIndex[frn] = idx;
                ResolvePendingChildrenUnsafe(slot, frn, idx);
            }
            if (slot.FolderLookup is not null && (flags & FileEntryFlags.Folder) != 0)
            {
                slot.FolderLookup[(parentIndex, ReadFoldedStringUnsafe(in _entries[idx]))] = idx;
            }
            TouchUnsafe();
            return idx;
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>
    /// Inserts or updates a file or folder by full Windows path, auto-creating any missing ancestor folders
    /// under the matching registered volume. Returns -1 if no registered volume owns <paramref name="fullPath"/>.
    /// </summary>
    public int UpsertPath(string fullPath, FileEntryFlags flags, long lastWriteUtcTicks = 0)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return -1;
        flags &= ~FileEntryFlags.Deleted;

        _lock.EnterWriteLock();
        try
        {
            if (!TryMatchVolumeUnsafe(fullPath, out var slot, out var relativeSegments) || relativeSegments.Count == 0)
            {
                return -1;
            }

            var folderLookup = EnsureFolderLookupUnsafe(slot);
            var parentIndex = EnsureAncestorFoldersUnsafe(slot, folderLookup, relativeSegments, relativeSegments.Count - 1);
            var leafName = relativeSegments[^1];
            var foldedLeaf = SearchNormalization.Fold(leafName);

            var existingIdx = FindChildEntryUnsafe(slot, folderLookup, parentIndex, foldedLeaf, (flags & FileEntryFlags.Folder) != 0);
            if (existingIdx >= 0)
            {
                ref var existing = ref _entries[existingIdx];
                if (!NameMatchesUnsafe(in existing, leafName))
                {
                    AppendNameUnsafe(leafName, out existing.NameOffset, out existing.NameLength, out existing.FoldedOffset, out existing.FoldedLength);
                }
                existing.Flags = flags;
                if (lastWriteUtcTicks > 0) existing.LastWriteUtcTicks = lastWriteUtcTicks;
                if ((flags & FileEntryFlags.Folder) != 0) folderLookup[(parentIndex, foldedLeaf)] = existingIdx;
                TouchUnsafe();
                return existingIdx;
            }

            var idx = AllocateEntryUnsafe(slot.Index, parentIndex, leafName, flags, frn: 0, lastWriteUtcTicks);
            if ((flags & FileEntryFlags.Folder) != 0)
            {
                folderLookup[(parentIndex, foldedLeaf)] = idx;
            }
            TouchUnsafe();
            return idx;
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Renames or reparents an entry identified by NTFS FRN.</summary>
    public bool Rename(
        byte volumeIndex,
        ulong frn,
        string newName,
        ulong? newParentFrn = null,
        FileEntryFlags? updatedFlags = null,
        long? lastWriteUtcTicks = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(newName);

        _lock.EnterWriteLock();
        try
        {
            if (volumeIndex >= _volumes.Count || !_volumes[volumeIndex].Active) return false;
            var slot = _volumes[volumeIndex];
            if (!slot.FrnToIndex.TryGetValue(frn, out var idx)) return false;

            ref var entry = ref _entries[idx];
            if ((entry.Flags & FileEntryFlags.Deleted) != 0) return false;

            var oldParent = entry.ParentIndex;
            var wasFolder = (entry.Flags & FileEntryFlags.Folder) != 0;
            var oldFolded = wasFolder && slot.FolderLookup is not null ? ReadFoldedStringUnsafe(in entry) : null;

            if (!NameMatchesUnsafe(in entry, newName))
            {
                AppendNameUnsafe(newName, out entry.NameOffset, out entry.NameLength, out entry.FoldedOffset, out entry.FoldedLength);
            }

            if (newParentFrn is { } pFrn)
            {
                entry.ParentIndex = ResolveParentIndexUnsafe(slot, pFrn, out var pendingParentFrn);
                UpdatePendingParentUnsafe(slot, idx, pendingParentFrn);
            }

            if (updatedFlags is { } f)
            {
                entry.Flags = f & ~FileEntryFlags.Deleted;
            }

            if (lastWriteUtcTicks is { } ticks && ticks > 0)
            {
                entry.LastWriteUtcTicks = ticks;
            }

            if (slot.FolderLookup is not null)
            {
                if (wasFolder && oldFolded is not null) slot.FolderLookup.Remove((oldParent, oldFolded));
                if ((entry.Flags & FileEntryFlags.Folder) != 0 && entry.ParentIndex >= VolumeRootParentIndex)
                {
                    slot.FolderLookup[(entry.ParentIndex, ReadFoldedStringUnsafe(in entry))] = idx;
                }
            }

            TouchUnsafe();
            return true;
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Renames or moves an entry identified by full path (suitable for user-space filesystem watchers).</summary>
    public bool RenamePath(
        string oldFullPath,
        string newFullPath,
        FileEntryFlags? updatedFlags = null,
        long? lastWriteUtcTicks = null)
    {
        if (string.IsNullOrWhiteSpace(oldFullPath) || string.IsNullOrWhiteSpace(newFullPath)) return false;

        _lock.EnterWriteLock();
        try
        {
            if (!TryFindEntryByPathUnsafe(oldFullPath, out var oldSlot, out var idx)) return false;
            if (!TryMatchVolumeUnsafe(newFullPath, out var newSlot, out var newSegments) || newSegments.Count == 0) return false;

            ref var entry = ref _entries[idx];
            var wasFolder = (entry.Flags & FileEntryFlags.Folder) != 0;
            var oldParent = entry.ParentIndex;
            var oldFolded = wasFolder && oldSlot.FolderLookup is not null ? ReadFoldedStringUnsafe(in entry) : null;

            var newFolderLookup = EnsureFolderLookupUnsafe(newSlot);
            var newParent = EnsureAncestorFoldersUnsafe(newSlot, newFolderLookup, newSegments, newSegments.Count - 1);
            var newLeaf = newSegments[^1];

            if (!NameMatchesUnsafe(in entry, newLeaf))
            {
                AppendNameUnsafe(newLeaf, out entry.NameOffset, out entry.NameLength, out entry.FoldedOffset, out entry.FoldedLength);
            }

            entry.ParentIndex = newParent;
            oldSlot.ChildPendingParent.Remove(idx);
            if (updatedFlags is { } f) entry.Flags = f & ~FileEntryFlags.Deleted;
            if (lastWriteUtcTicks is { } ticks && ticks > 0) entry.LastWriteUtcTicks = ticks;

            if (oldSlot.Index != newSlot.Index)
            {
                var oldVolIdx = oldSlot.Index;
                entry.VolumeIndex = newSlot.Index;
                if (entry.Frn != 0)
                {
                    oldSlot.FrnToIndex.Remove(entry.Frn);
                    newSlot.FrnToIndex[entry.Frn] = idx;
                }
                if (wasFolder)
                {
                    ReassignSubtreeVolumeUnsafe(idx, oldVolIdx, newSlot.Index);
                    oldSlot.FolderLookup = null;
                    newSlot.FolderLookup = null;
                }
            }
            else if (oldSlot.FolderLookup is not null)
            {
                if (wasFolder && oldFolded is not null) oldSlot.FolderLookup.Remove((oldParent, oldFolded));
                if ((entry.Flags & FileEntryFlags.Folder) != 0)
                {
                    oldSlot.FolderLookup[(newParent, ReadFoldedStringUnsafe(in entry))] = idx;
                }
            }

            TouchUnsafe();
            return true;
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Deletes a single entry identified by NTFS FRN.</summary>
    public bool Remove(byte volumeIndex, ulong frn)
    {
        _lock.EnterWriteLock();
        try
        {
            if (volumeIndex >= _volumes.Count || !_volumes[volumeIndex].Active) return false;
            var slot = _volumes[volumeIndex];
            if (!slot.FrnToIndex.Remove(frn, out var idx)) return false;
            return MarkDeletedUnsafe(slot, idx);
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Deletes a single entry by internal index.</summary>
    public bool RemoveByIndex(int entryIndex)
    {
        _lock.EnterWriteLock();
        try
        {
            if ((uint)entryIndex >= (uint)_entryCount) return false;
            var volIdx = _entries[entryIndex].VolumeIndex;
            var slot = _volumes[volIdx];
            if (_entries[entryIndex].Frn != 0) slot.FrnToIndex.Remove(_entries[entryIndex].Frn);
            return MarkDeletedUnsafe(slot, entryIndex);
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Deletes a single entry identified by full path.</summary>
    public bool RemovePath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        _lock.EnterWriteLock();
        try
        {
            if (!TryFindEntryByPathUnsafe(fullPath, out var slot, out var idx)) return false;
            if (_entries[idx].Frn != 0) slot.FrnToIndex.Remove(_entries[idx].Frn);
            return MarkDeletedUnsafe(slot, idx);
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Deletes an entry and all of its descendants by NTFS FRN. Returns the number of entries deleted.</summary>
    public int RemoveSubtree(byte volumeIndex, ulong frn)
    {
        _lock.EnterWriteLock();
        try
        {
            if (volumeIndex >= _volumes.Count || !_volumes[volumeIndex].Active) return 0;
            var slot = _volumes[volumeIndex];
            if (!slot.FrnToIndex.TryGetValue(frn, out var rootIdx)) return 0;
            return RemoveSubtreeUnsafe(slot, rootIdx);
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Deletes an entry and all of its descendants by internal entry index.</summary>
    public int RemoveSubtree(int rootEntryIndex)
    {
        _lock.EnterWriteLock();
        try
        {
            if ((uint)rootEntryIndex >= (uint)_entryCount) return 0;
            if ((_entries[rootEntryIndex].Flags & FileEntryFlags.Deleted) != 0) return 0;
            var slot = _volumes[_entries[rootEntryIndex].VolumeIndex];
            return RemoveSubtreeUnsafe(slot, rootEntryIndex);
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Deletes an entry and all of its descendants by full path.</summary>
    public int RemoveSubtreeByPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return 0;
        _lock.EnterWriteLock();
        try
        {
            if (!TryFindEntryByPathUnsafe(fullPath, out var slot, out var rootIdx)) return 0;
            return RemoveSubtreeUnsafe(slot, rootIdx);
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>
    /// Rebuilds the entry table and UTF-8 slab without tombstoned deletions, remapping parent indices
    /// and FRN lookup tables cleanly.
    /// </summary>
    public void Compact()
    {
        _lock.EnterWriteLock();
        try
        {
            if (_deletedCount == 0) return;

            var oldToNew = new int[_entryCount];
            Array.Fill(oldToNew, -1);

            var newCount = 0;
            var newSlabNeeded = 0;
            for (var i = 0; i < _entryCount; i++)
            {
                ref readonly var e = ref _entries[i];
                if ((e.Flags & FileEntryFlags.Deleted) != 0) continue;
                oldToNew[i] = newCount++;
                newSlabNeeded += e.NameLength;
                if (e.FoldedOffset != e.NameOffset) newSlabNeeded += e.FoldedLength;
            }

            var nextEntries = new EntryRecord[Math.Max(64, newCount)];
            var nextSlab = new byte[Math.Max(4096, newSlabNeeded)];
            var nextSlabPos = 0;

            for (var i = 0; i < _volumes.Count; i++)
            {
                _volumes[i].FrnToIndex.Clear();
                _volumes[i].FolderLookup = null;
            }

            for (var i = 0; i < _entryCount; i++)
            {
                var newIdx = oldToNew[i];
                if (newIdx < 0) continue;

                ref readonly var src = ref _entries[i];
                var nameOff = nextSlabPos;
                Buffer.BlockCopy(_nameSlab, src.NameOffset, nextSlab, nameOff, src.NameLength);
                nextSlabPos += src.NameLength;

                int foldedOff;
                if (src.FoldedOffset == src.NameOffset && src.FoldedLength == src.NameLength)
                {
                    foldedOff = nameOff;
                }
                else
                {
                    foldedOff = nextSlabPos;
                    Buffer.BlockCopy(_nameSlab, src.FoldedOffset, nextSlab, foldedOff, src.FoldedLength);
                    nextSlabPos += src.FoldedLength;
                }

                var remappedParent = RemapParentIndex(src.ParentIndex, oldToNew);

                nextEntries[newIdx] = new EntryRecord
                {
                    ParentIndex = remappedParent,
                    NameOffset = nameOff,
                    FoldedOffset = foldedOff,
                    NameLength = src.NameLength,
                    FoldedLength = src.FoldedLength,
                    VolumeIndex = src.VolumeIndex,
                    Flags = src.Flags,
                    Frn = src.Frn,
                    LastWriteUtcTicks = src.LastWriteUtcTicks,
                };

                if (src.Frn != 0 && src.VolumeIndex < _volumes.Count && _volumes[src.VolumeIndex].Active)
                {
                    _volumes[src.VolumeIndex].FrnToIndex[src.Frn] = newIdx;
                }
            }

            // Remap any remaining pending-child references.
            for (var i = 0; i < _volumes.Count; i++)
            {
                var slot = _volumes[i];
                var pending = slot.PendingChildren;
                if (pending.Count > 0)
                {
                    var emptyKeys = new List<ulong>();
                    foreach (var (parentFrn, list) in pending)
                    {
                        for (var j = list.Count - 1; j >= 0; j--)
                        {
                            var mapped = list[j] >= 0 && list[j] < oldToNew.Length ? oldToNew[list[j]] : -1;
                            if (mapped < 0) list.RemoveAt(j);
                            else list[j] = mapped;
                        }
                        if (list.Count == 0) emptyKeys.Add(parentFrn);
                    }
                    foreach (var k in emptyKeys) pending.Remove(k);
                }

                if (slot.ChildPendingParent.Count > 0)
                {
                    var remappedPending = new Dictionary<int, ulong>(slot.ChildPendingParent.Count);
                    foreach (var (oldChild, expectedParentFrn) in slot.ChildPendingParent)
                    {
                        var mapped = oldChild >= 0 && oldChild < oldToNew.Length ? oldToNew[oldChild] : -1;
                        if (mapped >= 0) remappedPending[mapped] = expectedParentFrn;
                    }
                    slot.ChildPendingParent.Clear();
                    foreach (var (newChild, expectedParentFrn) in remappedPending)
                    {
                        slot.ChildPendingParent[newChild] = expectedParentFrn;
                    }
                }
            }

            _entries = nextEntries;
            _entryCount = newCount;
            _liveCount = newCount;
            _deletedCount = 0;
            _nameSlab = nextSlab;
            _slabLength = nextSlabPos;
            TouchUnsafe();
        }
        finally { _lock.ExitWriteLock(); }
    }

    /// <summary>Reconstructs the full Windows path for an indexed entry, or null if deleted/invalid.</summary>
    public string? TryGetPath(int entryIndex)
    {
        _lock.EnterReadLock();
        try
        {
            if ((uint)entryIndex >= (uint)_entryCount) return null;
            if ((_entries[entryIndex].Flags & FileEntryFlags.Deleted) != 0) return null;
            Span<int> chain = stackalloc int[MaxPathDepth];
            return ReconstructPathUnsafe(entryIndex, chain);
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>Reconstructs the full Windows path for an indexed NTFS FRN, or null if absent.</summary>
    public string? TryGetPath(byte volumeIndex, ulong frn)
    {
        _lock.EnterReadLock();
        try
        {
            if (volumeIndex >= _volumes.Count || !_volumes[volumeIndex].Active) return null;
            if (!_volumes[volumeIndex].FrnToIndex.TryGetValue(frn, out var idx)) return null;
            if ((_entries[idx].Flags & FileEntryFlags.Deleted) != 0) return null;
            Span<int> chain = stackalloc int[MaxPathDepth];
            return ReconstructPathUnsafe(idx, chain);
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>Records that a file or folder was opened so future rankings and recents boost it.</summary>
    public void RecordRun(string path, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var ticks = (nowUtc ?? DateTimeOffset.UtcNow).UtcTicks;
        _runHistory.AddOrUpdate(
            path,
            _ => (1, ticks),
            (_, existing) => (Math.Min(existing.Count + 1, 1000), Math.Max(existing.LastRunUtcTicks, ticks)));

        if (_runHistory.Count > MaxRunHistoryEntries)
        {
            PruneRunHistory();
        }
    }

    /// <summary>Returns the recorded open count for <paramref name="path"/>.</summary>
    public int GetRunCount(string path) =>
        !string.IsNullOrWhiteSpace(path) && _runHistory.TryGetValue(path, out var entry) ? entry.Count : 0;

    /// <summary>
    /// Searches the index with multi-term, prefix, through-folder, filter, hidden, ignore-pattern,
    /// recent-only, and per-user privacy scoping, returning candidates ranked by <see cref="FileSearchQuery.Ranked"/>.
    /// </summary>
    public List<FileSearchResult> Search(
        FileSearchRequest request,
        FileSearchEnvironment environment,
        string? allowedUserHomePrefix = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(environment);

        var limit = Math.Max(1, request.Limit);
        var terms = FileSearchQuery.Terms(request.Query);

        _lock.EnterReadLock();
        try
        {
            if (request.RecentOnly || terms.Count == 0)
            {
                return SearchRecentUnsafe(request, environment, allowedUserHomePrefix, limit, cancellationToken);
            }

            return SearchTermsUnsafe(request, terms, environment, allowedUserHomePrefix, limit, cancellationToken);
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>Returns an internal snapshot view under read lock for <see cref="FileIndexSnapshotCodec"/>.</summary>
    internal void ExportForSnapshot(Action<IReadOnlyList<VolumeIndexCursor>, EntryRecord[], int, byte[], int, long> writer)
    {
        _lock.EnterReadLock();
        try
        {
            var volumes = new List<VolumeIndexCursor>(_volumes.Count);
            var volumeRemap = new byte[_volumes.Count];
            byte nextVol = 0;
            for (var i = 0; i < _volumes.Count; i++)
            {
                if (_volumes[i].Active)
                {
                    volumeRemap[i] = nextVol++;
                    volumes.Add(_volumes[i].Cursor);
                }
            }

            if (_deletedCount == 0 && volumes.Count == _volumes.Count)
            {
                writer(volumes, _entries, _entryCount, _nameSlab, _slabLength, _lastUpdatedUtcTicks);
                return;
            }

            // Compact into temporary snapshot arrays so tombstones are never written to disk.
            var oldToNew = new int[_entryCount];
            Array.Fill(oldToNew, -1);
            var liveCount = 0;
            var slabNeeded = 0;
            for (var i = 0; i < _entryCount; i++)
            {
                ref readonly var e = ref _entries[i];
                if ((e.Flags & FileEntryFlags.Deleted) != 0) continue;
                if (e.VolumeIndex >= _volumes.Count || !_volumes[e.VolumeIndex].Active) continue;
                oldToNew[i] = liveCount++;
                slabNeeded += e.NameLength;
                if (e.FoldedOffset != e.NameOffset) slabNeeded += e.FoldedLength;
            }

            var compactEntries = new EntryRecord[liveCount];
            var compactSlab = new byte[slabNeeded];
            var slabPos = 0;

            for (var i = 0; i < _entryCount; i++)
            {
                var dstIdx = oldToNew[i];
                if (dstIdx < 0) continue;
                ref readonly var src = ref _entries[i];

                var nameOff = slabPos;
                Buffer.BlockCopy(_nameSlab, src.NameOffset, compactSlab, nameOff, src.NameLength);
                slabPos += src.NameLength;

                int foldedOff;
                if (src.FoldedOffset == src.NameOffset && src.FoldedLength == src.NameLength)
                {
                    foldedOff = nameOff;
                }
                else
                {
                    foldedOff = slabPos;
                    Buffer.BlockCopy(_nameSlab, src.FoldedOffset, compactSlab, foldedOff, src.FoldedLength);
                    slabPos += src.FoldedLength;
                }

                compactEntries[dstIdx] = new EntryRecord
                {
                    ParentIndex = RemapParentIndex(src.ParentIndex, oldToNew),
                    NameOffset = nameOff,
                    FoldedOffset = foldedOff,
                    NameLength = src.NameLength,
                    FoldedLength = src.FoldedLength,
                    VolumeIndex = volumeRemap[src.VolumeIndex],
                    Flags = src.Flags,
                    Frn = src.Frn,
                    LastWriteUtcTicks = src.LastWriteUtcTicks,
                };
            }

            writer(volumes, compactEntries, liveCount, compactSlab, slabPos, _lastUpdatedUtcTicks);
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>Creates a hydrated <see cref="CompactFileIndex"/> from validated snapshot buffers.</summary>
    internal static CompactFileIndex ImportFromSnapshot(
        IReadOnlyList<VolumeIndexCursor> volumes,
        EntryRecord[] entries,
        byte[] nameSlab,
        long savedUtcTicks)
    {
        var index = new CompactFileIndex(Math.Max(64, entries.Length), Math.Max(4096, nameSlab.Length));
        for (var i = 0; i < volumes.Count; i++)
        {
            var rootPrefix = NormalizeRootPrefix(volumes[i].RootPath);
            index._volumes.Add(new VolumeSlot((byte)i, volumes[i] with { RootPath = rootPrefix }, rootPrefix));
        }

        index._entries = entries;
        index._entryCount = entries.Length;
        index._liveCount = entries.Length;
        index._deletedCount = 0;
        index._nameSlab = nameSlab;
        index._slabLength = nameSlab.Length;
        index._lastUpdatedUtcTicks = savedUtcTicks;

        for (var i = 0; i < entries.Length; i++)
        {
            ref readonly var e = ref entries[i];
            if (e.Frn != 0 && e.VolumeIndex < index._volumes.Count)
            {
                index._volumes[e.VolumeIndex].FrnToIndex[e.Frn] = i;
            }
        }

        return index;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lock.Dispose();
    }

    // ==================== Search Implementation ====================

    private List<FileSearchResult> SearchRecentUnsafe(
        FileSearchRequest request,
        FileSearchEnvironment environment,
        string? allowedUserHomePrefix,
        int limit,
        CancellationToken cancellationToken)
    {
        var homePrefix = string.IsNullOrWhiteSpace(environment.Home)
            ? string.Empty
            : environment.Home.TrimEnd('\\', '/') + "\\";
        var effectiveFilter = request.Filter == FileSearchFilter.All ? FileSearchFilter.All : request.Filter;
        var filesOnly = request.Filter == FileSearchFilter.All;

        // Track top (limit * 2) candidates by timestamp descending using a min-heap.
        var heapCap = Math.Max(limit * 2, 40);
        var heap = new PriorityQueue<(int EntryIndex, long SortTicks), long>(heapCap + 1);
        Span<int> chain = stackalloc int[MaxPathDepth];

        for (var i = 0; i < _entryCount; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            ref readonly var e = ref _entries[i];
            if ((e.Flags & FileEntryFlags.Deleted) != 0) continue;
            if (e.ParentIndex < VolumeRootParentIndex) continue;
            if (!request.IncludeHidden && (e.Flags & FileEntryFlags.Hidden) != 0) continue;

            var isFolder = (e.Flags & FileEntryFlags.Folder) != 0;
            if (filesOnly && isFolder) continue;
            if (!filesOnly && !FileSearchQuery.FilterAdmitsUtf8Name(effectiveFilter, FoldedSpanUnsafe(in e), isFolder)) continue;

            var ticks = e.LastWriteUtcTicks;
            if (ticks <= 0) continue;

            if (heap.Count >= heapCap && heap.TryPeek(out _, out var minTicks) && ticks <= minTicks)
            {
                continue;
            }

            // Reconstruct path only when candidate could enter the top heap.
            var path = ReconstructPathUnsafe(i, chain);
            if (path is null) continue;
            if (homePrefix.Length > 0 && !path.StartsWith(homePrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!FileSearchQuery.IsAllowedForUser(path, allowedUserHomePrefix)) continue;
            if (!request.IncludeHidden && FileSearchQuery.IsHiddenPath(path)) continue;
            if (FileSearchQuery.Prior(path, environment, request.IgnorePatterns) != 2) continue;

            heap.Enqueue((i, ticks), ticks);
            if (heap.Count > heapCap) heap.Dequeue();
        }

        var results = new List<(FileSearchResult Result, long SortTicks)>(heap.Count + _runHistory.Count);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (heap.TryDequeue(out var item, out _))
        {
            var path = ReconstructPathUnsafe(item.EntryIndex, chain);
            if (path is null || !seenPaths.Add(path)) continue;
            ref readonly var e = ref _entries[item.EntryIndex];
            var modified = e.LastWriteUtcTicks > 0 ? new DateTimeOffset(e.LastWriteUtcTicks, TimeSpan.Zero) : (DateTimeOffset?)null;
            var boostTicks = _runHistory.TryGetValue(path, out var run) ? Math.Max(item.SortTicks, run.LastRunUtcTicks) : item.SortTicks;
            results.Add((new FileSearchResult(path, (e.Flags & FileEntryFlags.Folder) != 0, null, modified), boostTicks));
        }

        // Also surface recently opened files from RecordRun if they pass filters (covers USN scans lacking mtimes).
        if (!_runHistory.IsEmpty)
        {
            foreach (var (path, run) in _runHistory)
            {
                if (seenPaths.Contains(path)) continue;
                if (homePrefix.Length > 0 && !path.StartsWith(homePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!FileSearchQuery.IsAllowedForUser(path, allowedUserHomePrefix)) continue;
                if (!request.IncludeHidden && FileSearchQuery.IsHiddenPath(path)) continue;
                if (FileSearchQuery.Prior(path, environment, request.IgnorePatterns) != 2) continue;
                if (!FileSearchQuery.FilterAdmits(effectiveFilter, path, isFolder: false)) continue;
                seenPaths.Add(path);
                results.Add((new FileSearchResult(path, false, null, new DateTimeOffset(run.LastRunUtcTicks, TimeSpan.Zero)), run.LastRunUtcTicks));
            }
        }

        return results
            .OrderByDescending(x => x.SortTicks)
            .ThenBy(x => x.Result.Path, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(x => x.Result)
            .ToList();
    }

    private List<FileSearchResult> SearchTermsUnsafe(
        FileSearchRequest request,
        IReadOnlyList<string> terms,
        FileSearchEnvironment environment,
        string? allowedUserHomePrefix,
        int limit,
        CancellationToken cancellationToken)
    {
        var termCount = terms.Count;
        var termUtf8 = new byte[termCount][];
        for (var t = 0; t < termCount; t++)
        {
            termUtf8[t] = Encoding.UTF8.GetBytes(terms[t]);
        }

        var firstTermUtf8 = termUtf8[0];
        var lastTermUtf8 = termUtf8[termCount - 1];
        var explicitHidden = FileSearchQuery.QueryTargetsHidden(terms);
        var includeHidden = request.IncludeHidden || explicitHidden;

        var activeIgnorePatterns = FilterExplicitlyTargetedPatterns(request.IgnorePatterns, terms);

        // Keep a bounded top-K heap of raw name matches (zero string allocations during the full scan!).
        var nameHeapCap = Math.Max(limit * 8, 1024);
        var nameHeap = new PriorityQueue<(int EntryIndex, int NameScore), int>(nameHeapCap + 1);
        var throughHeapCap = termCount >= 2 ? Math.Max(limit * 4, 400) : 0;
        var throughHeap = termCount >= 2 ? new PriorityQueue<(int EntryIndex, int NameScore), int>(throughHeapCap + 1) : null;

        for (var i = 0; i < _entryCount; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();

            ref readonly var e = ref _entries[i];
            if ((e.Flags & FileEntryFlags.Deleted) != 0) continue;
            if (e.ParentIndex < VolumeRootParentIndex) continue;
            if (!includeHidden && (e.Flags & FileEntryFlags.Hidden) != 0) continue;

            var isFolder = (e.Flags & FileEntryFlags.Folder) != 0;
            var foldedSpan = FoldedSpanUnsafe(in e);
            if (!FileSearchQuery.FilterAdmitsUtf8Name(request.Filter, foldedSpan, isFolder)) continue;

            // Fast first-term check for pure filename hits.
            var firstIdx = foldedSpan.IndexOf(firstTermUtf8);
            var allInName = firstIdx >= 0;
            if (allInName && termCount > 1)
            {
                for (var t = 1; t < termCount; t++)
                {
                    if (foldedSpan.IndexOf(termUtf8[t]) < 0)
                    {
                        allInName = false;
                        break;
                    }
                }
            }

            if (allInName)
            {
                var nameScore = ComputeUtf8NameScore(NameSpanUnsafe(in e), foldedSpan, termUtf8, firstIdx);
                if (nameHeap.Count < nameHeapCap)
                {
                    nameHeap.Enqueue((i, nameScore), nameScore);
                }
                else if (nameHeap.TryPeek(out _, out var minScore) && nameScore > minScore)
                {
                    nameHeap.DequeueEnqueue((i, nameScore), nameScore);
                }
                continue;
            }

            // Through-folder multi-term candidate: last term matches filename, earlier terms will be verified on full path.
            if (throughHeap is not null)
            {
                var lastIdx = foldedSpan.IndexOf(lastTermUtf8);
                if (lastIdx >= 0)
                {
                    var nameScore = ComputeUtf8SingleTermScore(NameSpanUnsafe(in e), foldedSpan, lastTermUtf8, lastIdx);
                    if (throughHeap.Count < throughHeapCap)
                    {
                        throughHeap.Enqueue((i, nameScore), nameScore);
                    }
                    else if (throughHeap.TryPeek(out _, out var minScore) && nameScore > minScore)
                    {
                        throughHeap.DequeueEnqueue((i, nameScore), nameScore);
                    }
                }
            }
        }

        // Reconstruct paths ONLY for the surviving top candidates.
        Span<int> chain = stackalloc int[MaxPathDepth];
        var primary = new List<FileSearchResult>(nameHeap.Count);
        var broadFallback = new List<FileSearchResult>(Math.Min(nameHeap.Count, 200));

        while (nameHeap.TryDequeue(out var item, out _))
        {
            var path = ReconstructPathUnsafe(item.EntryIndex, chain);
            if (path is null) continue;
            if (!FileSearchQuery.IsAllowedForUser(path, allowedUserHomePrefix)) continue;
            if (!includeHidden && FileSearchQuery.IsHiddenPath(path)) continue;

            ref readonly var e = ref _entries[item.EntryIndex];
            var result = ToResult(path, in e);

            if (activeIgnorePatterns is not null && FileSearchQuery.IsIgnoredPath(path, activeIgnorePatterns))
            {
                if (broadFallback.Count < 200) broadFallback.Add(result);
                continue;
            }

            primary.Add(result);
        }

        var ranked = primary.Count > 0
            ? FileSearchQuery.Ranked(primary, request.Query, environment, limit, activeIgnorePatterns, GetRunCount)
            : [];

        // Append multi-term through-folder matches if pure filename matches didn't fill the limit.
        if (throughHeap is not null && ranked.Count < limit)
        {
            var seen = new HashSet<string>(ranked.Select(r => r.Path), StringComparer.OrdinalIgnoreCase);
            var throughPrimary = new List<FileSearchResult>(throughHeap.Count);

            while (throughHeap.TryDequeue(out var item, out _))
            {
                var path = ReconstructPathUnsafe(item.EntryIndex, chain);
                if (path is null || seen.Contains(path)) continue;
                if (!FileSearchQuery.IsAllowedForUser(path, allowedUserHomePrefix)) continue;
                if (!includeHidden && FileSearchQuery.IsHiddenPath(path)) continue;

                var foldedPath = SearchNormalization.Fold(path);
                var matchesAllParentTerms = true;
                for (var t = 0; t < termCount - 1; t++)
                {
                    if (!foldedPath.Contains(terms[t], StringComparison.Ordinal))
                    {
                        matchesAllParentTerms = false;
                        break;
                    }
                }
                if (!matchesAllParentTerms) continue;

                ref readonly var e = ref _entries[item.EntryIndex];
                var result = ToResult(path, in e);

                if (activeIgnorePatterns is not null && FileSearchQuery.IsIgnoredPath(path, activeIgnorePatterns))
                {
                    if (broadFallback.Count < 200) broadFallback.Add(result);
                    continue;
                }

                throughPrimary.Add(result);
            }

            if (throughPrimary.Count > 0)
            {
                ranked.AddRange(FileSearchQuery.Ranked(
                    throughPrimary,
                    terms[termCount - 1],
                    environment,
                    limit - ranked.Count,
                    activeIgnorePatterns,
                    GetRunCount));
            }
        }

        // Broad fallback if all hits were inside ignored folders (e.g., searching a file inside node_modules).
        if (ranked.Count == 0 && broadFallback.Count > 0)
        {
            ranked = FileSearchQuery.Ranked(broadFallback, request.Query, environment, limit, ignorePatterns: null, GetRunCount);
        }

        return ranked;
    }

    private static FileSearchResult ToResult(string path, in EntryRecord entry) =>
        new(
            path,
            (entry.Flags & FileEntryFlags.Folder) != 0,
            Size: null,
            Modified: entry.LastWriteUtcTicks > 0 ? new DateTimeOffset(entry.LastWriteUtcTicks, TimeSpan.Zero) : null);

    private static IReadOnlyList<string>? FilterExplicitlyTargetedPatterns(
        IReadOnlyList<string>? ignorePatterns,
        IReadOnlyList<string> terms)
    {
        if (ignorePatterns is null || ignorePatterns.Count == 0) return null;
        List<string>? filtered = null;
        for (var i = 0; i < ignorePatterns.Count; i++)
        {
            var p = ignorePatterns[i];
            if (FileSearchQuery.QueryExplicitlyTargets(terms, p))
            {
                filtered ??= [.. ignorePatterns.Take(i)];
                continue;
            }
            filtered?.Add(p);
        }
        return filtered ?? ignorePatterns;
    }

    private static int ComputeUtf8NameScore(
        ReadOnlySpan<byte> rawName,
        ReadOnlySpan<byte> foldedName,
        byte[][] terms,
        int firstIdx)
    {
        var score = -4 * rawName.Length;
        var first = terms[0];
        if (firstIdx == 0) score += 2000;
        if (firstIdx >= 0)
        {
            if (firstIdx == 0 || IsUtf8WordStart(rawName, foldedName, firstIdx)) score += 1000;
            var end = firstIdx + first.Length;
            if (end == foldedName.Length || IsAsciiBoundary(foldedName[end])) score += 500;
        }
        if (terms.Length == 1)
        {
            if (foldedName.SequenceEqual(first)) score += 4000;
        }
        else
        {
            if (IsInOrderUtf8(foldedName, terms)) score += 1500;
        }
        return score;
    }

    private static int ComputeUtf8SingleTermScore(
        ReadOnlySpan<byte> rawName,
        ReadOnlySpan<byte> foldedName,
        byte[] term,
        int idx)
    {
        var score = -4 * rawName.Length;
        if (foldedName.SequenceEqual(term)) score += 4000;
        if (idx == 0) score += 2000;
        if (idx >= 0)
        {
            if (idx == 0 || IsUtf8WordStart(rawName, foldedName, idx)) score += 1000;
            var end = idx + term.Length;
            if (end == foldedName.Length || IsAsciiBoundary(foldedName[end])) score += 500;
        }
        return score;
    }

    private static bool IsInOrderUtf8(ReadOnlySpan<byte> foldedName, byte[][] terms)
    {
        var pos = 0;
        for (var i = 0; i < terms.Length; i++)
        {
            var found = foldedName[pos..].IndexOf(terms[i]);
            if (found < 0) return false;
            pos += found + terms[i].Length;
        }
        return true;
    }

    private static bool IsUtf8WordStart(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> folded, int index)
    {
        if (IsAsciiBoundary(folded[index - 1])) return true;
        return raw.Length == folded.Length
            && raw[index - 1] is >= (byte)'a' and <= (byte)'z'
            && raw[index] is >= (byte)'A' and <= (byte)'Z';
    }

    private static bool IsAsciiBoundary(byte b) =>
        b is (byte)' ' or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'(' or (byte)')' or (byte)'[' or (byte)']';

    // ==================== Internal Helpers (caller holds lock) ====================

    private VolumeSlot GetActiveVolumeOrThrow(byte volumeIndex)
    {
        if (volumeIndex >= _volumes.Count || !_volumes[volumeIndex].Active)
        {
            throw new ArgumentOutOfRangeException(nameof(volumeIndex), $"Volume index {volumeIndex} is not registered.");
        }
        return _volumes[volumeIndex];
    }

    private int ResolveParentIndexUnsafe(VolumeSlot slot, ulong parentFrn, out ulong pendingParentFrn)
    {
        pendingParentFrn = 0;
        if (parentFrn == 0) return VolumeRootParentIndex;
        if (slot.Cursor.RootFrn != 0 && parentFrn == slot.Cursor.RootFrn) return VolumeRootParentIndex;
        if (slot.FrnToIndex.TryGetValue(parentFrn, out var parentIdx)
            && (uint)parentIdx < (uint)_entryCount
            && (_entries[parentIdx].Flags & FileEntryFlags.Deleted) == 0)
        {
            return parentIdx;
        }
        pendingParentFrn = parentFrn;
        return UnresolvedParentIndex;
    }

    private static void UpdatePendingParentUnsafe(VolumeSlot slot, int childIdx, ulong pendingParentFrn)
    {
        if (pendingParentFrn == 0)
        {
            slot.ChildPendingParent.Remove(childIdx);
            return;
        }

        slot.ChildPendingParent[childIdx] = pendingParentFrn;
        if (!slot.PendingChildren.TryGetValue(pendingParentFrn, out var list))
        {
            list = [];
            slot.PendingChildren[pendingParentFrn] = list;
        }
        list.Add(childIdx);
    }

    private void ResolvePendingChildrenUnsafe(VolumeSlot slot, ulong parentFrn, int parentIdx)
    {
        if (!slot.PendingChildren.Remove(parentFrn, out var children)) return;
        for (var i = 0; i < children.Count; i++)
        {
            var childIdx = children[i];
            if ((uint)childIdx >= (uint)_entryCount) continue;
            ref var child = ref _entries[childIdx];
            if ((child.Flags & FileEntryFlags.Deleted) != 0) continue;
            if (child.VolumeIndex != slot.Index) continue;
            if (child.ParentIndex != UnresolvedParentIndex) continue;
            if (!slot.ChildPendingParent.TryGetValue(childIdx, out var expectedParentFrn) || expectedParentFrn != parentFrn)
            {
                continue;
            }

            slot.ChildPendingParent.Remove(childIdx);
            child.ParentIndex = parentIdx;
            if (slot.FolderLookup is not null && (child.Flags & FileEntryFlags.Folder) != 0)
            {
                slot.FolderLookup[(parentIdx, ReadFoldedStringUnsafe(in child))] = childIdx;
            }
        }
    }

    private static int RemapParentIndex(int oldParentIndex, int[] oldToNew)
    {
        if (oldParentIndex == VolumeRootParentIndex) return VolumeRootParentIndex;
        if (oldParentIndex >= 0 && oldParentIndex < oldToNew.Length)
        {
            var mapped = oldToNew[oldParentIndex];
            return mapped >= 0 ? mapped : UnresolvedParentIndex;
        }
        return UnresolvedParentIndex;
    }

    private int AllocateEntryUnsafe(
        byte volumeIndex,
        int parentIndex,
        string name,
        FileEntryFlags flags,
        ulong frn,
        long lastWriteUtcTicks)
    {
        if (_entryCount == _entries.Length)
        {
            var newCap = _entries.Length < 1024 ? 2048 : _entries.Length * 2;
            Array.Resize(ref _entries, newCap);
        }

        AppendNameUnsafe(name, out var nameOff, out var nameLen, out var foldedOff, out var foldedLen);
        var idx = _entryCount++;
        _entries[idx] = new EntryRecord
        {
            ParentIndex = parentIndex,
            NameOffset = nameOff,
            FoldedOffset = foldedOff,
            NameLength = nameLen,
            FoldedLength = foldedLen,
            VolumeIndex = volumeIndex,
            Flags = flags,
            Frn = frn,
            LastWriteUtcTicks = lastWriteUtcTicks,
        };
        _liveCount++;
        return idx;
    }

    private void AppendNameUnsafe(
        string name,
        out int nameOffset,
        out ushort nameLength,
        out int foldedOffset,
        out ushort foldedLength)
    {
        if (SearchNormalization.IsPlainAscii(name))
        {
            var len = Math.Min(name.Length, ushort.MaxValue);
            var hasUpper = false;
            for (var i = 0; i < len; i++)
            {
                if ((uint)(name[i] - 'A') <= ('Z' - 'A'))
                {
                    hasUpper = true;
                    break;
                }
            }

            var needed = hasUpper ? len * 2 : len;
            EnsureSlabCapacityUnsafe(needed);

            nameOffset = _slabLength;
            nameLength = (ushort)len;
            for (var i = 0; i < len; i++)
            {
                _nameSlab[nameOffset + i] = (byte)name[i];
            }
            _slabLength += len;

            if (!hasUpper)
            {
                foldedOffset = nameOffset;
                foldedLength = nameLength;
            }
            else
            {
                foldedOffset = _slabLength;
                foldedLength = nameLength;
                for (var i = 0; i < len; i++)
                {
                    var b = _nameSlab[nameOffset + i];
                    _nameSlab[foldedOffset + i] = (uint)(b - 'A') <= ('Z' - 'A') ? (byte)(b | 0x20) : b;
                }
                _slabLength += len;
            }
            return;
        }

        // Non-ASCII UTF-8 path.
        var origBytes = Encoding.UTF8.GetByteCount(name);
        if (origBytes > ushort.MaxValue)
        {
            name = name[..Math.Min(name.Length, 1024)];
            origBytes = Encoding.UTF8.GetByteCount(name);
        }
        var folded = SearchNormalization.Fold(name);
        var sameFold = string.Equals(name, folded, StringComparison.Ordinal);
        var foldedBytes = sameFold ? 0 : Encoding.UTF8.GetByteCount(folded);
        if (foldedBytes > ushort.MaxValue)
        {
            folded = folded[..Math.Min(folded.Length, 1024)];
            foldedBytes = Encoding.UTF8.GetByteCount(folded);
        }

        EnsureSlabCapacityUnsafe(origBytes + foldedBytes);

        nameOffset = _slabLength;
        nameLength = (ushort)Encoding.UTF8.GetBytes(name, _nameSlab.AsSpan(nameOffset, origBytes));
        _slabLength += nameLength;

        if (sameFold)
        {
            foldedOffset = nameOffset;
            foldedLength = nameLength;
        }
        else
        {
            foldedOffset = _slabLength;
            foldedLength = (ushort)Encoding.UTF8.GetBytes(folded, _nameSlab.AsSpan(foldedOffset, foldedBytes));
            _slabLength += foldedLength;
        }
    }

    private void EnsureSlabCapacityUnsafe(int additionalBytes)
    {
        var required = _slabLength + additionalBytes;
        if (required <= _nameSlab.Length) return;
        var nextCap = _nameSlab.Length;
        while (nextCap < required)
        {
            nextCap = nextCap < 64 * 1024 ? nextCap * 2 : (int)Math.Min((long)nextCap * 2, Array.MaxLength);
            if (nextCap < required) nextCap = required;
        }
        Array.Resize(ref _nameSlab, nextCap);
    }

    private ReadOnlySpan<byte> NameSpanUnsafe(in EntryRecord entry) =>
        _nameSlab.AsSpan(entry.NameOffset, entry.NameLength);

    private ReadOnlySpan<byte> FoldedSpanUnsafe(in EntryRecord entry) =>
        _nameSlab.AsSpan(entry.FoldedOffset, entry.FoldedLength);

    private string ReadFoldedStringUnsafe(in EntryRecord entry) =>
        Encoding.UTF8.GetString(_nameSlab, entry.FoldedOffset, entry.FoldedLength);

    private bool NameMatchesUnsafe(in EntryRecord entry, string candidate)
    {
        var span = NameSpanUnsafe(in entry);
        if (SearchNormalization.IsPlainAscii(candidate))
        {
            if (span.Length != candidate.Length) return false;
            for (var i = 0; i < span.Length; i++)
            {
                if (span[i] != (byte)candidate[i]) return false;
            }
            return true;
        }
        return string.Equals(Encoding.UTF8.GetString(span), candidate, StringComparison.Ordinal);
    }

    private bool MarkDeletedUnsafe(VolumeSlot slot, int idx)
    {
        ref var entry = ref _entries[idx];
        if ((entry.Flags & FileEntryFlags.Deleted) != 0) return false;

        if (slot.FolderLookup is not null && (entry.Flags & FileEntryFlags.Folder) != 0)
        {
            slot.FolderLookup.Remove((entry.ParentIndex, ReadFoldedStringUnsafe(in entry)));
        }

        slot.ChildPendingParent.Remove(idx);
        entry.Flags |= FileEntryFlags.Deleted;
        _liveCount--;
        _deletedCount++;
        TouchUnsafe();
        return true;
    }

    private int RemoveSubtreeUnsafe(VolumeSlot slot, int rootIdx)
    {
        if ((_entries[rootIdx].Flags & FileEntryFlags.Deleted) != 0) return 0;

        // Leaf file: fast O(1) removal.
        if ((_entries[rootIdx].Flags & FileEntryFlags.Folder) == 0)
        {
            if (_entries[rootIdx].Frn != 0) slot.FrnToIndex.Remove(_entries[rootIdx].Frn);
            return MarkDeletedUnsafe(slot, rootIdx) ? 1 : 0;
        }

        // Folder subtree: O(N) cycle-safe memoized ancestor pass (0=unknown, 1=keep, 2=delete).
        var state = new byte[_entryCount];
        state[rootIdx] = 2;
        Span<int> trail = stackalloc int[MaxPathDepth];

        for (var i = 0; i < _entryCount; i++)
        {
            if (state[i] != 0) continue;
            ref readonly var e = ref _entries[i];
            if ((e.Flags & FileEntryFlags.Deleted) != 0 || e.VolumeIndex != slot.Index)
            {
                state[i] = 1;
                continue;
            }

            var depth = 0;
            var cur = i;
            byte verdict = 1;
            while (cur >= 0 && cur < _entryCount && depth < MaxPathDepth)
            {
                var curState = state[cur];
                if (curState != 0)
                {
                    verdict = curState;
                    break;
                }
                if ((_entries[cur].Flags & FileEntryFlags.Deleted) != 0)
                {
                    verdict = 1;
                    break;
                }
                trail[depth++] = cur;
                cur = _entries[cur].ParentIndex;
            }

            for (var t = 0; t < depth; t++) state[trail[t]] = verdict;
        }

        var removed = 0;
        for (var i = 0; i < _entryCount; i++)
        {
            if (state[i] != 2) continue;
            ref var entry = ref _entries[i];
            if ((entry.Flags & FileEntryFlags.Deleted) != 0) continue;

            if (entry.Frn != 0) slot.FrnToIndex.Remove(entry.Frn);
            slot.ChildPendingParent.Remove(i);
            if (slot.FolderLookup is not null && (entry.Flags & FileEntryFlags.Folder) != 0)
            {
                slot.FolderLookup.Remove((entry.ParentIndex, ReadFoldedStringUnsafe(in entry)));
            }

            entry.Flags |= FileEntryFlags.Deleted;
            _liveCount--;
            _deletedCount++;
            removed++;
        }

        if (removed > 0) TouchUnsafe();
        return removed;
    }

    private void ReassignSubtreeVolumeUnsafe(int rootIdx, byte oldVolIdx, byte newVolIdx)
    {
        var oldSlot = _volumes[oldVolIdx];
        var newSlot = _volumes[newVolIdx];
        var state = new byte[_entryCount];
        state[rootIdx] = 2;
        Span<int> trail = stackalloc int[MaxPathDepth];

        for (var i = 0; i < _entryCount; i++)
        {
            if (state[i] != 0) continue;
            ref readonly var e = ref _entries[i];
            if ((e.Flags & FileEntryFlags.Deleted) != 0 || e.VolumeIndex != oldVolIdx)
            {
                state[i] = 1;
                continue;
            }
            var depth = 0;
            var cur = i;
            byte verdict = 1;
            while (cur >= 0 && cur < _entryCount && depth < MaxPathDepth)
            {
                var s = state[cur];
                if (s != 0) { verdict = s; break; }
                trail[depth++] = cur;
                cur = _entries[cur].ParentIndex;
            }
            for (var t = 0; t < depth; t++) state[trail[t]] = verdict;
        }

        for (var i = 0; i < _entryCount; i++)
        {
            if (state[i] != 2 || i == rootIdx) continue;
            ref var entry = ref _entries[i];
            entry.VolumeIndex = newVolIdx;
            if (entry.Frn != 0)
            {
                oldSlot.FrnToIndex.Remove(entry.Frn);
                newSlot.FrnToIndex[entry.Frn] = i;
            }
        }
    }

    private string? ReconstructPathUnsafe(int entryIndex, Span<int> chain)
    {
        var depth = 0;
        var cur = entryIndex;
        var volIdx = _entries[entryIndex].VolumeIndex;
        if (volIdx >= _volumes.Count || !_volumes[volIdx].Active) return null;

        while (cur >= 0)
        {
            if ((uint)cur >= (uint)_entryCount || depth >= MaxPathDepth) return null;
            if ((_entries[cur].Flags & FileEntryFlags.Deleted) != 0) return null;
            chain[depth++] = cur;
            cur = _entries[cur].ParentIndex;
        }
        if (cur != VolumeRootParentIndex) return null;

        var rootPrefix = _volumes[volIdx].RootPrefix;
        var totalChars = rootPrefix.Length + Math.Max(0, depth - 1);
        for (var i = 0; i < depth; i++)
        {
            ref readonly var e = ref _entries[chain[i]];
            totalChars += Encoding.UTF8.GetCharCount(_nameSlab, e.NameOffset, e.NameLength);
        }

        var sb = new StringBuilder(totalChars);
        sb.Append(rootPrefix);
        for (var i = depth - 1; i >= 0; i--)
        {
            ref readonly var e = ref _entries[chain[i]];
            if (i < depth - 1) sb.Append('\\');
            sb.Append(Encoding.UTF8.GetString(_nameSlab, e.NameOffset, e.NameLength));
        }
        return sb.ToString();
    }

    private bool TryMatchVolumeUnsafe(string fullPath, out VolumeSlot matchedSlot, out List<string> relativeSegments)
    {
        var normalized = fullPath.Trim().Replace('/', '\\');
        VolumeSlot? best = null;
        for (var i = 0; i < _volumes.Count; i++)
        {
            var slot = _volumes[i];
            if (!slot.Active) continue;
            if (normalized.StartsWith(slot.RootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (best is null || slot.RootPrefix.Length > best.RootPrefix.Length)
                {
                    best = slot;
                }
            }
        }

        if (best is null)
        {
            matchedSlot = null!;
            relativeSegments = [];
            return false;
        }

        var rel = normalized[best.RootPrefix.Length..].Trim('\\');
        relativeSegments = rel.Length == 0
            ? []
            : [.. rel.Split('\\', StringSplitOptions.RemoveEmptyEntries)];
        matchedSlot = best;
        return true;
    }

    private Dictionary<(int ParentIndex, string FoldedName), int> EnsureFolderLookupUnsafe(VolumeSlot slot)
    {
        if (slot.FolderLookup is not null) return slot.FolderLookup;

        var lookup = new Dictionary<(int ParentIndex, string FoldedName), int>();
        for (var i = 0; i < _entryCount; i++)
        {
            ref readonly var e = ref _entries[i];
            if (e.VolumeIndex != slot.Index) continue;
            if ((e.Flags & FileEntryFlags.Deleted) != 0) continue;
            if ((e.Flags & FileEntryFlags.Folder) == 0) continue;
            if (e.ParentIndex < VolumeRootParentIndex) continue;
            lookup[(e.ParentIndex, ReadFoldedStringUnsafe(in e))] = i;
        }
        slot.FolderLookup = lookup;
        return lookup;
    }

    private int EnsureAncestorFoldersUnsafe(
        VolumeSlot slot,
        Dictionary<(int ParentIndex, string FoldedName), int> folderLookup,
        List<string> segments,
        int folderCount)
    {
        var parentIdx = -1;
        for (var i = 0; i < folderCount; i++)
        {
            var seg = segments[i];
            var folded = SearchNormalization.Fold(seg);
            if (!folderLookup.TryGetValue((parentIdx, folded), out var folderIdx)
                || (_entries[folderIdx].Flags & FileEntryFlags.Deleted) != 0)
            {
                var folderFlags = FileEntryFlags.Folder;
                if (seg.Length > 1 && seg[0] == '.') folderFlags |= FileEntryFlags.Hidden;
                folderIdx = AllocateEntryUnsafe(slot.Index, parentIdx, seg, folderFlags, frn: 0, lastWriteUtcTicks: 0);
                folderLookup[(parentIdx, folded)] = folderIdx;
            }
            parentIdx = folderIdx;
        }
        return parentIdx;
    }

    private int FindChildEntryUnsafe(
        VolumeSlot slot,
        Dictionary<(int ParentIndex, string FoldedName), int> folderLookup,
        int parentIndex,
        string foldedName,
        bool preferFolder)
    {
        if (preferFolder && folderLookup.TryGetValue((parentIndex, foldedName), out var folderIdx)
            && (_entries[folderIdx].Flags & FileEntryFlags.Deleted) == 0)
        {
            return folderIdx;
        }

        var needleUtf8 = Encoding.UTF8.GetBytes(foldedName);
        for (var i = 0; i < _entryCount; i++)
        {
            ref readonly var e = ref _entries[i];
            if (e.VolumeIndex != slot.Index) continue;
            if (e.ParentIndex != parentIndex) continue;
            if ((e.Flags & FileEntryFlags.Deleted) != 0) continue;
            if (FoldedSpanUnsafe(in e).SequenceEqual(needleUtf8)) return i;
        }
        return -1;
    }

    private bool TryFindEntryByPathUnsafe(string fullPath, out VolumeSlot slot, out int entryIndex)
    {
        if (!TryMatchVolumeUnsafe(fullPath, out slot, out var segments) || segments.Count == 0)
        {
            entryIndex = -1;
            return false;
        }

        var folderLookup = EnsureFolderLookupUnsafe(slot);
        var parentIdx = -1;
        for (var i = 0; i < segments.Count - 1; i++)
        {
            var folded = SearchNormalization.Fold(segments[i]);
            if (!folderLookup.TryGetValue((parentIdx, folded), out var nextIdx)
                || (_entries[nextIdx].Flags & FileEntryFlags.Deleted) != 0)
            {
                entryIndex = -1;
                return false;
            }
            parentIdx = nextIdx;
        }

        var leafFolded = SearchNormalization.Fold(segments[^1]);
        if (folderLookup.TryGetValue((parentIdx, leafFolded), out var folderMatch)
            && (_entries[folderMatch].Flags & FileEntryFlags.Deleted) == 0)
        {
            entryIndex = folderMatch;
            return true;
        }

        entryIndex = FindChildEntryUnsafe(slot, folderLookup, parentIdx, leafFolded, preferFolder: false);
        return entryIndex >= 0;
    }

    private void PruneRunHistory()
    {
        var toRemove = _runHistory
            .OrderBy(kv => kv.Value.LastRunUtcTicks)
            .Take(_runHistory.Count - (MaxRunHistoryEntries * 3 / 4))
            .Select(kv => kv.Key)
            .ToList();
        foreach (var key in toRemove) _runHistory.TryRemove(key, out _);
    }

    private void TouchUnsafe() => _lastUpdatedUtcTicks = DateTimeOffset.UtcNow.UtcTicks;

    private static string NormalizeRootPrefix(string rootPath)
    {
        var trimmed = rootPath.Trim().Replace('/', '\\').TrimEnd('\\');
        return trimmed.Length == 0 ? "\\" : trimmed + "\\";
    }
}
