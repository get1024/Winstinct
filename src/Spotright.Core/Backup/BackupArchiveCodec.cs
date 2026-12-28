using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Spotright.Core.Backup;

/// <summary>
/// Pure codec for exporting, inspecting, and securely restoring portable <c>.spotright</c> ZIP backup archives.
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

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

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

    /// <summary>Exports selected Spotright data categories from <paramref name="dataRootDir"/> into <paramref name="outputStream"/>.</summary>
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
                    if (!File.Exists(sourcePath) || IsReparsePoint(sourcePath)) continue;

                    filesToArchive.Add(($"{DataPrefix}{binding.RelativePath}", sourcePath));
                    included |= binding.Category;
                }
                else
                {
                    var dirPath = Path.Combine(rootFull, binding.RelativePath);
                    if (!Directory.Exists(dirPath) || IsReparsePoint(dirPath)) continue;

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

        using (var archive = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: Utf8NoBom))
        {
            var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
            using (var manifestStream = manifestEntry.Open())
            using (var writer = new StreamWriter(manifestStream, Utf8NoBom, leaveOpen: false))
            {
                writer.Write(JsonSerializer.Serialize(manifest, JsonOptions));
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

    /// <summary>Exports selected Spotright data categories atomically to <paramref name="outputZipPath"/>.</summary>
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
        var parentDir = Path.GetDirectoryName(targetFull);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var tempPath = Path.Combine(
            parentDir ?? ".",
            $".{Path.GetFileName(targetFull)}.{Guid.NewGuid():N}.tmp");

        try
        {
            BackupManifest manifest;
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                manifest = ExportToStream(dataRootDir, fs, categories, appVersion, createdAtUtc, machineName);
            }

            File.Move(tempPath, targetFull, overwrite: true);
            return manifest;
        }
        catch
        {
            TryDeleteQuietly(tempPath);
            throw;
        }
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
        return ValidateAndReadManifest(archive, effectiveLimits, verifyAllStreams: true);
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
        var rootWithSep = EnsureTrailingSeparator(rootFull);
        var targetCategories = selectedCategories & BackupCategory.All;

        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);

        // Phase 1: Security-validate EVERY entry in the archive before touching disk.
        var manifest = ValidateAndReadManifest(archive, effectiveLimits, verifyAllStreams: true);

        var staged = new List<(string DestPath, byte[] Content)>();
        var warnings = new List<string>();
        var filesSkipped = 0;

        foreach (var entry in archive.Entries)
        {
            var normalizedName = NormalizeValidatedEntryPath(entry.FullName);

            // Skip directory entries and manifest.json from file-restore counting.
            if (IsDirectoryEntry(entry, normalizedName)
                || string.Equals(normalizedName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryMapArchiveEntryToCategory(normalizedName, out var category, out var relativeDataPath))
            {
                filesSkipped++;
                warnings.Add($"Skipped unrecognized archive entry '{normalizedName}'.");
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
            if (IsReparsePoint(rootFull))
            {
                throw new BackupSecurityException($"Destination root '{rootFull}' is a symlink or reparse point.");
            }
        }

        var filesRestored = 0;
        foreach (var (destPath, payload) in staged)
        {
            EnsureNoSymlinkInHierarchy(rootFull, destPath);
            WriteBytesAtomically(destPath, payload);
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
        BackupArchiveLimits limits,
        bool verifyAllStreams)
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

            if (entry.Length < 0 || entry.Length > limits.MaxEntryUncompressedBytes)
            {
                throw new BackupSecurityException(
                    $"Archive entry '{entry.FullName}' exceeds maximum uncompressed entry size of {limits.MaxEntryUncompressedBytes} bytes.");
            }

            declaredTotalBytes = checked(declaredTotalBytes + entry.Length);
            if (declaredTotalBytes > limits.MaxTotalUncompressedBytes)
            {
                throw new BackupSecurityException(
                    $"Archive declared uncompressed size exceeds maximum total limit of {limits.MaxTotalUncompressedBytes} bytes.");
            }

            var normalized = NormalizeValidatedEntryPath(entry.FullName);

            if (verifyAllStreams && !IsDirectoryEntry(entry, normalized))
            {
                var entryBytes = MeasureStreamBounded(entry, limits.MaxEntryUncompressedBytes);
                actualTotalBytes = checked(actualTotalBytes + entryBytes);
                if (actualTotalBytes > limits.MaxTotalUncompressedBytes)
                {
                    throw new BackupSecurityException(
                        $"Archive decompressed size exceeds maximum total limit of {limits.MaxTotalUncompressedBytes} bytes.");
                }
            }

            if (string.Equals(normalized, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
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
            manifest = JsonSerializer.Deserialize<BackupManifest>(manifestBytes, JsonOptions);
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

    /// <summary>Validates an archive entry path and attributes against ZipSlip, drive prefixes, and symlinks.</summary>
    internal static void ValidateEntrySecurity(ZipArchiveEntry entry, BackupArchiveLimits limits)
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

    private static string NormalizeValidatedEntryPath(string fullName) => fullName.TrimStart('/');

    private static bool IsDirectoryEntry(ZipArchiveEntry entry, string normalizedName) =>
        normalizedName.EndsWith('/')
        || (entry.Length == 0 && string.IsNullOrEmpty(entry.Name) && normalizedName.Length > 0);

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
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (!combined.StartsWith(rootWithSep, comparison))
        {
            throw new BackupSecurityException($"Archive entry '{relativeDataPath}' escapes destination root.");
        }

        return combined;
    }

    private static long MeasureStreamBounded(ZipArchiveEntry entry, long maxBytes)
    {
        using var stream = entry.Open();
        var buffer = new byte[16 * 1024];
        long total = 0;
        while (true)
        {
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                throw new BackupSecurityException(
                    $"Archive entry '{entry.FullName}' expanded past the {maxBytes}-byte security limit.");
            }
        }
        return total;
    }

    private static byte[] ReadEntryBounded(ZipArchiveEntry entry, long maxBytes)
    {
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        long total = 0;
        while (true)
        {
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                throw new BackupSecurityException(
                    $"Archive entry '{entry.FullName}' expanded past the {maxBytes}-byte security limit.");
            }
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static IEnumerable<string> EnumerateSafeFiles(string directory)
    {
        var pending = new Stack<string>();
        pending.Push(directory);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (IsReparsePoint(current)) continue;

            foreach (var file in Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly))
            {
                if (!IsReparsePoint(file))
                {
                    yield return file;
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(sub);
                if (!name.StartsWith('.') && !IsReparsePoint(sub))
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

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void EnsureNoSymlinkInHierarchy(string rootFull, string destFile)
    {
        var parent = Path.GetDirectoryName(destFile);
        if (string.IsNullOrEmpty(parent)) return;

        Directory.CreateDirectory(parent);

        var current = parent;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        while (!string.IsNullOrEmpty(current) && current.Length >= rootFull.Length)
        {
            if (Directory.Exists(current) && IsReparsePoint(current))
            {
                throw new BackupSecurityException($"Destination directory '{current}' is a symlink or reparse point.");
            }
            if (string.Equals(current, rootFull, comparison)) break;
            current = Path.GetDirectoryName(current);
        }

        if (File.Exists(destFile) && IsReparsePoint(destFile))
        {
            throw new BackupSecurityException($"Destination file '{destFile}' is a symlink or reparse point.");
        }
    }

    private static void WriteBytesAtomically(string targetPath, byte[] data)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tempPath, data);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDeleteQuietly(tempPath);
            throw;
        }
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of temp file.
        }
    }
}
