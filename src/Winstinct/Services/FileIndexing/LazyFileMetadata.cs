using System.Runtime.InteropServices;
using Winstinct.Core.Files;

namespace Winstinct.Services.FileIndexing;

/// <summary>
/// Fast Win32 <c>GetFileAttributesExW</c> metadata resolver used to lazily populate <c>Size</c> and
/// <c>Modified</c> timestamps for native file search hits without paying stat cost during full-disk scans.
/// </summary>
public static partial class LazyFileMetadata
{
    private const uint FileAttributeDirectory = 0x00000010;
    private const int GetFileExInfoStandard = 0;
    private const long FileTimeEpochUtcTicks = 504_911_232_000_000_000L; // 1601-01-01T00:00:00Z

    [StructLayout(LayoutKind.Sequential)]
    private struct WIN32_FILE_ATTRIBUTE_DATA
    {
        public uint dwFileAttributes;
        public uint ftCreationTimeLow;
        public uint ftCreationTimeHigh;
        public uint ftLastAccessTimeLow;
        public uint ftLastAccessTimeHigh;
        public uint ftLastWriteTimeLow;
        public uint ftLastWriteTimeHigh;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileAttributesExW(
        string lpFileName,
        int fInfoLevelId,
        out WIN32_FILE_ATTRIBUTE_DATA lpFileInformation);

    /// <summary>Reads file size, last-write UTC timestamp, and folder attribute in a single kernel call.</summary>
    public static bool TryGetMetadata(
        string path,
        out long? size,
        out DateTimeOffset? modified,
        out bool isFolder)
    {
        size = null;
        modified = null;
        isFolder = false;

        if (string.IsNullOrWhiteSpace(path)) return false;

        var queryPath = ToExtendedPath(path);
        if (!GetFileAttributesExW(queryPath, GetFileExInfoStandard, out var data))
        {
            return false;
        }

        isFolder = (data.dwFileAttributes & FileAttributeDirectory) != 0;
        if (!isFolder)
        {
            size = ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
        }

        var fileTime = ((long)data.ftLastWriteTimeHigh << 32) | data.ftLastWriteTimeLow;
        var utcTicks = FileTimeToUtcTicks(fileTime);
        if (utcTicks > 0)
        {
            modified = new DateTimeOffset(utcTicks, TimeSpan.Zero);
        }

        return true;
    }

    /// <summary>Reads Win32 attributes and last-write UTC ticks in one kernel call.</summary>
    internal static bool TryGetAttributesAndWriteTime(string path, out uint attributes, out long lastWriteUtcTicks)
    {
        attributes = 0;
        lastWriteUtcTicks = 0;
        if (string.IsNullOrWhiteSpace(path)) return false;

        var queryPath = ToExtendedPath(path);
        if (!GetFileAttributesExW(queryPath, GetFileExInfoStandard, out var data))
        {
            return false;
        }

        attributes = data.dwFileAttributes;
        var fileTime = ((long)data.ftLastWriteTimeHigh << 32) | data.ftLastWriteTimeLow;
        lastWriteUtcTicks = FileTimeToUtcTicks(fileTime);
        return true;
    }

    /// <summary>Returns <paramref name="result"/> with missing <c>Size</c> and/or <c>Modified</c> filled from disk.</summary>
    public static FileSearchResult Populate(FileSearchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var needsSize = !result.IsFolder && result.Size is null;
        var needsModified = result.Modified is null;
        if (!needsSize && !needsModified) return result;

        if (!TryGetMetadata(result.Path, out var size, out var modified, out var isFolder))
        {
            return result;
        }

        var nextSize = result.IsFolder || isFolder ? null : (result.Size ?? size);
        var nextModified = result.Modified ?? modified;
        if (nextSize == result.Size && nextModified == result.Modified) return result;

        return result with { Size = nextSize, Modified = nextModified };
    }

    /// <summary>Asynchronously populates missing <c>Size</c> and/or <c>Modified</c> off the UI thread.</summary>
    public static Task<FileSearchResult> PopulateAsync(FileSearchResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);

        if ((result.IsFolder || result.Size is not null) && result.Modified is not null)
        {
            return Task.FromResult(result);
        }

        return Task.Run(() => Populate(result), cancellationToken);
    }

    /// <summary>Converts a canonical Windows path to extended <c>\\?\</c> syntax when needed for long-path safety.</summary>
    internal static string ToExtendedPath(string path, bool forceExtended = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;

        var normalized = path.Replace('/', '\\');
        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal)
            || normalized.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return normalized;
        }

        if (!forceExtended && normalized.Length < 240)
        {
            return normalized;
        }

        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + normalized[2..];
        }

        if (normalized.Length >= 3 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':' && normalized[2] == '\\')
        {
            return @"\\?\" + normalized;
        }

        try
        {
            var full = Path.GetFullPath(normalized);
            if (full.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return @"\\?\UNC\" + full[2..];
            }
            return @"\\?\" + full;
        }
        catch
        {
            return normalized;
        }
    }

    internal static long FileTimeToUtcTicks(long fileTime)
    {
        if (fileTime <= 0) return 0;
        var maxDelta = DateTimeOffset.MaxValue.UtcTicks - FileTimeEpochUtcTicks;
        if (fileTime > maxDelta) return 0;
        return FileTimeEpochUtcTicks + fileTime;
    }
}
