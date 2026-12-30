using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Winstinct.IndexService.Native;

namespace Winstinct.IndexService.Ntfs;

/// <summary>
/// Discovers fixed NTFS volumes, queries/creates USN journals, resolves volume root FRNs, and opens
/// synchronous or overlapped volume handles while gracefully skipping locked BitLocker/inaccessible volumes.
/// </summary>
internal static unsafe class NtfsVolumeHelper
{
    private const ulong DefaultJournalMaxSize = 32UL * 1024 * 1024;
    private const ulong DefaultJournalAllocDelta = 8UL * 1024 * 1024;

    public static List<NtfsVolumeInfo> EnumerateFixedNtfsVolumes(ServiceLogger logger)
    {
        var results = new List<NtfsVolumeInfo>();
        var driveMask = Win32Ntfs.GetLogicalDrives();
        if (driveMask == 0) return results;

        Span<char> fsNameBuf = stackalloc char[64];

        for (var bit = 0; bit < 26; bit++)
        {
            if ((driveMask & (1u << bit)) == 0) continue;

            var letter = (char)('A' + bit);
            var rootPath = $"{letter}:\\";
            if (Win32Ntfs.GetDriveTypeW(rootPath) != Win32Ntfs.DRIVE_FIXED) continue;

            uint volumeSerial;
            string fsName;
            fixed (char* fsPtr = fsNameBuf)
            {
                if (!Win32Ntfs.GetVolumeInformationW(
                        rootPath,
                        lpVolumeNameBuffer: null,
                        nVolumeNameSize: 0,
                        out volumeSerial,
                        out _,
                        out _,
                        fsPtr,
                        (uint)fsNameBuf.Length))
                {
                    var err = Marshal.GetLastWin32Error();
                    logger.Warn($"Skipping volume {rootPath}: GetVolumeInformationW failed (Win32={err}).");
                    continue;
                }

                var len = fsNameBuf.IndexOf('\0');
                fsName = len >= 0 ? new string(fsNameBuf[..len]) : new string(fsNameBuf);
            }

            if (!fsName.Equals("NTFS", StringComparison.OrdinalIgnoreCase)) continue;

            var devicePath = $@"\\.\{letter}:";
            if (!TryInspectVolume(rootPath, devicePath, volumeSerial, logger, out var info))
            {
                continue;
            }

            results.Add(info!);
        }

        return results;
    }

    public static bool TryInspectVolume(
        string rootPath,
        string devicePath,
        uint fallbackSerial,
        ServiceLogger logger,
        out NtfsVolumeInfo? info)
    {
        info = null;

        if (!TryGetRootFrn(rootPath, out var rootFrn, out var handleSerial, out var rootErr))
        {
            logger.Warn($"Skipping volume {rootPath}: unable to read root FRN (Win32={rootErr}).");
            return false;
        }

        using var volumeHandle = OpenVolumeHandle(devicePath, overlapped: false, out var openErr);
        if (volumeHandle is null || volumeHandle.IsInvalid)
        {
            logger.Warn($"Skipping volume {rootPath}: unable to open {devicePath} (Win32={openErr}).");
            return false;
        }

        if (!TryQueryOrCreateJournal(volumeHandle, rootPath, logger, out var journal))
        {
            return false;
        }

        var serial = fallbackSerial != 0 ? fallbackSerial : handleSerial;
        info = new NtfsVolumeInfo(
            RootPath: rootPath,
            DevicePath: devicePath,
            VolumeSerial: serial,
            RootFrn: rootFrn,
            UsnJournalId: journal.UsnJournalID,
            FirstUsn: journal.FirstUsn,
            LowestValidUsn: journal.LowestValidUsn,
            NextUsn: journal.NextUsn);
        return true;
    }

    public static SafeFileHandle? OpenVolumeHandle(string devicePath, bool overlapped, out int win32Error)
    {
        var flags = overlapped ? Win32Ntfs.FILE_FLAG_OVERLAPPED : 0u;
        const uint share = Win32Ntfs.FILE_SHARE_READ | Win32Ntfs.FILE_SHARE_WRITE | Win32Ntfs.FILE_SHARE_DELETE;

        var handle = Win32Ntfs.CreateFileW(
            devicePath,
            Win32Ntfs.GENERIC_READ | Win32Ntfs.GENERIC_WRITE,
            share,
            IntPtr.Zero,
            Win32Ntfs.OPEN_EXISTING,
            flags,
            IntPtr.Zero);

        if (!handle.IsInvalid)
        {
            win32Error = Win32Ntfs.ERROR_SUCCESS;
            return handle;
        }

        win32Error = Marshal.GetLastWin32Error();
        handle.Dispose();

        // Fallback to read-only if volume is write-protected or denies write access.
        if (win32Error is Win32Ntfs.ERROR_ACCESS_DENIED or Win32Ntfs.ERROR_WRITE_PROTECT)
        {
            var roHandle = Win32Ntfs.CreateFileW(
                devicePath,
                Win32Ntfs.GENERIC_READ,
                share,
                IntPtr.Zero,
                Win32Ntfs.OPEN_EXISTING,
                flags,
                IntPtr.Zero);

            if (!roHandle.IsInvalid)
            {
                win32Error = Win32Ntfs.ERROR_SUCCESS;
                return roHandle;
            }

            win32Error = Marshal.GetLastWin32Error();
            roHandle.Dispose();
        }

        return null;
    }

    public static bool TryQueryOrCreateJournal(
        SafeFileHandle volumeHandle,
        string rootPath,
        ServiceLogger logger,
        out Win32Ntfs.USN_JOURNAL_DATA_V0 journalData)
    {
        journalData = default;

        if (TryQueryJournal(volumeHandle, out journalData, out var err))
        {
            return true;
        }

        if (err == Win32Ntfs.ERROR_JOURNAL_NOT_ACTIVE)
        {
            var createData = new Win32Ntfs.CREATE_USN_JOURNAL_DATA
            {
                MaximumSize = DefaultJournalMaxSize,
                AllocationDelta = DefaultJournalAllocDelta,
            };

            if (!Win32Ntfs.DeviceIoControl(
                    volumeHandle,
                    Win32Ntfs.FSCTL_CREATE_USN_JOURNAL,
                    &createData,
                    (uint)sizeof(Win32Ntfs.CREATE_USN_JOURNAL_DATA),
                    null,
                    0,
                    out _,
                    null))
            {
                var createErr = Marshal.GetLastWin32Error();
                logger.Warn($"Skipping volume {rootPath}: FSCTL_CREATE_USN_JOURNAL failed (Win32={createErr}).");
                return false;
            }

            if (TryQueryJournal(volumeHandle, out journalData, out err))
            {
                logger.Info($"Created NTFS USN journal on {rootPath} (JournalId=0x{journalData.UsnJournalID:X16}).");
                return true;
            }
        }

        logger.Warn($"Skipping volume {rootPath}: FSCTL_QUERY_USN_JOURNAL failed (Win32={err}).");
        return false;
    }

    private static bool TryQueryJournal(
        SafeFileHandle volumeHandle,
        out Win32Ntfs.USN_JOURNAL_DATA_V0 journalData,
        out int win32Error)
    {
        Win32Ntfs.USN_JOURNAL_DATA_V0 data = default;
        if (Win32Ntfs.DeviceIoControl(
                volumeHandle,
                Win32Ntfs.FSCTL_QUERY_USN_JOURNAL,
                null,
                0,
                &data,
                (uint)sizeof(Win32Ntfs.USN_JOURNAL_DATA_V0),
                out _,
                null))
        {
            journalData = data;
            win32Error = Win32Ntfs.ERROR_SUCCESS;
            return true;
        }

        journalData = default;
        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

    private static bool TryGetRootFrn(
        string rootPath,
        out ulong rootFrn,
        out uint volumeSerial,
        out int win32Error)
    {
        rootFrn = 0;
        volumeSerial = 0;

        using var rootHandle = Win32Ntfs.CreateFileW(
            @"\\?\" + rootPath,
            Win32Ntfs.FILE_READ_ATTRIBUTES,
            Win32Ntfs.FILE_SHARE_READ | Win32Ntfs.FILE_SHARE_WRITE | Win32Ntfs.FILE_SHARE_DELETE,
            IntPtr.Zero,
            Win32Ntfs.OPEN_EXISTING,
            Win32Ntfs.FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero);

        if (rootHandle.IsInvalid)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        if (!Win32Ntfs.GetFileInformationByHandle(rootHandle, out var info))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        rootFrn = info.FileReferenceNumber;
        volumeSerial = info.VolumeSerialNumber;
        win32Error = Win32Ntfs.ERROR_SUCCESS;
        return true;
    }
}
