using Winstinct.Core.Files;

namespace Winstinct.Services.FileIndexing;

/// <summary>
/// Unified contract for every file search backend (Native NTFS Service, Built-in User-Space Indexer,
/// voidtools Everything IPC, and the <see cref="HybridFileSearchProvider"/> router).
/// </summary>
public interface IFileSearchProvider
{
    /// <summary>Most recently observed operational status of this backend.</summary>
    FileIndexStatus Status { get; }

    /// <summary>Raised when <see cref="Status"/> transitions meaningfully (e.g. Indexing -> Ready or engine switch).</summary>
    event Action<FileIndexStatus>? StatusChanged;

    /// <summary>Executes a structured file search against this provider.</summary>
    Task<FileIndexSearchOutcome> SearchAsync(FileSearchRequest request, CancellationToken cancellationToken = default);

    /// <summary>Records that the user opened <paramref name="path"/> so frecency and Recent Files learn from it.</summary>
    void RecordRun(string path);

    /// <summary>Triggers a full rebuild/rescan of the backing index.</summary>
    Task RebuildAsync(CancellationToken cancellationToken = default);
}

/// <summary>Builds the canonical <see cref="FileSearchEnvironment"/> for the current Windows user session.</summary>
public static class FileSearchEnvironmentFactory
{
    public static FileSearchEnvironment CreateDefault() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ],
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ]);
}
