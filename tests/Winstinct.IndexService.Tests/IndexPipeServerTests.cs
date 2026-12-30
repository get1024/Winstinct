using System.IO.Pipes;
using Winstinct.Core.Files;
using Winstinct.IndexService.Ipc;
using Winstinct.IndexService.Native;

namespace Winstinct.IndexService.Tests;

public sealed class IndexPipeServerTests
{
    [Fact]
    public async Task NamedPipeServerRoundTripsCommandsAndEnforcesMultiUserPrivacyAgainstSpoofing()
    {
        var ct = TestContext.Current.CancellationToken;
        using var index = BuildMultiUserTestIndex();
        var handler = new InMemoryTestHandler(index);
        var logger = new ServiceLogger(writeConsole: false, logFilePath: null);
        var pipeName = $"Winstinct.FileIndex.Test.{Guid.NewGuid():N}";

        // Server identifies connected client as Alice regardless of what UserHomePath the client spoofs.
        var aliceIdentity = new FixedIdentityResolver(new ClientPrivacyScope(
            ClientSid: "S-1-5-21-1001",
            AllowedUserHomePrefix: @"C:\Users\Alice",
            VerifiedHomeForScoring: @"C:\Users\Alice",
            IsUnrestrictedSystem: false));

        await using var server = new IndexPipeServer(pipeName, handler, logger, aliceIdentity);
        server.Start();

        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(3000, ct);

        // 1. Ping & Status over persistent connection
        await IndexPipeProtocol.WriteRequestAsync(client, new IndexPipeRequest(IndexPipeCommands.Ping), ct);
        var pingResp = await IndexPipeProtocol.ReadResponseAsync(client, ct);
        Assert.NotNull(pingResp);
        Assert.True(pingResp.Ok);
        Assert.Equal(FileIndexState.Ready, pingResp.Status?.State);
        Assert.Equal(FileIndexEngineKind.NtfsService, pingResp.Status?.Engine);
        Assert.Equal(index.LiveCount, pingResp.Status?.IndexedCount);

        // 2. Spoofed search: client claims UserHomePath = Bob, searching for "tax-return".
        // Server MUST enforce Alice's verified profile and hide C:\Users\Bob\...
        var spoofedSearch = new IndexPipeRequest(
            IndexPipeCommands.Search,
            Search: new FileSearchRequest("tax-return", FileSearchFilter.All, Limit: 20),
            UserHomePath: @"C:\Users\Bob");
        await IndexPipeProtocol.WriteRequestAsync(client, spoofedSearch, ct);
        var searchResp = await IndexPipeProtocol.ReadResponseAsync(client, ct);
        Assert.NotNull(searchResp);
        Assert.True(searchResp.Ok);
        Assert.NotNull(searchResp.Results);

        var paths = searchResp.Results.Select(r => r.Path).ToList();
        Assert.Contains(@"C:\Users\Alice\Documents\tax-return.pdf", paths);
        Assert.Contains(@"C:\Users\Public\Documents\tax-return.pdf", paths);
        Assert.Contains(@"D:\Shared\tax-return.pdf", paths);
        Assert.DoesNotContain(@"C:\Users\Bob\Documents\tax-return.pdf", paths);

        // 3. RecordRun targeting Bob's private profile is denied; Alice's profile succeeds.
        await IndexPipeProtocol.WriteRequestAsync(
            client,
            new IndexPipeRequest(IndexPipeCommands.RecordRun, RunPath: @"C:\Users\Bob\Documents\tax-return.pdf"),
            ct);
        var deniedRun = await IndexPipeProtocol.ReadResponseAsync(client, ct);
        Assert.NotNull(deniedRun);
        Assert.False(deniedRun.Ok);
        Assert.Equal(0, index.GetRunCount(@"C:\Users\Bob\Documents\tax-return.pdf"));

        await IndexPipeProtocol.WriteRequestAsync(
            client,
            new IndexPipeRequest(IndexPipeCommands.RecordRun, RunPath: @"C:\Users\Alice\Documents\tax-return.pdf"),
            ct);
        var allowedRun = await IndexPipeProtocol.ReadResponseAsync(client, ct);
        Assert.NotNull(allowedRun);
        Assert.True(allowedRun.Ok);
        Assert.Equal(1, index.GetRunCount(@"C:\Users\Alice\Documents\tax-return.pdf"));

        // 4. Rebuild command invokes backend cleanly.
        await IndexPipeProtocol.WriteRequestAsync(client, new IndexPipeRequest(IndexPipeCommands.Rebuild), ct);
        var rebuildResp = await IndexPipeProtocol.ReadResponseAsync(client, ct);
        Assert.NotNull(rebuildResp);
        Assert.True(rebuildResp.Ok);
        Assert.Equal(1, handler.RebuildCount);

        // 5. Unsupported protocol version and unknown command return clean failures without dropping connection.
        await IndexPipeProtocol.WriteRequestAsync(client, new IndexPipeRequest(IndexPipeCommands.Ping, Version: 99), ct);
        var badVer = await IndexPipeProtocol.ReadResponseAsync(client, ct);
        Assert.NotNull(badVer);
        Assert.False(badVer.Ok);

        await IndexPipeProtocol.WriteRequestAsync(client, new IndexPipeRequest("unknown_op"), ct);
        var badCmd = await IndexPipeProtocol.ReadResponseAsync(client, ct);
        Assert.NotNull(badCmd);
        Assert.False(badCmd.Ok);
    }

    [Fact]
    public async Task HandlesConcurrentClientsWithRealWin32ImpersonationAndProfileLookup()
    {
        var ct = TestContext.Current.CancellationToken;
        using var index = BuildMultiUserTestIndex();
        var currentProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(currentProfile))
        {
            index.UpsertPath(Path.Combine(currentProfile, "Documents", "winstinct-live-impersonation.txt"), FileEntryFlags.None);
        }

        var handler = new InMemoryTestHandler(index);
        var logger = new ServiceLogger(writeConsole: false, logFilePath: null);
        var pipeName = $"Winstinct.FileIndex.RealImp.{Guid.NewGuid():N}";

        var observedScopes = new System.Collections.Concurrent.ConcurrentBag<ClientPrivacyScope>();
        var realResolver = new ObservingWin32Resolver(observedScopes);

        await using var server = new IndexPipeServer(pipeName, handler, logger, realResolver);
        server.Start();

        // Spawn 8 concurrent clients against the real DACL-hardened named pipe server.
        var tasks = Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(5000, ct);
            await IndexPipeProtocol.WriteRequestAsync(
                client,
                new IndexPipeRequest(
                    IndexPipeCommands.Search,
                    Search: new FileSearchRequest("tax-return", FileSearchFilter.All, Limit: 10),
                    UserHomePath: @"C:\Users\Bob"),
                ct);
            var resp = await IndexPipeProtocol.ReadResponseAsync(client, ct);
            Assert.NotNull(resp);
            Assert.True(resp.Ok);
            Assert.NotNull(resp.Results);
            // Current logged-in user (not Bob) must never see Bob's profile.
            Assert.DoesNotContain(resp.Results, r => r.Path.Contains(@"\Users\Bob\", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(resp.Results, r => r.Path.Equals(@"D:\Shared\tax-return.pdf", StringComparison.OrdinalIgnoreCase));
        });

        await Task.WhenAll(tasks);

        Assert.Equal(8, observedScopes.Count);
        Assert.All(observedScopes, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.ClientSid));
            Assert.False(string.IsNullOrWhiteSpace(s.AllowedUserHomePrefix));
        });
    }

    [Fact]
    public void ClientIdentityResolverFailsClosedForUnknownNonSystemSidsAndAllowsLocalSystem()
    {
        var unknownScope = Win32ClientIdentityResolver.ResolveScopeForSid(
            "S-1-5-21-999999-1005",
            (string _, out string? path) => { path = null; return false; });
        Assert.False(unknownScope.IsUnrestrictedSystem);
        Assert.Equal(Win32ClientIdentityResolver.FailClosedSentinelProfile, unknownScope.AllowedUserHomePrefix);
        Assert.False(FileSearchQuery.IsAllowedForUser(@"C:\Users\Alice\secret.txt", unknownScope.AllowedUserHomePrefix));
        Assert.False(FileSearchQuery.IsAllowedForUser(@"C:\Users\Bob\secret.txt", unknownScope.AllowedUserHomePrefix));
        Assert.True(FileSearchQuery.IsAllowedForUser(@"D:\Shared\public.txt", unknownScope.AllowedUserHomePrefix));

        var systemScope = Win32ClientIdentityResolver.ResolveScopeForSid(
            "S-1-5-18",
            (string _, out string? path) => { path = null; return false; });
        Assert.True(systemScope.IsUnrestrictedSystem);
        Assert.Null(systemScope.AllowedUserHomePrefix);

        var knownScope = Win32ClientIdentityResolver.ResolveScopeForSid(
            "S-1-5-21-1234-1001",
            (string _, out string? path) => { path = @"C:\Users\Alice\"; return true; });
        Assert.Equal(@"C:\Users\Alice", knownScope.AllowedUserHomePrefix);
        Assert.Equal(@"C:\Users\Alice", knownScope.VerifiedHomeForScoring);
    }

    [Fact]
    public void PipeSddlGrantsSystemAndAdminsFullControlAndAuthenticatedUsersReadWriteWithoutCreateInstance()
    {
        var systemSddl = Win32PipeSecurity.BuildPipeSddl("S-1-5-18");
        Assert.Equal($"D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;{Win32PipeSecurity.AuthenticatedUserPipeAccessMask};;;AU)", systemSddl);
        // Ensure FILE_CREATE_PIPE_INSTANCE (0x4) is NOT granted to Authenticated Users.
        var auMask = Convert.ToUInt32(Win32PipeSecurity.AuthenticatedUserPipeAccessMask, 16);
        Assert.Equal(0u, auMask & 0x00000004u);

        var userSddl = Win32PipeSecurity.BuildPipeSddl("S-1-5-21-111-222-333-1001");
        Assert.Contains("(A;;GA;;;S-1-5-21-111-222-333-1001)", userSddl);
    }

    [Fact]
    public async Task NtfsIndexEngineLoadsWarmSnapshotImmediatelyAndServesQueriesOverPipe()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempDir = Path.Combine(Path.GetTempPath(), $"winstinct-engine-test-{Guid.NewGuid():N}");
        var snapPath = Path.Combine(tempDir, "ntfs-index.bin");
        Directory.CreateDirectory(tempDir);

        try
        {
            using (var seed = new CompactFileIndex())
            {
                seed.SetVolume(new VolumeIndexCursor(@"Z:\", VolumeSerial: 0x55AA55AA, UsnJournalId: 777, NextUsn: 500, IsNtfs: true, RootFrn: 5));
                seed.UpsertPath(@"Z:\Docs\warm-startup-guide.md", FileEntryFlags.None);
                FileIndexSnapshotCodec.Save(snapPath, seed);
            }

            var logger = new ServiceLogger(writeConsole: false, logFilePath: null);
            await using var engine = new Winstinct.IndexService.Ntfs.NtfsIndexEngine(
                snapPath,
                logger,
                volumeEnumerator: _ => []);

            var pipeName = $"Winstinct.FileIndex.Warm.{Guid.NewGuid():N}";
            await using var server = new IndexPipeServer(pipeName, engine, logger);

            engine.Start();
            server.Start();

            // Even while background volume discovery runs (or degrades without admin), cached warm entries are searchable immediately.
            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(3000, ct);
            await IndexPipeProtocol.WriteRequestAsync(
                client,
                new IndexPipeRequest(
                    IndexPipeCommands.Search,
                    Search: new FileSearchRequest("warm-startup-guide", FileSearchFilter.Documents, Limit: 5)),
                ct);

            var resp = await IndexPipeProtocol.ReadResponseAsync(client, ct);
            Assert.NotNull(resp);
            Assert.True(resp.Ok);
            Assert.Equal(FileIndexEngineKind.NtfsService, resp.Status?.Engine);
            Assert.True(resp.Status?.IsServiceInstalled);
            Assert.NotNull(resp.Results);
            Assert.Contains(resp.Results, r => r.Path.Equals(@"Z:\Docs\warm-startup-guide.md", StringComparison.OrdinalIgnoreCase));

            await server.StopAsync(TimeSpan.FromSeconds(3));
            await engine.StopAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch { }
        }
    }

    [Fact]
    public async Task NtfsIndexEngineSerializesConcurrentRebuildsAndCleanlyAwaitsShutdownBeforeDispose()
    {
        var ct = TestContext.Current.CancellationToken;
        var logger = new ServiceLogger(writeConsole: false, logFilePath: null);
        var activeSyncs = 0;
        var maxConcurrentSyncs = 0;
        var totalSyncCalls = 0;

        List<Winstinct.IndexService.Ntfs.NtfsVolumeInfo> DelayedEnumerator(ServiceLogger _)
        {
            var current = Interlocked.Increment(ref activeSyncs);
            Interlocked.Increment(ref totalSyncCalls);
            int observed;
            while (current > (observed = Volatile.Read(ref maxConcurrentSyncs)))
            {
                Interlocked.CompareExchange(ref maxConcurrentSyncs, current, observed);
            }

            try
            {
                Thread.Sleep(25);
                return [];
            }
            finally
            {
                Interlocked.Decrement(ref activeSyncs);
            }
        }

        for (var round = 0; round < 5; round++)
        {
            var engine = new Winstinct.IndexService.Ntfs.NtfsIndexEngine(
                snapshotPath: string.Empty,
                logger,
                volumeEnumerator: DelayedEnumerator);

            engine.Start();

            // Hammer RequestRebuild() concurrently while initial sync is still active, then immediately stop & dispose.
            var rebuildCallers = Enumerable.Range(0, 6)
                .Select(_ => Task.Run(() => engine.RequestRebuild(), ct))
                .ToArray();
            await Task.WhenAll(rebuildCallers);

            // Allow rebuild to start/queue against _syncGate, then verify StopAsync + DisposeAsync unwind cleanly.
            await Task.Delay(10, ct);
            await engine.StopAsync(TimeSpan.FromSeconds(5));
            await engine.DisposeAsync();

            // Post-dispose calls must remain harmless no-ops.
            engine.RequestRebuild();
            engine.Start();
            await engine.DisposeAsync();
        }

        Assert.True(totalSyncCalls >= 5);
        Assert.Equal(1, maxConcurrentSyncs);
        Assert.Equal(0, Volatile.Read(ref activeSyncs));
    }

    private static CompactFileIndex BuildMultiUserTestIndex()
    {
        var index = new CompactFileIndex();
        index.SetVolume(new VolumeIndexCursor(@"C:\"));
        index.SetVolume(new VolumeIndexCursor(@"D:\"));
        index.UpsertPath(@"C:\Users\Alice\Documents\tax-return.pdf", FileEntryFlags.None);
        index.UpsertPath(@"C:\Users\Bob\Documents\tax-return.pdf", FileEntryFlags.None);
        index.UpsertPath(@"C:\Users\Public\Documents\tax-return.pdf", FileEntryFlags.None);
        index.UpsertPath(@"D:\Shared\tax-return.pdf", FileEntryFlags.None);
        return index;
    }

    private sealed class InMemoryTestHandler(CompactFileIndex index) : IIndexRequestHandler
    {
        public int RebuildCount { get; private set; }

        public FileIndexStatus GetStatus() => new(
            FileIndexState.Ready,
            FileIndexEngineKind.NtfsService,
            IndexedCount: index.LiveCount,
            LastUpdatedUtc: index.LastUpdatedUtc,
            Message: "Ready (test)",
            VolumeCount: index.VolumeCount,
            IsServiceInstalled: true);

        public List<FileSearchResult> Search(
            FileSearchRequest request,
            FileSearchEnvironment environment,
            string? allowedUserHomePrefix,
            CancellationToken cancellationToken) =>
            index.Search(request, environment, allowedUserHomePrefix, cancellationToken);

        public void RequestRebuild() => RebuildCount++;
        public void RecordRun(string path) => index.RecordRun(path);
    }

    private sealed class FixedIdentityResolver(ClientPrivacyScope scope) : IClientIdentityResolver
    {
        public ClientPrivacyScope ResolveClientScope(NamedPipeServerStream pipeServer) => scope;
    }

    private sealed class ObservingWin32Resolver(System.Collections.Concurrent.ConcurrentBag<ClientPrivacyScope> sink) : IClientIdentityResolver
    {
        private readonly Win32ClientIdentityResolver _inner = new();

        public ClientPrivacyScope ResolveClientScope(NamedPipeServerStream pipeServer)
        {
            var scope = _inner.ResolveClientScope(pipeServer);
            sink.Add(scope);
            return scope;
        }
    }
}
