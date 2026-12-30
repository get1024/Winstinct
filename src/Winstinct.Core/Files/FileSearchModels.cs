namespace Winstinct.Core.Files;

/// <summary>Preferred file search backend selected in Settings.</summary>
public enum FileSearchBackend
{
    /// <summary>Prefer Native NTFS Service, then running Everything, then Built-in User-Space Indexer.</summary>
    Auto,

    /// <summary>Use only Winstinct's built-in indexers (NTFS Service and/or User-Space Indexer).</summary>
    Native,

    /// <summary>Use external voidtools Everything IPC only.</summary>
    Everything,
}

/// <summary>Operational state of the active file index engine.</summary>
public enum FileIndexState
{
    Ready,
    Indexing,
    Degraded,
    Unavailable,
}

/// <summary>Which concrete search engine answered or is backing file search.</summary>
public enum FileIndexEngineKind
{
    None,
    NtfsService,
    Everything,
    UserSpace,
}

/// <summary>Bit flags stored per entry in <see cref="CompactFileIndex"/>.</summary>
[Flags]
public enum FileEntryFlags : byte
{
    None = 0,
    Folder = 1 << 0,
    Hidden = 1 << 1,
    Deleted = 1 << 2,
    System = 1 << 3,
}

/// <summary>Health and telemetry snapshot of a file search backend.</summary>
public sealed record FileIndexStatus(
    FileIndexState State,
    FileIndexEngineKind Engine,
    long IndexedCount = 0,
    DateTimeOffset? LastUpdatedUtc = null,
    string? Message = null,
    int VolumeCount = 0,
    bool IsServiceInstalled = false)
{
    public bool IsReady => State == FileIndexState.Ready;

    public bool CanServeResults => State is FileIndexState.Ready or FileIndexState.Indexing or FileIndexState.Degraded;

    public static FileIndexStatus Unavailable(
        string? message = null,
        FileIndexEngineKind engine = FileIndexEngineKind.None,
        bool isServiceInstalled = false) =>
        new(FileIndexState.Unavailable, engine, 0, null, message, 0, isServiceInstalled);
}

/// <summary>Structured provider-independent file search request.</summary>
public sealed record FileSearchRequest(
    string Query,
    FileSearchFilter Filter = FileSearchFilter.All,
    int Limit = FileSearchQuery.ScreenLimit,
    bool IncludeHidden = false,
    IReadOnlyList<string>? IgnorePatterns = null,
    bool RecentOnly = false);

/// <summary>Provider-level result set and engine health status for a single search.</summary>
public sealed record FileIndexSearchOutcome(
    IReadOnlyList<FileSearchResult> Results,
    FileIndexStatus Status);

/// <summary>Per-volume metadata and NTFS USN journal cursor persisted in binary snapshots.</summary>
public sealed record VolumeIndexCursor(
    string RootPath,
    uint VolumeSerial = 0,
    ulong UsnJournalId = 0,
    long NextUsn = 0,
    bool IsNtfs = true,
    ulong RootFrn = 0);
