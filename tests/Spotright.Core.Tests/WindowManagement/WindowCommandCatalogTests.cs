using Spotright.Core.Search;
using Spotright.Core.WindowManagement;

namespace Spotright.Core.Tests.WindowManagement;

public class WindowCommandCatalogTests
{
    [Fact]
    public void CatalogContainsExact39CommandsMatchingEnumAndCategoryCounts()
    {
        var enumValues = Enum.GetValues<WindowCommandId>();
        Assert.Equal(39, enumValues.Length);
        Assert.Equal(39, WindowCommandCatalog.All.Count);

        // Exact category counts: 4 + 4 + 2 + 5 + 11 + 10 + 1 + 2 = 39.
        Assert.Equal(4, WindowCommandCatalog.ByCategory(WindowCommandCategory.Halves).Count);
        Assert.Equal(4, WindowCommandCatalog.ByCategory(WindowCommandCategory.Quarters).Count);
        Assert.Equal(2, WindowCommandCatalog.ByCategory(WindowCommandCategory.Fourths).Count);
        Assert.Equal(5, WindowCommandCatalog.ByCategory(WindowCommandCategory.Thirds).Count);
        Assert.Equal(11, WindowCommandCatalog.ByCategory(WindowCommandCategory.Sizing).Count);
        Assert.Equal(10, WindowCommandCatalog.ByCategory(WindowCommandCategory.Moving).Count);
        Assert.Single(WindowCommandCatalog.ByCategory(WindowCommandCategory.Fullscreen));
        Assert.Equal(2, WindowCommandCatalog.ByCategory(WindowCommandCategory.VirtualDesktops).Count);

        var slugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in enumValues)
        {
            var info = WindowCommandCatalog.Get(id);
            Assert.Equal(id, info.Id);
            Assert.False(string.IsNullOrWhiteSpace(info.Slug));
            Assert.True(slugs.Add(info.Slug), $"Duplicate slug '{info.Slug}'.");
            Assert.False(string.IsNullOrWhiteSpace(info.Name));
            Assert.False(string.IsNullOrWhiteSpace(info.ChineseName));
            Assert.False(string.IsNullOrWhiteSpace(info.Glyph));
            Assert.NotEmpty(info.Keywords);
            Assert.NotEmpty(info.ChineseKeywords);
            Assert.NotNull(info.SearchProfile);
            Assert.Equal($"window:{info.Slug}", info.EntryId);
        }
    }

    [Fact]
    public void FindBySlugResolvesRawSlugAndPrefixedEntryIdCaseInsensitively()
    {
        var left = WindowCommandCatalog.FindBySlug("left-half");
        Assert.NotNull(left);
        Assert.Equal(WindowCommandId.LeftHalf, left.Id);

        var prefixed = WindowCommandCatalog.FindBySlug("  WINDOW:Top-Right-Quarter  ");
        Assert.NotNull(prefixed);
        Assert.Equal(WindowCommandId.TopRightQuarter, prefixed.Id);

        Assert.Null(WindowCommandCatalog.FindBySlug("does-not-exist"));
        Assert.Null(WindowCommandCatalog.FindBySlug("   "));
    }

    [Fact]
    public void SearchSupportsEnglishChineseAndPinyinQueries()
    {
        var en = WindowCommandCatalog.Search("left half");
        Assert.NotEmpty(en);
        Assert.Equal(WindowCommandId.LeftHalf, en[0].Id);

        var zh = WindowCommandCatalog.Search("左半屏");
        Assert.NotEmpty(zh);
        Assert.Equal(WindowCommandId.LeftHalf, zh[0].Id);

        var pinyin = WindowCommandCatalog.Search("zuidahua", SearchSensitivity.Medium);
        Assert.Contains(pinyin, c => c.Id == WindowCommandId.Maximize);

        var empty = WindowCommandCatalog.Search(string.Empty, limit: 10);
        Assert.Equal(10, empty.Count);
    }

    [Fact]
    public void ShortcutPresetsHaveUniqueValidChordsForAllFourBuiltInStyles()
    {
        var presets = Enum.GetValues<WindowShortcutPreset>();
        Assert.Equal(4, presets.Length);
        Assert.Equal(4, WindowShortcutPresets.All.Count);

        foreach (var preset in presets)
        {
            var map = WindowShortcutPresets.GetPreset(preset);
            Assert.True(map.Count >= 12, $"Preset {preset} should map core window commands.");

            // Every chord in a preset must be unique (no intra-preset hotkey conflicts).
            var seenChords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (cmd, chord) in map)
            {
                Assert.False(string.IsNullOrWhiteSpace(chord));
                Assert.Contains('+', chord);
                Assert.True(seenChords.Add(chord), $"Duplicate chord '{chord}' in preset {preset} for {cmd}.");
            }

            // Entry-ID map preserves count and uses canonical window:<slug> keys.
            var byEntry = WindowShortcutPresets.GetPresetByEntryId(preset);
            Assert.Equal(map.Count, byEntry.Count);
            Assert.All(byEntry.Keys, k => Assert.StartsWith("window:", k, StringComparison.Ordinal));
        }
    }
}
