using Winstinct.Core.Files;
using Winstinct.Services;

namespace Winstinct.Desktop.Tests.Services;

public sealed class FileSearchServiceTests
{
    private static readonly EverythingAnswer Empty = new(EverythingStatus.Ready, []);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededSearchNeverPublishesEvenWhenIndexIgnoresCancellation(bool replace)
    {
        var pending = new TaskCompletionSource<EverythingAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FileSearchService((query, _, _, _) =>
            query.Contains("first", StringComparison.Ordinal) ? pending.Task : Task.FromResult(Empty));
        var first = service.SearchAsync("first", FileSearchFilter.All, 5);
        if (replace)
            Assert.Equal("second", (await service.SearchAsync("second", FileSearchFilter.All, 5))?.Query);
        else
            service.Cancel();
        pending.SetResult(new EverythingAnswer(EverythingStatus.Ready, [new("first.txt", false, 1, null)]));
        Assert.Null(await first);
    }

    [Fact]
    public async Task BroadQueryFailureIsNotReportedAsEmptySuccess()
    {
        var service = new FileSearchService((query, _, _, _) => Task.FromResult(query == "\"example\""
            ? new EverythingAnswer(EverythingStatus.NotRunning, []) : Empty));
        var outcome = await service.SearchAsync("example", FileSearchFilter.All, 5);
        Assert.Equal(EverythingStatus.NotRunning, outcome?.Status);
    }

    [Fact]
    public async Task PrefixAndFolderResultsAreDistinctAndRespectLimit()
    {
        FileSearchResult file = new(@"C:\reports\quarterly summary.txt", false, 1, null);
        FileSearchResult other = new(@"C:\quarterly\summary.txt", false, 2, null);
        var service = new FileSearchService((query, _, _, _) => Task.FromResult(
            new EverythingAnswer(EverythingStatus.Ready, query.Contains("path:", StringComparison.Ordinal)
                ? [file, other, new(@"C:\quarterly\summary-long.txt", false, 3, null)]
                : [file])));
        var outcome = await service.SearchAsync("quarterly summary", FileSearchFilter.Documents, 2);
        Assert.NotNull(outcome);
        Assert.Equal([file, other], outcome.Results);
    }
}
