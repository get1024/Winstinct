using System.Diagnostics;
using Winstinct.Core.Files;
using Winstinct.Services.FileIndexing;

namespace Winstinct.Desktop.Tests.Services;

public sealed class UserSpaceFileIndexerTests
{
    private static string CreateTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstinct-user-idx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore transient test cleanup errors.
        }
    }

    [Fact]
    public async Task CrawlsTempTreeRespectsHiddenAndIgnorePatterns()
    {
        var root = CreateTempRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Docs"));
            Directory.CreateDirectory(Path.Combine(root, "node_modules", "pkg"));
            Directory.CreateDirectory(Path.Combine(root, ".secret"));

            var reportPath = Path.Combine(root, "Docs", "quarterly-report.pdf");
            var ignoredPath = Path.Combine(root, "node_modules", "pkg", "quarterly-bundle.js");
            var hiddenFilePath = Path.Combine(root, ".env");
            var hiddenDirFilePath = Path.Combine(root, ".secret", "token.txt");

            File.WriteAllText(reportPath, "pdf");
            File.WriteAllText(ignoredPath, "js");
            File.WriteAllText(hiddenFilePath, "KEY=1");
            File.WriteAllText(hiddenDirFilePath, "tok");

            var env = new FileSearchEnvironment(root, [], []);
            using var indexer = new UserSpaceFileIndexer(
                snapshotPath: null,
                environment: env,
                explicitRootsOverride: [root],
                seedWindowsRecent: false);

            var ct = TestContext.Current.CancellationToken;
            indexer.Configure(UserSpaceIndexScope.FullUserSpace, [], ["node_modules"]);
            await indexer.WaitForCurrentCrawlAsync(TimeSpan.FromSeconds(10), ct);

            Assert.Equal(FileIndexState.Ready, indexer.Status.State);
            Assert.Equal(FileIndexEngineKind.UserSpace, indexer.Status.Engine);

            var docsOutcome = await indexer.SearchAsync(new FileSearchRequest("quarterly", FileSearchFilter.Documents, 20), ct);
            var hit = Assert.Single(docsOutcome.Results);
            Assert.Equal(reportPath, hit.Path, StringComparer.OrdinalIgnoreCase);

            // node_modules was skipped during crawl.
            var ignoredOutcome = await indexer.SearchAsync(new FileSearchRequest("quarterly-bundle", FileSearchFilter.All, 20), ct);
            Assert.Empty(ignoredOutcome.Results);

            // Hidden dot-path is excluded unless IncludeHidden is true or explicitly targeted with leading dot.
            var tokenHiddenOff = await indexer.SearchAsync(new FileSearchRequest("token", FileSearchFilter.All, 20, IncludeHidden: false), ct);
            Assert.Empty(tokenHiddenOff.Results);

            var tokenHiddenOn = await indexer.SearchAsync(new FileSearchRequest("token", FileSearchFilter.All, 20, IncludeHidden: true), ct);
            Assert.Contains(tokenHiddenOn.Results, r => string.Equals(r.Path, hiddenDirFilePath, StringComparison.OrdinalIgnoreCase));

            var explicitDot = await indexer.SearchAsync(new FileSearchRequest(".env", FileSearchFilter.All, 20, IncludeHidden: false), ct);
            Assert.Contains(explicitDot.Results, r => string.Equals(r.Path, hiddenFilePath, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task CycleSafeWhenDirectoryJunctionLoopsToAncestor()
    {
        var root = CreateTempRoot();
        var sub = Path.Combine(root, "sub");
        var junction = Path.Combine(sub, "loop-back");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "leaf-file.txt"), "ok");

        // Create a real Windows directory junction (works without admin rights) pointing back to root.
        using (var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{root}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }))
        {
            proc?.WaitForExit(5000);
        }

        try
        {
            var env = new FileSearchEnvironment(root, [], []);
            using var indexer = new UserSpaceFileIndexer(
                snapshotPath: null,
                environment: env,
                explicitRootsOverride: [root],
                seedWindowsRecent: false);

            var ct = TestContext.Current.CancellationToken;
            indexer.Configure(UserSpaceIndexScope.FullUserSpace, [], []);
            await indexer.WaitForCurrentCrawlAsync(TimeSpan.FromSeconds(10), ct);

            Assert.Equal(FileIndexState.Ready, indexer.Status.State);
            var outcome = await indexer.SearchAsync(new FileSearchRequest("leaf-file", FileSearchFilter.All, 20), ct);
            Assert.Single(outcome.Results);
        }
        finally
        {
            if (Directory.Exists(junction))
            {
                try { Directory.Delete(junction, recursive: false); } catch { }
            }
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task SnapshotRoundTripEnablesInstantWarmStart()
    {
        var root = CreateTempRoot();
        var snapshotPath = Path.Combine(Path.GetTempPath(), $"winstinct-snap-{Guid.NewGuid():N}.bin");
        try
        {
            var alphaFile = Path.Combine(root, "alpha-budget.xlsx");
            File.WriteAllText(alphaFile, "xlsx");

            var ct = TestContext.Current.CancellationToken;
            var env = new FileSearchEnvironment(root, [], []);
            using (var first = new UserSpaceFileIndexer(snapshotPath, env, explicitRootsOverride: [root], seedWindowsRecent: false))
            {
                first.Configure(UserSpaceIndexScope.FullUserSpace, [], []);
                await first.WaitForCurrentCrawlAsync(TimeSpan.FromSeconds(10), ct);
            }

            Assert.True(File.Exists(snapshotPath));

            using var second = new UserSpaceFileIndexer(snapshotPath, env, explicitRootsOverride: [root], seedWindowsRecent: false);
            second.Configure(UserSpaceIndexScope.FullUserSpace, [], []);
            await second.WaitForCurrentCrawlAsync(TimeSpan.FromSeconds(10), ct);

            var outcome = await second.SearchAsync(new FileSearchRequest("alpha-budget", FileSearchFilter.All, 10), ct);
            var hit = Assert.Single(outcome.Results);
            Assert.Equal(alphaFile, hit.Path, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root);
            if (File.Exists(snapshotPath)) File.Delete(snapshotPath);
        }
    }

    [Fact]
    public async Task LiveFileSystemWatcherTracksCreateRenameAndDelete()
    {
        var root = CreateTempRoot();
        try
        {
            var existingPath = Path.Combine(root, "initial-note.md");
            File.WriteAllText(existingPath, "v1");

            var ct = TestContext.Current.CancellationToken;
            var env = new FileSearchEnvironment(root, [], []);
            using var indexer = new UserSpaceFileIndexer(null, env, explicitRootsOverride: [root], seedWindowsRecent: false);
            indexer.Configure(UserSpaceIndexScope.FullUserSpace, [], []);
            await indexer.WaitForCurrentCrawlAsync(TimeSpan.FromSeconds(10), ct);

            // Create
            var createdPath = Path.Combine(root, "live-created-spec.txt");
            File.WriteAllText(createdPath, "hello");
            Assert.True(await WaitUntilAsync(async () =>
            {
                var r = await indexer.SearchAsync(new FileSearchRequest("live-created-spec", FileSearchFilter.All, 10), ct);
                return r.Results.Any(f => string.Equals(f.Path, createdPath, StringComparison.OrdinalIgnoreCase));
            }, ct));

            // Rename
            var renamedPath = Path.Combine(root, "live-renamed-spec.txt");
            File.Move(createdPath, renamedPath);
            Assert.True(await WaitUntilAsync(async () =>
            {
                var r = await indexer.SearchAsync(new FileSearchRequest("live-renamed-spec", FileSearchFilter.All, 10), ct);
                return r.Results.Any(f => string.Equals(f.Path, renamedPath, StringComparison.OrdinalIgnoreCase));
            }, ct));

            // Delete
            File.Delete(renamedPath);
            Assert.True(await WaitUntilAsync(async () =>
            {
                var r = await indexer.SearchAsync(new FileSearchRequest("live-renamed-spec", FileSearchFilter.All, 10), ct);
                return r.Results.Count == 0;
            }, ct));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task RecordRunSurfacesInRecentQuery()
    {
        // Use a non-AppData temp directory because FileSearchQuery.Prior intentionally demotes \AppData\ from Recent results.
        var root = Path.Combine(AppContext.BaseDirectory, "recent-test-tmp", $"run-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var docPath = Path.Combine(root, "recent-proposal.md");
            File.WriteAllText(docPath, "proposal");

            var ct = TestContext.Current.CancellationToken;
            var env = new FileSearchEnvironment(root, [], []);
            using var indexer = new UserSpaceFileIndexer(null, env, explicitRootsOverride: [root], seedWindowsRecent: false);
            indexer.Configure(UserSpaceIndexScope.FullUserSpace, [], []);
            await indexer.WaitForCurrentCrawlAsync(TimeSpan.FromSeconds(10), ct);

            indexer.RecordRun(docPath);
            var recent = await indexer.SearchAsync(new FileSearchRequest("", FileSearchFilter.All, 10, RecentOnly: true), ct);
            Assert.Contains(recent.Results, r => string.Equals(r.Path, docPath, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ConcurrentSearchAndRecordRunDuringRepeatedRebuildAndConfigureNeverThrows()
    {
        var root = CreateTempRoot();
        var snapshotPath = Path.Combine(Path.GetTempPath(), $"winstinct-stress-{Guid.NewGuid():N}.bin");
        try
        {
            var samplePaths = new List<string>(160);
            for (var d = 0; d < 8; d++)
            {
                var sub = Path.Combine(root, $"folder-{d}");
                Directory.CreateDirectory(sub);
                for (var f = 0; f < 20; f++)
                {
                    var file = Path.Combine(sub, $"stress-item-{d}-{f}.txt");
                    File.WriteAllText(file, "payload");
                    samplePaths.Add(file);
                }
            }

            var ct = TestContext.Current.CancellationToken;
            var env = new FileSearchEnvironment(root, [], []);
            var indexer = new UserSpaceFileIndexer(snapshotPath, env, explicitRootsOverride: [root], seedWindowsRecent: false);
            var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
            using var stopWorkers = CancellationTokenSource.CreateLinkedTokenSource(ct);

            var readers = Enumerable.Range(0, 4).Select(workerId => Task.Run(async () =>
            {
                var iter = 0;
                while (!stopWorkers.IsCancellationRequested)
                {
                    try
                    {
                        var query = (iter & 1) == 0 ? "stress-item" : $"folder-{workerId}";
                        _ = await indexer.SearchAsync(new FileSearchRequest(query, FileSearchFilter.All, 25), stopWorkers.Token);
                        indexer.RecordRun(samplePaths[(iter + workerId) % samplePaths.Count]);
                        iter++;
                    }
                    catch (OperationCanceledException) when (stopWorkers.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        errors.Add(ex);
                    }
                }
            }, CancellationToken.None)).ToArray();

            try
            {
                indexer.Configure(UserSpaceIndexScope.FullUserSpace, [], ["node_modules"]);
                for (var round = 0; round < 6; round++)
                {
                    indexer.Configure(UserSpaceIndexScope.FullUserSpace, [], round % 2 == 0 ? ["dist"] : ["node_modules", "bin"]);
                    await Task.Delay(15, ct);
                    await indexer.RebuildAsync(ct);
                }

                await indexer.WaitForCurrentCrawlAsync(TimeSpan.FromSeconds(15), ct);
                Assert.Equal(FileIndexState.Ready, indexer.Status.State);

                var verified = await indexer.SearchAsync(new FileSearchRequest("stress-item-3-10", FileSearchFilter.All, 10), ct);
                Assert.Single(verified.Results);
            }
            finally
            {
                // Dispose while readers are still racing to verify zero use-after-dispose / SynchronizationLockException.
                indexer.Dispose();
                stopWorkers.Cancel();
                await Task.WhenAll(readers);
            }

            Assert.Empty(errors);
        }
        finally
        {
            TryDeleteDirectory(root);
            if (File.Exists(snapshotPath)) File.Delete(snapshotPath);
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> predicate, CancellationToken ct, int timeoutMs = 4000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (await predicate()) return true;
            await Task.Delay(75, ct);
        }
        return await predicate();
    }
}
