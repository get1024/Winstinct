using System.IO.Compression;
using System.Text.Json;

namespace Winstinct.Core.Backup;

/// <summary>
/// Pure codec for exporting, inspecting, and securely restoring portable <c>.winstinct</c> ZIP backup archives.
/// Enforces allowlisted category paths, strict ZipSlip / symlink rejection, decompression size caps,
/// and atomic file writes.
/// </summary>
public static class BackupArchiveCodec
{
    public const string ManifestEntryName = "manifest.json";
    public const string DataPrefix = "data/";

    private const uint UnixFileTypeMask = 0xF000;
    private const uint UnixSymlinkType = 0xA000;
    private const uint UnixRegularFileType = 0x8000;
    private const uint UnixDirectoryType = 0x4000;

    private const int StreamBufferSize = 16 * 1024;

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private readonly record struct CategoryBinding(BackupCategory Category, string RelativePath, bool IsDirectory);

    private static readonly IReadOnlyList<CategoryBinding> Bindings =
    [
        new(BackupCategory.Settings, "settings.json", IsDirectory: false),
        new(BackupCategory.Ranking, "launcher-ranking.json", IsDirectory: false),
        new(BackupCategory.Favorites, "favorites.json", IsDirectory: false),
        new(BackupCategory.Customization, "launcher-customization.json", IsDirectory: false),
        new(BackupCategory.Snippets, "snippets", IsDirectory: true),
        new(BackupCategory.Quicklinks, "quicklinks.json", IsDirectory: false),
        new(BackupCategory.WindowLayouts, "window-layouts.json", IsDirectory: false),
        new(BackupCategory.CustomCommands, "custom-commands.json", IsDirectory: false),
        new(BackupCategory.Notes, "notes", IsDirectory: true),
        new(BackupCategory.EmojiUsage, "emoji-usage.json", IsDirectory: false),
    ];

    /// <summary>Exports selected Winstinct data categories from <paramref name="dataRootDir"/> into <paramref name="outputStream"/>.</summary>
    public static BackupManifest ExportToStream(
        string dataRootDir,
        Stream outputStream,
        BackupCategory categories,
        string appVersion,
        DateTimeOffset? createdAtUtc = null,
        string? machineName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRootDir);
        ArgumentNullException.ThrowIfNull(outputStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(appVersion);

        var rootFull = Path.GetFullPath(dataRootDir);
        var effectiveCategories = categories & BackupCategory.All;
        var included = BackupCategory.None;

        var filesToArchive = new List<(string ArchivePath, string SourcePath)>();

        if (Directory.Exists(rootFull))
        {
            foreach (var binding in Bindings)
            {
                if ((effectiveCategories & binding.Category) == 0) continue;

                if (!binding.IsDirectory)
                {
                    var sourcePath = Path.Combine(rootFull, binding.RelativePath);
                    if (!File.Exists(sourcePath) || FileSystemSafety.IsReparsePoint(sourcePath)) continue;

                    filesToArchive.Add(($"{DataPrefix}{binding.RelativePath}", sourcePath));
                    included |= binding.Category;
                }
                else
                {
                    var dirPath = Path.Combine(rootFull, binding.RelativePath);
                    if (!Directory.Exists(dirPath) || FileSystemSafety.IsReparsePoint(dirPath)) continue;

                    var addedAny = false;
                    foreach (var filePath in EnumerateSafeFiles(dirPath))
                    {
                        var rel = Path.GetRelativePath(rootFull, filePath).Replace('\\', '/');
                        if (ShouldSkipExportFile(rel)) continue;
                        filesToArchive.Add(($"{DataPrefix}{rel}", filePath));
                        addedAny = true;
                    }

                    if (addedAny)
                    {
                        included |= binding.Category;
                    }
                }
            }
        }

        filesToArchive.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.ArchivePath, b.ArchivePath));

        var manifest = new BackupManifest(
            FormatVersion: BackupManifest.CurrentFormatVersion,
            AppVersion: appVersion.Trim(),
            CreatedAtUtc: (createdAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            MachineName: string.IsNullOrWhiteSpace(machineName) ? Environment.MachineName : machineName.Trim(),
            IncludedCategories: included,
            ExcludedDisclosures: BackupManifest.DefaultExcludedDisclosures);

        using (var archive = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: FileSystemSafety.Utf8NoBom))
        {
            var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
            using (var manifestStream = manifestEntry.Open())
            using (var writer = new StreamWriter(manifestStream, FileSystemSafety.Utf8NoBom, leaveOpen: false))
            {
                writer.Write(JsonSerializer.Serialize(manifest, CoreJsonOptions.IndentedWithEnums));
            }

            foreach (var (archivePath, sourcePath) in filesToArchive)
            {
                var entry = archive.CreateEntry(archivePath, CompressionLevel.Optimal);
                using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var entryStream = entry.Open();
                input.CopyTo(entryStream);
            }
        }

        return manifest;
    }

    /// <summary>Exports selected Winstinct data categories atomically to <paramref name="outputZipPath"/>.</summary>
    public static BackupManifest ExportToFile(
        string dataRootDir,
        string outputZipPath,
        BackupCategory categories,
        string appVersion,
        DateTimeOffset? createdAtUtc = null,
        string? machineName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputZipPath);

        var targetFull = Path.GetFullPath(outputZipPath);
        return WriteFileAtomically(targetFull, tempPath =>
        {
            using var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            return ExportToStream(dataRootDir, fs, categories, appVersion, createdAtUtc, machineName);
        });
    }

    /// <summary>
    /// Validates every entry in <paramref name="zipPath"/> against ZipSlip, symlink, and size-bomb rules
    /// and returns its parsed <see cref="BackupManifest"/>.
    /// </summary>
    public static BackupManifest InspectArchive(string zipPath, BackupArchiveLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return InspectStream(fs, limits);
    }

    /// <summary>
    /// Validates every entry in <paramref name="zipStream"/> against ZipSlip, symlink, and size-bomb rules
    /// and returns its parsed <see cref="BackupManifest"/>.
    /// </summary>
    public static BackupManifest InspectStream(Stream zipStream, BackupArchiveLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        var effectiveLimits = ValidateLimits(limits);

        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        return ValidateAndReadManifest(archive, effectiveLimits);
    }

    /// <summary>
    /// Validates and restores <paramref name="selectedCategories"/> from <paramref name="zipPath"/> into
    /// <paramref name="dataRootDir"/> using two-phase validation and atomic per-file replacement.
    /// </summary>
    public static BackupRestoreSummary ImportFromFile(
        string zipPath,
        string dataRootDir,
        BackupCategory selectedCategories,
        BackupArchiveLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ImportFromStream(fs, dataRootDir, selectedCategories, limits);
    }

    /// <summary>
    /// Validates and restores <paramref name="selectedCategories"/> from <paramref name="zipStream"/> into
    /// <paramref name="dataRootDir"/> using two-phase validation and atomic per-file replacement.
    /// </summary>
    public static BackupRestoreSummary ImportFromStream(
        Stream zipStream,
        string dataRootDir,
        BackupCategory selectedCategories,
        BackupArchiveLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRootDir);

        var effectiveLimits = ValidateLimits(limits);
        var rootFull = Path.GetFullPath(dataRootDir);
        var rootWithSep = FileSystemSafety.EnsureTrailingSeparator(rootFull);
        var targetCategories = selectedCategories & BackupCategory.All;

        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);

        // Phase 1: Security-validate EVERY entry in the archive before touching disk.
        var manifest = ValidateAndReadManifest(archive, effectiveLimits);

        var staged = new List<(string DestPath, byte[] Content)>();
        var warnings = new List<string>();
        var filesSkipped = 0;

        foreach (var entry in archive.Entries)
        {
            var entryName = entry.FullName;

            // Skip directory entries and manifest.json from file-restore counting.
            if (IsDirectoryEntry(entry, entryName)
                || string.Equals(entryName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryMapArchiveEntryToCategory(entryName, out var category, out var relativeDataPath))
            {
                filesSkipped++;
                warnings.Add($"Skipped unrecognized archive entry '{entryName}'.");
                continue;
            }

            if ((targetCategories & category) == 0)
            {
                filesSkipped++;
                continue;
            }

            var destinationPath = ResolveConfinedDestination(rootFull, rootWithSep, relativeDataPath);
            var payload = ReadEntryBounded(entry, effectiveLimits.MaxEntryUncompressedBytes);
            staged.Add((destinationPath, payload));
        }

        // Phase 2: Ensure destination directories are symlink-free and write every file atomically.
        if (staged.Count > 0)
        {
            Directory.CreateDirectory(rootFull);
            if (FileSystemSafety.IsReparsePoint(rootFull))
            {
                throw new BackupSecurityException($"Destination root '{rootFull}' is a symlink or reparse point.");
            }
        }

        var filesRestored = 0;
        foreach (var (destPath, payload) in staged)
        {
            EnsureNoSymlinkInHierarchy(rootFull, destPath);
            FileSystemSafety.WriteBytesAtomically(destPath, payload);
            filesRestored++;
        }

        return new BackupRestoreSummary(filesRestored, filesSkipped, warnings, manifest);
    }

    private static BackupArchiveLimits ValidateLimits(BackupArchiveLimits? limits)
    {
        var effective = limits ?? BackupArchiveLimits.Default;
        if (effective.MaxEntryUncompressedBytes <= 0
            || effective.MaxTotalUncompressedBytes <= 0
            || effective.MaxEntryCount <= 0
            || effective.MaxManifestBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limits), "Archive limits must all be positive.");
        }
        return effective;
    }

    private static BackupManifest ValidateAndReadManifest(
        ZipArchive archive,
        BackupArchiveLimits limits)
    {
        if (archive.Entries.Count > limits.MaxEntryCount)
        {
            throw new BackupSecurityException(
                $"Archive entry count ({archive.Entries.Count}) exceeds maximum allowed ({limits.MaxEntryCount}).");
        }

        ZipArchiveEntry? manifestEntry = null;
        long declaredTotalBytes = 0;
        long actualTotalBytes = 0;

        foreach (var entry in archive.Entries)
        {
            ValidateEntrySecurity(entry, limits);

            declaredTotalBytes = checked(declaredTotalBytes + entry.Length);
            if (declaredTotalBytes > limits.MaxTotalUncompressedBytes)
            {
                throw new BackupSecurityException(
                    $"Archive declared uncompressed size exceeds maximum total limit of {limits.MaxTotalUncompressedBytes} bytes.");
            }

            var entryName = entry.FullName;

            if (!IsDirectoryEntry(entry, entryName))
            {
                var entryBytes = MeasureStreamBounded(entry, limits.MaxEntryUncompressedBytes);
                actualTotalBytes = checked(actualTotalBytes + entryBytes);
                if (actualTotalBytes > limits.MaxTotalUncompressedBytes)
                {
                    throw new BackupSecurityException(
                        $"Archive decompressed size exceeds maximum total limit of {limits.MaxTotalUncompressedBytes} bytes.");
                }
            }

            if (string.Equals(entryName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                if (manifestEntry is not null)
                {
                    throw new BackupSecurityException("Archive contains duplicate manifest.json entries.");
                }
                manifestEntry = entry;
            }
        }

        if (manifestEntry is null)
        {
            throw new InvalidDataException($"Backup archive is missing required '{ManifestEntryName}'.");
        }

        var manifestBytes = ReadEntryBounded(manifestEntry, Math.Min(limits.MaxManifestBytes, limits.MaxEntryUncompressedBytes));
        BackupManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(manifestBytes, CoreJsonOptions.IndentedWithEnums);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid '{ManifestEntryName}': {ex.Message}", ex);
        }

        if (manifest is null)
        {
            throw new InvalidDataException($"Backup '{ManifestEntryName}' deserialized to null.");
        }
        if (manifest.FormatVersion <= 0 || manifest.FormatVersion > BackupManifest.CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"Unsupported backup format version {manifest.FormatVersion} (supported: 1..{BackupManifest.CurrentFormatVersion}).");
        }
        if (string.IsNullOrWhiteSpace(manifest.AppVersion))
        {
            throw new InvalidDataException("Backup manifest is missing 'appVersion'.");
        }

        var disclosures = manifest.ExcludedDisclosures is { Count: > 0 }
            ? manifest.ExcludedDisclosures
            : BackupManifest.DefaultExcludedDisclosures;

        return manifest with { ExcludedDisclosures = disclosures };
    }

    private static void ValidateEntrySecurity(ZipArchiveEntry entry, BackupArchiveLimits limits)
    {
        var rawName = entry.FullName;
        if (string.IsNullOrWhiteSpace(rawName))
        {
            throw new BackupSecurityException("Archive contains an entry with an empty path.");
        }

        for (var i = 0; i < rawName.Length; i++)
        {
            if (rawName[i] < 0x20)
            {
                throw new BackupSecurityException($"Archive entry '{rawName}' contains an illegal control character.");
            }
        }

        // Reject Unix symlinks and non-regular/non-directory special files (FIFO, device nodes, sockets).
        var unixMode = (uint)entry.ExternalAttributes >> 16;
        var unixFileType = unixMode & UnixFileTypeMask;
        if (unixFileType != 0)
        {
            if (unixFileType == UnixSymlinkType)
            {
                throw new BackupSecurityException($"Archive entry '{rawName}' is a symbolic link and is not allowed.");
            }
            if (unixFileType != UnixRegularFileType && unixFileType != UnixDirectoryType)
            {
                throw new BackupSecurityException(
                    $"Archive entry '{rawName}' has disallowed POSIX file type 0x{unixFileType:X4}.");
            }
        }

        // Reject Windows reparse points / symlinks / junctions encoded in lower 16 bits.
        var winAttrs = (FileAttributes)(entry.ExternalAttributes & 0xFFFF);
        if ((winAttrs & FileAttributes.ReparsePoint) != 0)
        {
            throw new BackupSecurityException($"Archive entry '{rawName}' has Windows ReparsePoint attribute and is not allowed.");
        }

        // Reject rooted Unix or Windows paths, UNC prefixes, and leading slashes/backslashes.
        if (rawName.StartsWith('/') || rawName.StartsWith('\\') || Path.IsPathRooted(rawName))
        {
            throw new BackupSecurityException($"Archive entry '{rawName}' uses a rooted path and is not allowed.");
        }

        // Reject Windows drive prefixes (C:\, C:/, C:file) and NTFS Alternate Data Streams (file:stream).
        if (rawName.Contains(':'))
        {
            throw new BackupSecurityException($"Archive entry '{rawName}' contains a drive prefix or colon and is not allowed.");
        }

        // Reject any '..' traversal sequence regardless of forward or backslash separators.
        if (rawName.Contains("..", StringComparison.Ordinal))
        {
            throw new BackupSecurityException($"Archive entry '{rawName}' contains path traversal sequence '..' and is not allowed.");
        }

        // Reject backslashes that attempt to escape or introduce ambiguous Windows separators.
        if (rawName.Contains('\\'))
        {
            throw new BackupSecurityException($"Archive entry '{rawName}' contains a backslash path separator and is not allowed.");
        }

        var segments = rawName.Split('/', StringSplitOptions.None);
        var checkLimit = rawName.EndsWith('/') ? segments.Length - 1 : segments.Length;
        for (var i = 0; i < checkLimit; i++)
        {
            var seg = segments[i];
            if (seg.Length == 0 || seg is "." or "..")
            {
                throw new BackupSecurityException($"Archive entry '{rawName}' contains an invalid path segment.");
            }
        }

        if (entry.Length < 0 || entry.Length > limits.MaxEntryUncompressedBytes)
        {
            throw new BackupSecurityException(
                $"Archive entry '{rawName}' exceeds maximum uncompressed size ({limits.MaxEntryUncompressedBytes} bytes).");
        }
    }

    private static bool IsDirectoryEntry(ZipArchiveEntry entry, string entryName) =>
        entryName.EndsWith('/')
        || (entry.Length == 0 && string.IsNullOrEmpty(entry.Name) && entryName.Length > 0);

    private static bool TryMapArchiveEntryToCategory(
        string archivePath,
        out BackupCategory category,
        out string relativeDataPath)
    {
        category = BackupCategory.None;
        relativeDataPath = string.Empty;

        if (!archivePath.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rel = archivePath[DataPrefix.Length..];
        if (string.IsNullOrWhiteSpace(rel)) return false;

        foreach (var binding in Bindings)
        {
            if (!binding.IsDirectory)
            {
                if (string.Equals(rel, binding.RelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    category = binding.Category;
                    relativeDataPath = binding.RelativePath;
                    return true;
                }
            }
            else
            {
                var dirPrefix = binding.RelativePath + "/";
                if (rel.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase) && rel.Length > dirPrefix.Length)
                {
                    category = binding.Category;
                    relativeDataPath = rel;
                    return true;
                }
            }
        }

        return false;
    }

    private static string ResolveConfinedDestination(string rootFull, string rootWithSep, string relativeDataPath)
    {
        var osRelative = relativeDataPath.Replace('/', Path.DirectorySeparatorChar);
        var combined = Path.GetFullPath(Path.Combine(rootFull, osRelative));

        if (!combined.StartsWith(rootWithSep, PathComparison))
        {
            throw new BackupSecurityException($"Archive entry '{relativeDataPath}' escapes destination root.");
        }

        return combined;
    }

    private static long MeasureStreamBounded(ZipArchiveEntry entry, long maxBytes)
    {
        using var stream = entry.Open();
        return CopyStreamBounded(
            stream,
            maxBytes,
            destination: null,
            $"Archive entry '{entry.FullName}' expanded past the {maxBytes}-byte security limit.");
    }

    private static byte[] ReadEntryBounded(ZipArchiveEntry entry, long maxBytes)
    {
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        CopyStreamBounded(
            stream,
            maxBytes,
            ms,
            $"Archive entry '{entry.FullName}' expanded past the {maxBytes}-byte security limit.");
        return ms.ToArray();
    }

    internal static long CopyStreamBounded(Stream source, long maxBytes, Stream? destination, string limitExceededMessage)
    {
        var buffer = new byte[StreamBufferSize];
        long total = 0;
        while (true)
        {
            var read = source.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                throw new BackupSecurityException(limitExceededMessage);
            }
            destination?.Write(buffer, 0, read);
        }
        return total;
    }

    private static IEnumerable<string> EnumerateSafeFiles(string directory)
    {
        var pending = new Stack<string>();
        pending.Push(directory);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (FileSystemSafety.IsReparsePoint(current)) continue;

            foreach (var file in Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly))
            {
                if (!FileSystemSafety.IsReparsePoint(file))
                {
                    yield return file;
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(sub);
                if (!name.StartsWith('.') && !FileSystemSafety.IsReparsePoint(sub))
                {
                    pending.Push(sub);
                }
            }
        }
    }

    private static bool ShouldSkipExportFile(string relativePosixPath)
    {
        var fileName = Path.GetFileName(relativePosixPath);
        if (string.IsNullOrEmpty(fileName)) return true;
        if (fileName.StartsWith('.')) return true;
        if (fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static void EnsureNoSymlinkInHierarchy(string rootFull, string destFile)
    {
        var parent = Path.GetDirectoryName(destFile);
        if (string.IsNullOrEmpty(parent)) return;

        // Verify all existing ancestors before creating subdirectories so we never traverse an existing symlink.
        var current = parent;
        while (!string.IsNullOrEmpty(current) && current.Length >= rootFull.Length)
        {
            if (Directory.Exists(current) && FileSystemSafety.IsReparsePoint(current))
            {
                throw new BackupSecurityException($"Destination directory '{current}' is a symlink or reparse point.");
            }
            if (string.Equals(current, rootFull, PathComparison)) break;
            current = Path.GetDirectoryName(current);
        }

        Directory.CreateDirectory(parent);

        if (File.Exists(destFile) && FileSystemSafety.IsReparsePoint(destFile))
        {
            throw new BackupSecurityException($"Destination file '{destFile}' is a symlink or reparse point.");
        }
    }

    private static T WriteFileAtomically<T>(string targetPath, Func<string, T> writeTemp)
    {
        var parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var tempPath = Path.Combine(parentDir ?? ".", $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var result = writeTemp(tempPath);
            File.Move(tempPath, targetPath, overwrite: true);
            return result;
        }
        catch
        {
            FileSystemSafety.TryDeleteQuietly(tempPath);
            throw;
        }
    }
}
