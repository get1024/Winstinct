using System.Runtime.InteropServices;
using System.Text;
using Winstinct.Core.Files;
using Winstinct.Services.FileIndexing;

namespace Winstinct.Services;

/// <summary>Why a file search could not answer.</summary>
public enum EverythingStatus { Ready, NotRunning, Indexing, Failed }

public sealed record EverythingAnswer(EverythingStatus Status, IReadOnlyList<FileSearchResult> Results, long TotalResults = 0);

/// <summary>
/// File search through voidtools Everything's IPC, via its MIT-licensed SDK DLL. Everything keeps the
/// NTFS index current in real time from the USN journal.
/// The SDK keeps process-wide state. Queries and run-count updates share one gate across all clients.
/// </summary>
public sealed class EverythingClient : IFileSearchProvider
{
    private const uint RequestFullPath = 0x4, RequestSize = 0x10, RequestDateModified = 0x40;
    private const uint SortNameAscending = 1, SortDateModifiedDescending = 14;
    private const uint ErrorIpc = 2;

    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal delegate Task<EverythingAnswer> RawSearchDelegate(string search, int max, bool newestFirst, CancellationToken token);

    private readonly FileSearchEnvironment _environment;
    private readonly RawSearchDelegate _rawSearch;
    private volatile FileIndexStatus _status = FileIndexStatus.Unavailable(engine: FileIndexEngineKind.Everything);
    private long _lastTotalCount;

    public EverythingClient(FileSearchEnvironment? environment = null)
    {
        _environment = environment ?? FileSearchEnvironmentFactory.CreateDefault();
        _rawSearch = SearchAsync;
    }

    internal EverythingClient(RawSearchDelegate rawSearch, FileSearchEnvironment? environment = null)
    {
        _rawSearch = rawSearch ?? throw new ArgumentNullException(nameof(rawSearch));
        _environment = environment ?? FileSearchEnvironmentFactory.CreateDefault();
    }

    public FileIndexStatus Status => _status;

    public event Action<FileIndexStatus>? StatusChanged;

    public Task<EverythingAnswer> SearchAsync(string search, int max, bool newestFirst, CancellationToken token) =>
        RunSerializedAsync(() => Query(search, max, newestFirst, token), token);

    /// <summary>Probes Everything IPC liveness and total indexed entry count.</summary>
    public async Task<FileIndexStatus> ProbeStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var ans = await _rawSearch("", 1, newestFirst: false, cancellationToken).ConfigureAwait(false);
            if (ans.Status == EverythingStatus.Ready && ans.TotalResults > 0)
            {
                Interlocked.Exchange(ref _lastTotalCount, ans.TotalResults);
            }
            var mapped = MapStatus(ans.Status, ans.TotalResults > 0 ? ans.TotalResults : Interlocked.Read(ref _lastTotalCount));
            UpdateStatus(mapped);
            return mapped;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            var failed = MapStatus(EverythingStatus.Failed, 0);
            UpdateStatus(failed);
            return failed;
        }
    }

    public async Task<FileIndexSearchOutcome> SearchAsync(FileSearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var limit = Math.Max(1, request.Limit);
        var terms = FileSearchQuery.Terms(request.Query);

        if (request.RecentOnly || terms.Count == 0)
        {
            var recent = await _rawSearch(
                FileSearchQuery.EverythingRecentSearch(_environment, request.Filter),
                Math.Max(limit * 4, FileSearchQuery.RecentLimit * 4),
                newestFirst: true,
                cancellationToken).ConfigureAwait(false);

            var recentResults = recent.Results
                .Where(r => FileSearchQuery.Prior(r.Path, _environment, request.IgnorePatterns) == 2
                    && (request.IncludeHidden || !FileSearchQuery.IsHiddenPath(r.Path)))
                .Take(limit)
                .ToList();

            var recentStatus = MapStatus(recent.Status, Interlocked.Read(ref _lastTotalCount));
            UpdateStatus(recentStatus);
            return new FileIndexSearchOutcome(recentResults, recentStatus);
        }

        var activeIgnorePatterns = FilterExplicitlyTargetedPatterns(request.IgnorePatterns, terms);
        var effectiveHidden = request.IncludeHidden || FileSearchQuery.QueryTargetsHidden(terms);

        var clean = await _rawSearch(
            FileSearchQuery.EverythingSearch(request.Query, request.Filter, excludeNoise: true, effectiveHidden, activeIgnorePatterns),
            300,
            newestFirst: false,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (clean.Status != EverythingStatus.Ready)
        {
            var failStatus = MapStatus(clean.Status, 0);
            UpdateStatus(failStatus);
            return new FileIndexSearchOutcome([], failStatus);
        }

        var prefixed = await _rawSearch(
            PrefixSearch(terms, request.Filter, effectiveHidden, activeIgnorePatterns),
            200,
            newestFirst: false,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var status = prefixed.Status != EverythingStatus.Ready ? prefixed.Status : clean.Status;
        var merged = clean.Results
            .Concat(prefixed.Results)
            .DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (merged.Count == 0 && status == EverythingStatus.Ready)
        {
            // Explicit AppData, node_modules, hidden, or .git queries fall back to the unfiltered index.
            var broad = await _rawSearch(
                FileSearchQuery.EverythingSearch(request.Query, request.Filter, excludeNoise: false, includeHidden: true, ignorePatterns: null),
                200,
                newestFirst: false,
                cancellationToken).ConfigureAwait(false);
            status = broad.Status;
            merged.AddRange(broad.Results);
        }

        var ranked = FileSearchQuery.Ranked(merged, request.Query, _environment, limit, activeIgnorePatterns);
        if (ranked.Count < limit && status == EverythingStatus.Ready
            && FileSearchQuery.EverythingThroughFoldersSearch(terms, request.Filter) is { } throughQuery)
        {
            var through = await _rawSearch(throughQuery, 150, newestFirst: false, cancellationToken).ConfigureAwait(false);
            if (through.Status == EverythingStatus.Ready && through.Results.Count > 0)
            {
                var seen = ranked.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var filteredThrough = through.Results.Where(r =>
                    !seen.Contains(r.Path)
                    && (effectiveHidden || !FileSearchQuery.IsHiddenPath(r.Path))
                    && (activeIgnorePatterns is null || !FileSearchQuery.IsIgnoredPath(r.Path, activeIgnorePatterns)));
                ranked.AddRange(FileSearchQuery.Ranked(
                    filteredThrough,
                    terms[^1],
                    _environment,
                    limit - ranked.Count,
                    activeIgnorePatterns));
            }
        }

        var mappedStatus = MapStatus(status, Interlocked.Read(ref _lastTotalCount));
        UpdateStatus(mappedStatus);
        return new FileIndexSearchOutcome(ranked, mappedStatus);
    }

    public async Task RebuildAsync(CancellationToken cancellationToken = default)
    {
        await RunSerializedAsync(() =>
        {
            try { return Native.Everything_RebuildDB(); }
            catch (Exception e) when (IsSdkUnavailable(e)) { return false; }
        }, cancellationToken).ConfigureAwait(false);
        await ProbeStatusAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Tells Everything a file was opened, so its own Run Count sort learns too.</summary>
    public void RecordRun(string path) => _ = RunSerializedAsync(() =>
    {
        try { return Native.Everything_IncRunCountFromFileNameW(path); }
        catch (Exception e) when (IsSdkUnavailable(e)) { return 0u; }
    }, CancellationToken.None);

    private static string PrefixSearch(
        IReadOnlyList<string> terms,
        FileSearchFilter filter,
        bool includeHidden,
        IReadOnlyList<string>? ignorePatterns)
    {
        var rest = FileSearchQuery.EverythingSearch(
            string.Join(' ', terms.Skip(1)),
            filter,
            excludeNoise: true,
            includeHidden: includeHidden,
            ignorePatterns: ignorePatterns);
        return $"startwith:\"{terms[0].Replace("\"", "")}\" {rest}".Trim();
    }

    private static IReadOnlyList<string>? FilterExplicitlyTargetedPatterns(
        IReadOnlyList<string>? ignorePatterns,
        IReadOnlyList<string> terms)
    {
        if (ignorePatterns is null || ignorePatterns.Count == 0) return null;
        List<string>? filtered = null;
        for (var i = 0; i < ignorePatterns.Count; i++)
        {
            var pattern = ignorePatterns[i];
            if (FileSearchQuery.QueryExplicitlyTargets(terms, pattern))
            {
                filtered ??= [.. ignorePatterns.Take(i)];
                continue;
            }
            filtered?.Add(pattern);
        }
        return filtered ?? ignorePatterns;
    }

    private static FileIndexStatus MapStatus(EverythingStatus status, long totalCount) => status switch
    {
        EverythingStatus.Ready => new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.Everything, totalCount, DateTimeOffset.UtcNow),
        EverythingStatus.Indexing => new FileIndexStatus(FileIndexState.Indexing, FileIndexEngineKind.Everything, totalCount, null, L.EverythingIndexing),
        EverythingStatus.NotRunning => FileIndexStatus.Unavailable(L.EverythingNotRunning, FileIndexEngineKind.Everything),
        _ => FileIndexStatus.Unavailable(L.EverythingFailed, FileIndexEngineKind.Everything),
    };

    private void UpdateStatus(FileIndexStatus next)
    {
        var previous = _status;
        if (previous == next) return;
        _status = next;
        StatusChanged?.Invoke(next);
    }

    private static async Task<T> RunSerializedAsync<T>(Func<T> action, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(action, token).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    private static bool IsSdkUnavailable(Exception e) =>
        e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    private static EverythingAnswer Query(string search, int max, bool newestFirst, CancellationToken token)
    {
        try
        {
            Native.Everything_Reset();
            Native.Everything_SetSearchW(search);
            Native.Everything_SetRequestFlags(RequestFullPath | RequestSize | RequestDateModified);
            Native.Everything_SetSort(newestFirst ? SortDateModifiedDescending : SortNameAscending);
            Native.Everything_SetMax((uint)max);
            if (!Native.Everything_QueryW(true))
            {
                var error = Native.Everything_GetLastError();
                return new EverythingAnswer(error == ErrorIpc ? EverythingStatus.NotRunning : EverythingStatus.Failed, []);
            }
            if (!Native.Everything_IsDBLoaded()) return new EverythingAnswer(EverythingStatus.Indexing, []);

            var total = (long)Native.Everything_GetTotResults();
            var count = Native.Everything_GetNumResults();
            var results = new List<FileSearchResult>((int)count);
            var buffer = new StringBuilder(1024);
            for (uint i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                buffer.Clear();
                var written = Native.Everything_GetResultFullPathNameW(i, buffer, (uint)buffer.Capacity);
                // Never pass a truncated path to a file action.
                while (written >= buffer.Capacity - 1 && buffer.Capacity < 32768)
                {
                    buffer.Clear();
                    buffer.EnsureCapacity(Math.Min(buffer.Capacity * 2, 32768));
                    written = Native.Everything_GetResultFullPathNameW(i, buffer, (uint)buffer.Capacity);
                }
                if (written >= buffer.Capacity - 1) continue;
                var path = buffer.ToString();
                if (path.Length == 0) continue;
                long? size = Native.Everything_GetResultSize(i, out var bytes) && bytes >= 0 ? bytes : null;
                DateTimeOffset? modified = Native.Everything_GetResultDateModified(i, out var fileTime) && fileTime > 0
                    ? DateTimeOffset.FromFileTime(fileTime) : null;
                results.Add(new FileSearchResult(path, Native.Everything_IsFolderResult(i), size, modified));
            }
            return new EverythingAnswer(EverythingStatus.Ready, results, total);
        }
        catch (Exception e) when (IsSdkUnavailable(e))
        {
            return new EverythingAnswer(EverythingStatus.Failed, []);
        }
    }

    /// <summary>The installed Everything.exe, for the Start Everything action.</summary>
    public static string? FindInstallation()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Everything", "Everything.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Everything", "Everything.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Everything", "Everything.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static class Native
    {
        private const string Dll = "Everything64.dll";

        static Native()
        {
            NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, (name, assembly, path) =>
            {
                if (name != Dll) return IntPtr.Zero;
                var file = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "EverythingARM64.dll" : Dll;
                return NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, file));
            });
        }

        [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern void Everything_SetSearchW(string search);
        [DllImport(Dll)] public static extern void Everything_SetRequestFlags(uint flags);
        [DllImport(Dll)] public static extern void Everything_SetSort(uint sort);
        [DllImport(Dll)] public static extern void Everything_SetMax(uint max);
        [DllImport(Dll)] public static extern bool Everything_QueryW(bool wait);
        [DllImport(Dll)] public static extern uint Everything_GetLastError();
        [DllImport(Dll)] public static extern bool Everything_IsDBLoaded();
        [DllImport(Dll)] public static extern uint Everything_GetNumResults();
        [DllImport(Dll)] public static extern uint Everything_GetTotResults();
        [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern uint Everything_GetResultFullPathNameW(uint index, StringBuilder buffer, uint size);
        [DllImport(Dll)] public static extern bool Everything_IsFolderResult(uint index);
        [DllImport(Dll)] public static extern bool Everything_GetResultSize(uint index, out long size);
        [DllImport(Dll)] public static extern bool Everything_GetResultDateModified(uint index, out long fileTime);
        [DllImport(Dll)] public static extern void Everything_Reset();
        [DllImport(Dll)] public static extern bool Everything_RebuildDB();
        [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern uint Everything_IncRunCountFromFileNameW(string path);
    }
}
