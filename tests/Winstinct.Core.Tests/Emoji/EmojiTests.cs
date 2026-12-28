using Winstinct.Core.Emoji;

namespace Winstinct.Core.Tests.Emoji;

public class EmojiTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CatalogIsRichUniqueCoversAllCategoriesAndDeveloperSymbols()
    {
        var all = EmojiCatalog.All;
        Assert.True(all.Count >= 350, $"Expected at least 350 entries, got {all.Count}.");

        // All glyphs must be unique.
        Assert.Equal(all.Count, all.Select(e => e.Glyph).Distinct(StringComparer.Ordinal).Count());

        // Every content category must be populated.
        EmojiCategory[] contentCategories =
        [
            EmojiCategory.Smileys,
            EmojiCategory.People,
            EmojiCategory.AnimalsNature,
            EmojiCategory.FoodDrink,
            EmojiCategory.TravelPlaces,
            EmojiCategory.Activities,
            EmojiCategory.Objects,
            EmojiCategory.Symbols,
            EmojiCategory.Flags,
        ];
        foreach (var cat in contentCategories)
        {
            Assert.NotEmpty(EmojiCatalog.ByCategory(cat));
        }

        // Essential developer & typography symbols must all be present.
        string[] requiredSymbols =
        [
            "←", "→", "↑", "↓", "↵", "⇥", "⌘", "⌃", "⌥", "⇧",
            "±", "×", "÷", "≠", "≈", "≤", "≥", "∞", "√",
            "…", "—", "–", "•", "·", "©", "®", "™",
            "€", "£", "¥", "₹", "₩", "₿",
        ];
        foreach (var sym in requiredSymbols)
        {
            var found = EmojiCatalog.FindByGlyph(sym);
            Assert.NotNull(found);
            Assert.True(found.IsSymbol);
        }
    }

    [Fact]
    public void ApplySkinToneHandlesSimpleVs16ZwjAndNonTonedEmoji()
    {
        // Simple skin-tone-capable emoji across all 5 Fitzpatrick modifiers.
        Assert.Equal("👍🏻", EmojiSkinTones.ApplySkinTone("👍", EmojiSkinTone.Light));
        Assert.Equal("👍🏼", EmojiSkinTones.ApplySkinTone("👍", EmojiSkinTone.MediumLight));
        Assert.Equal("👍🏽", EmojiSkinTones.ApplySkinTone("👍", EmojiSkinTone.Medium));
        Assert.Equal("👍🏾", EmojiSkinTones.ApplySkinTone("👍", EmojiSkinTone.MediumDark));
        Assert.Equal("👍🏿", EmojiSkinTones.ApplySkinTone("👍", EmojiSkinTone.Dark));

        // Replacing an existing modifier never stacks modifiers.
        Assert.Equal("👍🏿", EmojiSkinTones.ApplySkinTone("👍🏻", EmojiSkinTone.Dark));
        Assert.Equal("👍", EmojiSkinTones.ApplySkinTone("👍🏽", EmojiSkinTone.Default));

        // VS-16 text-default emoji replaces U+FE0F with modifier, and restores U+FE0F on Default.
        Assert.Equal("\u270C\U0001F3FB", EmojiSkinTones.ApplySkinTone("✌️", EmojiSkinTone.Light));
        Assert.Equal("✌️", EmojiSkinTones.ApplySkinTone("\u270C\U0001F3FB", EmojiSkinTone.Default));

        // ZWJ sequence inserts modifier right after the base person before U+200D.
        Assert.Equal("👨🏽‍💻", EmojiSkinTones.ApplySkinTone("👨‍💻", EmojiSkinTone.Medium));
        Assert.Equal("👨‍💻", EmojiSkinTones.ApplySkinTone("👨🏽‍💻", EmojiSkinTone.Default));

        // Non-toned emoji and symbols are left completely untouched.
        Assert.Equal("🔥", EmojiSkinTones.ApplySkinTone("🔥", EmojiSkinTone.Dark));
        Assert.Equal("😀", EmojiSkinTones.ApplySkinTone("😀", EmojiSkinTone.Light));
        Assert.Equal("🚀", EmojiSkinTones.ApplySkinTone("🚀", EmojiSkinTone.Medium));
        Assert.Equal("←", EmojiSkinTones.ApplySkinTone("←", EmojiSkinTone.MediumDark));
        Assert.Equal("€", EmojiSkinTones.ApplySkinTone("€", EmojiSkinTone.Dark));
    }

    [Theory]
    [InlineData("fire", "🔥")]
    [InlineData(":fire:", "🔥")]
    [InlineData("check", "✅")]
    [InlineData("rocket", "🚀")]
    [InlineData("heart", "❤️")]
    [InlineData(":+1:", "👍")]
    [InlineData("huo", "🔥")]
    [InlineData("火", "🔥")]
    [InlineData("火箭", "🚀")]
    [InlineData("huojian", "🚀")]
    [InlineData("对勾", "✅")]
    [InlineData("duigou", "✅")]
    [InlineData("笑哭", "😂")]
    [InlineData("xiaoku", "😂")]
    [InlineData("bitcoin", "₿")]
    [InlineData("euro", "€")]
    [InlineData("infinity", "∞")]
    public void SearchFindsBilingualEnglishChinesePinyinAndSymbolQueries(string query, string expectedTopGlyph)
    {
        var results = EmojiCatalog.Search(query, limit: 10);
        Assert.NotEmpty(results);
        Assert.Contains(results.Take(3), e => e.Glyph == expectedTopGlyph);
    }

    [Fact]
    public void SearchSupportsExactTopRankForSignatureQueriesAndCategoryFiltering()
    {
        Assert.Equal("🔥", EmojiCatalog.Search("fire")[0].Glyph);
        Assert.Equal("🔥", EmojiCatalog.Search("火")[0].Glyph);
        Assert.Equal("🚀", EmojiCatalog.Search("rocket")[0].Glyph);
        Assert.Equal("🚀", EmojiCatalog.Search("火箭")[0].Glyph);
        Assert.Equal("😂", EmojiCatalog.Search("笑哭")[0].Glyph);
        Assert.Equal("✅", EmojiCatalog.Search("对勾")[0].Glyph);

        var onlySymbols = EmojiCatalog.Search("arrow", EmojiCategory.Symbols);
        Assert.NotEmpty(onlySymbols);
        Assert.All(onlySymbols, e => Assert.Equal(EmojiCategory.Symbols, e.Category));
    }

    [Fact]
    public void UsageStorePersistsFrequencyRecencyPinsOrderAndSkinTone()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winstinct-emoji-{Guid.NewGuid():N}.json");
        var now = BaseTime;
        try
        {
            var store = new EmojiUsageStore(path, () => now);
            store.SetSkinTone(EmojiSkinTone.Medium);

            // Recording a toned glyph normalizes to base glyph.
            store.RecordUse("👍🏽");
            now = now.AddMinutes(1);
            store.RecordUse("👍");
            now = now.AddMinutes(1);
            store.RecordUse("🚀");

            Assert.Equal(2, store.Frequent.GetCount("👍"));
            Assert.Equal("👍", store.MostFrequent()[0].Glyph);
            Assert.Equal("🚀", store.MostRecent()[0].Glyph);

            // Pinning preserves user order and supports reordering.
            Assert.True(store.Pin("🔥"));
            Assert.True(store.Pin("🚀"));
            Assert.True(store.Pin("✅"));
            Assert.False(store.Pin("🔥")); // duplicate pin no-op
            Assert.Equal(["🔥", "🚀", "✅"], store.PinnedGlyphs);

            Assert.True(store.MovePin("✅", -1));
            Assert.Equal(["🔥", "✅", "🚀"], store.PinnedGlyphs);

            Assert.True(store.Unpin("🔥"));
            Assert.Equal(["✅", "🚀"], store.PinnedGlyphs);

            // Reload from disk.
            var reloaded = new EmojiUsageStore(path, () => now);
            Assert.Equal(EmojiSkinTone.Medium, reloaded.PreferredSkinTone);
            Assert.Equal(["✅", "🚀"], reloaded.PinnedGlyphs);
            Assert.Equal(2, reloaded.Frequent.GetCount("👍"));
            Assert.True(reloaded.GetUsageBonus("👍") > reloaded.GetUsageBonus("🚀"));

            // FrequentlyUsed category view reflects usage store.
            var freqView = EmojiCatalog.ByCategory(EmojiCategory.FrequentlyUsed, reloaded);
            Assert.Equal(["🚀", "👍"], freqView.Select(e => e.Glyph));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void StandaloneFrequentAndPinnedStoresPersistIndependently()
    {
        var freqPath = Path.Combine(Path.GetTempPath(), $"winstinct-freq-{Guid.NewGuid():N}.json");
        var pinPath = Path.Combine(Path.GetTempPath(), $"winstinct-pin-{Guid.NewGuid():N}.json");
        try
        {
            var freq = new FrequentEmojiStore(freqPath, () => BaseTime);
            freq.RecordUse("🔥");
            freq.RecordUse("🔥");

            var pin = new PinnedEmojiStore(pinPath);
            pin.Pin("🎉");
            pin.Pin("✨");

            Assert.Equal(2, new FrequentEmojiStore(freqPath, () => BaseTime).GetCount("🔥"));
            Assert.Equal(["🎉", "✨"], new PinnedEmojiStore(pinPath).PinnedGlyphs);
        }
        finally
        {
            if (File.Exists(freqPath)) File.Delete(freqPath);
            if (File.Exists(pinPath)) File.Delete(pinPath);
        }
    }
}
