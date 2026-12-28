using Winstinct.Core.Notes;
using Winstinct.Core.Search;

namespace Winstinct.Core.Tests.Notes;

public class NotesTests
{
    [Fact]
    public void DeriveTitleStripsMarkdownHashesAndWhitespaceWithUntitledFallback()
    {
        Assert.Equal("Project Plan", NoteMarkdown.DeriveTitle("# Project Plan\nBody text"));
        Assert.Equal("Deep Heading", NoteMarkdown.DeriveTitle("\n\n  ###   Deep Heading  \r\nMore"));
        Assert.Equal("Plain First Line", NoteMarkdown.DeriveTitle("  Plain First Line  "));
        Assert.Equal("会议记录", NoteMarkdown.DeriveTitle("## 会议记录\n讨论内容"));
        Assert.Equal("Second Line Title", NoteMarkdown.DeriveTitle("#   \nSecond Line Title"));

        Assert.Equal(NoteMarkdown.UntitledTitle, NoteMarkdown.DeriveTitle(""));
        Assert.Equal(NoteMarkdown.UntitledTitle, NoteMarkdown.DeriveTitle("   \r\n\t  "));
        Assert.Equal(NoteMarkdown.UntitledTitle, NoteMarkdown.DeriveTitle("####   "));
        Assert.Equal(NoteMarkdown.UntitledTitle, NoteMarkdown.DeriveTitle(null));
    }

    [Fact]
    public void CountWordsAndCharactersHandleLatinCjkMixedAndEmojiText()
    {
        Assert.Equal(0, NoteMarkdown.CountWords(""));
        Assert.Equal(0, NoteMarkdown.CountWords("   --- ### ... ，。！？ "));
        Assert.Equal(2, NoteMarkdown.CountWords("Hello world"));
        Assert.Equal(3, NoteMarkdown.CountWords("don't stop now"));
        Assert.Equal(4, NoteMarkdown.CountWords("你好世界"));
        Assert.Equal(5, NoteMarkdown.CountWords("こんにちは"));
        Assert.Equal(4, NoteMarkdown.CountWords("Winstinct 2026 发布!"));
        Assert.Equal(7, NoteMarkdown.CountWords("Hello 世界, C# 10 测试"));

        Assert.Equal(0, NoteMarkdown.CountCharacters(""));
        Assert.Equal(5, NoteMarkdown.CountCharacters("Hello"));
        Assert.Equal(4, NoteMarkdown.CountCharacters("你好世界"));
        Assert.Equal(4, NoteMarkdown.CountCharacters("Hi \U0001F600"));
        Assert.Equal(NoteMarkdown.CountCharacters("a\nb"), NoteMarkdown.CountCharacters("a\r\nb"));
        Assert.Equal(3, NoteMarkdown.CountCharacters("a\r\nb"));
    }

    [Fact]
    public void ToggleCheckboxAtLineFlipsTargetLineAndPreservesFormattingAndNewlines()
    {
        const string lfDoc = "# Tasks\n- [ ] Buy coffee\n  * [x] Ship Core\n+ [X] Review\nPlain line";
        var toggled0 = NoteMarkdown.ToggleCheckboxAtLine(lfDoc, 1);
        Assert.Equal("# Tasks\n- [x] Buy coffee\n  * [x] Ship Core\n+ [X] Review\nPlain line", toggled0);

        var toggled1 = NoteMarkdown.ToggleCheckboxAtLine(toggled0, 2);
        Assert.Equal("# Tasks\n- [x] Buy coffee\n  * [ ] Ship Core\n+ [X] Review\nPlain line", toggled1);

        var toggled2 = NoteMarkdown.ToggleCheckboxAtLine(toggled1, 3);
        Assert.Equal("# Tasks\n- [x] Buy coffee\n  * [ ] Ship Core\n+ [ ] Review\nPlain line", toggled2);

        // Non-checkbox lines and out-of-range indexes stay untouched.
        Assert.Equal(lfDoc, NoteMarkdown.ToggleCheckboxAtLine(lfDoc, 0));
        Assert.Equal(lfDoc, NoteMarkdown.ToggleCheckboxAtLine(lfDoc, 4));
        Assert.Equal(lfDoc, NoteMarkdown.ToggleCheckboxAtLine(lfDoc, -1));
        Assert.Equal(lfDoc, NoteMarkdown.ToggleCheckboxAtLine(lfDoc, 99));

        // CRLF preservation.
        const string crlfDoc = "- [ ] First\r\n- [x] Second\r\n";
        Assert.Equal("- [x] First\r\n- [x] Second\r\n", NoteMarkdown.ToggleCheckboxAtLine(crlfDoc, 0));
    }

    [Fact]
    public void ContinueListOnEnterAutoContinuesBulletsNumbersCheckboxesAndClearsEmptyMarkers()
    {
        var dash = NoteMarkdown.ContinueListOnEnter("- Buy milk");
        Assert.True(dash.ShouldContinue);
        Assert.False(dash.ClearCurrentLine);
        Assert.Equal("- ", dash.NextLinePrefix);

        var star = NoteMarkdown.ContinueListOnEnter("  * Nested item");
        Assert.True(star.ShouldContinue);
        Assert.Equal("  * ", star.NextLinePrefix);

        var ordered = NoteMarkdown.ContinueListOnEnter("1. First step");
        Assert.True(ordered.ShouldContinue);
        Assert.Equal("2. ", ordered.NextLinePrefix);

        var orderedParen = NoteMarkdown.ContinueListOnEnter("  9) Ninth");
        Assert.True(orderedParen.ShouldContinue);
        Assert.Equal("  10) ", orderedParen.NextLinePrefix);

        var uncheckedBox = NoteMarkdown.ContinueListOnEnter("- [ ] Write tests");
        Assert.True(uncheckedBox.ShouldContinue);
        Assert.Equal("- [ ] ", uncheckedBox.NextLinePrefix);

        var checkedBox = NoteMarkdown.ContinueListOnEnter("  - [x] Finished item");
        Assert.True(checkedBox.ShouldContinue);
        Assert.Equal("  - [ ] ", checkedBox.NextLinePrefix);

        // Empty list items should clear the bullet instead of repeating it.
        foreach (var emptyLine in new[] { "- ", "  * ", "1. ", "3) ", "- [ ] ", "  - [x]   " })
        {
            var clear = NoteMarkdown.ContinueListOnEnter(emptyLine);
            Assert.False(clear.ShouldContinue);
            Assert.True(clear.ClearCurrentLine);
            Assert.True(clear.Handled);
            Assert.Equal(string.Empty, clear.NextLinePrefix);
        }

        // Plain prose is not handled as a list.
        var plain = NoteMarkdown.ContinueListOnEnter("Just a sentence.");
        Assert.False(plain.Handled);
        Assert.Equal(ListContinuation.None, plain);
    }

    [Fact]
    public void SmartPasteUrlWrapsValidHttpAndHttpsLinksAndIgnoresInvalidInputs()
    {
        Assert.Equal("[Winstinct](https://winstinct.app)", NoteMarkdown.SmartPasteUrl("Winstinct", "https://winstinct.app"));
        Assert.Equal("[Docs](http://localhost:8080/docs)", NoteMarkdown.SmartPasteUrl("Docs", "  http://localhost:8080/docs  "));
        Assert.Equal(
            "[C Language](https://en.wikipedia.org/wiki/C_%28programming_language%29)",
            NoteMarkdown.SmartPasteUrl("C Language", "https://en.wikipedia.org/wiki/C_(programming_language)"));

        // Invalid or non-HTTP(S) pastes stay untouched.
        Assert.Equal("not a url", NoteMarkdown.SmartPasteUrl("Winstinct", "not a url"));
        Assert.Equal("ftp://files.example.com", NoteMarkdown.SmartPasteUrl("Files", "ftp://files.example.com"));
        Assert.Equal("javascript:alert(1)", NoteMarkdown.SmartPasteUrl("Click", "javascript:alert(1)"));
        Assert.Equal("https://winstinct.app", NoteMarkdown.SmartPasteUrl("", "https://winstinct.app"));
        Assert.Equal("https://winstinct.app", NoteMarkdown.SmartPasteUrl("   ", "https://winstinct.app"));
        Assert.Equal("https://winstinct.app", NoteMarkdown.SmartPasteUrl("Line 1\nLine 2", "https://winstinct.app"));
        Assert.Equal("https://new.example.com", NoteMarkdown.SmartPasteUrl("https://old.example.com", "https://new.example.com"));
    }

    [Fact]
    public void NoteStoreCrudPersistsPlainMarkdownWithoutFrontmatterAndSupportsSearch()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winstinct-notes-{Guid.NewGuid():N}");
        var now = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

        try
        {
            var store = new NoteStore(tempDir, () => now);
            Assert.Empty(store.LoadAll());

            var note1 = store.Create("# Release Checklist\n- [ ] Verify checksums\n- [ ] Publish binaries");
            Assert.Equal("Release Checklist", note1.Title);
            Assert.NotNull(note1.FilePath);
            Assert.True(File.Exists(note1.FilePath));
            // Plain .md with zero frontmatter.
            Assert.Equal("# Release Checklist\n- [ ] Verify checksums\n- [ ] Publish binaries", File.ReadAllText(note1.FilePath!));

            now = now.AddMinutes(5);
            var note2 = store.Create("## 架构设计备忘\n记录液态玻璃和离线词典方案。");

            now = now.AddMinutes(5);
            var updatedNote1 = store.Save(note1 with
            {
                Content = "# Final Release Checklist\n- [x] Verify checksums\n- [ ] Tag v2.0",
            });
            Assert.Equal("Final Release Checklist", updatedNote1.Title);
            Assert.Equal(now, updatedNote1.UpdatedAt);

            var loaded = store.LoadAll();
            Assert.Equal(2, loaded.Count);
            // Newest-updated note appears first.
            Assert.Equal(note1.Id, loaded[0].Id);
            Assert.Equal("Final Release Checklist", loaded[0].Title);
            Assert.Equal(note2.Id, loaded[1].Id);

            // Search by English title, body text, Chinese Han, and Pinyin.
            var titleHits = store.Search("Final Release", SearchSensitivity.Medium);
            Assert.NotEmpty(titleHits);
            Assert.Equal(note1.Id, titleHits[0].Id);

            var bodyHits = store.Search("checksums", SearchSensitivity.Medium);
            Assert.Contains(bodyHits, n => n.Id == note1.Id);

            var zhHits = store.Search("架构设计", SearchSensitivity.Medium);
            Assert.Contains(zhHits, n => n.Id == note2.Id);

            var pinyinHits = store.Search("jiagou", SearchSensitivity.Medium);
            Assert.Contains(pinyinHits, n => n.Id == note2.Id);

            // Path traversal IDs are safely rejected.
            Assert.Null(store.GetById("../outside"));
            Assert.False(store.Delete("../outside"));
            Assert.Throws<ArgumentException>(() => store.Save(note1 with { Id = "../escape" }));

            // Delete removes file cleanly.
            Assert.True(store.Delete(note1.Id));
            Assert.False(store.Delete(note1.Id));
            Assert.Null(store.GetById(note1.Id));
            Assert.Single(store.LoadAll());

            // Hidden dotfiles and non-.md files are ignored; deep body content beyond line 64 still matches Search.
            File.WriteAllText(Path.Combine(tempDir, ".hidden.md"), "# Secret");
            File.WriteAllText(Path.Combine(tempDir, "ignore.txt"), "Not markdown");
            var longLines = string.Join('\n', Enumerable.Range(1, 75).Select(i => i == 75 ? "NeedleTokenDeepInBody" : $"Filler line {i}"));
            var deepNote = store.Create($"# Deep Note\n{longLines}");
            Assert.Equal(2, store.LoadAll().Count);
            var deepHits = store.Search("NeedleTokenDeepInBody", SearchSensitivity.Medium);
            Assert.Contains(deepHits, n => n.Id == deepNote.Id);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
