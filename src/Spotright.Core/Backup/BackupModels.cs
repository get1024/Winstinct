namespace Spotright.Core.Backup;

/// <summary>Selectable Spotright data categories included in or restored from a portable backup archive.</summary>
[Flags]
public enum BackupCategory
{
    None = 0,
    Settings = 1 << 0,
    Ranking = 1 << 1,
    Favorites = 1 << 2,
    Customization = 1 << 3,
    Snippets = 1 << 4,
    Quicklinks = 1 << 5,
    WindowLayouts = 1 << 6,
    CustomCommands = 1 << 7,
    Notes = 1 << 8,
    EmojiUsage = 1 << 9,
    All = Settings | Ranking | Favorites | Customization | Snippets | Quicklinks | WindowLayouts | CustomCommands | Notes | EmojiUsage,
}

/// <summary>Metadata manifest embedded at the root of every Spotright backup archive (<c>manifest.json</c>).</summary>
public sealed record BackupManifest(
    int FormatVersion,
    string AppVersion,
    DateTimeOffset CreatedAtUtc,
    string MachineName,
    BackupCategory IncludedCategories,
    IReadOnlyList<string> ExcludedDisclosures)
{
    public const int CurrentFormatVersion = 1;

    /// <summary>
    /// Security-sensitive local data categories that are intentionally omitted from portable backup archives
    /// and disclosed transparently in every generated manifest.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultExcludedDisclosures =
    [
        "Clipboard history SQLite database (clipboard.db) and cached clipboard images are excluded to protect copied passwords, private text, and screenshots.",
        "Sensitive input-hook and deep-link execution consents are excluded so security approvals remain local to each machine.",
        "API tokens, credentials, and local encryption keys are excluded and never written to backup archives.",
    ];
}

/// <summary>Outcome summary returned after restoring selected categories from a Spotright backup archive.</summary>
public sealed record BackupRestoreSummary(
    int FilesRestored,
    int FilesSkipped,
    IReadOnlyList<string> Warnings,
    BackupManifest Manifest);

/// <summary>Resource and size limits enforced while inspecting or importing backup archives.</summary>
public sealed record BackupArchiveLimits(
    long MaxEntryUncompressedBytes = 10L * 1024 * 1024,
    long MaxTotalUncompressedBytes = 50L * 1024 * 1024,
    int MaxEntryCount = 5_000,
    long MaxManifestBytes = 256L * 1024)
{
    public static BackupArchiveLimits Default { get; } = new();
}

/// <summary>Thrown when a backup archive violates path confinement, symlink, or decompression safety limits.</summary>
public sealed class BackupSecurityException(string message, Exception? innerException = null)
    : IOException(message, innerException);
