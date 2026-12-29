using Winstinct.Core.CustomCommands;
using Winstinct.Core.Emoji;
using Winstinct.Core.Launcher;
using Winstinct.Core.Quicklinks;

namespace Winstinct.Core.Tests.Persistence;

public sealed class PersistenceTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("winstinct-json-");
    private string FilePath => Path.Combine(_directory.FullName, "state.json");
    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void ConcurrentWritersUseIndependentTemporaryFiles()
    {
        File.WriteAllText(FilePath + ".tmp", "unrelated");
        var values = Enumerable.Range(1, 20).Select(i => new string((char)('a' + i), 1024 * i)).ToArray();
        Parallel.ForEach(values, value => AtomicFile.WriteAllText(FilePath, value));
        Assert.Contains(File.ReadAllText(FilePath), values);
        Assert.Equal("unrelated", File.ReadAllText(FilePath + ".tmp"));
        Assert.Single(_directory.GetFiles("*.tmp"));
    }

    [Fact]
    public void OptionalStateDefaultsWhileAuthoredDataRejectsCorruption()
    {
        File.WriteAllText(FilePath, "{");
        Assert.Empty(new EmojiUsageStore(FilePath).PinnedGlyphs);
        Assert.False(new QuicklinkStore(FilePath).IsAvailable);
        Assert.False(new CustomCommandStore(FilePath).IsAvailable);
        Assert.Equal("{", File.ReadAllText(FilePath));
    }

    [Fact]
    public void LegacyCommandsPreserveEnumCasingAndOmitNulls()
    {
        File.WriteAllText(FilePath, """
            { // hand-edited legacy file
              "Commands": [{"Id":"shell","Name":"命令","Command":"echo hello","Shell":0,"Arguments":[],},],
            }
            """);
        var store = new CustomCommandStore(FilePath);
        Assert.Single(store.All);
        var json = store.ExportJson();
        Assert.Contains("\"shell\": \"PowerShell\"", json);
        Assert.Contains("命令", json);
        Assert.DoesNotContain("\"alias\"", json);
    }
}
