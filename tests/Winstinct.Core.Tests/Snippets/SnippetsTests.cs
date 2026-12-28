using System.Globalization;
using Winstinct.Core.Snippets;

namespace Winstinct.Core.Tests.Snippets;

public class SnippetsTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 5, 10, 14, 35, 20, TimeSpan.Zero);

    // MARK: - TemplateEngine

    [Fact]
    public void TemplateEngineExpandsAllBuiltInTokensAndDateArithmetic()
    {
        var uuidSeq = 0;
        var context = new TemplateContext
        {
            Clipboard = "  hello world  ",
            ClipboardHistory = ["  hello world  ", "older clip"],
            Selection = "selected text",
            Now = FixedNow,
            Culture = CultureInfo.InvariantCulture,
            NextUuid = () => $"00000000-0000-0000-0000-00000000000{++uuidSeq}",
            NextRandomInt = (min, max) => min + (max - min) / 2,
        };

        Assert.Equal("  hello world  ", TemplateEngine.Expand("{clipboard}", context).Text);
        Assert.Equal("older clip", TemplateEngine.Expand("{clipboard offset=1}", context).Text);
        Assert.Equal("HELLO WORLD", TemplateEngine.Expand("{clipboard | trim | uppercase}", context).Text);

        var selResult = TemplateEngine.Expand("Quote: {selection}", context);
        Assert.Equal("Quote: selected text", selResult.Text);
        Assert.True(selResult.ReadsSelection);

        Assert.Equal("2026-05-10", TemplateEngine.Expand("{date}", context).Text);
        Assert.Equal("2026-05-10", TemplateEngine.Expand("{date format=\"yyyy-MM-dd\"}", context).Text);
        Assert.Equal("2026-05-13", TemplateEngine.Expand("{date +3d}", context).Text);
        Assert.Equal("2026-04-26", TemplateEngine.Expand("{date -2w}", context).Text);
        Assert.Equal("2026-06-10", TemplateEngine.Expand("{date +1M}", context).Text);
        Assert.Equal("2027-05-08", TemplateEngine.Expand("{date +1y -2d format=\"yyyy-MM-dd\"}", context).Text);
        Assert.Equal("2026-05-13", TemplateEngine.Expand("{date offset=\"+3d\"}", context).Text);

        Assert.Equal("14:35", TemplateEngine.Expand("{time}", context).Text);
        Assert.Equal("14:35:20", TemplateEngine.Expand("{time format=\"HH:mm:ss\"}", context).Text);
        Assert.Equal("17:05", TemplateEngine.Expand("{time +2h +30m}", context).Text);
        Assert.Equal("2026-05-10 14:35", TemplateEngine.Expand("{datetime}", context).Text);
        Assert.Equal("Sunday", TemplateEngine.Expand("{day}", context).Text);

        Assert.Equal(
            "00000000-0000-0000-0000-000000000001 / 00000000-0000-0000-0000-000000000002",
            TemplateEngine.Expand("{uuid} / {uuid}", context).Text);

        Assert.Equal("50", TemplateEngine.Expand("{random 1..100}", context).Text);
        Assert.Equal("0", TemplateEngine.Expand("{random -10..10}", context).Text);
        Assert.Equal("499999", TemplateEngine.Expand("{random}", context).Text);

        // Live Random.Shared range check when NextRandomInt is not injected.
        var liveRand = int.Parse(TemplateEngine.Expand("{random 10..20}", new TemplateContext()).Text, CultureInfo.InvariantCulture);
        Assert.InRange(liveRand, 10, 20);
    }

    [Fact]
    public void TemplateEngineComputesExactUtf16CursorOffsetFromEnd()
    {
        var context = new TemplateContext { Now = FixedNow };

        var middle = TemplateEngine.Expand("Hello {cursor}World", context);
        Assert.Equal("Hello World", middle.Text);
        Assert.Equal(5, middle.CursorOffsetFromEnd);

        var start = TemplateEngine.Expand("{cursor}Hello", context);
        Assert.Equal("Hello", start.Text);
        Assert.Equal(5, start.CursorOffsetFromEnd);

        var end = TemplateEngine.Expand("Hello {cursor}", context);
        Assert.Equal("Hello ", end.Text);
        Assert.Equal(0, end.CursorOffsetFromEnd);

        var none = TemplateEngine.Expand("Plain text", context);
        Assert.Null(none.CursorOffsetFromEnd);

        // First cursor wins; all cursor markers are removed.
        var multiple = TemplateEngine.Expand("A{cursor}BC{cursor}D", context);
        Assert.Equal("ABCD", multiple.Text);
        Assert.Equal(3, multiple.CursorOffsetFromEnd);

        // Emoji surrogate pair after cursor counts as 2 UTF-16 code units plus '!' = 3.
        var surrogate = TemplateEngine.Expand("Hi {cursor}\U0001F600!", context);
        Assert.Equal("Hi \U0001F600!", surrogate.Text);
        Assert.Equal(3, surrogate.CursorOffsetFromEnd);
    }

    [Fact]
    public void TemplateEngineExtractsAndResolvesArgumentsWithoutReexpandingValues()
    {
        const string template =
            "Hi {argument name=\"Recipient\"}, welcome to {argument name=\"Project\" default=\"Winstinct\"}! " +
            "Role: {argument name=\"Role\" options=\"Dev, PM, Design\"}. Bye {argument name=\"Recipient\"}!";

        var extracted = TemplateEngine.ExtractArguments(template);
        Assert.Equal(3, extracted.Count);
        Assert.Equal("Recipient", extracted[0].Name);
        Assert.False(extracted[0].IsOptional);
        Assert.Equal("Project", extracted[1].Name);
        Assert.True(extracted[1].IsOptional);
        Assert.Equal("Winstinct", extracted[1].DefaultValue);
        Assert.Equal("Role", extracted[2].Name);
        Assert.Equal(["Dev", "PM", "Design"], extracted[2].Options);

        // Without supplied arguments: Project uses default, Recipient & Role stay unresolved in first-appearance order.
        var partial = TemplateEngine.Expand(template, new TemplateContext { Now = FixedNow });
        Assert.Equal(["Recipient", "Role"], partial.UnresolvedArguments.Select(a => a.Name));
        Assert.Contains("welcome to Winstinct!", partial.Text);
        Assert.Contains("{argument name=\"Recipient\"}", partial.Text);

        // With supplied arguments containing literal token syntax: values must NOT be expanded again.
        var full = TemplateEngine.Expand(template, new TemplateContext
        {
            Now = FixedNow,
            Arguments = new Dictionary<string, string>
            {
                ["Recipient"] = "{date}",
                ["Role"] = "Dev",
            },
        });
        Assert.Empty(full.UnresolvedArguments);
        Assert.Equal("Hi {date}, welcome to Winstinct! Role: Dev. Bye {date}!", full.Text);
    }

    [Fact]
    public void TemplateEnginePreservesMalformedTokensAndGuardsNestedSnippetCycles()
    {
        var snippets = new List<SnippetEntry>
        {
            new() { Id = "sig", Name = "Signature", Content = "-- Ada {cursor}", Enabled = true },
            new() { Id = "a", Name = "CycleA", Content = "A:{snippet:CycleB}", Enabled = true },
            new() { Id = "b", Name = "CycleB", Content = "B:{snippet:CycleA}", Enabled = true },
        };

        var context = new TemplateContext { Now = FixedNow, Snippets = snippets };

        var nested = TemplateEngine.Expand("Body\n{snippet:Signature}!", context);
        Assert.Equal("Body\n-- Ada !", nested.Text);
        Assert.Equal(1, nested.CursorOffsetFromEnd);

        // Cycle breaks cleanly without stack overflow and leaves the cyclic reference visible.
        var cyclic = TemplateEngine.Expand("{snippet:CycleA}", context);
        Assert.Equal("A:B:{snippet:CycleA}", cyclic.Text);

        // Unknown / malformed tokens remain intact while valid neighbors still expand.
        var mixed = TemplateEngine.Expand("{unknown} {date +3x} {random 10..5} {date}", context);
        Assert.Equal("{unknown} {date +3x} {random 10..5} 2026-05-10", mixed.Text);

        // Modifiers: json-stringify & percent-encode.
        var ctx = new TemplateContext { Clipboard = "a \"b\"\nc" };
        Assert.Equal("a \\\"b\\\"\\nc", TemplateEngine.Expand("{clipboard | json-stringify}", ctx).Text);
        Assert.Equal("a%20%22b%22%0Ac", TemplateEngine.Expand("{clipboard | percent-encode}", ctx).Text);
    }

    // MARK: - SnippetMarkdownCodec & SnippetStore

    [Fact]
    public void MarkdownCodecRoundTripsAllFrontmatterFieldsAndPreservesBodyVerbatim()
    {
        var original = new SnippetEntry
        {
            Id = "snip-001",
            Name = "Meeting \"Notes\" \\ Weekly",
            Content = "\n# Notes\n\n---\nLine with emoji \U0001F680 and 中文\n\n",
            Keyword = ";notes",
            Enabled = true,
            AutoExpand = false,
            Shortcut = "Ctrl+Alt+N",
            Tags = ["work", "meeting notes", "会议"],
            CreatedAt = FixedNow,
            UpdatedAt = FixedNow.AddHours(2),
        };

        var markdown = SnippetMarkdownCodec.Serialize(original);
        var parsed = SnippetMarkdownCodec.Parse(markdown);

        Assert.Equal(original.Id, parsed.Id);
        Assert.Equal(original.Name, parsed.Name);
        Assert.Equal(original.Content, parsed.Content);
        Assert.Equal(original.Keyword, parsed.Keyword);
        Assert.Equal(original.Enabled, parsed.Enabled);
        Assert.Equal(original.AutoExpand, parsed.AutoExpand);
        Assert.Equal(original.Shortcut, parsed.Shortcut);
        Assert.Equal(original.Tags, parsed.Tags);
        Assert.Equal(original.CreatedAt, parsed.CreatedAt);
        Assert.Equal(original.UpdatedAt, parsed.UpdatedAt);
    }

    [Fact]
    public void MarkdownCodecSupportsHandEditedYamlAndPlainMarkdownFiles()
    {
        var plain = SnippetMarkdownCodec.Parse("Just raw template {date}", @"C:\snippets\daily-standup.md", FixedNow);
        Assert.Equal("Daily Standup", plain.Name);
        Assert.Equal("Just raw template {date}", plain.Content);
        Assert.True(plain.Enabled);
        Assert.True(plain.AutoExpand);

        const string blockListYaml = """
            ---
            name: Quick Greeting
            keyword: ;hi
            tags:
              - personal
              - email
            ---
            Hello there!
            """;
        var parsed = SnippetMarkdownCodec.Parse(blockListYaml, @"C:\snippets\quick-greeting.md", FixedNow);
        Assert.Equal("Quick Greeting", parsed.Name);
        Assert.Equal(";hi", parsed.Keyword);
        Assert.Equal(["personal", "email"], parsed.Tags);
        Assert.Equal("Hello there!", parsed.Content);

        Assert.Throws<FormatException>(() => SnippetMarkdownCodec.Parse("---\nname: \"unclosed\""));
        Assert.Equal("snippet-con", SnippetMarkdownCodec.Slugify("CON"));
        Assert.Equal("meeting-notes-2026", SnippetMarkdownCodec.Slugify("Meeting Notes! (2026)"));
    }

    [Fact]
    public void SnippetStoreSavesAtomicallyUpdatesInPlaceDeletesAndSearchesWithFuzzyAndPinyin()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winstinct-snippets-{Guid.NewGuid():N}");
        var now = FixedNow;
        try
        {
            var store = new SnippetStore(tempDir, () => now);
            Assert.Empty(store.LoadAll());

            var s1 = store.Save(new SnippetEntry
            {
                Name = "Work Email",
                Content = "ada@winstinct.dev",
                Keyword = ";email",
                Tags = ["contact", "work"],
            });
            var s2 = store.Save(new SnippetEntry
            {
                Name = "Work Email", // Duplicate name gets -2.md suffix
                Content = "ada.backup@winstinct.dev",
                Keyword = ";email2",
            });
            var s3 = store.Save(new SnippetEntry
            {
                Name = "会议记录",
                Content = "## 会议纪要 {date}",
                Keyword = ";hy",
                Tags = ["工作"],
            });
            var disabled = store.Save(new SnippetEntry
            {
                Name = "Deprecated Template",
                Content = "old",
                Keyword = ";old",
                Enabled = false,
            });

            Assert.EndsWith("work-email.md", s1.FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("work-email-2.md", s2.FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            // Editing s1 updates the same file in place and preserves CreatedAt while advancing UpdatedAt.
            now = now.AddMinutes(30);
            var s1Updated = store.Save(s1 with { Content = "ada.lovelace@winstinct.dev" });
            Assert.Equal(s1.FilePath, s1Updated.FilePath);
            Assert.Equal(s1.CreatedAt, s1Updated.CreatedAt);
            Assert.Equal(now, s1Updated.UpdatedAt);

            // A malformed file alongside valid files is surfaced as an issue without breaking LoadAll.
            File.WriteAllText(Path.Combine(tempDir, "broken.md"), "---\nname: \"unterminated");
            var (loaded, issues) = store.LoadAllWithIssues();
            Assert.Equal(4, loaded.Count);
            Assert.Single(issues);

            // Fuzzy English search & exact keyword match
            var emailHits = store.Search(";email");
            Assert.NotEmpty(emailHits);
            Assert.Equal(s1.Id, emailHits[0].Id);

            // Direct Chinese search
            var cjkHits = store.Search("会议");
            Assert.Single(cjkHits);
            Assert.Equal(s3.Id, cjkHits[0].Id);

            // Pinyin search via Winstinct.Core.Search (on Windows with icu.dll)
            var pinyinHits = store.Search("huiyi");
            Assert.Contains(pinyinHits, x => x.Id == s3.Id);

            // Disabled snippets excluded by default, included on demand.
            Assert.Empty(store.Search("Deprecated"));
            Assert.Single(store.Search("Deprecated", includeDisabled: true));

            // Delete removes file cleanly.
            Assert.True(store.Delete(disabled.Id));
            Assert.False(store.Delete(disabled.Id));
            Assert.Equal(3, store.LoadAll().Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    // MARK: - KeywordExpander

    [Fact]
    public void KeywordExpanderTriggersSymbolPrefixedImmediatelyAndWordBoundaryOnDelimiter()
    {
        var email = new SnippetEntry { Id = "1", Name = "Email", Content = "ada@example.com", Keyword = ";email", Enabled = true, AutoExpand = true };
        var shrug = new SnippetEntry { Id = "2", Name = "Shrug", Content = @"¯\_(ツ)_/¯", Keyword = ":shrug", Enabled = true, AutoExpand = true };
        var sig = new SnippetEntry { Id = "3", Name = "Signature", Content = "-- Ada", Keyword = "/sig", Enabled = true, AutoExpand = true };
        var atAt = new SnippetEntry { Id = "4", Name = "AtAt", Content = "ada@example.com", Keyword = "@@", Enabled = true, AutoExpand = true };
        var omw = new SnippetEntry { Id = "5", Name = "OMW", Content = "On my way!", Keyword = "omw", Enabled = true, AutoExpand = true };
        var noAuto = new SnippetEntry { Id = "6", Name = "Manual", Content = "manual", Keyword = ";man", Enabled = true, AutoExpand = false };
        var off = new SnippetEntry { Id = "7", Name = "Disabled", Content = "off", Keyword = ";off", Enabled = false, AutoExpand = true };

        var expander = new KeywordExpander([email, shrug, sig, atAt, omw, noAuto, off]);

        // Immediate symbol-prefixed matches (case-insensitive)
        var mEmail = Feed(expander, "Contact me at ;EMAIL");
        Assert.NotNull(mEmail);
        Assert.Equal(email.Id, mEmail.Snippet.Id);
        Assert.Equal(6, mEmail.BackspaceCount);
        Assert.Null(mEmail.TrailingDelimiter);

        var mShrug = Feed(expander, ":shrug");
        Assert.NotNull(mShrug);
        Assert.Equal(shrug.Id, mShrug.Snippet.Id);
        Assert.Equal(6, mShrug.BackspaceCount);
        Assert.Null(mShrug.TrailingDelimiter);

        var mSig = Feed(expander, "/sig");
        Assert.NotNull(mSig);
        Assert.Equal(4, mSig.BackspaceCount);

        var mAt = Feed(expander, "@@");
        Assert.NotNull(mAt);
        Assert.Equal(2, mAt.BackspaceCount);

        // Word-boundary keyword does not trigger before delimiter
        Assert.Null(Feed(expander, "omw"));
        var mOmwSpace = expander.OnCharacter(' ');
        Assert.NotNull(mOmwSpace);
        Assert.Equal(omw.Id, mOmwSpace.Snippet.Id);
        Assert.Equal(4, mOmwSpace.BackspaceCount); // "omw" + ' '
        Assert.Equal(' ', mOmwSpace.TrailingDelimiter);

        // Word-boundary keyword triggers on sentence punctuation after space or opening paren
        var mOmwPunct = Feed(expander, "Be there (OMW)");
        Assert.NotNull(mOmwPunct);
        Assert.Equal(omw.Id, mOmwPunct.Snippet.Id);
        Assert.Equal(4, mOmwPunct.BackspaceCount);
        Assert.Equal(')', mOmwPunct.TrailingDelimiter);

        // Must NOT trigger mid-word, with underscore/hyphen prefix, or inside an email address
        Assert.Null(Feed(expander, "fromw "));
        Assert.Null(Feed(expander, "my_omw "));
        Assert.Null(Feed(expander, "re-omw "));
        Assert.Null(Feed(expander, "omw@example.com "));
        Assert.Null(Feed(expander, "omw_test "));

        // Disabled or AutoExpand=false snippets never trigger
        Assert.Null(Feed(expander, ";man"));
        Assert.Null(Feed(expander, ";off"));
    }

    [Fact]
    public void KeywordExpanderHandlesBackspaceResetAndRingBufferCap()
    {
        var email = new SnippetEntry { Id = "1", Name = "Email", Content = "ada@example.com", Keyword = ";email", Enabled = true, AutoExpand = true };
        var expander = new KeywordExpander([email], maxBufferLength: 16);

        // Backspace repairs a typo mid-keyword
        Assert.Null(Feed(expander, ";emaz"));
        expander.OnBackspace();
        var match = Feed(expander, "il");
        Assert.NotNull(match);
        Assert.Equal(email.Id, match.Snippet.Id);

        // OnReset cancels partial keyword
        Assert.Null(Feed(expander, ";ema"));
        expander.OnReset();
        Assert.Empty(expander.CurrentBuffer);
        Assert.Null(Feed(expander, "il"));

        // Ring buffer caps memory while still matching keywords typed after long text
        Assert.Null(Feed(expander, new string('x', 50)));
        Assert.Equal(16, expander.CurrentBuffer.Length);
        var afterLong = Feed(expander, ";email");
        Assert.NotNull(afterLong);
        Assert.Equal(email.Id, afterLong.Snippet.Id);
    }

    private static KeywordMatch? Feed(KeywordExpander expander, string text)
    {
        KeywordMatch? last = null;
        foreach (var c in text)
        {
            var hit = expander.OnCharacter(c);
            if (hit is not null) last = hit;
        }
        return last;
    }
}
