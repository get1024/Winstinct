using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Winstinct.Core.Files;
using Winstinct.IndexService.Native;

namespace Winstinct.IndexService.Ntfs;

/// <summary>Zero-allocation view of a parsed <c>USN_RECORD_V2</c> or <c>USN_RECORD_V3</c> record.</summary>
internal readonly ref struct ParsedUsnRecord
{
    public uint RecordLength { get; init; }
    public ushort MajorVersion { get; init; }
    public ulong FileReferenceNumber { get; init; }
    public ulong ParentFileReferenceNumber { get; init; }
    public long Usn { get; init; }
    public long TimeStamp { get; init; }
    public uint Reason { get; init; }
    public uint FileAttributes { get; init; }
    public ReadOnlySpan<char> FileName { get; init; }
}

internal enum UsnApplyOutcome
{
    Ignored,
    Upserted,
    Renamed,
    Removed,
}

internal enum UsnJournalErrorAction
{
    None,
    RescanVolume,
    VolumeUnavailable,
    Cancelled,
    TransientRetry,
}

/// <summary>Immutable descriptor of a live fixed NTFS volume and its active USN journal.</summary>
internal sealed record NtfsVolumeInfo(
    string RootPath,
    string DevicePath,
    uint VolumeSerial,
    ulong RootFrn,
    ulong UsnJournalId,
    long FirstUsn,
    long LowestValidUsn,
    long NextUsn);

/// <summary>
/// Allocation-free parser for NTFS <c>FSCTL_ENUM_USN_DATA</c> and <c>FSCTL_READ_USN_JOURNAL</c> buffers
/// supporting both <c>USN_RECORD_V2</c> (64-bit FRN) and <c>USN_RECORD_V3</c> (128-bit FRN), plus
/// incremental index mutation and journal-wrap classification logic.
/// </summary>
internal static class UsnRecordParser
{
    public const int UsnRecordV2MinLength = 60;
    public const int UsnRecordV3MinLength = 76;

    // Max valid Windows FILETIME corresponding to DateTime.MaxValue (9999-12-31 23:59:59.9999999 UTC).
    private const long MaxValidFileTime = 2_650_467_743_999_999_999L;

    private static readonly HashSet<string> NtfsSystemMetafiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "$MFT", "$MFTMirr", "$LogFile", "$Volume", "$AttrDef",
        "$Bitmap", "$Boot", "$BadClus", "$Secure", "$UpCase",
        "$Extend", "$ObjId", "$Quota", "$Reparse", "$UsnJrnl", "$RmMetadata",
    };

    /// <summary>Reads the leading 8-byte next-cursor (next FRN or next USN) from a DeviceIoControl buffer.</summary>
    public static bool TryReadNextCursor(ReadOnlySpan<byte> buffer, out long nextCursor, out int offset)
    {
        if (buffer.Length < sizeof(long))
        {
            nextCursor = 0;
            offset = 0;
            return false;
        }
        nextCursor = BinaryPrimitives.ReadInt64LittleEndian(buffer);
        offset = sizeof(long);
        return true;
    }

    /// <summary>
    /// Parses the next <c>USN_RECORD_V2</c> or <c>USN_RECORD_V3</c> at <paramref name="offset"/> without
    /// allocating strings or managed arrays, advancing <paramref name="offset"/> past the record.
    /// Unknown major versions with valid record lengths are skipped cleanly.
    /// </summary>
    public static bool TryReadNext(ReadOnlySpan<byte> buffer, ref int offset, out ParsedUsnRecord record)
    {
        record = default;

        while (offset >= 0 && offset + 8 <= buffer.Length)
        {
            var remaining = buffer[offset..];
            var recordLength = BinaryPrimitives.ReadUInt32LittleEndian(remaining);
            if (recordLength < 8 || recordLength > (uint)remaining.Length)
            {
                return false;
            }

            var majorVersion = BinaryPrimitives.ReadUInt16LittleEndian(remaining.Slice(4, 2));
            var recordSlice = remaining[..(int)recordLength];
            offset += (int)recordLength;

            if (majorVersion == 2)
            {
                if (recordLength < UsnRecordV2MinLength)
                {
                    return false;
                }

                var frn = BinaryPrimitives.ReadUInt64LittleEndian(recordSlice.Slice(8, 8));
                var parentFrn = BinaryPrimitives.ReadUInt64LittleEndian(recordSlice.Slice(16, 8));
                var usn = BinaryPrimitives.ReadInt64LittleEndian(recordSlice.Slice(24, 8));
                var timeStamp = BinaryPrimitives.ReadInt64LittleEndian(recordSlice.Slice(32, 8));
                var reason = BinaryPrimitives.ReadUInt32LittleEndian(recordSlice.Slice(40, 4));
                var attributes = BinaryPrimitives.ReadUInt32LittleEndian(recordSlice.Slice(52, 4));
                var fileNameLength = BinaryPrimitives.ReadUInt16LittleEndian(recordSlice.Slice(56, 2));
                var fileNameOffset = BinaryPrimitives.ReadUInt16LittleEndian(recordSlice.Slice(58, 2));

                if (!TrySliceUtf16Name(recordSlice, UsnRecordV2MinLength, fileNameOffset, fileNameLength, out var nameSpan))
                {
                    continue;
                }

                record = new ParsedUsnRecord
                {
                    RecordLength = recordLength,
                    MajorVersion = majorVersion,
                    FileReferenceNumber = frn,
                    ParentFileReferenceNumber = parentFrn,
                    Usn = usn,
                    TimeStamp = timeStamp,
                    Reason = reason,
                    FileAttributes = attributes,
                    FileName = nameSpan,
                };
                return true;
            }

            if (majorVersion == 3)
            {
                if (recordLength < UsnRecordV3MinLength)
                {
                    return false;
                }

                // NTFS 128-bit FILE_ID_128 stores the 64-bit NTFS FRN in the lower 8 bytes (LE).
                var frn = BinaryPrimitives.ReadUInt64LittleEndian(recordSlice.Slice(8, 8));
                var parentFrn = BinaryPrimitives.ReadUInt64LittleEndian(recordSlice.Slice(24, 8));
                var usn = BinaryPrimitives.ReadInt64LittleEndian(recordSlice.Slice(40, 8));
                var timeStamp = BinaryPrimitives.ReadInt64LittleEndian(recordSlice.Slice(48, 8));
                var reason = BinaryPrimitives.ReadUInt32LittleEndian(recordSlice.Slice(56, 4));
                var attributes = BinaryPrimitives.ReadUInt32LittleEndian(recordSlice.Slice(68, 4));
                var fileNameLength = BinaryPrimitives.ReadUInt16LittleEndian(recordSlice.Slice(72, 2));
                var fileNameOffset = BinaryPrimitives.ReadUInt16LittleEndian(recordSlice.Slice(74, 2));

                if (!TrySliceUtf16Name(recordSlice, UsnRecordV3MinLength, fileNameOffset, fileNameLength, out var nameSpan))
                {
                    continue;
                }

                record = new ParsedUsnRecord
                {
                    RecordLength = recordLength,
                    MajorVersion = majorVersion,
                    FileReferenceNumber = frn,
                    ParentFileReferenceNumber = parentFrn,
                    Usn = usn,
                    TimeStamp = timeStamp,
                    Reason = reason,
                    FileAttributes = attributes,
                    FileName = nameSpan,
                };
                return true;
            }

            // Unknown future USN record major version: already skipped via offset += recordLength.
        }

        return false;
    }

    /// <summary>Converts Win32 <c>FILE_ATTRIBUTE_*</c> flags to <see cref="FileEntryFlags"/>.</summary>
    public static FileEntryFlags ToEntryFlags(uint fileAttributes)
    {
        var flags = FileEntryFlags.None;
        if ((fileAttributes & Win32Ntfs.FILE_ATTRIBUTE_DIRECTORY) != 0) flags |= FileEntryFlags.Folder;
        if ((fileAttributes & Win32Ntfs.FILE_ATTRIBUTE_HIDDEN) != 0) flags |= FileEntryFlags.Hidden;
        if ((fileAttributes & Win32Ntfs.FILE_ATTRIBUTE_SYSTEM) != 0) flags |= FileEntryFlags.System;
        return flags;
    }

    /// <summary>Converts a Windows FILETIME (100ns since 1601-01-01 UTC) to .NET UTC ticks, or 0 if unset/invalid.</summary>
    public static long FileTimeToUtcTicks(long rawFileTime)
    {
        if (rawFileTime <= 0 || rawFileTime > MaxValidFileTime) return 0;
        return DateTime.FromFileTimeUtc(rawFileTime).Ticks;
    }

    /// <summary>Applies a parsed USN record to <paramref name="index"/> for full MFT enumeration or live incremental sync.</summary>
    public static UsnApplyOutcome ApplyRecord(
        CompactFileIndex index,
        byte volumeIndex,
        ulong rootFrn,
        in ParsedUsnRecord record,
        bool isFullEnumeration)
    {
        if (record.FileReferenceNumber == 0 || record.FileName.IsEmpty)
        {
            return UsnApplyOutcome.Ignored;
        }

        if (rootFrn != 0 && record.FileReferenceNumber == rootFrn)
        {
            return UsnApplyOutcome.Ignored;
        }

        if (record.FileName is "." or "..")
        {
            return UsnApplyOutcome.Ignored;
        }

        var flags = ToEntryFlags(record.FileAttributes);
        if ((flags & FileEntryFlags.System) != 0 && record.FileName[0] == '$')
        {
            var metaCandidate = record.FileName.ToString();
            if (NtfsSystemMetafiles.Contains(metaCandidate))
            {
                return UsnApplyOutcome.Ignored;
            }
        }

        var ticks = FileTimeToUtcTicks(record.TimeStamp);

        if (isFullEnumeration)
        {
            index.Upsert(
                volumeIndex,
                record.FileReferenceNumber,
                record.ParentFileReferenceNumber,
                record.FileName.ToString(),
                flags,
                ticks);
            return UsnApplyOutcome.Upserted;
        }

        var reason = record.Reason;

        // Check delete first so create+delete records for short-lived temp files never leave stale entries.
        if ((reason & Win32Ntfs.USN_REASON_FILE_DELETE) != 0)
        {
            if ((flags & FileEntryFlags.Folder) != 0)
            {
                index.RemoveSubtree(volumeIndex, record.FileReferenceNumber);
            }
            else
            {
                index.Remove(volumeIndex, record.FileReferenceNumber);
            }
            return UsnApplyOutcome.Removed;
        }

        if ((reason & Win32Ntfs.USN_REASON_RENAME_NEW_NAME) != 0)
        {
            var name = record.FileName.ToString();
            if (!index.Rename(
                    volumeIndex,
                    record.FileReferenceNumber,
                    name,
                    record.ParentFileReferenceNumber,
                    flags,
                    ticks > 0 ? ticks : null))
            {
                index.Upsert(
                    volumeIndex,
                    record.FileReferenceNumber,
                    record.ParentFileReferenceNumber,
                    name,
                    flags,
                    ticks);
            }
            return UsnApplyOutcome.Renamed;
        }

        var isCreateOrMeta = (reason & (Win32Ntfs.USN_REASON_FILE_CREATE | Win32Ntfs.USN_REASON_BASIC_INFO_CHANGE | Win32Ntfs.USN_REASON_HARD_LINK_CHANGE)) != 0;
        var isClosedWrite = (reason & Win32Ntfs.USN_REASON_CLOSE) != 0
            && (reason & (Win32Ntfs.USN_REASON_DATA_OVERWRITE | Win32Ntfs.USN_REASON_DATA_EXTEND | Win32Ntfs.USN_REASON_DATA_TRUNCATION)) != 0;

        if (isCreateOrMeta || isClosedWrite)
        {
            index.Upsert(
                volumeIndex,
                record.FileReferenceNumber,
                record.ParentFileReferenceNumber,
                record.FileName.ToString(),
                flags,
                ticks);
            return UsnApplyOutcome.Upserted;
        }

        return UsnApplyOutcome.Ignored;
    }

    /// <summary>
    /// Determines whether a saved snapshot cursor can catch up incrementally via <c>FSCTL_READ_USN_JOURNAL</c>
    /// or requires a full <c>FSCTL_ENUM_USN_DATA</c> rescan.
    /// </summary>
    public static bool CanCatchUpFromCursor(VolumeIndexCursor? savedCursor, NtfsVolumeInfo liveVolume)
    {
        ArgumentNullException.ThrowIfNull(liveVolume);
        if (savedCursor is null || !savedCursor.IsNtfs) return false;
        if (savedCursor.VolumeSerial == 0 || savedCursor.VolumeSerial != liveVolume.VolumeSerial) return false;
        if (savedCursor.UsnJournalId == 0 || savedCursor.UsnJournalId != liveVolume.UsnJournalId) return false;
        if (savedCursor.RootFrn != 0 && liveVolume.RootFrn != 0 && savedCursor.RootFrn != liveVolume.RootFrn) return false;

        var minValidUsn = Math.Max(liveVolume.FirstUsn, liveVolume.LowestValidUsn);
        return savedCursor.NextUsn >= minValidUsn && savedCursor.NextUsn <= liveVolume.NextUsn;
    }

    /// <summary>Classifies a Win32 error returned by <c>FSCTL_READ_USN_JOURNAL</c> into a recovery action.</summary>
    public static UsnJournalErrorAction ClassifyReadError(int win32Error) => win32Error switch
    {
        Win32Ntfs.ERROR_SUCCESS => UsnJournalErrorAction.None,
        Win32Ntfs.ERROR_OPERATION_ABORTED => UsnJournalErrorAction.Cancelled,
        Win32Ntfs.ERROR_JOURNAL_ENTRY_DELETED
            or Win32Ntfs.ERROR_JOURNAL_DELETE_IN_PROGRESS
            or Win32Ntfs.ERROR_JOURNAL_NOT_ACTIVE
            or Win32Ntfs.ERROR_INVALID_PARAMETER => UsnJournalErrorAction.RescanVolume,
        Win32Ntfs.ERROR_ACCESS_DENIED
            or Win32Ntfs.ERROR_NOT_READY
            or Win32Ntfs.ERROR_LOCKED
            or Win32Ntfs.ERROR_DEVICE_NOT_CONNECTED
            or Win32Ntfs.ERROR_FVE_LOCKED_VOLUME => UsnJournalErrorAction.VolumeUnavailable,
        _ => UsnJournalErrorAction.TransientRetry,
    };

    private static bool TrySliceUtf16Name(
        ReadOnlySpan<byte> recordSlice,
        int minOffset,
        ushort fileNameOffset,
        ushort fileNameLength,
        out ReadOnlySpan<char> fileName)
    {
        fileName = default;
        if (fileNameLength == 0 || (fileNameLength & 1) != 0) return false;
        if (fileNameOffset < minOffset) return false;
        if ((uint)fileNameOffset + fileNameLength > (uint)recordSlice.Length) return false;

        fileName = MemoryMarshal.Cast<byte, char>(recordSlice.Slice(fileNameOffset, fileNameLength));
        return true;
    }
}
