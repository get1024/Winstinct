using Winstinct.Core.Files;
using Winstinct.Core.Settings;
using Winstinct.Services;
using Winstinct.Services.FileIndexing;

namespace Winstinct.Desktop.Tests.Services;

public sealed class FileSearchServiceTests
{
    private static readonly FileIndexStatus ReadyStatus = new(FileIndexState.Ready, FileIndexEngineKind.UserSpace, 10);

    private sealed class DelegateProvider(Func<FileSearchRequest, CancellationToken, Task<FileIndexSearchOutcome>> handler)
        : IFileSearchProvider
    {
        public FileIndexStatus Status { get; set; } = ReadyStatus;
        public event Action<FileIndexStatus>? StatusChanged;
        public List<string> RecordedRuns { get; } = [];

        public Task<FileIndexSearchOutcome> SearchAsync(FileSearchRequest request, CancellationToken cancellationToken = default) =>
            handler(request, cancellationToken);

        public void RecordRun(string path) => RecordedRuns.Add(path);

        public Task RebuildAsync(CancellationToken cancellationToken = default)
        {
            StatusChanged?.Invoke(Status);
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededSearchNeverPublishesEvenWhenProviderIgnoresCancellation(bool replace)
    {
        var pending = new TaskCompletionSource<FileIndexSearchOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new DelegateProvider((request, _) =>
            request.Query.Contains("first", StringComparison.Ordinal)
                ? pending.Task
                : Task.FromResult(new FileIndexSearchOutcome([], ReadyStatus)));

        var service = new FileSearchService(provider);
        var first = service.SearchAsync("first", FileSearchFilter.All, 5);
        if (replace)
        {
            Assert.Equal("second", (await service.SearchAsync("second", FileSearchFilter.All, 5))?.Query);
        }
        else
        {
            service.Cancel();
        }

        pending.SetResult(new FileIndexSearchOutcome([new("first.txt", false, 1, null)], ReadyStatus));
        Assert.Null(await first);
    }

    [Fact]
    public async Task LiveSettingsIncludeHiddenAndIgnorePatternsFlowIntoRequests()
    {
        FileSearchRequest? captured = null;
        var provider = new DelegateProvider((request, _) =>
        {
            captured = request;
            return Task.FromResult(new FileIndexSearchOutcome([], ReadyStatus));
        });

        var settings = new FileSearchSettings
        {
            IncludeHidden = false,
            IgnorePatterns = ["node_modules", "dist"],
        };
        var service = new FileSearchService(provider, () => settings);

        await service.SearchAsync("readme", FileSearchFilter.Documents, 15);
        Assert.NotNull(captured);
        Assert.False(captured.IncludeHidden);
        Assert.Equal(["node_modules", "dist"], captured.IgnorePatterns);
        Assert.False(captured.RecentOnly);

        settings.IncludeHidden = true;
        settings.IgnorePatterns = ["build"];
        await service.SearchAsync("readme", FileSearchFilter.All, 10);
        Assert.True(captured.IncludeHidden);
        Assert.Equal(["build"], captured.IgnorePatterns);
    }

    [Fact]
    public async Task EmptyQuerySendsRecentOnlyRequestBoundedByRecentLimit()
    {
        FileSearchRequest? captured = null;
        var provider = new DelegateProvider((request, _) =>
        {
            captured = request;
            return Task.FromResult(new FileIndexSearchOutcome([], ReadyStatus));
        });

        var service = new FileSearchService(provider);
        await service.SearchAsync("   ", FileSearchFilter.Images, 200);

        Assert.NotNull(captured);
        Assert.True(captured.RecentOnly);
        Assert.Equal(FileSearchQuery.RecentLimit, captured.Limit);
        Assert.Equal(FileSearchFilter.Images, captured.Filter);
    }

    [Fact]
    public async Task DirectLocalPathResolvesOnDiskEvenWhenProviderIsUnavailable()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"winstinct-direct-{Guid.NewGuid():N}.txt");
        File.WriteAllText(tempFile, "hello native search");
        try
        {
            var unavailable = FileIndexStatus.Unavailable("offline", FileIndexEngineKind.Everything);
            var provider = new DelegateProvider((_, _) => Task.FromResult(new FileIndexSearchOutcome([], unavailable)))
            {
                Status = unavailable,
            };

            var service = new FileSearchService(provider);
            var outcome = await service.SearchAsync(tempFile, FileSearchFilter.Documents, 10);

            Assert.NotNull(outcome);
            Assert.True(outcome.Status.CanServeResults);
            var hit = Assert.Single(outcome.Results);
            Assert.Equal(tempFile, hit.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(19, hit.Size);
            Assert.NotNull(hit.Modified);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EverythingClientBroadQueryFailureIsNotReportedAsEmptySuccess()
    {
        var client = new EverythingClient((query, _, _, _) => Task.FromResult(
            query == "\"example\""
                ? new EverythingAnswer(EverythingStatus.NotRunning, [])
                : new EverythingAnswer(EverythingStatus.Ready, [])));

        var outcome = await client.SearchAsync(new FileSearchRequest("example", FileSearchFilter.All, 5), TestContext.Current.CancellationToken);
        Assert.Equal(FileIndexState.Unavailable, outcome.Status.State);
        Assert.Equal(FileIndexEngineKind.Everything, outcome.Status.Engine);
    }

    [Fact]
    public async Task EverythingClientPassesDynamicHiddenAndIgnorePatternsAndDeduplicatesThroughFolders()
    {
        var queries = new List<string>();
        FileSearchResult file = new(@"C:\reports\quarterly summary.txt", false, 1, null);
        FileSearchResult other = new(@"C:\quarterly\summary.txt", false, 2, null);

        var client = new EverythingClient((query, _, _, _) =>
        {
            queries.Add(query);
            return Task.FromResult(new EverythingAnswer(
                EverythingStatus.Ready,
                query.Contains("path:", StringComparison.Ordinal)
                    ? [file, other, new(@"C:\quarterly\summary-long.txt", false, 3, null)]
                    : [file]));
        });

        var outcome = await client.SearchAsync(new FileSearchRequest(
            "quarterly summary",
            FileSearchFilter.Documents,
            Limit: 2,
            IncludeHidden: false,
            IgnorePatterns: ["dist"]), TestContext.Current.CancellationToken);

        Assert.Equal(FileIndexState.Ready, outcome.Status.State);
        Assert.Equal([file, other], outcome.Results);
        Assert.Contains(queries, q => q.Contains("!\"\\.\"", StringComparison.Ordinal) && !q.Contains("!attrib:H", StringComparison.Ordinal) && q.Contains("!\"\\dist\\\"", StringComparison.Ordinal));
    }
}
