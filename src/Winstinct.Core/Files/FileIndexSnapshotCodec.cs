using System.Security.Cryptography;
using System.Text;

namespace Winstinct.Core.Files;

/// <summary>
/// Atomic binary snapshot serializer/deserializer for <see cref="CompactFileIndex"/>.
/// Persists format version, per-volume USN cursors (<c>RootPath</c>, <c>VolumeSerial</c>,
/// <c>UsnJournalId</c>, <c>NextUsn</c>, <c>IsNtfs</c>, <c>RootFrn</c>), flat compacted entries,
/// UTF-8 name slab, and a trailing SHA-256 integrity digest.
/// </summary>
public static class FileIndexSnapshotCodec
{
    public const int CurrentFormatVersion = 1;

    private static readonly byte[] Magic = [(byte)'W', (byte)'F', (byte)'I', (byte)'X'];
    private const int Sha256Bytes = 32;
    private const int MaxVolumes = 255;
    private const int MaxEntries = 20_000_000;
    private const int MaxSlabBytes = 1_000_000_000;
    private const int MaxRootPathBytes = 4096;

    /// <summary>Atomically writes <paramref name="index"/> to <paramref name="path"/> via a temp file + move.</summary>
    public static void Save(string path, CompactFileIndex index)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(index);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 64 * 1024))
            {
                Save(fs, index);
                fs.Flush(flushToDisk: false);
            }
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            FileSystemSafety.TryDeleteQuietly(tempPath);
            throw;
        }
    }

    /// <summary>Writes a compacted binary snapshot of <paramref name="index"/> to <paramref name="stream"/>.</summary>
    public static void Save(Stream stream, CompactFileIndex index)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(index);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var hashStream = new HashingWriteStream(stream, hasher);
        using var writer = new BinaryWriter(hashStream, FileSystemSafety.Utf8NoBom, leaveOpen: true);

        index.ExportForSnapshot((volumes, entries, entryCount, slab, slabLength, lastUpdatedTicks) =>
        {
            writer.Write(Magic);
            writer.Write(CurrentFormatVersion);
            writer.Write(0u); // reserved flags
            writer.Write(lastUpdatedTicks > 0 ? lastUpdatedTicks : DateTimeOffset.UtcNow.UtcTicks);

            writer.Write(volumes.Count);
            for (var i = 0; i < volumes.Count; i++)
            {
                var v = volumes[i];
                var rootBytes = Encoding.UTF8.GetBytes(v.RootPath);
                writer.Write(rootBytes.Length);
                writer.Write(rootBytes);
                writer.Write(v.VolumeSerial);
                writer.Write(v.UsnJournalId);
                writer.Write(v.NextUsn);
                writer.Write(v.IsNtfs);
                writer.Write(v.RootFrn);
            }

            writer.Write(entryCount);
            for (var i = 0; i < entryCount; i++)
            {
                ref readonly var e = ref entries[i];
                writer.Write(e.ParentIndex);
                writer.Write(e.NameOffset);
                writer.Write(e.FoldedOffset);
                writer.Write(e.NameLength);
                writer.Write(e.FoldedLength);
                writer.Write(e.VolumeIndex);
                writer.Write((byte)e.Flags);
                writer.Write(e.Frn);
                writer.Write(e.LastWriteUtcTicks);
            }

            writer.Write(slabLength);
            if (slabLength > 0)
            {
                writer.Write(slab, 0, slabLength);
            }
        });

        writer.Flush();
        var digest = hasher.GetHashAndReset();
        stream.Write(digest);
        stream.Flush();
    }

    /// <summary>Loads a validated snapshot from <paramref name="path"/>, returning false on missing or corrupt data.</summary>
    public static bool TryLoad(string path, out CompactFileIndex? index)
    {
        index = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024);
            index = Load(fs);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException)
        {
            return false;
        }
    }

    /// <summary>Reads and validates a binary snapshot from <paramref name="stream"/>, throwing <see cref="InvalidDataException"/> on corruption.</summary>
    public static CompactFileIndex Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var hashStream = new HashingReadStream(stream, hasher);
        using var reader = new BinaryReader(hashStream, FileSystemSafety.Utf8NoBom, leaveOpen: true);

        Span<byte> magic = stackalloc byte[4];
        ReadExact(hashStream, magic);
        if (!magic.SequenceEqual(Magic))
        {
            throw new InvalidDataException("Invalid file index snapshot magic header.");
        }

        var version = reader.ReadInt32();
        if (version != CurrentFormatVersion)
        {
            throw new InvalidDataException($"Unsupported file index snapshot version {version}.");
        }

        _ = reader.ReadUInt32(); // reserved flags
        var savedUtcTicks = reader.ReadInt64();

        var volumeCount = reader.ReadInt32();
        if (volumeCount < 0 || volumeCount > MaxVolumes)
        {
            throw new InvalidDataException($"Invalid volume count {volumeCount}.");
        }

        var volumes = new VolumeIndexCursor[volumeCount];
        for (var i = 0; i < volumeCount; i++)
        {
            var rootLen = reader.ReadInt32();
            if (rootLen <= 0 || rootLen > MaxRootPathBytes)
            {
                throw new InvalidDataException($"Invalid volume root path length {rootLen}.");
            }
            var rootBytes = new byte[rootLen];
            ReadExact(hashStream, rootBytes);
            var rootPath = Encoding.UTF8.GetString(rootBytes);
            var serial = reader.ReadUInt32();
            var journalId = reader.ReadUInt64();
            var nextUsn = reader.ReadInt64();
            var isNtfs = reader.ReadBoolean();
            var rootFrn = reader.ReadUInt64();

            volumes[i] = new VolumeIndexCursor(rootPath, serial, journalId, nextUsn, isNtfs, rootFrn);
        }

        var entryCount = reader.ReadInt32();
        if (entryCount < 0 || entryCount > MaxEntries)
        {
            throw new InvalidDataException($"Invalid entry count {entryCount}.");
        }

        var entries = new CompactFileIndex.EntryRecord[entryCount];
        for (var i = 0; i < entryCount; i++)
        {
            var parentIndex = reader.ReadInt32();
            var nameOffset = reader.ReadInt32();
            var foldedOffset = reader.ReadInt32();
            var nameLength = reader.ReadUInt16();
            var foldedLength = reader.ReadUInt16();
            var volumeIndex = reader.ReadByte();
            var flags = (FileEntryFlags)reader.ReadByte();
            var frn = reader.ReadUInt64();
            var lastWriteTicks = reader.ReadInt64();

            if (volumeIndex >= volumeCount)
            {
                throw new InvalidDataException($"Entry {i} references invalid volume index {volumeIndex}.");
            }
            if (parentIndex < CompactFileIndex.UnresolvedParentIndex || parentIndex >= entryCount)
            {
                throw new InvalidDataException($"Entry {i} references invalid parent index {parentIndex}.");
            }

            entries[i] = new CompactFileIndex.EntryRecord
            {
                ParentIndex = parentIndex,
                NameOffset = nameOffset,
                FoldedOffset = foldedOffset,
                NameLength = nameLength,
                FoldedLength = foldedLength,
                VolumeIndex = volumeIndex,
                Flags = flags & ~FileEntryFlags.Deleted,
                Frn = frn,
                LastWriteUtcTicks = lastWriteTicks,
            };
        }

        var slabLength = reader.ReadInt32();
        if (slabLength < 0 || slabLength > MaxSlabBytes)
        {
            throw new InvalidDataException($"Invalid name slab length {slabLength}.");
        }

        var slab = new byte[slabLength];
        if (slabLength > 0)
        {
            ReadExact(hashStream, slab);
        }

        // Validate every entry's slab slices before trusting the snapshot.
        for (var i = 0; i < entryCount; i++)
        {
            ref readonly var e = ref entries[i];
            if (e.NameOffset < 0 || (long)e.NameOffset + e.NameLength > slabLength)
            {
                throw new InvalidDataException($"Entry {i} name slice exceeds slab bounds.");
            }
            if (e.FoldedOffset < 0 || (long)e.FoldedOffset + e.FoldedLength > slabLength)
            {
                throw new InvalidDataException($"Entry {i} folded name slice exceeds slab bounds.");
            }
        }

        var computedDigest = hasher.GetHashAndReset();
        Span<byte> storedDigest = stackalloc byte[Sha256Bytes];
        ReadExact(stream, storedDigest);
        if (!CryptographicOperations.FixedTimeEquals(computedDigest, storedDigest))
        {
            throw new InvalidDataException("File index snapshot SHA-256 integrity check failed.");
        }

        return CompactFileIndex.ImportFromSnapshot(volumes, entries, slab, savedUtcTicks);
    }

    private static void ReadExact(Stream stream, Span<byte> destination)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = stream.Read(destination[total..]);
            if (read == 0) throw new EndOfStreamException("Unexpected end of file index snapshot.");
            total += read;
        }
    }

    private sealed class HashingWriteStream(Stream inner, IncrementalHash hasher) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            hasher.AppendData(buffer, offset, count);
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            hasher.AppendData(buffer);
            inner.Write(buffer);
        }
    }

    private sealed class HashingReadStream(Stream inner, IncrementalHash hasher) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            if (read > 0) hasher.AppendData(buffer, offset, read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            if (read > 0) hasher.AppendData(buffer[..read]);
            return read;
        }
    }
}
