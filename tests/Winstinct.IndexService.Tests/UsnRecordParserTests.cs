using System.Buffers.Binary;
using System.Text;
using Winstinct.Core.Files;
using Winstinct.IndexService.Native;
using Winstinct.IndexService.Ntfs;

namespace Winstinct.IndexService.Tests;

public sealed class UsnRecordParserTests
{
    [Fact]
    public void ParsesPackedUsnRecordV2AndV3BuffersAndSkipsUnknownVersions()
    {
        const ulong frn1 = 0x0007_0000_0000_1234UL;
        const ulong parent1 = 0x0005_0000_0000_0005UL;
        const ulong frn2 = 0x0009_0000_0000_5678UL;
        const ulong parent2 = frn1;
        var ts1 = new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Utc).ToFileTimeUtc();
        var ts2 = new DateTime(2026, 6, 16, 14, 45, 0, DateTimeKind.Utc).ToFileTimeUtc();

        using var ms = new MemoryStream();
        Span<byte> cursorBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(cursorBytes, 999_000L);
        ms.Write(cursorBytes);

        // V2 directory record
        ms.Write(BuildUsnRecordV2(frn1, parent1, usn: 1000, ts1, Win32Ntfs.USN_REASON_FILE_CREATE, Win32Ntfs.FILE_ATTRIBUTE_DIRECTORY, "Projects"));
        // Unknown future V4 record (should be cleanly skipped!)
        ms.Write(BuildUnknownVersionRecord(majorVersion: 4, recordLength: 88));
        // V3 Unicode file record (128-bit FRN with non-zero upper bytes ignored for NTFS low 64-bit FRN)
        ms.Write(BuildUsnRecordV3(frn2, parent2, usn: 2000, ts2, Win32Ntfs.USN_REASON_RENAME_NEW_NAME, Win32Ntfs.FILE_ATTRIBUTE_HIDDEN, "年度报告-2026.pdf"));

        var buffer = ms.ToArray();
        Assert.True(UsnRecordParser.TryReadNextCursor(buffer, out var nextCursor, out var offset));
        Assert.Equal(999_000L, nextCursor);
        Assert.Equal(8, offset);

        Assert.True(UsnRecordParser.TryReadNext(buffer, ref offset, out var rec1));
        Assert.Equal((ushort)2, rec1.MajorVersion);
        Assert.Equal(frn1, rec1.FileReferenceNumber);
        Assert.Equal(parent1, rec1.ParentFileReferenceNumber);
        Assert.Equal(1000L, rec1.Usn);
        Assert.Equal(ts1, rec1.TimeStamp);
        Assert.Equal(Win32Ntfs.USN_REASON_FILE_CREATE, rec1.Reason);
        Assert.Equal(Win32Ntfs.FILE_ATTRIBUTE_DIRECTORY, rec1.FileAttributes);
        Assert.Equal("Projects", rec1.FileName.ToString());

        Assert.True(UsnRecordParser.TryReadNext(buffer, ref offset, out var rec2));
        Assert.Equal((ushort)3, rec2.MajorVersion);
        Assert.Equal(frn2, rec2.FileReferenceNumber);
        Assert.Equal(parent2, rec2.ParentFileReferenceNumber);
        Assert.Equal(2000L, rec2.Usn);
        Assert.Equal(ts2, rec2.TimeStamp);
        Assert.Equal(Win32Ntfs.USN_REASON_RENAME_NEW_NAME, rec2.Reason);
        Assert.Equal(Win32Ntfs.FILE_ATTRIBUTE_HIDDEN, rec2.FileAttributes);
        Assert.Equal("年度报告-2026.pdf", rec2.FileName.ToString());

        Assert.False(UsnRecordParser.TryReadNext(buffer, ref offset, out _));
        Assert.Equal(buffer.Length, offset);
    }

    [Fact]
    public void HandlesTruncatedOrCorruptUsnBuffersSafely()
    {
        // Too short for header cursor
        Assert.False(UsnRecordParser.TryReadNextCursor(new byte[4], out _, out _));

        // Zero RecordLength must terminate immediately without looping
        var zeroLen = new byte[128];
        var offset = 8;
        Assert.False(UsnRecordParser.TryReadNext(zeroLen, ref offset, out _));

        // RecordLength larger than remaining buffer
        var oversized = new byte[72];
        BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(8), 200);
        BinaryPrimitives.WriteUInt16LittleEndian(oversized.AsSpan(12), 2);
        offset = 8;
        Assert.False(UsnRecordParser.TryReadNext(oversized, ref offset, out _));

        // Odd FileNameLength (invalid UTF-16 byte length) gets skipped cleanly
        var badName = BuildUsnRecordV2(10, 5, 1, 0, Win32Ntfs.USN_REASON_FILE_CREATE, 0, "abc");
        BinaryPrimitives.WriteUInt16LittleEndian(badName.AsSpan(56), 3); // odd bytes
        offset = 0;
        Assert.False(UsnRecordParser.TryReadNext(badName, ref offset, out _));
    }

    [Fact]
    public void AppliesOutOfOrderFullEnumAndLiveIncrementalUsnRecordsToCompactFileIndex()
    {
        const ulong rootFrn = 0x0005_0000_0000_0005UL;
        const ulong docsFrn = 0x0001_0000_0000_0020UL;
        const ulong archiveFrn = 0x0001_0000_0000_0021UL;
        const ulong fileFrn = 0x0002_0000_0000_0030UL;
        const ulong subFileFrn = 0x0002_0000_0000_0031UL;

        using var index = new CompactFileIndex();
        var vol = index.SetVolume(new VolumeIndexCursor(@"C:\", VolumeSerial: 0x12345678, UsnJournalId: 42, NextUsn: 100, IsNtfs: true, RootFrn: rootFrn));

        // 1. Out-of-order full MFT scan: child arrives BEFORE its parent folder, plus root & $MFT metafiles.
        var enumRecords = new[]
        {
            BuildUsnRecordV2(rootFrn, rootFrn, 1, 0, 0, Win32Ntfs.FILE_ATTRIBUTE_DIRECTORY, "."),
            BuildUsnRecordV2(0x0001_0000_0000_0000UL, rootFrn, 2, 0, 0, Win32Ntfs.FILE_ATTRIBUTE_HIDDEN | Win32Ntfs.FILE_ATTRIBUTE_SYSTEM, "$MFT"),
            BuildUsnRecordV2(fileFrn, docsFrn, 3, 0, 0, 0, "report.docx"),
            BuildUsnRecordV3(docsFrn, rootFrn, 4, 0, 0, Win32Ntfs.FILE_ATTRIBUTE_DIRECTORY, "Documents"),
            BuildUsnRecordV2(archiveFrn, rootFrn, 5, 0, 0, Win32Ntfs.FILE_ATTRIBUTE_DIRECTORY, "Archive"),
        };

        foreach (var raw in enumRecords)
        {
            var off = 0;
            Assert.True(UsnRecordParser.TryReadNext(raw, ref off, out var rec));
            UsnRecordParser.ApplyRecord(index, vol, rootFrn, in rec, isFullEnumeration: true);
        }

        // Root '.' and $MFT skipped; Documents, Archive, and report.docx indexed with deferred parent resolved!
        Assert.Equal(3, index.LiveCount);
        Assert.Equal(@"C:\Documents\report.docx", index.TryGetPath(vol, fileFrn));

        // 2. Live USN: RENAME_OLD_NAME is ignored, RENAME_NEW_NAME moves report.docx -> Archive\final.docx.
        var ts = new DateTime(2026, 7, 1, 8, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
        var oldNameRaw = BuildUsnRecordV2(fileFrn, docsFrn, 101, ts, Win32Ntfs.USN_REASON_RENAME_OLD_NAME, 0, "report.docx");
        var newNameRaw = BuildUsnRecordV2(fileFrn, archiveFrn, 102, ts, Win32Ntfs.USN_REASON_RENAME_NEW_NAME, 0, "final.docx");

        var offOld = 0;
        Assert.True(UsnRecordParser.TryReadNext(oldNameRaw, ref offOld, out var oldRec));
        Assert.Equal(UsnApplyOutcome.Ignored, UsnRecordParser.ApplyRecord(index, vol, rootFrn, in oldRec, isFullEnumeration: false));

        var offNew = 0;
        Assert.True(UsnRecordParser.TryReadNext(newNameRaw, ref offNew, out var newRec));
        Assert.Equal(UsnApplyOutcome.Renamed, UsnRecordParser.ApplyRecord(index, vol, rootFrn, in newRec, isFullEnumeration: false));
        Assert.Equal(@"C:\Archive\final.docx", index.TryGetPath(vol, fileFrn));

        // 3. Live USN: create nested file under Archive, then short-lived CREATE|DELETE temp file.
        var createRaw = BuildUsnRecordV3(subFileFrn, archiveFrn, 103, ts, Win32Ntfs.USN_REASON_FILE_CREATE, 0, "notes.txt");
        var offCreate = 0;
        Assert.True(UsnRecordParser.TryReadNext(createRaw, ref offCreate, out var createRec));
        Assert.Equal(UsnApplyOutcome.Upserted, UsnRecordParser.ApplyRecord(index, vol, rootFrn, in createRec, isFullEnumeration: false));
        Assert.Equal(@"C:\Archive\notes.txt", index.TryGetPath(vol, subFileFrn));

        const ulong tempFrn = 0x0002_0000_0000_0099UL;
        var tempRaw = BuildUsnRecordV2(tempFrn, docsFrn, 104, ts, Win32Ntfs.USN_REASON_FILE_CREATE | Win32Ntfs.USN_REASON_FILE_DELETE | Win32Ntfs.USN_REASON_CLOSE, 0, "scratch.tmp");
        var offTemp = 0;
        Assert.True(UsnRecordParser.TryReadNext(tempRaw, ref offTemp, out var tempRec));
        Assert.Equal(UsnApplyOutcome.Removed, UsnRecordParser.ApplyRecord(index, vol, rootFrn, in tempRec, isFullEnumeration: false));
        Assert.Null(index.TryGetPath(vol, tempFrn));

        // 4. Live USN: deleting Archive folder removes Archive AND its entire subtree (final.docx + notes.txt).
        var delFolderRaw = BuildUsnRecordV2(archiveFrn, rootFrn, 105, ts, Win32Ntfs.USN_REASON_FILE_DELETE | Win32Ntfs.USN_REASON_CLOSE, Win32Ntfs.FILE_ATTRIBUTE_DIRECTORY, "Archive");
        var offDel = 0;
        Assert.True(UsnRecordParser.TryReadNext(delFolderRaw, ref offDel, out var delRec));
        Assert.Equal(UsnApplyOutcome.Removed, UsnRecordParser.ApplyRecord(index, vol, rootFrn, in delRec, isFullEnumeration: false));

        Assert.Null(index.TryGetPath(vol, archiveFrn));
        Assert.Null(index.TryGetPath(vol, fileFrn));
        Assert.Null(index.TryGetPath(vol, subFileFrn));
        Assert.Equal(@"C:\Documents", index.TryGetPath(vol, docsFrn));
        Assert.Equal(1, index.LiveCount);
    }

    [Fact]
    public void EvaluatesJournalWrapCatchUpAndErrorClassification()
    {
        var live = new NtfsVolumeInfo(
            RootPath: @"C:\",
            DevicePath: @"\\.\C:",
            VolumeSerial: 0xAABBCCDD,
            RootFrn: 0x0005_0000_0000_0005UL,
            UsnJournalId: 0x1122334455667788UL,
            FirstUsn: 1_000,
            LowestValidUsn: 5_000,
            NextUsn: 20_000);

        // Exact valid catch-up cursor
        var valid = new VolumeIndexCursor(@"C:\", live.VolumeSerial, live.UsnJournalId, NextUsn: 12_500, IsNtfs: true, RootFrn: live.RootFrn);
        Assert.True(UsnRecordParser.CanCatchUpFromCursor(valid, live));

        // Boundary: NextUsn == LowestValidUsn and NextUsn == live.NextUsn are valid
        Assert.True(UsnRecordParser.CanCatchUpFromCursor(valid with { NextUsn = 5_000 }, live));
        Assert.True(UsnRecordParser.CanCatchUpFromCursor(valid with { NextUsn = 20_000 }, live));

        // Wrapped journal (NextUsn < LowestValidUsn) -> must full rescan
        Assert.False(UsnRecordParser.CanCatchUpFromCursor(valid with { NextUsn = 4_999 }, live));

        // Future cursor (NextUsn > live.NextUsn) -> must full rescan
        Assert.False(UsnRecordParser.CanCatchUpFromCursor(valid with { NextUsn = 20_001 }, live));

        // Serial or JournalID or RootFrn mismatch -> must full rescan
        Assert.False(UsnRecordParser.CanCatchUpFromCursor(valid with { VolumeSerial = 0x99999999 }, live));
        Assert.False(UsnRecordParser.CanCatchUpFromCursor(valid with { UsnJournalId = 0xDEADBEEF }, live));
        Assert.False(UsnRecordParser.CanCatchUpFromCursor(valid with { RootFrn = 999 }, live));
        Assert.False(UsnRecordParser.CanCatchUpFromCursor(valid with { IsNtfs = false }, live));
        Assert.False(UsnRecordParser.CanCatchUpFromCursor(null, live));

        // Win32 read error classification
        Assert.Equal(UsnJournalErrorAction.RescanVolume, UsnRecordParser.ClassifyReadError(Win32Ntfs.ERROR_JOURNAL_ENTRY_DELETED));
        Assert.Equal(UsnJournalErrorAction.RescanVolume, UsnRecordParser.ClassifyReadError(Win32Ntfs.ERROR_JOURNAL_NOT_ACTIVE));
        Assert.Equal(UsnJournalErrorAction.RescanVolume, UsnRecordParser.ClassifyReadError(Win32Ntfs.ERROR_JOURNAL_DELETE_IN_PROGRESS));
        Assert.Equal(UsnJournalErrorAction.RescanVolume, UsnRecordParser.ClassifyReadError(Win32Ntfs.ERROR_INVALID_PARAMETER));
        Assert.Equal(UsnJournalErrorAction.VolumeUnavailable, UsnRecordParser.ClassifyReadError(Win32Ntfs.ERROR_ACCESS_DENIED));
        Assert.Equal(UsnJournalErrorAction.VolumeUnavailable, UsnRecordParser.ClassifyReadError(Win32Ntfs.ERROR_LOCKED));
        Assert.Equal(UsnJournalErrorAction.VolumeUnavailable, UsnRecordParser.ClassifyReadError(Win32Ntfs.ERROR_FVE_LOCKED_VOLUME));
        Assert.Equal(UsnJournalErrorAction.Cancelled, UsnRecordParser.ClassifyReadError(Win32Ntfs.ERROR_OPERATION_ABORTED));
        Assert.Equal(UsnJournalErrorAction.TransientRetry, UsnRecordParser.ClassifyReadError(12345));
    }

    private static byte[] BuildUsnRecordV2(
        ulong frn,
        ulong parentFrn,
        long usn,
        long fileTime,
        uint reason,
        uint fileAttributes,
        string fileName)
    {
        var nameBytes = Encoding.Unicode.GetBytes(fileName);
        var rawLen = UsnRecordParser.UsnRecordV2MinLength + nameBytes.Length;
        var alignedLen = (rawLen + 7) & ~7;
        var buf = new byte[alignedLen];

        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), (uint)alignedLen);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), 2); // MajorVersion
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6), 0); // MinorVersion
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(8), frn);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(16), parentFrn);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(24), usn);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(32), fileTime);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(40), reason);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(52), fileAttributes);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(56), (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(58), UsnRecordParser.UsnRecordV2MinLength);
        nameBytes.CopyTo(buf, UsnRecordParser.UsnRecordV2MinLength);
        return buf;
    }

    private static byte[] BuildUsnRecordV3(
        ulong frnLow64,
        ulong parentFrnLow64,
        long usn,
        long fileTime,
        uint reason,
        uint fileAttributes,
        string fileName)
    {
        var nameBytes = Encoding.Unicode.GetBytes(fileName);
        var rawLen = UsnRecordParser.UsnRecordV3MinLength + nameBytes.Length;
        var alignedLen = (rawLen + 7) & ~7;
        var buf = new byte[alignedLen];

        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), (uint)alignedLen);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), 3); // MajorVersion
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6), 0); // MinorVersion
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(8), frnLow64);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(16), 0); // High 64 bits (0 on NTFS)
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(24), parentFrnLow64);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(32), 0);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(40), usn);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(48), fileTime);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(56), reason);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(68), fileAttributes);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(72), (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(74), UsnRecordParser.UsnRecordV3MinLength);
        nameBytes.CopyTo(buf, UsnRecordParser.UsnRecordV3MinLength);
        return buf;
    }

    private static byte[] BuildUnknownVersionRecord(ushort majorVersion, int recordLength)
    {
        var buf = new byte[recordLength];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), (uint)recordLength);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), majorVersion);
        return buf;
    }
}
