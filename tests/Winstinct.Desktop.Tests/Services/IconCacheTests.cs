using Winstinct.Services;

namespace Winstinct.Desktop.Tests.Services;

public sealed class IconCacheTests
{
    [Fact]
    public async Task PurgeSeparatesPendingRequestsByLifetimeAndGeneration()
    {
        // No dispatcher is pumped: even a fast shell cannot publish before the purge.
        using var cache = new IconCache();
        var path = Path.Combine(AppContext.BaseDirectory, "icon-lifetime-test.txt");
        var first = cache.GetAsync(path, 24, transient: true);
        var persistent = cache.GetAsync(path, 24);
        Assert.NotSame(first, persistent);
        Assert.Same(first, cache.GetAsync(path.ToUpperInvariant(), 24, transient: true));
        cache.PurgeTransient();
        Assert.True(first.IsCompletedSuccessfully);
        Assert.False(persistent.IsCompleted);
        var next = cache.GetAsync(path, 24, transient: true);
        Assert.NotSame(first, next);
        cache.Dispose();
        Assert.Null(await first);
        Assert.Null(await persistent);
        Assert.Null(await next);
    }
}
