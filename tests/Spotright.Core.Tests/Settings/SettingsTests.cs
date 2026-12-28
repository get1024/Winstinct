using System.Text.Json;
using Spotright.Core.Emoji;
using Spotright.Core.Search;
using Spotright.Core.Settings;

namespace Spotright.Core.Tests.Settings;

public class SettingsTests
{
    [Fact]
    public void DeserializerIsBackwardCompatibleWithOriginalEightKeySettingsJson()
    {
        const string legacyJson = """
        {
          // Original Spotright 8-key settings.json
          "hotkey": "Ctrl+Space",
          "windowMode": "expanded",
          "searchSensitivity": "high",
          "fileResultsInLauncher": false,
          "showSuggestions": false,
          "followCursor": false,
          "popToRootSeconds": 30,
          "launchAtLogin": true,
        }
        """;

        var result = SettingsSerializer.Deserialize(legacyJson);

        Assert.Empty(result.Issues);
        var s = result.Settings;
        Assert.Equal("Ctrl+Space", s.Hotkey);
        Assert.Equal(WindowMode.Expanded, s.WindowMode);
        Assert.Equal(SearchSensitivity.High, s.SearchSensitivity);
        Assert.False(s.FileResultsInLauncher);
        Assert.False(s.ShowSuggestions);
        Assert.False(s.FollowCursor);
        Assert.Equal(30, s.PopToRootSeconds);
        Assert.True(s.LaunchAtLogin);

        // New defaults stay intact.
        Assert.Equal("system", s.Language);
        Assert.True(s.ShowTrayIcon);
        Assert.Equal(LiquidGlassIntensity.Regular, s.LiquidGlassIntensity);
        Assert.Equal(8, s.Emoji.GridColumns);

        // Serializing back keeps all 8 original keys at top level cleanly unescaped.
        var saved = SettingsSerializer.Serialize(s);
        Assert.Contains("\"hotkey\": \"Ctrl+Space\"", saved);
        Assert.Contains("\"windowMode\": \"expanded\"", saved);
        Assert.Contains("\"searchSensitivity\": \"high\"", saved);
        Assert.Contains("\"fileResultsInLauncher\": false", saved);
        Assert.Contains("\"showSuggestions\": false", saved);
        Assert.Contains("\"followCursor\": false", saved);
        Assert.Contains("\"popToRootSeconds\": 30", saved);
        Assert.Contains("\"launchAtLogin\": true", saved);
    }

    [Fact]
    public void FullSettingsSchemaRoundTripsCleanlyAndPreservesUnknownFields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spotright-settings-{Guid.NewGuid():N}.json");
        try
        {
            // Seed file with unknown future/plugin fields and comments.
            const string initial = """
            {
              // Hand-edited comment
              "hotkey": "Alt+Space",
              "futureExperimentalFlag": true,
              "customPlugin": { "endpoint": "https://local.test" },
              "clipboard": {
                "enabled": true,
                "futureClipboardOption": 42
              }
            }
            """;
            File.WriteAllText(path, initial);

            var loaded = SettingsSerializer.LoadFromFile(path);
            Assert.Empty(loaded.Issues);

            var s = loaded.Settings;
            s.Language = "zh-Hans";
            s.ThemeMode = ThemeMode.Dark;
            s.InterfaceSize = InterfaceSize.Large;
            s.LiquidGlassIntensity = LiquidGlassIntensity.Subtle;
            s.EscapeBehavior = EscapeBehavior.CloseAndPopToRoot;
            s.CompactBarCommands = ["command:clipboard-history", "command:search-emoji", "command:quicklinks"];
            s.AppSearchScopes = [@"D:\PortableApps"];
            s.HyperKeyEnabled = true;
            s.HyperKeySource = HyperKeySource.RightAlt;
            s.HyperKeyIncludeShift = true;
            s.CommandHotkeys["command:clipboard-history"] = "Ctrl+Shift+V";
            s.Clipboard.Retention = ClipboardRetention.ThirtyDays;
            s.Clipboard.OcrEnabled = true;
            s.Clipboard.DefaultAction = ClipboardDefaultAction.PastePlainText;
            s.Snippets.Enabled = true;
            s.Snippets.AutoExpandEnabled = true;
            s.Snippets.FolderPath = @"D:\Snippets";
            s.Quicklinks.ConfirmDelete = false;
            s.Calculator.NumberFormat = CalculatorNumberFormat.Plain;
            s.Emoji.SkinTone = EmojiSkinTone.Medium;
            s.Emoji.GridColumns = 9;
            s.FileSearch.IncludeHidden = true;

            SettingsSerializer.SaveToFile(path, s, preserveUnknownFields: true);

            var rawSaved = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(rawSaved);
            Assert.True(doc.RootElement.GetProperty("futureExperimentalFlag").GetBoolean());
            Assert.Equal("https://local.test", doc.RootElement.GetProperty("customPlugin").GetProperty("endpoint").GetString());
            Assert.Equal(42, doc.RootElement.GetProperty("clipboard").GetProperty("futureClipboardOption").GetInt32());

            var reloaded = SettingsSerializer.LoadFromFile(path);
            Assert.Empty(reloaded.Issues);
            Assert.Equal("zh-Hans", reloaded.Settings.Language);
            Assert.Equal(ThemeMode.Dark, reloaded.Settings.ThemeMode);
            Assert.Equal(InterfaceSize.Large, reloaded.Settings.InterfaceSize);
            Assert.Equal(LiquidGlassIntensity.Subtle, reloaded.Settings.LiquidGlassIntensity);
            Assert.Equal(EscapeBehavior.CloseAndPopToRoot, reloaded.Settings.EscapeBehavior);
            Assert.Equal(["command:clipboard-history", "command:search-emoji", "command:quicklinks"], reloaded.Settings.CompactBarCommands);
            Assert.Equal([@"D:\PortableApps"], reloaded.Settings.AppSearchScopes);
            Assert.True(reloaded.Settings.HyperKeyEnabled);
            Assert.Equal(HyperKeySource.RightAlt, reloaded.Settings.HyperKeySource);
            Assert.True(reloaded.Settings.HyperKeyIncludeShift);
            Assert.Equal("Ctrl+Shift+V", reloaded.Settings.CommandHotkeys["command:clipboard-history"]);
            Assert.Equal(ClipboardRetention.ThirtyDays, reloaded.Settings.Clipboard.Retention);
            Assert.True(reloaded.Settings.Clipboard.OcrEnabled);
            Assert.Equal(ClipboardDefaultAction.PastePlainText, reloaded.Settings.Clipboard.DefaultAction);
            Assert.True(reloaded.Settings.Snippets.Enabled);
            Assert.Equal(@"D:\Snippets", reloaded.Settings.Snippets.FolderPath);
            Assert.False(reloaded.Settings.Quicklinks.ConfirmDelete);
            Assert.Equal(CalculatorNumberFormat.Plain, reloaded.Settings.Calculator.NumberFormat);
            Assert.Equal(EmojiSkinTone.Medium, reloaded.Settings.Emoji.SkinTone);
            Assert.Equal(9, reloaded.Settings.Emoji.GridColumns);
            Assert.True(reloaded.Settings.FileSearch.IncludeHidden);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DeserializerIsolatesInvalidValuesAndClampsRanges()
    {
        const string messyJson = """
        {
          "hotkey": "Win+Alt+Space",
          "popToRootSeconds": "not-an-int",
          "windowMode": "gigantic",
          "compactBarCommands": ["a", "b", "c", "d", "e"],
          "emoji": {
            "gridColumns": 99
          }
        }
        """;

        var result = SettingsSerializer.Deserialize(messyJson);

        Assert.Equal("Win+Alt+Space", result.Settings.Hotkey);
        Assert.Equal(90, result.Settings.PopToRootSeconds); // kept default
        Assert.Equal(WindowMode.Compact, result.Settings.WindowMode); // kept default
        Assert.Equal(["a", "b", "c", "d"], result.Settings.CompactBarCommands); // clamped to 4
        Assert.Equal(EmojiSettings.MaxGridColumns, result.Settings.Emoji.GridColumns); // clamped to 10
        Assert.True(result.Issues.Count >= 4);

        var broken = SettingsSerializer.Deserialize("{ broken json");
        Assert.Single(broken.Issues);
        Assert.Equal("Alt+Space", broken.Settings.Hotkey);
    }

    [Fact]
    public void DeserializerAcceptsGroupedSectionSyntaxAsWellAsTopLevelKeys()
    {
        const string groupedJson = """
        {
          "general": {
            "language": "zh-CN",
            "popToRootSeconds": 45
          },
          "appearance": {
            "themeMode": "dark",
            "windowMode": "expanded"
          },
          "hotkeys": {
            "hyperKeyEnabled": true,
            "hyperKeySource": "rightCtrl"
          }
        }
        """;

        var result = SettingsSerializer.Deserialize(groupedJson);
        Assert.Empty(result.Issues);
        Assert.Equal("zh-Hans", result.Settings.Language);
        Assert.Equal(45, result.Settings.PopToRootSeconds);
        Assert.Equal(ThemeMode.Dark, result.Settings.ThemeMode);
        Assert.Equal(WindowMode.Expanded, result.Settings.WindowMode);
        Assert.True(result.Settings.HyperKeyEnabled);
        Assert.Equal(HyperKeySource.RightCtrl, result.Settings.HyperKeySource);
    }

    [Fact]
    public void SettingsDiffDetectsChangedPathsAndAffectedSectionsForHotReload()
    {
        var before = new SpotrightSettings();
        var after = before.Clone();

        var emptyDiff = SettingsDiff.Compute(before, after);
        Assert.False(emptyDiff.HasChanges);
        Assert.Equal(SettingsSection.None, emptyDiff.ChangedSections);

        after.ThemeMode = ThemeMode.Light;
        after.CommandHotkeys["command:clipboard-history"] = "Ctrl+Shift+V";
        after.Clipboard.Retention = ClipboardRetention.SevenDays;
        after.Emoji.GridColumns = 10;

        var diff = SettingsDiff.Compute(before, after);
        Assert.True(diff.HasChanges);
        Assert.True(diff.Affects(SettingsSection.Appearance));
        Assert.True(diff.Affects(SettingsSection.HotKeys));
        Assert.True(diff.Affects(SettingsSection.Clipboard));
        Assert.True(diff.Affects(SettingsSection.Emoji));
        Assert.False(diff.Affects(SettingsSection.FileSearch));
        Assert.Contains(diff.Changes, c => c.Path == "themeMode");
        Assert.Contains(diff.Changes, c => c.Path == "commandHotkeys.command:clipboard-history");
        Assert.Contains(diff.Changes, c => c.Path == "clipboard.retention");
        Assert.Contains(diff.Changes, c => c.Path == "emoji.gridColumns");
    }

    [Fact]
    public void LauncherCustomizationStorePersistsAliasesHiddenAndHotkeysWithConflictDetection()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spotright-custom-{Guid.NewGuid():N}.json");
        try
        {
            var store = new LauncherCustomizationStore(path);
            store.SetAlias("app:vscode", "code");
            store.SetHidden("app:edge", true);
            store.SetHotkey("command:clipboard-history", "Ctrl+Shift+V");
            store.SetHotkey("app:vscode", "Alt+C");

            Assert.Equal("code", store.GetAlias("app:vscode"));
            Assert.True(store.IsHidden("app:edge"));
            Assert.Equal("Ctrl+Shift+V", store.GetHotkey("command:clipboard-history"));

            // Conflict check normalizes modifier order and spelling.
            Assert.Equal("command:clipboard-history", store.FindHotkeyConflict("Shift+Control+v", excludingEntryId: "app:notepad"));
            Assert.Null(store.FindHotkeyConflict("Shift+Control+v", excludingEntryId: "command:clipboard-history"));

            // Snapshot is immutable.
            var snap = store.TakeSnapshot();
            store.SetAlias("app:vscode", "vsc");
            Assert.Equal("code", snap.GetAlias("app:vscode"));
            Assert.Equal("vsc", store.GetAlias("app:vscode"));

            // Reload from disk.
            var reloaded = new LauncherCustomizationStore(path);
            Assert.Equal("vsc", reloaded.GetAlias("app:vscode"));
            Assert.True(reloaded.IsHidden("app:edge"));
            Assert.Equal("Ctrl+Shift+V", reloaded.GetHotkey("command:clipboard-history"));

            // RemoveEntry cleans up all metadata for an entry.
            reloaded.RemoveEntry("app:vscode");
            Assert.Null(reloaded.GetAlias("app:vscode"));
            Assert.Null(reloaded.GetHotkey("app:vscode"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void WindowsSettingsCatalogHasRichBilingualCoverageAndSearch()
    {
        var all = WindowsSettingsCatalog.All;
        Assert.True(all.Count >= 45, $"Expected at least 45 Windows settings entries, got {all.Count}.");
        Assert.Equal(all.Count, all.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, e =>
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Name));
            Assert.False(string.IsNullOrWhiteSpace(e.ChineseName));
            Assert.False(string.IsNullOrWhiteSpace(e.Target));
            Assert.False(string.IsNullOrWhiteSpace(e.IconGlyph));
        });

        // English queries.
        Assert.Contains(WindowsSettingsCatalog.Search("display").Take(3), e => e.Id == "display");
        Assert.Contains(WindowsSettingsCatalog.Search("bluetooth").Take(3), e => e.Id == "bluetooth");
        Assert.Contains(WindowsSettingsCatalog.Search("dark mode").Take(3), e => e.Id == "colors-dark-mode");
        Assert.Contains(WindowsSettingsCatalog.Search("windows update").Take(3), e => e.Id == "windows-update");
        Assert.Contains(WindowsSettingsCatalog.Search("environment variables").Take(3), e => e.Id == "environment-variables");
        Assert.Contains(WindowsSettingsCatalog.Search("task manager").Take(3), e => e.Id == "task-manager");

        // Simplified Chinese & Pinyin queries.
        Assert.Contains(WindowsSettingsCatalog.Search("蓝牙").Take(3), e => e.Id == "bluetooth");
        Assert.Contains(WindowsSettingsCatalog.Search("lanya").Take(3), e => e.Id == "bluetooth");
        Assert.Contains(WindowsSettingsCatalog.Search("深色模式").Take(3), e => e.Id == "colors-dark-mode");
        Assert.Contains(WindowsSettingsCatalog.Search("环境变量").Take(3), e => e.Id == "environment-variables");
        Assert.Contains(WindowsSettingsCatalog.Search("任务管理器").Take(3), e => e.Id == "task-manager");
        Assert.Contains(WindowsSettingsCatalog.Search("设备管理器").Take(3), e => e.Id == "device-manager");
    }
}
