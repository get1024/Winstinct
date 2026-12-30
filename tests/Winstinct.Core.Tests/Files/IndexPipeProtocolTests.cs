using System.Buffers.Binary;
using System.Text;
using Winstinct.Core.Files;

namespace Winstinct.Core.Tests.Files;

public sealed class IndexPipeProtocolTests
{
    [Fact]
    public async Task RoundTripsAllRequestCommandsAndResponsesOverSingleStream()
    {
        var ct = TestContext.Current.CancellationToken;
        using var stream = new MemoryStream();

        var requests = new[]
        {
            new IndexPipeRequest(IndexPipeCommands.Ping),
            new IndexPipeRequest(IndexPipeCommands.Status, UserHomePath: @"C:\Users\Alice"),
            new IndexPipeRequest(
                IndexPipeCommands.Search,
                Search: new FileSearchRequest("budget 2026", FileSearchFilter.Documents, 50, IncludeHidden: true, IgnorePatterns: ["dist", "*.tmp"], RecentOnly: false),
                UserHomePath: @"C:\Users\Alice",
                SystemRoots: [@"C:\Windows", @"C:\ProgramData"],
                AppRoots: [@"C:\Program Files"]),
            new IndexPipeRequest(IndexPipeCommands.Rebuild),
            new IndexPipeRequest(IndexPipeCommands.RecordRun, RunPath: @"C:\Users\Alice\Documents\budget.pdf", UserHomePath: @"C:\Users\Alice"),
        };

        foreach (var req in requests)
        {
            await IndexPipeProtocol.WriteRequestAsync(stream, req, ct);
        }

        stream.Position = 0;
        for (var i = 0; i < requests.Length; i++)
        {
            var decoded = await IndexPipeProtocol.ReadRequestAsync(stream, ct);
            Assert.NotNull(decoded);
            Assert.Equal(requests[i].Command, decoded.Command);
            Assert.Equal(IndexPipeProtocol.CurrentProtocolVersion, decoded.Version);
            Assert.Equal(requests[i].UserHomePath, decoded.UserHomePath);
            Assert.Equal(requests[i].RunPath, decoded.RunPath);
            if (requests[i].Search is { } expectedSearch)
            {
                Assert.NotNull(decoded.Search);
                Assert.Equal(expectedSearch.Query, decoded.Search.Query);
                Assert.Equal(expectedSearch.Filter, decoded.Search.Filter);
                Assert.Equal(expectedSearch.Limit, decoded.Search.Limit);
                Assert.Equal(expectedSearch.IncludeHidden, decoded.Search.IncludeHidden);
                Assert.Equal(expectedSearch.IgnorePatterns, decoded.Search.IgnorePatterns);
                Assert.Equal(expectedSearch.RecentOnly, decoded.Search.RecentOnly);
            }
        }

        // Clean EOF returns null.
        Assert.Null(await IndexPipeProtocol.ReadRequestAsync(stream, ct));

        // Response round-trip (Success + Failure).
        using var respStream = new MemoryStream();
        var now = new DateTimeOffset(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);
        var okResp = IndexPipeResponse.Success(
            status: new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.NtfsService, IndexedCount: 420_000, LastUpdatedUtc: now, VolumeCount: 2, IsServiceInstalled: true),
            results: [new FileSearchResult(@"C:\Users\Alice\Documents\budget.pdf", false, 4096, now)]);
        var errResp = IndexPipeResponse.Failure("Access denied", FileIndexStatus.Unavailable("Stopped", FileIndexEngineKind.NtfsService));

        await IndexPipeProtocol.WriteResponseAsync(respStream, okResp, ct);
        await IndexPipeProtocol.WriteResponseAsync(respStream, errResp, ct);
        respStream.Position = 0;

        var decodedOk = await IndexPipeProtocol.ReadResponseAsync(respStream, ct);
        Assert.NotNull(decodedOk);
        Assert.True(decodedOk.Ok);
        Assert.Equal(IndexPipeProtocol.CurrentProtocolVersion, decodedOk.Version);
        Assert.Equal(FileIndexState.Ready, decodedOk.Status?.State);
        Assert.Equal(FileIndexEngineKind.NtfsService, decodedOk.Status?.Engine);
        Assert.Equal(420_000, decodedOk.Status?.IndexedCount);
        Assert.Single(decodedOk.Results!);
        Assert.Equal(@"C:\Users\Alice\Documents\budget.pdf", decodedOk.Results![0].Path);

        var decodedErr = await IndexPipeProtocol.ReadResponseAsync(respStream, ct);
        Assert.NotNull(decodedErr);
        Assert.False(decodedErr.Ok);
        Assert.Equal("Access denied", decodedErr.Error);
        Assert.Equal(FileIndexState.Unavailable, decodedErr.Status?.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(IndexPipeProtocol.MaxFrameBytes + 1)]
    public async Task ReadRejectsInvalidOrOversizedFrameLengths(int frameLength)
    {
        var ct = TestContext.Current.CancellationToken;
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, frameLength);
        using var ms = new MemoryStream(header);

        await Assert.ThrowsAsync<InvalidDataException>(() => IndexPipeProtocol.ReadRequestAsync(ms, ct));
    }

    [Fact]
    public async Task ReadRejectsTruncatedAndMalformedFrames()
    {
        var ct = TestContext.Current.CancellationToken;

        // Truncated header (2 bytes)
        await Assert.ThrowsAsync<EndOfStreamException>(() =>
            IndexPipeProtocol.ReadRequestAsync(new MemoryStream([0x05, 0x00]), ct));

        // Truncated payload (claims 10 bytes, only 3 present)
        var trunc = new byte[7];
        BinaryPrimitives.WriteInt32LittleEndian(trunc, 10);
        await Assert.ThrowsAsync<EndOfStreamException>(() =>
            IndexPipeProtocol.ReadRequestAsync(new MemoryStream(trunc), ct));

        // Malformed JSON payload
        var badJson = Encoding.UTF8.GetBytes("{not-json");
        var frame = new byte[4 + badJson.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, badJson.Length);
        badJson.CopyTo(frame, 4);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            IndexPipeProtocol.ReadRequestAsync(new MemoryStream(frame), ct));

        // Literal "null" payload
        var nullJson = Encoding.UTF8.GetBytes("null");
        var nullFrame = new byte[4 + nullJson.Length];
        BinaryPrimitives.WriteInt32LittleEndian(nullFrame, nullJson.Length);
        nullJson.CopyTo(nullFrame, 4);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            IndexPipeProtocol.ReadRequestAsync(new MemoryStream(nullFrame), ct));

        // Oversized outbound payload rejected before writing
        var huge = new IndexPipeRequest(IndexPipeCommands.Search, RunPath: new string('a', IndexPipeProtocol.MaxFrameBytes + 128));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            IndexPipeProtocol.WriteRequestAsync(new MemoryStream(), huge, ct));
    }
}
