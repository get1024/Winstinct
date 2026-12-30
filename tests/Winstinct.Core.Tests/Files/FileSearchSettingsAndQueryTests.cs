using System.Text.Json.Nodes;
using Winstinct.Core.CloudSync;
using Winstinct.Core.Files;
using Winstinct.Core.Settings;

namespace Winstinct.Core.Tests.Files;

public sealed class FileSearchSettingsAndQueryTests
{
    private static readonly FileSearchEnvironment Env = new(
        @"C:\Users\Alice",
        [@"C:\Windows", @"C:\ProgramData"],
        [@"C:\Program Files", @"C:\Program Files (x86)"]);

    [Fact]
    public void DynamicHiddenIgnoreAndUserScopeHelpersWorkCorrectly()
    {
        Assert.True(FileSearchQuery.IsHiddenPath(@"C:\Users\Alice\.env"));
        Assert.True(FileSearchQuery.IsHiddenPath(@"C:\Users\Alice\.config\settings.json"));
        Assert.False(FileSearchQuery.IsHiddenPath(@"C:\Users\Alice\Documents\report.pdf"));

        Assert.True(FileSearchQuery.MatchesIgnorePattern(@"D:\repo\dist\bundle.js", "dist"));
        Assert.False(FileSearchQuery.MatchesIgnorePattern(@"D:\repo\distribution\bundle.js", "dist"));
        Assert.True(FileSearchQuery.MatchesIgnorePattern(@"D:\repo\build\output\app.dll", @"build\output"));
        Assert.True(FileSearchQuery.MatchesIgnorePattern(@"D:\repo\temp\cache.tmp", "*.tmp"));
        Assert.False(FileSearchQuery.MatchesIgnorePattern(@"D:\repo\temp\cache.txt", "*.tmp"));

        Assert.Equal(0, FileSearchQuery.Prior(@"D:\repo\dist\bundle.js", Env, ["dist"]));
        Assert.Equal(2, FileSearchQuery.Prior(@"D:\repo\dist\bundle.js", Env, []));

        // User privacy scoping
        Assert.True(FileSearchQuery.IsAllowedForUser(@"C:\Users\Alice\Documents\a.pdf", @"C:\Users\Alice"));
        Assert.True(FileSearchQuery.IsAllowedForUser(@"C:\Users\Public\Documents\a.pdf", @"C:\Users\Alice"));
        Assert.True(FileSearchQuery.IsAllowedForUser(@"D:\Projects\a.pdf", @"C:\Users\Alice"));
        Assert.False(FileSearchQuery.IsAllowedForUser(@"C:\Users\Bob\Documents\a.pdf", @"C:\Users\Alice"));
        Assert.False(FileSearchQuery.IsAllowedForUser(@"C:\Users\Bob", @"C:\Users\Alice"));

        // Dynamic EverythingSearch honors includeHidden (using fast in-memory dot-path exclusion, never unindexed !attrib:H) and custom ignorePatterns
        var evQuery = FileSearchQuery.EverythingSearch("app", FileSearchFilter.All, excludeNoise: true, includeHidden: false, ignorePatterns: ["dist", "*.tmp"]);
        Assert.Contains("!\"\\.\"", evQuery);
        Assert.DoesNotContain("!attrib:H", evQuery);
        Assert.Contains("!\"\\dist\\\"", evQuery);
        Assert.Contains("!\"*.tmp\"", evQuery);
        Assert.Contains("\"app\"", evQuery);

        var evWithHidden = FileSearchQuery.EverythingSearch("app", FileSearchFilter.All, excludeNoise: true, includeHidden: true, ignorePatterns: []);
        Assert.DoesNotContain("!\"\\.\"", evWithHidden);
        Assert.DoesNotContain("!attrib:H", evWithHidden);
    }

    [Fact]
    public void FileSearchSettingsSerializeRoundTripBackwardCompatiblyAndDiffCleanly()
    {
        // Old settings.json without new fields loads with clean defaults.
        const string legacyJson = """
        {
          "fileSearch": {
            "enabled": true,
            "includeHidden": true,
            "ignorePatterns": ["node_modules", "dist"]
          }
        }
        """;

        var loaded = SettingsSerializer.Deserialize(legacyJson);
        Assert.Empty(loaded.Issues);
        Assert.Equal(FileSearchBackend.Auto, loaded.Settings.FileSearch.Backend);
        Assert.Empty(loaded.Settings.FileSearch.IndexedFolders);
        Assert.False(loaded.Settings.FileSearch.EnableNtfsService);
        Assert.True(loaded.Settings.FileSearch.IncludeHidden);
        Assert.Equal(["node_modules", "dist"], loaded.Settings.FileSearch.IgnorePatterns);

        // Update new fields, round-trip, and verify diff.
        var updated = loaded.Settings.Clone();
        updated.FileSearch.Backend = FileSearchBackend.Native;
        updated.FileSearch.IndexedFolders = [@"D:\Work", @"E:\Docs", @"D:\Work"];
        updated.FileSearch.EnableNtfsService = true;

        var serialized = SettingsSerializer.Serialize(updated);
        var roundTripped = SettingsSerializer.Deserialize(serialized);
        Assert.Empty(roundTripped.Issues);
        Assert.Equal(FileSearchBackend.Native, roundTripped.Settings.FileSearch.Backend);
        Assert.Equal([@"D:\Work", @"E:\Docs"], roundTripped.Settings.FileSearch.IndexedFolders);
        Assert.True(roundTripped.Settings.FileSearch.EnableNtfsService);

        var diff = SettingsDiff.Compute(loaded.Settings, roundTripped.Settings);
        Assert.True(diff.Affects(SettingsSection.FileSearch));
        Assert.Contains(diff.Changes, c => c.Path == "fileSearch.backend");
        Assert.Contains(diff.Changes, c => c.Path == "fileSearch.indexedFolders");
        Assert.Contains(diff.Changes, c => c.Path == "fileSearch.enableNtfsService");

        // Invalid backend enum is isolated cleanly with an issue and keeps default.
        var invalid = SettingsSerializer.Deserialize("""{"fileSearch":{"backend":"bogus"}}""");
        Assert.Single(invalid.Issues);
        Assert.Equal(FileSearchBackend.Auto, invalid.Settings.FileSearch.Backend);
    }

    [Fact]
    public void SyncSettingScopeMarksNtfsServiceAndIndexedFoldersDeviceLocalOnly()
    {
        Assert.Equal(SettingSyncScope.DeviceLocalOnly, SyncSettingScope.Classify("fileSearch.enableNtfsService"));
        Assert.Equal(SettingSyncScope.DeviceLocalOnly, SyncSettingScope.Classify("fileSearch.indexedFolders"));
        Assert.Equal(SettingSyncScope.Syncable, SyncSettingScope.Classify("fileSearch.backend"));

        const string localJson = """
        {
          "fileSearch": {
            "enabled": true,
            "backend": "auto",
            "includeHidden": false,
            "ignorePatterns": ["node_modules"],
            "indexedFolders": ["D:\\LocalWork"],
            "enableNtfsService": true
          }
        }
        """;

        var stripped = SyncSettingScope.StripDeviceLocalKeys(localJson);
        var strippedObj = JsonNode.Parse(stripped)!["fileSearch"]!.AsObject();
        Assert.Equal("auto", strippedObj["backend"]!.GetValue<string>());
        Assert.False(strippedObj.ContainsKey("enableNtfsService"));
        Assert.False(strippedObj.ContainsKey("indexedFolders"));

        const string remoteJson = """
        {
          "fileSearch": {
            "enabled": true,
            "backend": "native",
            "includeHidden": true,
            "ignorePatterns": ["node_modules", "dist"],
            "indexedFolders": ["Z:\\RemotePath"],
            "enableNtfsService": false
          }
        }
        """;

        var merged = SyncSettingScope.MergeSyncedSettings(localJson, remoteJson);
        var mergedObj = JsonNode.Parse(merged)!["fileSearch"]!.AsObject();
        Assert.Equal("native", mergedObj["backend"]!.GetValue<string>());
        Assert.True(mergedObj["includeHidden"]!.GetValue<bool>());
        Assert.True(mergedObj["enableNtfsService"]!.GetValue<bool>());
        Assert.Equal(@"D:\LocalWork", mergedObj["indexedFolders"]![0]!.GetValue<string>());
    }
}
