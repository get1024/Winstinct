using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Winstinct.Core.Files;
using Winstinct.Native;

namespace Winstinct.Services.FileIndexing;

internal enum UserSpaceIndexScope
{
    None,
    NonNtfsSupplement,
    FullUserSpace,
}

internal interface IUserSpaceBackend : IFileSearchProvider, IDisposable
{
    UserSpaceIndexScope ActiveScope { get; }
    bool HasActiveRoots { get; }
    void Configure(UserSpaceIndexScope scope, IReadOnlyList<string> indexedFolders, IReadOnlyList<string> ignorePatterns);
    void Stop();
}

/// <summary>
/// Zero-UAC out-of-the-box file indexer using parallel Win32 <c>FindFirstFileExW</c> traversal,
/// <see cref="CompactFileIndex"/> slab storage, <see cref="FileIndexSnapshotCodec"/> warm-start
/// persistence, live <see cref="FileSystemWatcher"/> tracking, and Windows Recent MRU seeding.
/// </summary>
public sealed class UserSpaceFileIndexer : IUserSpaceBackend
{
    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;
    private const uint FindFirstExLargeFetch = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    private const uint FileAttributeHidden = 0x00000002;
    private const uint FileAttributeSystem = 0x00000004;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint FileAttributeOffline = 0x00001000;
    private const uint FileAttributeRecallOnOpen = 0x00040000;

    private const uint IoReparseTagCloudBase = 0x9000001Au;
    private const uint IoReparseTagCloudMask = 0x0000F000u;

    private const int WatcherBufferBytes = 64 * 1024;
    private const int MaxWatchedRoots = 16;

    private static readonly HashSet<string> AlwaysSkippedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin",
        "System Volume Information",
        "WinSxS",
        "Config.Msi",
        "Recovery",
        "PerfLogs",
        "MSOCache",
        "WindowsApps",
        "WpSystem",
        "$WinREAgent",
        "$SysReset",
    };

    private static readonly HashSet<string> DefaultHomeTopLevelSkippedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData",
        "Application Data",
        "Local Settings",
        "NetHood",
        "PrintHood",
        "Recent",
        "SendTo",
        "Start Menu",
        "Templates",
        "Cookies",
        "My Documents",
        "Searches",
        ".nuget",
        ".cache",
        ".cargo",
        ".rustup",
        ".gradle",
        ".m2",
        ".npm",
        ".pnpm-store",
        ".yarn",
        ".vscode-server",
    };

    private static readonly HashSet<string> NonSystemDriveSkippedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows",
        "ProgramData",
        "Program Files",
        "Program Files (x86)",
        "SteamLibrary",
    };

    private sealed record CrawlRoot(
        string Path,
        int MaxDepth,
        int MaxEntries,
        bool IsUserHome,
        bool IsExplicit,
        bool IsNonSystemDriveRoot,
        bool IsNtfs);

    private readonly record struct CrawlWorkItem(string DirectoryPath, int ParentIndex, int Depth);

    private enum WatcherKind { Created, Changed, Deleted, Renamed, Overflow }

    private readonly record struct WatcherEvent(
        WatcherKind Kind,
        string FullPath,
        string? OldFullPath,
        CrawlRoot Root);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct WIN32_FIND_DATAW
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
        public uint dwReserved0;
        public uint dwReserved1;
        public fixed char cFileName[260];
        public fixed char cAlternateFileName[14];
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileExW(
        string lpFileName,
        int fInfoLevelId,
        out WIN32_FIND_DATAW lpFindFileData,
        int fSearchOp,
        IntPtr lpSearchFilter,
        uint dwAdditionalFlags);

    [DllImport("kernel32.dll", EntryPoint = "FindNextFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATAW lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr hFindFile);

    private readonly string? _snapshotPath;
    private readonly FileSearchEnvironment _environment;
    private readonly IReadOnlyList<string>? _explicitRootsOverride;
    private readonly bool _seedWindowsRecent;
    private readonly string? _recentFolderOverride;

    private sealed class IndexHolder(CompactFileIndex index)
    {
        // Initial reference count of 1 represents ownership by the active _indexHolder slot (or staging owner).
        private int _refCount = 1;

        public CompactFileIndex Index { get; } = index;

        public bool TryAcquire()
        {
            while (true)
            {
                var current = Volatile.Read(ref _refCount);
                if (current <= 0) return false;
                if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                {
                    return true;
                }
            }
        }

        public IndexLease AcquireLease()
        {
            if (!TryAcquire())
            {
                throw new ObjectDisposedException(nameof(CompactFileIndex));
            }
            return new IndexLease(this);
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref _refCount) == 0)
            {
                Index.Dispose();
            }
        }
    }

    private readonly struct IndexLease(IndexHolder holder) : IDisposable
    {
        public CompactFileIndex Index => holder.Index;
        public void Dispose() => holder.Release();
    }

    private readonly Lock _stateGate = new();
    private readonly Lock _indexSwapGate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly Timer _saveTimer;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<string, long> _recentMru = new(StringComparer.OrdinalIgnoreCase);

    private IndexHolder? _indexHolder = new(new CompactFileIndex());
    private bool _indexDisposed;
    private volatile FileIndexStatus _status = new(FileIndexState.Indexing, FileIndexEngineKind.UserSpace);
    private UserSpaceIndexScope _activeScope = UserSpaceIndexScope.None;
    private IReadOnlyList<string> _configuredFolders = [];
    private IReadOnlyList<string> _ignorePatterns = [];
    private HashSet<string> _ignoredDirNames = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<CrawlRoot> _activeRoots = [];

    private CancellationTokenSource? _lifecycleCts;
    private Channel<WatcherEvent>? _watcherChannel;
    private Task? _watcherConsumerTask;
    private Task _activeCrawlTask = Task.CompletedTask;
    private FileSystemWatcher? _recentWatcher;

    private bool _snapshotLoadedOnce;
    private volatile bool _dirty;
    private bool _disposed;

    public UserSpaceFileIndexer(
        string? snapshotPath,
        FileSearchEnvironment? environment = null)
        : this(snapshotPath, environment, explicitRootsOverride: null, seedWindowsRecent: true, recentFolderOverride: null)
    {
    }

    internal UserSpaceFileIndexer(
        string? snapshotPath,
        FileSearchEnvironment? environment,
        IReadOnlyList<string>? explicitRootsOverride,
        bool seedWindowsRecent = false,
        string? recentFolderOverride = null)
    {
        _snapshotPath = snapshotPath;
        _environment = environment ?? FileSearchEnvironmentFactory.CreateDefault();
        _explicitRootsOverride = explicitRootsOverride;
        _seedWindowsRecent = seedWindowsRecent;
        _recentFolderOverride = recentFolderOverride;
        _saveTimer = new Timer(OnSaveTimerTick, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public FileIndexStatus Status => _status;

    public event Action<FileIndexStatus>? StatusChanged;

    internal UserSpaceIndexScope ActiveScope
    {
        get { lock (_stateGate) return _activeScope; }
    }

    UserSpaceIndexScope IUserSpaceBackend.ActiveScope => ActiveScope;

    public bool HasActiveRoots
    {
        get { lock (_stateGate) return _activeRoots.Count > 0; }
    }

    /// <summary>Awaits the currently running crawl (primarily for deterministic tests and rebuild calls).</summary>
    internal Task WaitForCurrentCrawlAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        Task crawl;
        lock (_stateGate) crawl = _activeCrawlTask;
        return crawl.WaitAsync(timeout, cancellationToken);
    }

    /// <summary>Configures active scope, extra folders, and ignore patterns; starts or restarts crawling only if changed.</summary>
    internal void Configure(
        UserSpaceIndexScope scope,
        IReadOnlyList<string> indexedFolders,
        IReadOnlyList<string> ignorePatterns)
    {
        var foldersCopy = indexedFolders is null ? [] : indexedFolders.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        var ignoresCopy = ignorePatterns is null ? [] : ignorePatterns.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();

        if (scope == UserSpaceIndexScope.None)
        {
            Stop();
            return;
        }

        CancellationTokenSource? previousCts = null;
        Task? previousCrawl = null;
        Task? previousConsumer = null;
        CancellationTokenSource nextCts;
        IReadOnlyList<CrawlRoot> roots;

        lock (_stateGate)
        {
            if (_disposed) return;

            var sameConfig = _activeScope == scope
                && _configuredFolders.SequenceEqual(foldersCopy, StringComparer.OrdinalIgnoreCase)
                && _ignorePatterns.SequenceEqual(ignoresCopy, StringComparer.OrdinalIgnoreCase)
                && _lifecycleCts is not null;

            if (sameConfig) return;

            _activeScope = scope;
            _configuredFolders = foldersCopy;
            _ignorePatterns = ignoresCopy;
            _ignoredDirNames = BuildIgnoredDirNameSet(ignoresCopy);
            roots = ResolveCrawlRoots(scope, foldersCopy);
            _activeRoots = roots;

            previousCts = _lifecycleCts;
            previousCrawl = _activeCrawlTask;
            previousConsumer = _watcherConsumerTask;
            StopWatchersLocked();
            _watcherChannel?.Writer.TryComplete();

            if (roots.Count == 0)
            {
                _lifecycleCts = null;
                _watcherChannel = null;
                _watcherConsumerTask = null;
                _activeCrawlTask = Task.CompletedTask;
                TrySwapIndexHolder(new IndexHolder(new CompactFileIndex()));
                PublishStatus(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.UserSpace, 0, DateTimeOffset.UtcNow, VolumeCount: 0));
                RetireCts(previousCts, previousCrawl, previousConsumer);
                return;
            }

            nextCts = new CancellationTokenSource();
            _lifecycleCts = nextCts;
            var channel = Channel.CreateBounded<WatcherEvent>(new BoundedChannelOptions(4096)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });
            _watcherChannel = channel;
            _watcherConsumerTask = Task.Run(() => ConsumeWatcherEventsAsync(channel.Reader, nextCts.Token));
            _activeCrawlTask = Task.Run(() => RunInitialLoadAndCrawlAsync(scope, roots, nextCts.Token));
        }

        RetireCts(previousCts, previousCrawl, previousConsumer);
    }

    void IUserSpaceBackend.Configure(
        UserSpaceIndexScope scope,
        IReadOnlyList<string> indexedFolders,
        IReadOnlyList<string> ignorePatterns) => Configure(scope, indexedFolders, ignorePatterns);

    public void Stop()
    {
        CancellationTokenSource? ctsToCancel;
        Task? crawlToRetire;
        Task? consumerToRetire;
        lock (_stateGate)
        {
            if (_activeScope == UserSpaceIndexScope.None && _lifecycleCts is null) return;
            _activeScope = UserSpaceIndexScope.None;
            _activeRoots = [];
            ctsToCancel = _lifecycleCts;
            crawlToRetire = _activeCrawlTask;
            consumerToRetire = _watcherConsumerTask;
            _lifecycleCts = null;
            _watcherConsumerTask = null;
            StopWatchersLocked();
            _watcherChannel?.Writer.TryComplete();
            _watcherChannel = null;
        }

        RetireCts(ctsToCancel, crawlToRetire, consumerToRetire);
    }

    public Task<FileIndexSearchOutcome> SearchAsync(FileSearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryAcquireIndex(out var lease))
        {
            return Task.FromResult(new FileIndexSearchOutcome([], FileIndexStatus.Unavailable(engine: FileIndexEngineKind.UserSpace)));
        }

        using (lease)
        {
            var index = lease.Index;
            var results = index.Search(request, _environment, allowedUserHomePrefix: null, cancellationToken);
            var currentStatus = _status with
            {
                IndexedCount = index.LiveCount,
                VolumeCount = index.VolumeCount,
                LastUpdatedUtc = index.LastUpdatedUtc ?? _status.LastUpdatedUtc,
            };
            return Task.FromResult(new FileIndexSearchOutcome(results, currentStatus));
        }
    }

    public void RecordRun(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var now = DateTimeOffset.UtcNow;
        _recentMru[path] = now.UtcTicks;
        if (TryAcquireIndex(out var lease))
        {
            using (lease)
            {
                lease.Index.RecordRun(path, now);
            }
        }
    }

    public async Task RebuildAsync(CancellationToken cancellationToken = default)
    {
        UserSpaceIndexScope scope;
        IReadOnlyList<string> folders;
        IReadOnlyList<string> ignores;
        CancellationTokenSource? previousCts;
        Task? previousCrawl;
        Task? previousConsumer;
        CancellationTokenSource nextCts;
        IReadOnlyList<CrawlRoot> roots;
        Task crawlTask;

        lock (_stateGate)
        {
            if (_disposed) return;
            scope = _activeScope == UserSpaceIndexScope.None ? UserSpaceIndexScope.FullUserSpace : _activeScope;
            folders = _configuredFolders;
            ignores = _ignorePatterns;
            _activeScope = scope;
            _ignoredDirNames = BuildIgnoredDirNameSet(ignores);
            roots = ResolveCrawlRoots(scope, folders);
            _activeRoots = roots;

            previousCts = _lifecycleCts;
            previousCrawl = _activeCrawlTask;
            previousConsumer = _watcherConsumerTask;
            StopWatchersLocked();
            _watcherChannel?.Writer.TryComplete();

            if (roots.Count == 0)
            {
                _lifecycleCts = null;
                _watcherChannel = null;
                _watcherConsumerTask = null;
                _activeCrawlTask = Task.CompletedTask;
                RetireCts(previousCts, previousCrawl, previousConsumer);
                return;
            }

            nextCts = new CancellationTokenSource();
            _lifecycleCts = nextCts;
            var channel = Channel.CreateBounded<WatcherEvent>(new BoundedChannelOptions(4096)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });
            _watcherChannel = channel;
            var hasExistingEntries = GetCurrentIndexMetrics().LiveCount > 0;
            _watcherConsumerTask = Task.Run(() => ConsumeWatcherEventsAsync(channel.Reader, nextCts.Token));
            crawlTask = Task.Run(() => RunCrawlOnlyAsync(scope, roots, useWarmSwap: hasExistingEntries, nextCts.Token));
            _activeCrawlTask = crawlTask;
        }

        RetireCts(previousCts, previousCrawl, previousConsumer);

        await crawlTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        CancellationTokenSource? ctsToCancel;
        Task crawlToWait;
        Task? consumerToWait;
        UserSpaceIndexScope scopeAtDispose;
        lock (_stateGate)
        {
            if (_disposed) return;
            _disposed = true;
            scopeAtDispose = _activeScope;
            ctsToCancel = _lifecycleCts;
            crawlToWait = _activeCrawlTask;
            consumerToWait = _watcherConsumerTask;
            _lifecycleCts = null;
            _watcherConsumerTask = null;
            StopWatchersLocked();
            _watcherChannel?.Writer.TryComplete();
            _watcherChannel = null;
        }

        _saveTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        using (var timerDone = new ManualResetEvent(false))
        {
            if (_saveTimer.Dispose(timerDone))
            {
                timerDone.WaitOne(500);
            }
        }

        ctsToCancel?.Cancel();
        try
        {
            var waitTasks = consumerToWait is not null ? new[] { crawlToWait, consumerToWait } : new[] { crawlToWait };
            Task.WaitAll(waitTasks, TimeSpan.FromMilliseconds(500));
        }
        catch
        {
            // Expected on cancellation or timeout during shutdown.
        }
        RetireCts(ctsToCancel, crawlToWait, consumerToWait);

        if (_dirty && scopeAtDispose == UserSpaceIndexScope.FullUserSpace && !string.IsNullOrWhiteSpace(_snapshotPath))
        {
            if (TryAcquireIndex(out var saveLease))
            {
                using (saveLease)
                {
                    TrySaveSnapshotSync(saveLease.Index);
                }
            }
        }

        TrySwapIndexHolder(null);
        _saveGate.Dispose();
    }

    private bool TryAcquireIndex(out IndexLease lease)
    {
        while (true)
        {
            var holder = Volatile.Read(ref _indexHolder);
            if (holder is null)
            {
                lease = default;
                return false;
            }
            if (holder.TryAcquire())
            {
                lease = new IndexLease(holder);
                return true;
            }
        }
    }

    private bool TrySwapIndexHolder(IndexHolder? replacement)
    {
        IndexHolder? previous;
        lock (_indexSwapGate)
        {
            if (_indexDisposed && replacement is not null)
            {
                replacement.Release();
                return false;
            }
            if (replacement is null)
            {
                _indexDisposed = true;
            }
            previous = Interlocked.Exchange(ref _indexHolder, replacement);
        }
        previous?.Release();
        return true;
    }

    private (int LiveCount, int VolumeCount, DateTimeOffset? LastUpdatedUtc) GetCurrentIndexMetrics()
    {
        if (!TryAcquireIndex(out var lease)) return (0, 0, null);
        using (lease)
        {
            return (lease.Index.LiveCount, lease.Index.VolumeCount, lease.Index.LastUpdatedUtc);
        }
    }

    private static void RetireCts(CancellationTokenSource? cts, params Task?[] dependentTasks)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { return; }

        var active = dependentTasks.Where(t => t is not null && !t.IsCompleted).Cast<Task>().ToArray();
        if (active.Length == 0)
        {
            cts.Dispose();
            return;
        }

        _ = Task.WhenAll(active).ContinueWith(_ => cts.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    // ==================== Crawl & Warm Snapshot Lifecycle ====================

    private async Task RunInitialLoadAndCrawlAsync(
        UserSpaceIndexScope scope,
        IReadOnlyList<CrawlRoot> roots,
        CancellationToken ct)
    {
        var hasWarmSnapshot = false;

        if (!_snapshotLoadedOnce
            && scope == UserSpaceIndexScope.FullUserSpace
            && !string.IsNullOrWhiteSpace(_snapshotPath)
            && FileIndexSnapshotCodec.TryLoad(_snapshotPath, out var loaded)
            && loaded is not null
            && loaded.LiveCount > 0
            && SnapshotMatchesRoots(loaded, roots))
        {
            _snapshotLoadedOnce = true;
            ApplyRecordedMru(loaded);
            var loadedCount = loaded.LiveCount;
            var loadedUpdated = loaded.LastUpdatedUtc;
            var loadedVolumes = loaded.VolumeCount;
            if (!TrySwapIndexHolder(new IndexHolder(loaded))) return;
            hasWarmSnapshot = true;

            PublishStatus(new FileIndexStatus(
                FileIndexState.Indexing,
                FileIndexEngineKind.UserSpace,
                loadedCount,
                loadedUpdated,
                L.FileIndexingRefreshing,
                loadedVolumes));
        }
        else
        {
            _snapshotLoadedOnce = true;
        }

        // Seed Recent MRU early so empty-query Recent Files populates right away.
        if (_seedWindowsRecent && scope == UserSpaceIndexScope.FullUserSpace)
        {
            _ = Task.Run(() => SeedRecentMruAsync(ct), ct);
        }

        await RunCrawlOnlyAsync(scope, roots, useWarmSwap: hasWarmSnapshot, ct).ConfigureAwait(false);
    }

    private async Task RunCrawlOnlyAsync(
        UserSpaceIndexScope scope,
        IReadOnlyList<CrawlRoot> roots,
        bool useWarmSwap,
        CancellationToken ct)
    {
        IndexHolder? stagingHolder = null;
        var stagingOwnershipTransferred = false;
        IndexLease? coldCrawlLease = null;

        try
        {
            // Cold start crawls directly into the live index (pinned by coldCrawlLease) for immediate progressive hits;
            // warm start/rebuild crawls into an isolated staging index and swaps atomically to prevent result flicker.
            CompactFileIndex targetIndex;
            if (useWarmSwap)
            {
                var currentMetrics = GetCurrentIndexMetrics();
                targetIndex = new CompactFileIndex(initialEntryCapacity: Math.Max(4096, currentMetrics.LiveCount));
                ApplyRecordedMru(targetIndex);
                stagingHolder = new IndexHolder(targetIndex);
            }
            else
            {
                targetIndex = new CompactFileIndex(initialEntryCapacity: 16384, initialSlabBytes: 512 * 1024);
                ApplyRecordedMru(targetIndex);
                var liveHolder = new IndexHolder(targetIndex);
                coldCrawlLease = liveHolder.AcquireLease();
                if (!TrySwapIndexHolder(liveHolder)) return;
            }

            var startMetrics = GetCurrentIndexMetrics();
            PublishStatus(new FileIndexStatus(
                FileIndexState.Indexing,
                FileIndexEngineKind.UserSpace,
                startMetrics.LiveCount,
                startMetrics.LastUpdatedUtc,
                L.FileIndexingInProgress(startMetrics.LiveCount),
                roots.Count));

            // Attach live watchers before crawling finishes so changes during crawl aren't missed.
            StartWatchers(roots, scope);

            var lastProgressTick = Environment.TickCount64;

            foreach (var root in roots)
            {
                ct.ThrowIfCancellationRequested();
                if (!Directory.Exists(root.Path)) continue;

                var volIdx = targetIndex.SetVolume(new VolumeIndexCursor(root.Path, IsNtfs: root.IsNtfs));
                await CrawlRootParallelAsync(targetIndex, volIdx, root, () =>
                {
                    var now = Environment.TickCount64;
                    if (now - lastProgressTick >= 250)
                    {
                        lastProgressTick = now;
                        var liveCount = useWarmSwap ? Math.Max(GetCurrentIndexMetrics().LiveCount, targetIndex.LiveCount) : targetIndex.LiveCount;
                        PublishStatus(new FileIndexStatus(
                            FileIndexState.Indexing,
                            FileIndexEngineKind.UserSpace,
                            liveCount,
                            DateTimeOffset.UtcNow,
                            L.FileIndexingInProgress(liveCount),
                            roots.Count));
                    }
                }, ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();

            if (useWarmSwap && stagingHolder is not null)
            {
                ApplyRecordedMru(targetIndex);
                stagingOwnershipTransferred = true;
                if (!TrySwapIndexHolder(stagingHolder)) return;
            }

            var finalMetrics = GetCurrentIndexMetrics();
            PublishStatus(new FileIndexStatus(
                FileIndexState.Ready,
                FileIndexEngineKind.UserSpace,
                finalMetrics.LiveCount,
                DateTimeOffset.UtcNow,
                null,
                finalMetrics.VolumeCount));

            if (scope == UserSpaceIndexScope.FullUserSpace && !string.IsNullOrWhiteSpace(_snapshotPath))
            {
                ScheduleSnapshotSave(TimeSpan.FromSeconds(2));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || _disposed)
        {
            // Expected on scope switch, rebuild, or shutdown.
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            // Expected during shutdown teardown.
        }
        catch (Exception ex)
        {
            Log.Write($"UserSpaceFileIndexer crawl error: {ex.Message}");
            var metrics = GetCurrentIndexMetrics();
            PublishStatus(new FileIndexStatus(
                FileIndexState.Degraded,
                FileIndexEngineKind.UserSpace,
                metrics.LiveCount,
                metrics.LastUpdatedUtc,
                ex.Message,
                metrics.VolumeCount));
        }
        finally
        {
            coldCrawlLease?.Dispose();
            if (stagingHolder is not null && !stagingOwnershipTransferred)
            {
                stagingHolder.Release();
            }
        }
    }

    private async Task CrawlRootParallelAsync(
        CompactFileIndex targetIndex,
        byte volumeIndex,
        CrawlRoot root,
        Action onProgress,
        CancellationToken ct)
    {
        var queue = new ConcurrentQueue<CrawlWorkItem>();
        queue.Enqueue(new CrawlWorkItem(root.Path, ParentIndex: -1, Depth: 0));

        var pending = 1;
        var rootEntryCount = 0;
        using var available = new SemaphoreSlim(1);
        using var doneCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var workerCount = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
        var workers = new Task[workerCount];

        for (var w = 0; w < workerCount; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                while (true)
                {
                    try
                    {
                        await available.WaitAsync(doneCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (!queue.TryDequeue(out var item)) continue;
                    try
                    {
                        CrawlDirectorySync(
                            targetIndex,
                            volumeIndex,
                            root,
                            item,
                            queue,
                            available,
                            ref pending,
                            ref rootEntryCount,
                            onProgress,
                            doneCts.Token);
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref pending) == 0)
                        {
                            doneCts.Cancel();
                        }
                    }
                }
            }, CancellationToken.None);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    private unsafe void CrawlDirectorySync(
        CompactFileIndex targetIndex,
        byte volumeIndex,
        CrawlRoot root,
        CrawlWorkItem item,
        ConcurrentQueue<CrawlWorkItem> queue,
        SemaphoreSlim available,
        ref int pending,
        ref int rootEntryCount,
        Action onProgress,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        if (Volatile.Read(ref rootEntryCount) >= root.MaxEntries) return;

        var trimmedDir = item.DirectoryPath.TrimEnd('\\');
        var searchPattern = LazyFileMetadata.ToExtendedPath(trimmedDir + @"\*", forceExtended: true);

        var handle = FindFirstFileExW(
            searchPattern,
            FindExInfoBasic,
            out var findData,
            FindExSearchNameMatch,
            IntPtr.Zero,
            FindFirstExLargeFetch);

        if (handle == InvalidHandleValue) return;

        try
        {
            do
            {
                if (ct.IsCancellationRequested) return;

                var nameSpan = ReadFindFileName(in findData);
                if (nameSpan.IsEmpty || IsDotEntry(nameSpan)) continue;

                var attrs = findData.dwFileAttributes;
                var isFolder = (attrs & FileAttributeDirectory) != 0;

                if (isFolder && ShouldSkipDirectory(root, item.Depth, nameSpan))
                {
                    continue;
                }

                var currentTotal = Interlocked.Increment(ref rootEntryCount);
                if (currentTotal > root.MaxEntries)
                {
                    return;
                }

                var name = new string(nameSpan);
                var flags = BuildFlags(attrs, nameSpan);
                var fileTime = ((long)findData.ftLastWriteTimeHigh << 32) | findData.ftLastWriteTimeLow;
                var writeUtcTicks = LazyFileMetadata.FileTimeToUtcTicks(fileTime);

                var entryIndex = targetIndex.UpsertByParentIndex(
                    volumeIndex,
                    item.ParentIndex,
                    name,
                    flags,
                    frn: 0,
                    lastWriteUtcTicks: writeUtcTicks);

                if ((currentTotal & 2047) == 0)
                {
                    onProgress();
                }

                if (isFolder && item.Depth < root.MaxDepth && CanDescendDirectory(attrs, findData.dwReserved0))
                {
                    var childPath = trimmedDir + "\\" + name;
                    Interlocked.Increment(ref pending);
                    queue.Enqueue(new CrawlWorkItem(childPath, entryIndex, item.Depth + 1));
                    available.Release();
                }
            }
            while (FindNextFileW(handle, out findData));
        }
        finally
        {
            FindClose(handle);
        }
    }

    private static unsafe ReadOnlySpan<char> ReadFindFileName(in WIN32_FIND_DATAW data)
    {
        fixed (char* ptr = data.cFileName)
        {
            var span = new ReadOnlySpan<char>(ptr, 260);
            var nul = span.IndexOf('\0');
            return nul >= 0 ? span[..nul] : span;
        }
    }

    private static bool IsDotEntry(ReadOnlySpan<char> name) =>
        (name.Length == 1 && name[0] == '.') || (name.Length == 2 && name[0] == '.' && name[1] == '.');

    private static bool CanDescendDirectory(uint attrs, uint reparseTag)
    {
        if ((attrs & FileAttributeReparsePoint) == 0)
        {
            return (attrs & (FileAttributeOffline | FileAttributeRecallOnOpen)) == 0;
        }

        // Never follow symlinks or directory junctions (cycle-safe).
        // Allow synced OneDrive cloud placeholder folders ONLY when they will not trigger cloud recall on open.
        var isCloudPlaceholder = (reparseTag & ~IoReparseTagCloudMask) == IoReparseTagCloudBase;
        return isCloudPlaceholder && (attrs & (FileAttributeOffline | FileAttributeRecallOnOpen)) == 0;
    }

    private bool ShouldSkipDirectory(CrawlRoot root, int depth, ReadOnlySpan<char> dirName)
    {
        var nameStr = dirName.ToString();
        if (AlwaysSkippedDirs.Contains(nameStr)) return true;

        if (root.IsUserHome && depth == 0 && DefaultHomeTopLevelSkippedDirs.Contains(nameStr))
        {
            return true;
        }

        if (root.IsNonSystemDriveRoot && depth == 0 && NonSystemDriveSkippedDirs.Contains(nameStr))
        {
            return true;
        }

        if (_ignoredDirNames.Contains(nameStr))
        {
            return true;
        }

        return false;
    }

    private static FileEntryFlags BuildFlags(uint attrs, ReadOnlySpan<char> name)
    {
        var flags = FileEntryFlags.None;
        if ((attrs & FileAttributeDirectory) != 0) flags |= FileEntryFlags.Folder;
        if ((attrs & FileAttributeHidden) != 0 || (name.Length > 1 && name[0] == '.')) flags |= FileEntryFlags.Hidden;
        if ((attrs & FileAttributeSystem) != 0) flags |= FileEntryFlags.System;
        return flags;
    }

    // ==================== Root Resolution ====================

    private IReadOnlyList<CrawlRoot> ResolveCrawlRoots(UserSpaceIndexScope scope, IReadOnlyList<string> configuredFolders)
    {
        var result = new List<CrawlRoot>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(CrawlRoot candidate)
        {
            var normalized = NormalizeRootKey(candidate.Path);
            if (normalized.Length == 0 || !seen.Add(normalized)) return;
            result.Add(candidate with { Path = normalized });
        }

        if (scope == UserSpaceIndexScope.FullUserSpace && _explicitRootsOverride is not null)
        {
            foreach (var raw in _explicitRootsOverride)
            {
                if (string.IsNullOrWhiteSpace(raw) || !Directory.Exists(raw)) continue;
                TryAdd(new CrawlRoot(raw, MaxDepth: 24, MaxEntries: 400_000, IsUserHome: false, IsExplicit: true, IsNonSystemDriveRoot: false, IsNtfs: IsNtfsPath(raw)));
            }
            return result;
        }

        var systemDriveRoot = GetDriveRoot(_environment.Home)
            ?? GetDriveRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))
            ?? @"C:\";

        if (scope == UserSpaceIndexScope.NonNtfsSupplement)
        {
            foreach (var drive in SafeGetReadyDrives())
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                if (IsNtfsDrive(drive)) continue;
                TryAdd(new CrawlRoot(
                    drive.RootDirectory.FullName,
                    MaxDepth: 8,
                    MaxEntries: 100_000,
                    IsUserHome: false,
                    IsExplicit: false,
                    IsNonSystemDriveRoot: true,
                    IsNtfs: false));
            }

            foreach (var rawFolder in configuredFolders)
            {
                var expanded = ExpandFolderPath(rawFolder);
                if (expanded is null || !Directory.Exists(expanded)) continue;
                if (IsNtfsPath(expanded)) continue;
                if (IsAlreadyCoveredBy(expanded, result)) continue;
                TryAdd(new CrawlRoot(
                    expanded,
                    MaxDepth: 24,
                    MaxEntries: 400_000,
                    IsUserHome: false,
                    IsExplicit: true,
                    IsNonSystemDriveRoot: false,
                    IsNtfs: false));
            }

            return result;
        }

        // FullUserSpace mode: %USERPROFILE% + user-configured extra folders + non-system/non-NTFS drives.
        var homePath = _environment.Home;
        if (!string.IsNullOrWhiteSpace(homePath) && Directory.Exists(homePath))
        {
            TryAdd(new CrawlRoot(
                homePath,
                MaxDepth: 20,
                MaxEntries: 400_000,
                IsUserHome: true,
                IsExplicit: false,
                IsNonSystemDriveRoot: false,
                IsNtfs: IsNtfsPath(homePath)));
        }

        foreach (var rawFolder in configuredFolders)
        {
            var expanded = ExpandFolderPath(rawFolder);
            if (expanded is null || !Directory.Exists(expanded)) continue;
            // Allow explicitly configured folders even if inside a default-skipped home subdir (e.g. AppData).
            if (IsUnderHomeNonSkipped(expanded, homePath)) continue;
            TryAdd(new CrawlRoot(
                expanded,
                MaxDepth: 24,
                MaxEntries: 400_000,
                IsUserHome: false,
                IsExplicit: true,
                IsNonSystemDriveRoot: false,
                IsNtfs: IsNtfsPath(expanded)));
        }

        // Include non-system fixed data drives (fast bounded depth) and removable/non-NTFS volumes out of the box.
        foreach (var drive in SafeGetReadyDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
            var driveRoot = drive.RootDirectory.FullName;
            var isNtfs = IsNtfsDrive(drive);
            var isSystemDrive = string.Equals(driveRoot, systemDriveRoot, StringComparison.OrdinalIgnoreCase);

            if (isSystemDrive && isNtfs) continue;
            if (configuredFolders.Count > 0 && isNtfs && drive.DriveType == DriveType.Fixed)
            {
                // When the user explicitly curated IndexedFolders, still index non-NTFS/removable drives automatically.
                continue;
            }

            TryAdd(new CrawlRoot(
                driveRoot,
                MaxDepth: isNtfs ? 4 : 6,
                MaxEntries: isNtfs ? 75_000 : 50_000,
                IsUserHome: false,
                IsExplicit: false,
                IsNonSystemDriveRoot: true,
                IsNtfs: isNtfs));
        }

        return result;
    }

    private string? ExpandFolderPath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        if (FileSearchQuery.ExpandLocalPath(expanded, _environment.Home) is { } local)
        {
            return local;
        }
        try
        {
            return Path.GetFullPath(expanded);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsUnderHomeNonSkipped(string candidate, string homePath)
    {
        if (string.IsNullOrWhiteSpace(homePath)) return false;
        var homePrefix = homePath.TrimEnd('\\') + "\\";
        if (!candidate.StartsWith(homePrefix, StringComparison.OrdinalIgnoreCase)) return false;
        var remainder = candidate[homePrefix.Length..];
        var sep = remainder.IndexOf('\\');
        var firstSegment = sep >= 0 ? remainder[..sep] : remainder;
        return !DefaultHomeTopLevelSkippedDirs.Contains(firstSegment);
    }

    private static bool IsAlreadyCoveredBy(string candidate, List<CrawlRoot> existing)
    {
        foreach (var root in existing)
        {
            var prefix = root.Path.EndsWith('\\') ? root.Path : root.Path + "\\";
            if (string.Equals(candidate, root.Path, StringComparison.OrdinalIgnoreCase)
                || candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool SnapshotMatchesRoots(CompactFileIndex loaded, IReadOnlyList<CrawlRoot> roots)
    {
        var loadedVolumes = loaded.GetVolumes();
        if (loadedVolumes.Count == 0 || roots.Count == 0) return false;
        foreach (var root in roots)
        {
            if (loaded.TryGetVolumeIndex(root.Path, out _)) return true;
        }
        return false;
    }

    private static string NormalizeRootKey(string path)
    {
        var cleaned = path.Trim().Replace('/', '\\');
        if (cleaned.Length == 2 && char.IsAsciiLetter(cleaned[0]) && cleaned[1] == ':') return cleaned + "\\";
        if (cleaned.Length == 3 && char.IsAsciiLetter(cleaned[0]) && cleaned[1] == ':' && cleaned[2] == '\\') return cleaned;
        return cleaned.TrimEnd('\\');
    }

    private static string? GetDriveRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetPathRoot(path); }
        catch { return null; }
    }

    private static IReadOnlyList<DriveInfo> SafeGetReadyDrives()
    {
        var ready = new List<DriveInfo>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.IsReady) ready.Add(drive);
                }
                catch
                {
                    // Ignore locked/unmounted drives.
                }
            }
        }
        catch
        {
            // Ignore enumeration failure.
        }
        return ready;
    }

    private static bool IsNtfsDrive(DriveInfo drive)
    {
        try
        {
            return string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsNtfsPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var root = GetDriveRoot(path);
        if (string.IsNullOrEmpty(root)) return false;
        try
        {
            var info = new DriveInfo(root);
            return info.IsReady && string.Equals(info.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static HashSet<string> BuildIgnoredDirNameSet(IReadOnlyList<string> ignorePatterns)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in ignorePatterns)
        {
            var norm = raw.Trim().Replace('/', '\\').Trim('\\');
            if (norm.Length == 0 || norm.IndexOfAny(['\\', '*', '?']) >= 0) continue;
            set.Add(norm);
        }
        return set;
    }

    // ==================== Live FileSystemWatcher Tracking ====================

    private void StartWatchers(IReadOnlyList<CrawlRoot> roots, UserSpaceIndexScope scope)
    {
        lock (_stateGate)
        {
            if (_disposed || _watcherChannel is null) return;
            StopWatchersLocked();

            var writer = _watcherChannel.Writer;
            var attached = 0;

            foreach (var root in roots)
            {
                if (attached >= MaxWatchedRoots) break;
                if (!Directory.Exists(root.Path)) continue;

                try
                {
                    var capturedRoot = root;
                    var watcher = new FileSystemWatcher(root.Path)
                    {
                        IncludeSubdirectories = true,
                        InternalBufferSize = WatcherBufferBytes,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                    };

                    watcher.Created += (_, e) => writer.TryWrite(new WatcherEvent(WatcherKind.Created, e.FullPath, null, capturedRoot));
                    watcher.Changed += (_, e) => writer.TryWrite(new WatcherEvent(WatcherKind.Changed, e.FullPath, null, capturedRoot));
                    watcher.Deleted += (_, e) => writer.TryWrite(new WatcherEvent(WatcherKind.Deleted, e.FullPath, null, capturedRoot));
                    watcher.Renamed += (_, e) => writer.TryWrite(new WatcherEvent(WatcherKind.Renamed, e.FullPath, e.OldFullPath, capturedRoot));
                    watcher.Error += (_, _) => writer.TryWrite(new WatcherEvent(WatcherKind.Overflow, capturedRoot.Path, null, capturedRoot));

                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                    attached++;
                }
                catch (Exception ex)
                {
                    Log.Write($"UserSpaceFileIndexer watcher skipped for '{root.Path}': {ex.Message}");
                }
            }

            if (_seedWindowsRecent && scope == UserSpaceIndexScope.FullUserSpace)
            {
                var recentDir = _recentFolderOverride
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Recent");
                if (Directory.Exists(recentDir))
                {
                    try
                    {
                        var recentWatcher = new FileSystemWatcher(recentDir, "*.lnk")
                        {
                            IncludeSubdirectories = false,
                            InternalBufferSize = 16 * 1024,
                            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                        };
                        recentWatcher.Created += (_, e) => OnRecentShortcutTouched(e.FullPath);
                        recentWatcher.Changed += (_, e) => OnRecentShortcutTouched(e.FullPath);
                        recentWatcher.EnableRaisingEvents = true;
                        _recentWatcher = recentWatcher;
                    }
                    catch
                    {
                        // Optional MRU live watcher.
                    }
                }
            }
        }
    }

    private void StopWatchersLocked()
    {
        foreach (var watcher in _watchers)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            catch
            {
                // Ignore disposal races.
            }
        }
        _watchers.Clear();

        if (_recentWatcher is not null)
        {
            try
            {
                _recentWatcher.EnableRaisingEvents = false;
                _recentWatcher.Dispose();
            }
            catch
            {
                // Ignore disposal races.
            }
            _recentWatcher = null;
        }
    }

    private async Task ConsumeWatcherEventsAsync(ChannelReader<WatcherEvent> reader, CancellationToken ct)
    {
        var overflowRoots = new Dictionary<string, CrawlRoot>(StringComparer.OrdinalIgnoreCase);

        try
        {
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                var mutated = false;
                while (reader.TryRead(out var ev))
                {
                    ct.ThrowIfCancellationRequested();

                    if (ev.Kind == WatcherKind.Overflow)
                    {
                        overflowRoots[ev.Root.Path] = ev.Root;
                        continue;
                    }

                    if (ApplyWatcherEvent(ev))
                    {
                        mutated = true;
                    }
                }

                if (overflowRoots.Count > 0)
                {
                    var rootsToRescan = overflowRoots.Values.ToList();
                    overflowRoots.Clear();
                    foreach (var root in rootsToRescan)
                    {
                        await RescanRootInPlaceAsync(root, ct).ConfigureAwait(false);
                        mutated = true;
                    }
                }

                if (mutated)
                {
                    if (TryAcquireIndex(out var lease))
                    {
                        using (lease)
                        {
                            var idx = lease.Index;
                            if (idx.NeedsCompaction) idx.Compact();

                            if (_status.State == FileIndexState.Ready)
                            {
                                PublishStatus(_status with
                                {
                                    IndexedCount = idx.LiveCount,
                                    LastUpdatedUtc = idx.LastUpdatedUtc ?? DateTimeOffset.UtcNow,
                                    VolumeCount = idx.VolumeCount,
                                });
                            }
                        }
                    }

                    if (_activeScope == UserSpaceIndexScope.FullUserSpace && !string.IsNullOrWhiteSpace(_snapshotPath))
                    {
                        ScheduleSnapshotSave(TimeSpan.FromSeconds(15));
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private bool ApplyWatcherEvent(WatcherEvent ev)
    {
        if (!TryAcquireIndex(out var lease)) return false;
        using (lease)
        {
            var index = lease.Index;

            switch (ev.Kind)
            {
                case WatcherKind.Deleted:
                    return index.RemoveSubtreeByPath(ev.FullPath) > 0;

                case WatcherKind.Renamed:
                {
                    if (IsPathSkippedByWatcher(ev.Root, ev.FullPath))
                    {
                        return !string.IsNullOrWhiteSpace(ev.OldFullPath) && index.RemoveSubtreeByPath(ev.OldFullPath) > 0;
                    }

                    FileEntryFlags? updatedFlags = null;
                    long? writeTicks = null;
                    var isFolder = false;
                    if (LazyFileMetadata.TryGetAttributesAndWriteTime(ev.FullPath, out var attrs, out var ticks))
                    {
                        var leaf = Path.GetFileName(ev.FullPath.AsSpan());
                        updatedFlags = BuildFlags(attrs, leaf);
                        writeTicks = ticks;
                        isFolder = (attrs & FileAttributeDirectory) != 0;
                    }

                    if (!string.IsNullOrWhiteSpace(ev.OldFullPath)
                        && index.RenamePath(ev.OldFullPath, ev.FullPath, updatedFlags, writeTicks))
                    {
                        return true;
                    }

                    if (!string.IsNullOrWhiteSpace(ev.OldFullPath))
                    {
                        index.RemoveSubtreeByPath(ev.OldFullPath);
                    }

                    if (updatedFlags is { } flags)
                    {
                        var entryIdx = index.UpsertPath(ev.FullPath, flags, writeTicks ?? 0);
                        if (entryIdx >= 0 && isFolder)
                        {
                            CrawlNewSubtreeSync(index, ev.Root, ev.FullPath, entryIdx);
                        }
                        return entryIdx >= 0;
                    }
                    return false;
                }

                case WatcherKind.Created:
                case WatcherKind.Changed:
                {
                    if (IsPathSkippedByWatcher(ev.Root, ev.FullPath)) return false;
                    if (!LazyFileMetadata.TryGetAttributesAndWriteTime(ev.FullPath, out var attrs, out var writeTicks))
                    {
                        return false;
                    }

                    var leaf = Path.GetFileName(ev.FullPath.AsSpan());
                    if (leaf.IsEmpty) return false;
                    var flags = BuildFlags(attrs, leaf);
                    var entryIdx = index.UpsertPath(ev.FullPath, flags, writeTicks);
                    if (entryIdx >= 0 && ev.Kind == WatcherKind.Created && (attrs & FileAttributeDirectory) != 0 && (attrs & FileAttributeReparsePoint) == 0)
                    {
                        CrawlNewSubtreeSync(index, ev.Root, ev.FullPath, entryIdx);
                    }
                    return entryIdx >= 0;
                }

                default:
                    return false;
            }
        }
    }

    private void CrawlNewSubtreeSync(CompactFileIndex index, CrawlRoot root, string dirPath, int dirEntryIndex)
    {
        if (!index.TryGetVolumeIndex(root.Path, out var volIdx)) return;

        var queue = new Queue<CrawlWorkItem>();
        queue.Enqueue(new CrawlWorkItem(dirPath, dirEntryIndex, Depth: 1));
        var added = 0;
        const int maxSubtreeBudget = 10_000;

        while (queue.Count > 0 && added < maxSubtreeBudget)
        {
            var current = queue.Dequeue();
            var trimmed = current.DirectoryPath.TrimEnd('\\');
            var pattern = LazyFileMetadata.ToExtendedPath(trimmed + @"\*", forceExtended: true);
            var handle = FindFirstFileExW(pattern, FindExInfoBasic, out var data, FindExSearchNameMatch, IntPtr.Zero, FindFirstExLargeFetch);
            if (handle == InvalidHandleValue) continue;

            try
            {
                do
                {
                    var nameSpan = ReadFindFileName(in data);
                    if (nameSpan.IsEmpty || IsDotEntry(nameSpan)) continue;

                    var attrs = data.dwFileAttributes;
                    var isFolder = (attrs & FileAttributeDirectory) != 0;
                    if (isFolder && ShouldSkipDirectory(root, current.Depth, nameSpan)) continue;

                    var name = new string(nameSpan);
                    var flags = BuildFlags(attrs, nameSpan);
                    var ft = ((long)data.ftLastWriteTimeHigh << 32) | data.ftLastWriteTimeLow;
                    var ticks = LazyFileMetadata.FileTimeToUtcTicks(ft);

                    var idx = index.UpsertByParentIndex(volIdx, current.ParentIndex, name, flags, frn: 0, lastWriteUtcTicks: ticks);
                    added++;

                    if (isFolder && current.Depth < root.MaxDepth && CanDescendDirectory(attrs, data.dwReserved0))
                    {
                        queue.Enqueue(new CrawlWorkItem(trimmed + "\\" + name, idx, current.Depth + 1));
                    }
                }
                while (added < maxSubtreeBudget && FindNextFileW(handle, out data));
            }
            finally
            {
                FindClose(handle);
            }
        }
    }

    private async Task RescanRootInPlaceAsync(CrawlRoot root, CancellationToken ct)
    {
        if (!Directory.Exists(root.Path)) return;
        if (!TryAcquireIndex(out var lease)) return;
        using (lease)
        {
            var index = lease.Index;
            var volIdx = index.SetVolume(new VolumeIndexCursor(root.Path, IsNtfs: root.IsNtfs));
            index.ClearVolume(volIdx, deactivateVolume: false);
            await CrawlRootParallelAsync(index, volIdx, root, static () => { }, ct).ConfigureAwait(false);
            if (index.NeedsCompaction) index.Compact();
        }
    }

    private bool IsPathSkippedByWatcher(CrawlRoot root, string fullPath)
    {
        var prefix = root.Path.EndsWith('\\') ? root.Path : root.Path + "\\";
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        var rel = fullPath.AsSpan(prefix.Length);
        var pos = 0;
        var depth = 0;
        while (pos < rel.Length)
        {
            var sep = rel[pos..].IndexOf('\\');
            var seg = sep < 0 ? rel[pos..] : rel.Slice(pos, sep);
            if (!seg.IsEmpty)
            {
                var segStr = seg.ToString();
                if (AlwaysSkippedDirs.Contains(segStr)) return true;
                if (root.IsUserHome && depth == 0 && DefaultHomeTopLevelSkippedDirs.Contains(segStr)) return true;
                if (root.IsNonSystemDriveRoot && depth == 0 && NonSystemDriveSkippedDirs.Contains(segStr)) return true;
                if (_ignoredDirNames.Contains(segStr)) return true;
            }
            if (sep < 0) break;
            pos += sep + 1;
            depth++;
        }

        return false;
    }

    // ==================== Windows Recent MRU Seeding ====================

    private void SeedRecentMruAsync(CancellationToken ct)
    {
        var recentDir = _recentFolderOverride
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Recent");
        if (!Directory.Exists(recentDir)) return;

        var thread = new Thread(() =>
        {
            try
            {
                var links = new DirectoryInfo(recentDir)
                    .EnumerateFiles("*.lnk", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Take(60)
                    .ToList();

                foreach (var link in links)
                {
                    if (ct.IsCancellationRequested) return;
                    TryRecordRecentShortcut(link.FullName, link.LastWriteTimeUtc);
                }
            }
            catch
            {
                // Best-effort MRU seeding.
            }
        })
        {
            IsBackground = true,
            Name = "Winstinct recent MRU seed",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void OnRecentShortcutTouched(string lnkPath)
    {
        if (string.IsNullOrWhiteSpace(lnkPath)) return;
        var thread = new Thread(() =>
        {
            try
            {
                if (!File.Exists(lnkPath)) return;
                TryRecordRecentShortcut(lnkPath, File.GetLastWriteTimeUtc(lnkPath));
            }
            catch
            {
                // Ignore transient lock while Explorer writes .lnk.
            }
        })
        {
            IsBackground = true,
            Name = "Winstinct recent MRU update",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void TryRecordRecentShortcut(string lnkPath, DateTime lastWriteUtc)
    {
        var target = ResolveShortcutTarget(lnkPath);
        if (string.IsNullOrWhiteSpace(target) || target.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return;
        }
        if (!LazyFileMetadata.TryGetMetadata(target, out _, out _, out var isFolder) || isFolder)
        {
            return;
        }

        var stamp = new DateTimeOffset(DateTime.SpecifyKind(lastWriteUtc, DateTimeKind.Utc));
        _recentMru.AddOrUpdate(target, stamp.UtcTicks, (_, prev) => Math.Max(prev, stamp.UtcTicks));
        if (TryAcquireIndex(out var lease))
        {
            using (lease)
            {
                lease.Index.RecordRun(target, stamp);
            }
        }
    }

    private static string? ResolveShortcutTarget(string lnkPath)
    {
        object? itemObj = null;
        try
        {
            var iid = typeof(Shell.IShellItem2).GUID;
            Shell.SHCreateItemFromParsingName(lnkPath, IntPtr.Zero, ref iid, out itemObj);
            if (itemObj is Shell.IShellItem2 item2)
            {
                return Shell.StringProperty(item2, Shell.PKEY_Link_TargetParsingPath);
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (itemObj is not null) Marshal.ReleaseComObject(itemObj);
        }
    }

    private void ApplyRecordedMru(CompactFileIndex index)
    {
        foreach (var (path, ticks) in _recentMru)
        {
            if (ticks > 0)
            {
                index.RecordRun(path, new DateTimeOffset(ticks, TimeSpan.Zero));
            }
        }
    }

    // ==================== Debounced Snapshot Persistence ====================

    private void ScheduleSnapshotSave(TimeSpan delay)
    {
        _dirty = true;
        lock (_stateGate)
        {
            if (_disposed) return;
            _saveTimer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnSaveTimerTick(object? state)
    {
        if (_disposed || !_dirty) return;
        if (_activeScope != UserSpaceIndexScope.FullUserSpace || string.IsNullOrWhiteSpace(_snapshotPath)) return;
        try
        {
            if (!_saveGate.Wait(0)) return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            if (_disposed || !_dirty) return;
            _dirty = false;
            if (TryAcquireIndex(out var lease))
            {
                using (lease)
                {
                    TrySaveSnapshotSync(lease.Index);
                }
            }
        }
        finally
        {
            try { _saveGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    private void TrySaveSnapshotSync(CompactFileIndex index)
    {
        if (string.IsNullOrWhiteSpace(_snapshotPath) || index.LiveCount == 0) return;
        try
        {
            FileIndexSnapshotCodec.Save(_snapshotPath, index);
        }
        catch (Exception ex)
        {
            Log.Write($"UserSpaceFileIndexer snapshot save failed: {ex.Message}");
        }
    }

    private void PublishStatus(FileIndexStatus next)
    {
        var prev = _status;
        if (prev == next) return;
        _status = next;
        StatusChanged?.Invoke(next);
    }
}
