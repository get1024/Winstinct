using System.IO.Pipes;
using Winstinct.Core.Files;
using Winstinct.Core.Settings;
using Winstinct.Services.FileIndexing;

namespace Winstinct.Desktop.Tests.Services;

public sealed class HybridFileSearchProviderTests
{
    private static readonly FileSearchEnvironment TestEnv = new(@"C:\Users\Tester", [@"C:\Windows"], [@"C:\Program Files"]);

    private sealed class FakeProvider(FileIndexStatus status, IReadOnlyList<FileSearchResult>? results = null)
        : IFileSearchProvider
    {
        public FileIndexStatus Status { get; set; } = status;
        public IReadOnlyList<FileSearchResult> Results { get; set; } = results ?? [];
        public int SearchCalls { get; private set; }
        public int RebuildCalls { get; private set; }
        public List<string> Runs { get; } = [];
        public event Action<FileIndexStatus>? StatusChanged;

        public Task<FileIndexSearchOutcome> SearchAsync(FileSearchRequest request, CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            return Task.FromResult(new FileIndexSearchOutcome(Results, Status));
        }

        public void RecordRun(string path) => Runs.Add(path);

        public Task RebuildAsync(CancellationToken cancellationToken = default)
        {
            RebuildCalls++;
            StatusChanged?.Invoke(Status);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUserSpaceBackend(FileIndexStatus status, IReadOnlyList<FileSearchResult>? results = null)
        : IUserSpaceBackend
    {
        public UserSpaceIndexScope ActiveScope { get; private set; } = UserSpaceIndexScope.None;
        public bool HasActiveRoots { get; set; }
        public FileIndexStatus Status { get; set; } = status;
        public IReadOnlyList<FileSearchResult> Results { get; set; } = results ?? [];
        public int ConfigureCalls { get; private set; }
        public int SearchCalls { get; private set; }
        public bool Disposed { get; private set; }
        public event Action<FileIndexStatus>? StatusChanged;

        public void Configure(UserSpaceIndexScope scope, IReadOnlyList<string> indexedFolders, IReadOnlyList<string> ignorePatterns)
        {
            ConfigureCalls++;
            ActiveScope = scope;
            if (scope == UserSpaceIndexScope.FullUserSpace) HasActiveRoots = true;
            StatusChanged?.Invoke(Status);
        }

        public void Stop()
        {
            ActiveScope = UserSpaceIndexScope.None;
            HasActiveRoots = false;
        }

        public Task<FileIndexSearchOutcome> SearchAsync(FileSearchRequest request, CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            return Task.FromResult(new FileIndexSearchOutcome(Results, Status));
        }

        public void RecordRun(string path) { }
        public Task RebuildAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task AutoModePrefersNtfsServiceAndKeepsUserSpaceOutOfFullCrawl()
    {
        var ntfsHit = new FileSearchResult(@"C:\Users\Tester\notes.md", false, null, null);
        var ntfs = new FakeProvider(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.NtfsService, 500_000, IsServiceInstalled: true), [ntfsHit]);
        var everything = new FakeProvider(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.Everything, 500_000));
        var userSpace = new FakeUserSpaceBackend(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.UserSpace, 1_000))
        {
            HasActiveRoots = false,
        };

        using var hybrid = new HybridFileSearchProvider(
            ntfs, everything, userSpace,
            serviceProbe: () => new NtfsServiceProbe(true, true, false, null),
            probeNtfsStatusAsync: _ => Task.FromResult(ntfs.Status),
            probeEverythingStatusAsync: _ => Task.FromResult(everything.Status),
            new FileSearchSettings { Backend = FileSearchBackend.Auto },
            TestEnv);

        var ct = TestContext.Current.CancellationToken;
        var started = await hybrid.StartAsync(ct);
        Assert.Equal(FileIndexEngineKind.NtfsService, started.Engine);
        Assert.Equal(UserSpaceIndexScope.NonNtfsSupplement, userSpace.ActiveScope);

        var outcome = await hybrid.SearchAsync(new FileSearchRequest("notes"), ct);
        Assert.Equal(FileIndexEngineKind.NtfsService, outcome.Status.Engine);
        Assert.Single(outcome.Results, ntfsHit);
        Assert.Equal(0, everything.SearchCalls);
        Assert.Equal(0, userSpace.SearchCalls);
    }

    [Fact]
    public async Task AutoModeUsesRunningEverythingWithoutStartingUserSpace()
    {
        var evHit = new FileSearchResult(@"C:\Users\Tester\slides.pptx", false, 1024, null);
        var ntfs = new FakeProvider(FileIndexStatus.Unavailable(engine: FileIndexEngineKind.NtfsService));
        var everything = new FakeProvider(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.Everything, 200_000), [evHit]);
        var userSpace = new FakeUserSpaceBackend(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.UserSpace, 1_000));

        using var hybrid = new HybridFileSearchProvider(
            ntfs, everything, userSpace,
            serviceProbe: () => new NtfsServiceProbe(false, false, false, null),
            probeNtfsStatusAsync: _ => Task.FromResult(ntfs.Status),
            probeEverythingStatusAsync: _ => Task.FromResult(everything.Status),
            new FileSearchSettings { Backend = FileSearchBackend.Auto },
            TestEnv);

        var ct = TestContext.Current.CancellationToken;
        var started = await hybrid.StartAsync(ct);
        Assert.Equal(FileIndexEngineKind.Everything, started.Engine);
        Assert.Equal(UserSpaceIndexScope.None, userSpace.ActiveScope);
        Assert.Equal(0, userSpace.ConfigureCalls);

        var outcome = await hybrid.SearchAsync(new FileSearchRequest("slides"), ct);
        Assert.Equal(FileIndexEngineKind.Everything, outcome.Status.Engine);
        Assert.Single(outcome.Results, evHit);
        Assert.Equal(UserSpaceIndexScope.None, userSpace.ActiveScope);
    }

    [Fact]
    public async Task AutoModeFallsBackLazilyToBuiltInUserSpaceWhenNtfsAndEverythingUnavailable()
    {
        var userHit = new FileSearchResult(@"C:\Users\Tester\budget.xlsx", false, null, null);
        var ntfs = new FakeProvider(FileIndexStatus.Unavailable(engine: FileIndexEngineKind.NtfsService));
        var everything = new FakeProvider(FileIndexStatus.Unavailable(engine: FileIndexEngineKind.Everything));
        var userSpace = new FakeUserSpaceBackend(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.UserSpace, 4200), [userHit]);

        using var hybrid = new HybridFileSearchProvider(
            ntfs, everything, userSpace,
            serviceProbe: () => new NtfsServiceProbe(false, false, false, null),
            probeNtfsStatusAsync: _ => Task.FromResult(ntfs.Status),
            probeEverythingStatusAsync: _ => Task.FromResult(everything.Status),
            new FileSearchSettings { Backend = FileSearchBackend.Auto },
            TestEnv);

        var outcome = await hybrid.SearchAsync(new FileSearchRequest("budget"), TestContext.Current.CancellationToken);
        Assert.Equal(FileIndexEngineKind.UserSpace, outcome.Status.Engine);
        Assert.Equal(UserSpaceIndexScope.FullUserSpace, userSpace.ActiveScope);
        Assert.Single(outcome.Results, userHit);
    }

    [Fact]
    public async Task NativeModeNeverQueriesExternalEverything()
    {
        var userHit = new FileSearchResult(@"C:\Users\Tester\plan.md", false, null, null);
        var ntfs = new FakeProvider(FileIndexStatus.Unavailable(engine: FileIndexEngineKind.NtfsService));
        var everything = new FakeProvider(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.Everything, 999_999));
        var userSpace = new FakeUserSpaceBackend(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.UserSpace, 1200), [userHit]);

        using var hybrid = new HybridFileSearchProvider(
            ntfs, everything, userSpace,
            serviceProbe: () => new NtfsServiceProbe(false, false, false, null),
            probeNtfsStatusAsync: _ => Task.FromResult(ntfs.Status),
            probeEverythingStatusAsync: _ => Task.FromResult(everything.Status),
            new FileSearchSettings { Backend = FileSearchBackend.Native },
            TestEnv);

        var ct = TestContext.Current.CancellationToken;
        await hybrid.StartAsync(ct);
        var outcome = await hybrid.SearchAsync(new FileSearchRequest("plan"), ct);

        Assert.Equal(FileIndexEngineKind.UserSpace, outcome.Status.Engine);
        Assert.Equal(0, everything.SearchCalls);
        Assert.Single(outcome.Results, userHit);
    }

    [Fact]
    public async Task EverythingModeNeverQueriesNtfsOrStartsUserSpace()
    {
        var ntfs = new FakeProvider(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.NtfsService, 500_000));
        var everything = new FakeProvider(FileIndexStatus.Unavailable("not running", FileIndexEngineKind.Everything));
        var userSpace = new FakeUserSpaceBackend(new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.UserSpace, 100));

        using var hybrid = new HybridFileSearchProvider(
            ntfs, everything, userSpace,
            serviceProbe: () => new NtfsServiceProbe(true, true, false, null),
            probeNtfsStatusAsync: _ => Task.FromResult(ntfs.Status),
            probeEverythingStatusAsync: _ => Task.FromResult(everything.Status),
            new FileSearchSettings { Backend = FileSearchBackend.Everything },
            TestEnv);

        var ct = TestContext.Current.CancellationToken;
        await hybrid.StartAsync(ct);
        var outcome = await hybrid.SearchAsync(new FileSearchRequest("notes"), ct);

        Assert.Equal(FileIndexState.Unavailable, outcome.Status.State);
        Assert.Equal(FileIndexEngineKind.Everything, outcome.Status.Engine);
        Assert.Equal(0, ntfs.SearchCalls);
        Assert.Equal(UserSpaceIndexScope.None, userSpace.ActiveScope);
    }

    [Fact]
    public async Task NtfsServiceMergesNonNtfsUserSpaceSupplementWithoutDuplicates()
    {
        var shared = new FileSearchResult(@"E:\Photos\vacation.jpg", false, null, null);
        var ntfsOnly = new FileSearchResult(@"C:\Users\Tester\vacation-plan.md", false, null, null);
        var usbOnly = new FileSearchResult(@"F:\vacation-video.mp4", false, null, null);

        var ntfs = new FakeProvider(
            new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.NtfsService, 100_000, VolumeCount: 2, IsServiceInstalled: true),
            [ntfsOnly, shared]);
        var everything = new FakeProvider(FileIndexStatus.Unavailable(engine: FileIndexEngineKind.Everything));
        var userSpace = new FakeUserSpaceBackend(
            new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.UserSpace, 500, VolumeCount: 1),
            [shared, usbOnly])
        {
            HasActiveRoots = true,
        };

        using var hybrid = new HybridFileSearchProvider(
            ntfs, everything, userSpace,
            serviceProbe: () => new NtfsServiceProbe(true, true, false, null),
            probeNtfsStatusAsync: _ => Task.FromResult(ntfs.Status),
            probeEverythingStatusAsync: _ => Task.FromResult(everything.Status),
            new FileSearchSettings { Backend = FileSearchBackend.Auto },
            TestEnv);

        var outcome = await hybrid.SearchAsync(new FileSearchRequest("vacation", Limit: 10), TestContext.Current.CancellationToken);
        Assert.Equal(FileIndexEngineKind.NtfsService, outcome.Status.Engine);
        Assert.Equal(100_500, outcome.Status.IndexedCount);
        Assert.Equal(3, outcome.Results.Count);
        Assert.Equal(3, outcome.Results.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task NtfsPipeClientRoundTripsSearchAndStatusOverNamedPipe()
    {
        var pipeName = $"Winstinct.TestPipe.{Guid.NewGuid():N}";
        var expectedResult = new FileSearchResult(@"C:\Users\Tester\contract.pdf", false, null, null);
        var serverStatus = new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.NtfsService, 123_456, DateTimeOffset.UtcNow, VolumeCount: 2, IsServiceInstalled: true);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            // Handle two sequential connections: Status then Search.
            for (var i = 0; i < 2; i++)
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(cts.Token);
                var req = await IndexPipeProtocol.ReadRequestAsync(server, cts.Token);
                var resp = req?.Command == IndexPipeCommands.Search
                    ? IndexPipeResponse.Success(serverStatus, [expectedResult])
                    : IndexPipeResponse.Success(serverStatus);
                await IndexPipeProtocol.WriteResponseAsync(server, resp, cts.Token);
            }
        }, cts.Token);

        var client = new NtfsPipeClient(
            pipeName,
            TestEnv,
            serviceProbe: () => new NtfsServiceProbe(true, true, false, null),
            connectTimeoutMs: 1500,
            ioTimeoutMs: 2000);

        var status = await client.QueryStatusAsync(cts.Token);
        Assert.Equal(FileIndexState.Ready, status.State);
        Assert.Equal(123_456, status.IndexedCount);

        var search = await client.SearchAsync(new FileSearchRequest("contract"), cts.Token);
        Assert.Equal(FileIndexState.Ready, search.Status.State);
        var hit = Assert.Single(search.Results);
        Assert.Equal(expectedResult.Path, hit.Path);

        await serverTask;
    }
}
