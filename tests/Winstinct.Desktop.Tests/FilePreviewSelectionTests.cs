using Winstinct.Core.Files;
using Winstinct.Palette;

namespace Winstinct.Desktop.Tests;

public sealed class FilePreviewSelectionTests
{
    [Fact]
    public void SwitchingBackToSamePathDoesNotRevivePreviousRequest()
    {
        using var preview = new FilePreviewSelection();
        var a = new FileSearchResult("a", false, 1, null);
        Assert.True(preview.TryStart(a, 256, out var first));
        Assert.False(preview.TryStart(a, 256, out _));
        Assert.False(first.IsCancellationRequested);
        Assert.True(preview.TryStart(a with { Path = "b" }, 256, out var second));
        Assert.True(preview.TryStart(a, 256, out var current));
        Assert.True(first.IsCancellationRequested);
        Assert.True(second.IsCancellationRequested);
        Assert.False(current.IsCancellationRequested);
        preview.Clear();
        Assert.True(current.IsCancellationRequested);
        Assert.True(preview.TryStart(a, 256, out _));
        Assert.True(preview.TryStart(a, 512, out _));
        Assert.True(preview.TryStart(a with { Size = 2 }, 512, out _));
    }
}
