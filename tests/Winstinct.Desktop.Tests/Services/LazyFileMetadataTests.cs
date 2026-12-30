using Winstinct.Core.Files;
using Winstinct.Services.FileIndexing;

namespace Winstinct.Desktop.Tests.Services;

public sealed class LazyFileMetadataTests
{
    [Fact]
    public void PopulatesSizeAndModifiedForExistingFile()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"winstinct-meta-{Guid.NewGuid():N}.txt");
        var payload = "Winstinct native search metadata test payload";
        File.WriteAllText(tempFile, payload);
        try
        {
            var initial = new FileSearchResult(tempFile, IsFolder: false, Size: null, Modified: null);
            var populated = LazyFileMetadata.Populate(initial);

            Assert.Equal(payload.Length, populated.Size);
            Assert.NotNull(populated.Modified);
            Assert.InRange(populated.Modified.Value, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void LeavesSizeNullAndPopulatesModifiedForDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winstinct-meta-dir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var initial = new FileSearchResult(tempDir, IsFolder: true, Size: null, Modified: null);
            var populated = LazyFileMetadata.Populate(initial);

            Assert.Null(populated.Size);
            Assert.NotNull(populated.Modified);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PopulateAsyncShortCircuitsWhenAlreadyPopulated()
    {
        var fixedStamp = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var alreadyComplete = new FileSearchResult(@"C:\does-not-exist-anywhere\file.txt", false, 42, fixedStamp);

        var result = await LazyFileMetadata.PopulateAsync(alreadyComplete, TestContext.Current.CancellationToken);
        Assert.Same(alreadyComplete, result);
    }

    [Fact]
    public void ReturnsOriginalUnchangedForMissingPath()
    {
        var missing = new FileSearchResult(
            Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.bin"),
            IsFolder: false,
            Size: null,
            Modified: null);

        var populated = LazyFileMetadata.Populate(missing);
        Assert.Same(missing, populated);
    }

    [Fact]
    public void ToExtendedPathHandlesStandardLongAndUncPaths()
    {
        var shortPath = @"C:\Users\Demo\file.txt";
        Assert.Equal(shortPath, LazyFileMetadata.ToExtendedPath(shortPath, forceExtended: false));
        Assert.Equal(@"\\?\" + shortPath, LazyFileMetadata.ToExtendedPath(shortPath, forceExtended: true));

        var longPath = @"C:\Users\Demo\" + new string('a', 250) + @"\report.pdf";
        Assert.StartsWith(@"\\?\C:\", LazyFileMetadata.ToExtendedPath(longPath), StringComparison.Ordinal);

        var uncPath = @"\\server\share\" + new string('b', 240) + @"\doc.md";
        Assert.StartsWith(@"\\?\UNC\server\share\", LazyFileMetadata.ToExtendedPath(uncPath), StringComparison.Ordinal);

        var alreadyExtended = @"\\?\C:\foo\bar.txt";
        Assert.Equal(alreadyExtended, LazyFileMetadata.ToExtendedPath(alreadyExtended, forceExtended: true));
    }
}
