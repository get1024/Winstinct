using Winstinct.Core.Quicklinks;
using Winstinct.Core.Search;

namespace Winstinct.Core.Tests.Quicklinks;

public class QuicklinkTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ExtractPlaceholdersParsesArgumentsAttributesAndBuiltInTokensInOrder()
    {
        const string template =
            "https://example.com/search?q={argument name=\"Query\" default=\"hello\" percent-encoded=\"true\"}&env={argument name=\"Env\" options=\"dev, staging, prod\"}&clip={clipboard | uppercase}&sel={selection}&d={date format=\"yyyy-MM-dd\"}&legacy={query}";

        var placeholders = QuicklinkTemplate.ExtractPlaceholders(template);

        Assert.Equal(6, placeholders.Count);

        Assert.Equal(QuicklinkPlaceholderKind.Argument, placeholders[0].Kind);
        Assert.Equal("Query", placeholders[0].Name);
        Assert.Equal("hello", placeholders[0].DefaultValue);
        Assert.True(placeholders[0].PercentEncoded);
        Assert.False(placeholders[0].IsRequired);

        Assert.Equal(QuicklinkPlaceholderKind.Argument, placeholders[1].Kind);
        Assert.Equal("Env", placeholders[1].Name);
        Assert.Equal(["dev", "staging", "prod"], placeholders[1].Options);
        Assert.True(placeholders[1].IsRequired);

        Assert.Equal(QuicklinkPlaceholderKind.Clipboard, placeholders[2].Kind);
        Assert.Equal(["uppercase"], placeholders[2].Modifiers);

        Assert.Equal(QuicklinkPlaceholderKind.Selection, placeholders[3].Kind);

        Assert.Equal(QuicklinkPlaceholderKind.Date, placeholders[4].Kind);
        Assert.Equal("yyyy-MM-dd", placeholders[4].Format);

        Assert.Equal(QuicklinkPlaceholderKind.Argument, placeholders[5].Kind);
        Assert.Equal("Query", placeholders[5].Name);
    }

    [Fact]
    public void ExtractArgumentsDeduplicatesAndRemainsRequiredIfAnyOccurrenceLacksDefault()
    {
        const string template =
            "https://example.com/{argument name=\"Repo\" default=\"winstinct\"}/compare/{argument name=\"Repo\"}?tab={argument name=\"Tab\" default=\"code\"}";

        var args = QuicklinkTemplate.ExtractArguments(template);

        Assert.Equal(2, args.Count);
        Assert.Equal("Repo", args[0].Name);
        Assert.True(args[0].IsRequired);
        Assert.Equal("Tab", args[1].Name);
        Assert.False(args[1].IsRequired);
    }

    [Fact]
    public void BuildTargetUrlEncodesQueryArgumentsAndAppliesModifiersBeforeEncoding()
    {
        const string template = "https://www.google.com/search?q={argument name=\"Query\" | trim | uppercase}&ref={clipboard}";
        var target = QuicklinkTemplate.BuildTarget(
            template,
            new Dictionary<string, string> { ["Query"] = "  c# & .net 10  " },
            clipboard: "a=b&c=d");

        Assert.Equal("https://www.google.com/search?q=C%23%20%26%20.NET%2010&ref=a%3Db%26c%3Dd", target);
    }

    [Fact]
    public void BuildTargetRespectsRawAndPercentEncodedFalseModifiers()
    {
        const string rawTemplate = "https://github.com/{argument name=\"Path\" | raw}";
        var rawTarget = QuicklinkTemplate.BuildTarget(
            rawTemplate,
            new Dictionary<string, string> { ["Path"] = "get1024/Winstinct/issues" });
        Assert.Equal("https://github.com/get1024/Winstinct/issues", rawTarget);

        const string attrTemplate = "https://github.com/{argument name=\"Path\" percent-encoded=\"false\"}";
        var attrTarget = QuicklinkTemplate.BuildTarget(
            attrTemplate,
            new Dictionary<string, string> { ["Path"] = "get1024/Winstinct" });
        Assert.Equal("https://github.com/get1024/Winstinct", attrTarget);
    }

    [Fact]
    public void BuildTargetSupportsUnnamedArgumentQueryAliasSelectionAliasAndDefaults()
    {
        var t1 = QuicklinkTemplate.BuildTarget(
            "https://bing.com/search?q={argument}",
            new Dictionary<string, string> { ["argument"] = "hello world" });
        Assert.Equal("https://bing.com/search?q=hello%20world", t1);

        var t2 = QuicklinkTemplate.BuildTarget(
            "https://bing.com/search?q={query}",
            new Dictionary<string, string> { ["query"] = "中文搜索" });
        Assert.Equal("https://bing.com/search?q=%E4%B8%AD%E6%96%87%E6%90%9C%E7%B4%A2", t2);

        var t3 = QuicklinkTemplate.BuildTarget(
            "https://translate.google.com/?text={selectedText}&lang={argument name=\"Lang\" default=\"zh-CN\"}",
            arguments: null,
            selection: "hello & welcome");
        Assert.Equal("https://translate.google.com/?text=hello%20%26%20welcome&lang=zh-CN", t3);
    }

    [Fact]
    public void BuildTargetExpandsHomeAndEnvVarsForLocalPathsWithoutUrlEncoding()
    {
        var tildeTarget = QuicklinkTemplate.BuildTarget(
            "~/Notes/{date format=\"yyyy-MM-dd\"} {argument name=\"Title\"}.md",
            new Dictionary<string, string> { ["Title"] = "My Meeting & Plan" },
            now: BaseTime,
            homeDirectory: @"C:\Users\Ada");

        Assert.Equal(@"C:\Users\Ada\Notes\2026-12-20 My Meeting & Plan.md", tildeTarget);

        var envTarget = QuicklinkTemplate.BuildTarget(
            @"%PROJECTS%\Winstinct\{argument name=""File""}",
            new Dictionary<string, string> { ["File"] = "README 100%.md" },
            getEnvironmentVariable: name => name == "PROJECTS" ? @"D:\Work" : null);

        Assert.Equal(@"D:\Work\Winstinct\README 100%.md", envTarget);
    }

    [Theory]
    [InlineData("https://github.com/get1024/Winstinct", QuicklinkDestinationKind.Web, "https://github.com/get1024/Winstinct")]
    [InlineData("github.com/search?q=test", QuicklinkDestinationKind.Web, "https://github.com/search?q=test")]
    [InlineData("localhost:3000/api", QuicklinkDestinationKind.Web, "https://localhost:3000/api")]
    [InlineData(@"C:\Users\Ada\Documents", QuicklinkDestinationKind.Path, @"C:\Users\Ada\Documents")]
    [InlineData(@"\\fileserver\shared\docs", QuicklinkDestinationKind.Path, @"\\fileserver\shared\docs")]
    [InlineData("smb://nas.local/media", QuicklinkDestinationKind.Network, "smb://nas.local/media")]
    [InlineData("ms-settings:display", QuicklinkDestinationKind.DeepLink, "ms-settings:display")]
    [InlineData("vscode://file/C:/src/app.cs", QuicklinkDestinationKind.DeepLink, "vscode://file/C:/src/app.cs")]
    [InlineData("not a link", QuicklinkDestinationKind.Invalid, "")]
    public void DetectDestinationClassifiesShapesAccurately(string input, QuicklinkDestinationKind expectedKind, string expectedNormalized)
    {
        var kind = QuicklinkTemplate.DetectDestination(input, out var normalized, homeDirectory: @"C:\Users\Ada");
        Assert.Equal(expectedKind, kind);
        Assert.Equal(expectedNormalized, normalized);
    }

    [Fact]
    public void ResolveReportsMissingArgumentsAndContextFlags()
    {
        var result = QuicklinkTemplate.Resolve(
            "https://example.com/{argument name=\"Org\"}/{argument name=\"Repo\" default=\"core\"}?c={clipboard}&s={selection}",
            arguments: new Dictionary<string, string>(),
            clipboard: "clip",
            selection: "sel");

        Assert.Equal(QuicklinkDestinationKind.Web, result.Kind);
        Assert.Equal(["Org"], result.MissingArguments);
        Assert.True(result.UsedClipboard);
        Assert.True(result.UsedSelection);
    }

    [Fact]
    public void StoreSupportsCrudPinOrderingPersistenceAndSearch()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winstinct-quicklinks-{Guid.NewGuid():N}.json");
        var now = BaseTime;
        try
        {
            var store = new QuicklinkStore(path, () => now);
            Assert.True(store.IsAvailable);

            var docs = store.Add(new QuicklinkEntry
            {
                Name = "Dotnet Docs",
                Link = "https://learn.microsoft.com/search/?terms={argument}",
                Keyword = "dn",
                IconGlyph = "\uE736",
            });

            now = now.AddMinutes(1);
            var gh = store.Add(new QuicklinkEntry
            {
                Name = "GitHub Issues",
                Link = "https://github.com/search?q={argument}&type=issues",
                Alias = "ghi",
                ShowInLauncher = true,
            });

            now = now.AddMinutes(1);
            var hidden = store.Add(new QuicklinkEntry
            {
                Name = "Internal Admin",
                Link = "https://admin.internal.local",
                ShowInLauncher = false,
            });

            // Pin GitHub Issues -> moves ahead of Dotnet Docs in canonical order.
            now = now.AddMinutes(1);
            store.TogglePin(gh.Id);
            Assert.Equal(gh.Id, store.All[0].Id);

            // Update preserves CreatedAt and updates UpdatedAt.
            now = now.AddMinutes(5);
            var updated = store.Update(docs with { Name = ".NET Documentation" });
            Assert.Equal(docs.CreatedAt, updated.CreatedAt);
            Assert.Equal(now, updated.UpdatedAt);

            // Updating a missing ID throws instead of silently recreating.
            Assert.Throws<KeyNotFoundException>(() =>
                store.Update(new QuicklinkEntry { Id = "missing", Name = "Ghost", Link = "https://example.com" }));

            // Duplicate gets a brand new ID and is unpinned.
            var copy = store.Duplicate(gh.Id);
            Assert.NotEqual(gh.Id, copy.Id);
            Assert.False(copy.IsPinned);

            // Search by exact alias and name; launcherOnly filters hidden entry.
            var byAlias = store.Search("ghi");
            Assert.Equal(gh.Id, byAlias[0].Id);

            var launcherSearch = store.Search("Internal", launcherOnly: true);
            Assert.Empty(launcherSearch);
            var allSearch = store.Search("Internal", launcherOnly: false);
            Assert.Single(allSearch);
            Assert.Equal(hidden.Id, allSearch[0].Id);

            // Reload from disk verifies atomic persistence.
            var reloaded = new QuicklinkStore(path, () => now);
            Assert.True(reloaded.IsAvailable);
            Assert.Equal(store.All.Count, reloaded.All.Count);
            Assert.Equal(".NET Documentation", reloaded.Find(docs.Id)!.Name);
            Assert.True(reloaded.Find(gh.Id)!.IsPinned);

            // Delete removes and persists.
            Assert.True(reloaded.Delete(copy.Id));
            Assert.Null(reloaded.Find(copy.Id));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CorruptQuicklinksFileIsNeverDeletedOrOverwritten()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winstinct-quicklinks-corrupt-{Guid.NewGuid():N}.json");
        const string corruptContent = "{ not valid json !!!";
        try
        {
            File.WriteAllText(path, corruptContent);
            var store = new QuicklinkStore(path, () => BaseTime);

            Assert.False(store.IsAvailable);
            Assert.NotNull(store.LoadError);
            Assert.Empty(store.All);

            Assert.Throws<QuicklinkStorageException>(() =>
                store.Add(new QuicklinkEntry { Name = "Test", Link = "https://example.com" }));

            // File must survive byte-for-byte.
            Assert.Equal(corruptContent, File.ReadAllText(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ImportExportJsonMergesDeduplicatesAndSupportsBareArrays()
    {
        var source = new QuicklinkStore(null, () => BaseTime);
        var defaults = source.SeedDefaultsIfEmpty();
        Assert.True(defaults.Count >= 6);

        var exported = source.ExportJson();
        Assert.Contains("\"version\": 1", exported);
        Assert.Contains(@"https://www.google.com/search?q={argument name=\""Query\""}", exported);

        // Import into a target that already has Google Search (different link) and an identical GitHub link.
        var target = new QuicklinkStore(null, () => BaseTime);
        var existingGoogle = target.Add(new QuicklinkEntry
        {
            Id = "my-google",
            Name = "Google Search",
            Link = "https://google.com/?q={argument}",
        });

        var importResult = target.ImportJson(exported);
        Assert.Equal(defaults.Count - 1, importResult.ImportedCount);
        Assert.Equal(1, importResult.SkippedDuplicates);
        Assert.Equal(0, importResult.SkippedInvalid);
        Assert.All(importResult.Imported, e => Assert.NotEqual(existingGoogle.Id, e.Id));

        // Bare JSON array with intra-file duplicate and one invalid entry.
        const string bareArray = """
        [
          { "name": "Rust Docs", "link": "https://docs.rs/{argument}" },
          { "name": "Rust Docs", "link": "https://doc.rust-lang.org" },
          { "name": "", "link": "https://missing-name.example" }
        ]
        """;

        var bareResult = target.ImportJson(bareArray);
        Assert.Equal(1, bareResult.ImportedCount);
        Assert.Equal(1, bareResult.SkippedDuplicates);
        Assert.Equal(1, bareResult.SkippedInvalid);
        Assert.Contains(target.All, e => e.Name == "Rust Docs");
    }
}
