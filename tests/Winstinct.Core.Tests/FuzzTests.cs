using Winstinct.Core.Launcher;
using Winstinct.Core.Search;

namespace Winstinct.Core.Tests;

/// <summary>Verifies fuzzy alignment, transliteration, sensitivity filtering, and ranking tie-breaks.</summary>
public class FuzzTests
{
    private static MatchOutcome? Match(string query, string title) =>
        LauncherMatch.Match(new SearchText(query, true), new SearchText(title, true));

    [Theory]
    [InlineData("s", "Safari", 4)]
    [InlineData("s", "Clipboard History", 2)]
    [InlineData("sa", "Safari", 6)]
    [InlineData("sa", "Slack", 5)]
    [InlineData("vsc", "Visual Studio Code", 8)]
    [InlineData("gc", "Google Chrome", 6)]
    [InlineData("ss", "System Settings", 6)]
    [InlineData("settings", "System Settings", 17)]
    [InlineData("sett", "System Settings", 9)]
    [InlineData("chrome", "Google Chrome", 13)]
    [InlineData("chrome", "Chrome Remote Desktop", 14)]
    [InlineData("olu", "Set Volume", 6)]
    [InlineData("code", "Xcode", 8)]
    [InlineData("code", "Visual Studio Code", 9)]
    [InlineData("sfr", "Safari", 6)]
    [InlineData("notes", "Search Notes", 11)]
    [InlineData("google chrome", "Google-Chrome", 28)]
    [InlineData("vs code", "Visual Studio Code", 16)]
    [InlineData("p", "TablePlus", 3)]
    [InlineData("p", "1Password", 3)]
    [InlineData("e", "HTMLEditor", 3)]
    [InlineData("l", "HTMLEditor", 2)]
    [InlineData("s", "CaféStack", 2)]
    public void TheAlignmentProducesThePinnedScore(string query, string title, int expected)
    {
        var outcome = Match(query, title);
        Assert.NotNull(outcome);
        Assert.False(outcome.Value.IsExact);
        Assert.Equal(expected, outcome.Value.Score);
    }

    [Fact]
    public void AlignmentDistinguishesExactNamesMissingLettersAndSeparators()
    {
        Assert.Equal(MatchOutcome.Exact, Match("brew", "Brew"));
        Assert.Equal(MatchOutcome.Exact, Match("微信", "微信"));
        Assert.Null(Match("xyz", "Safari"));
        Assert.Null(Match("safarix", "Safari"));
        Assert.Null(Match("", "Safari"));
        Assert.Equal(MatchOutcome.Scored(14, 1), Match("vs-code", "vscode"));
        Assert.Equal(MatchOutcome.Scored(8, 0), Match("a--", "a---"));
    }

    [Fact]
    public void JoiningSearchTextPreservesCamelCaseWordStarts()
    {
        var title = new SearchText("Search", true);
        var subtitle = new SearchText("OrbStack", true);
        Assert.Equal([10], title.JoinedWith(subtitle).Humps);
    }

    [Theory]
    [InlineData("olu", "Set Volume", SearchSensitivity.High, false)]
    [InlineData("olu", "Set Volume", SearchSensitivity.Medium, true)]
    [InlineData("code", "Xcode", SearchSensitivity.High, false)]
    [InlineData("code", "Xcode", SearchSensitivity.Medium, true)]
    [InlineData("pec", "Accessibility Inspector", SearchSensitivity.Medium, true)]
    [InlineData("vsc", "Visual Studio Code", SearchSensitivity.High, true)]
    [InlineData("chrome", "Google Chrome", SearchSensitivity.High, true)]
    [InlineData("stack", "OrbStack", SearchSensitivity.High, true)]
    [InlineData("password", "1Password", SearchSensitivity.High, true)]
    [InlineData("edit", "BBEdit", SearchSensitivity.High, true)]
    [InlineData("s", "Clipboard History", SearchSensitivity.Medium, false)]
    [InlineData("s", "Clipboard History", SearchSensitivity.Low, true)]
    [InlineData("sfr", "Safari", SearchSensitivity.Low, true)]
    [InlineData("wx", "微信", SearchSensitivity.High, true)]
    [InlineData("weixin", "微信", SearchSensitivity.High, true)]
    public void SensitivityFiltersTheAlignment(string query, string title, SearchSensitivity level, bool accepted)
    {
        var queryText = new SearchText(query, true);
        var result = LauncherMatch.Match(queryText, new SearchText(title, true));
        Assert.Equal(accepted, result is { } r && level.Accepts(r, queryText.Units.Length));
    }

    [Theory]
    [InlineData("微信", "wei xin")]
    [InlineData("网易云音乐", "wang yi yun yin le")]
    [InlineData("Safari浏览器", "safari liu lan qi")]
    [InlineData("Телеграм", "telegram")]
    [InlineData("メモ帳", "memo")]
    [InlineData("Café Noir", "cafe noir")]
    [InlineData("ｃａｆｅ", "cafe")]
    [InlineData("Visual Studio Code", "visual studio code")]
    [InlineData("\u200ESafari", "safari")]
    public void SearchTextFoldsAndRomanizesNames(string name, string expected)
    {
        Assert.Equal(expected, new SearchText(name, true).String);
    }

    [Fact]
    public void ProfileDropsRepeatedNamesAndPlaceholdersAndKeepsAlternateScripts()
    {
        var settings = new Entry("System Settings", alternates: ["System Settings", "系统设置"],
            keywords: ["ALTERNATE_NAME_1", "System Settings", "Preferences"]).Profile;
        Assert.Single(settings.AlternateTitles);
        Assert.Equal("系统设置", settings.AlternateTitles[0].String);
        Assert.Equal(["preferences"], settings.Keywords.Select(k => k.String));
    }

    [Fact]
    public void ADistinctSubtitleIsSearchableInBothOrders()
    {
        var command = new Entry("Search", subtitle: "Brew").Profile;
        Assert.Equal("brew", command.Subtitle?.String);
        Assert.Equal(["search brew", "brew search"], command.Keywords.Select(k => k.String));
        Assert.Null(new Entry("Zed", subtitle: "zed").Profile.Subtitle);
    }

    public static TheoryData<string, Entry[], string> SignalCases => new()
    {
        { "fig", [new Entry("Fig"), new Entry("Figma", alias: "fig")], "Figma" },
        { "brew", [new Entry("Brewer"), new Entry("Search", subtitle: "Brew")], "Search" },
        { "sp", [new Entry("Spotify"), new Entry("Arc", alias: "spaces")], "Arc" },
        { "ma", [new Entry("Search", subtitle: "Maps"), new Entry("Maps")], "Maps" },
        { "chat", [new Entry("ChatGPT"), new Entry("AI Chat", boosts: ["ai", "chat"])], "AI Chat" },
        { "chat", [new Entry("ChatGPT", frecency: 300), new Entry("AI Chat", frecency: 101, boosts: ["chat"])], "ChatGPT" },
        { "notes", [new Entry("Search Notes", frecency: 900, terms: ["notes"]), new Entry("Notes")], "Notes" },
        { "not", [new Entry("Not"), new Entry("Notes", frecency: 200, terms: ["not"])], "Notes" },
        { "sa", [new Entry("Safari"), new Entry("Slack", frecency: 150, terms: ["sa"])], "Slack" },
        { "s", [new Entry("Slack", frecency: 400), new Entry("Safari", frecency: 101, terms: ["safari"])], "Safari" },
        { "cale", [new Entry("Calendar"), new Entry("Fantastical", keywords: ["calendar"], frecency: 150, terms: ["cal"])], "Fantastical" },
        { "cale", [new Entry("Calendar"), new Entry("Fantastical", keywords: ["calendar"], frecency: 150, terms: ["ca"])], "Calendar" },
        { "chrome", [new Entry("Google Chrome", frecency: 800), new Entry("Chrome Remote Desktop")], "Chrome Remote Desktop" },
        { "s", [new Entry("Safari"), new Entry("Slack", frecency: 200)], "Slack" },
        { "ap", [new Entry("AirPort Utility"), new Entry("App Store")], "App Store" },
        { "dev", [new Entry("Desk View", priority: 4), new Entry("Device Hub", priority: 1)], "Device Hub" },
        { "ap", [new Entry("App Store"), new Entry("AirPort Utility", frecency: 200)], "AirPort Utility" },
        { "settings", [new Entry("Winstinct Settings", priority: 3), new Entry("System Settings", priority: 4)], "System Settings" },
        { "wx", [new Entry("Wireshark"), new Entry("微信")], "微信" },
    };

    [Theory]
    [MemberData(nameof(SignalCases))]
    public void RankingSignalsPickTheWinner(string query, Entry[] entries, string first)
    {
        Assert.Equal(first, Entry.Ranked(query, entries).First());
    }

    [Fact]
    public void ALaterAliasWordHelpsOnlyWhenItsScoreIsStrongEnough()
    {
        var appearance = new Entry("Toggle System Appearance", alias: "toggle light / dark");
        Assert.Equal(["Toggle System Appearance"], Entry.Ranked("dark", [new Entry("Safari"), appearance]));
        Assert.Equal(["Darkroom", "Toggle System Appearance"], Entry.Ranked("dark", [appearance, new Entry("Darkroom")]));
        Assert.Empty(Entry.Ranked("term", [new Entry("Ghostty", alias: "myterm")]));
    }

    [Fact]
    public void NamesAndAlternateTitlesRankWhileKeywordsOnlyFind()
    {
        Assert.Equal(["Item 2", "Item 10"], Entry.Ranked("item", [new Entry("Item 10"), new Entry("Item 2")]));
        Assert.Equal(["iCal Import", "Calendar"],
            Entry.Ranked("ical", [new Entry("Calendar", keywords: ["iCal"]), new Entry("iCal Import")]));
        Assert.Equal(["系统设置", "Utility"],
            Entry.Ranked("sys", [new Entry("Utility", keywords: ["sysadmin"]), new Entry("系统设置", alternates: ["System Settings"])]));
    }

    [Fact]
    public void BrowseOrderPrefersUsageThenAliasThenKindThenTitle()
    {
        Entry[] entries =
        [
            new("Zed"), new("Arc", alias: "a"), new("Maps", frecency: 300), new("Books", priority: 4),
            new("Calendar"),
        ];
        var order = LauncherOrder.ByUsage(entries, e => e.Signals).Select(e => e.Name);
        Assert.Equal(["Maps", "Arc", "Books", "Calendar", "Zed"], order);
    }
}

/// <summary>A lightweight launcher entry fixture built from plain values for unit tests.</summary>
public sealed class Entry(
    string name, string[]? alternates = null, string? subtitle = null, string[]? keywords = null,
    string? alias = null, double frecency = 1, string[]? terms = null, int priority = 0, string[]? boosts = null)
{
    public string Name => name;

    public SearchProfile Profile { get; } = EntryNaming.Profile(new EntryNaming.Sources(name)
    {
        AlternateTitles = alternates ?? [],
        Subtitle = subtitle,
        Keywords = keywords ?? [],
    });

    public LauncherOrder.Signals Signals { get; } = new(
        alias is null ? null : new SearchText(alias, false),
        new LauncherUsage(frecency, terms ?? []), priority, name)
    {
        BoostedTerms = new HashSet<string>(boosts ?? []),
    };

    public static List<string> Ranked(string query, IReadOnlyList<Entry> entries) =>
        LauncherOrder.Ranked(entries, new LauncherOrder.Query(query), SearchSensitivity.High, 200,
            e => e.Profile, e => e.Signals).Select(e => e.Name).ToList();

    public override string ToString() => name;
}
