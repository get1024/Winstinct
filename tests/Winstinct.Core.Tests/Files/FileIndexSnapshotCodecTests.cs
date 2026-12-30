using Winstinct.Core.Files;

namespace Winstinct.Core.Tests.Files;

public sealed class FileIndexSnapshotCodecTests
{
    private static readonly FileSearchEnvironment Env = new(
        @"C:\Users\Alice",
        [@"C:\Windows", @"C:\ProgramData"],
        [@"C:\Program Files", @"C:\Program Files (x86)"]);

    [Fact]
    public void AtomicFileRoundTripPreservesVolumesUsnCursorsEntriesAndCompactsDeletions()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winstinct-idx-{Guid.NewGuid():N}.bin");
        try
        {
            using var original = new CompactFileIndex();
            var volC = original.SetVolume(new VolumeIndexCursor(@"C:\", VolumeSerial: 0xAABBCCDD, UsnJournalId: 123456789UL, NextUsn: 987654321L, IsNtfs: true, RootFrn: 5));
            var volE = original.SetVolume(new VolumeIndexCursor(@"E:\USB", VolumeSerial: 0x11223344, UsnJournalId: 0, NextUsn: 0, IsNtfs: false, RootFrn: 0));

            var ts = new DateTimeOffset(2026, 7, 15, 8, 30, 0, TimeSpan.Zero).UtcTicks;
            original.Upsert(volC, 100, 5, "Users", FileEntryFlags.Folder);
            original.Upsert(volC, 101, 100, "Alice", FileEntryFlags.Folder);
            original.Upsert(volC, 102, 101, "季度总结.docx", FileEntryFlags.None, ts);
            original.Upsert(volC, 103, 101, ".env", FileEntryFlags.Hidden, ts);
            original.Upsert(volC, 104, 101, "stale.tmp", FileEntryFlags.None, ts);
            original.UpsertByParentIndex(volE, -1, "Backup.7z", FileEntryFlags.None, lastWriteUtcTicks: ts);

            // Delete one entry prior to saving; snapshot should compact it out automatically.
            Assert.True(original.Remove(volC, 104));
            Assert.Equal(1, original.DeletedCount);

            FileIndexSnapshotCodec.Save(path, original);

            Assert.True(FileIndexSnapshotCodec.TryLoad(path, out var loaded));
            Assert.NotNull(loaded);
            using (loaded)
            {
                Assert.Equal(5, loaded.LiveCount);
                Assert.Equal(0, loaded.DeletedCount);

                var vols = loaded.GetVolumes();
                Assert.Equal(2, vols.Count);
                Assert.Equal(@"C:\", vols[0].RootPath);
                Assert.Equal(0xAABBCCDDu, vols[0].VolumeSerial);
                Assert.Equal(123456789UL, vols[0].UsnJournalId);
                Assert.Equal(987654321L, vols[0].NextUsn);
                Assert.True(vols[0].IsNtfs);
                Assert.Equal(5UL, vols[0].RootFrn);

                Assert.Equal(@"E:\USB\", vols[1].RootPath);
                Assert.False(vols[1].IsNtfs);

                Assert.Equal(@"C:\Users\Alice\季度总结.docx", loaded.TryGetPath(0, 102));
                Assert.Equal(@"C:\Users\Alice\.env", loaded.TryGetPath(0, 103));
                Assert.Null(loaded.TryGetPath(0, 104));

                var ct = TestContext.Current.CancellationToken;
                var hits = loaded.Search(new FileSearchRequest("季度总结", FileSearchFilter.Documents, 10), Env, cancellationToken: ct);
                Assert.Single(hits);
                Assert.Equal(@"C:\Users\Alice\季度总结.docx", hits[0].Path);
                Assert.Equal(new DateTimeOffset(ts, TimeSpan.Zero), hits[0].Modified);

                var usbHits = loaded.Search(new FileSearchRequest("backup", FileSearchFilter.Archives, 10), Env, cancellationToken: ct);
                Assert.Single(usbHits);
                Assert.Equal(@"E:\USB\Backup.7z", usbHits[0].Path);
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CorruptTruncatedOrUnsupportedSnapshotsAreRejected()
    {
        using var original = new CompactFileIndex();
        var vol = original.SetVolume(new VolumeIndexCursor(@"C:\", RootFrn: 5));
        original.Upsert(vol, 10, 5, "hello.txt", FileEntryFlags.None);

        using var ms = new MemoryStream();
        FileIndexSnapshotCodec.Save(ms, original);
        var validBytes = ms.ToArray();

        // Bad magic header
        var badMagic = (byte[])validBytes.Clone();
        badMagic[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => FileIndexSnapshotCodec.Load(new MemoryStream(badMagic)));

        // Unsupported version
        var badVersion = (byte[])validBytes.Clone();
        badVersion[4] = 99;
        Assert.Throws<InvalidDataException>(() => FileIndexSnapshotCodec.Load(new MemoryStream(badVersion)));

        // Single bit flip in payload caught by SHA-256 trailer
        var bitFlip = (byte[])validBytes.Clone();
        bitFlip[validBytes.Length - 40] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => FileIndexSnapshotCodec.Load(new MemoryStream(bitFlip)));

        // Truncated file
        var truncated = validBytes[..(validBytes.Length / 2)];
        Assert.Throws<EndOfStreamException>(() => FileIndexSnapshotCodec.Load(new MemoryStream(truncated)));

        // TryLoad on missing or corrupt path returns false cleanly without throwing
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.bin");
        Assert.False(FileIndexSnapshotCodec.TryLoad(missingPath, out var missingIdx));
        Assert.Null(missingIdx);

        var corruptPath = Path.Combine(Path.GetTempPath(), $"corrupt-{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllBytes(corruptPath, bitFlip);
            Assert.False(FileIndexSnapshotCodec.TryLoad(corruptPath, out var corruptIdx));
            Assert.Null(corruptIdx);
        }
        finally
        {
            if (File.Exists(corruptPath)) File.Delete(corruptPath);
        }
    }
}
