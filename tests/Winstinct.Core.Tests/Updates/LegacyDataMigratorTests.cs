using System.Text.Json;
using Winstinct.Core.AI;
using Winstinct.Core.Clipboard;
using Winstinct.Core.CloudSync;
using Winstinct.Core.CustomCommands;
using Winstinct.Core.DeepLinks;
using Winstinct.Core.Launcher;
using Winstinct.Core.Quicklinks;
using Winstinct.Core.Settings;
using Winstinct.Core.Snippets;
using Winstinct.Core.Support;
using Winstinct.Core.Updates;

namespace Winstinct.Core.Tests.Updates;

public class LegacyDataMigratorTests : IDisposable
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public LegacyDataMigratorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"winstinct-migration-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void MigrateIfNeededReturnsNotNeededWhenLegacyDirectoryIsMissingOrHasOnlyLogs()
    {
        var legacy = Path.Combine(_tempRoot, "Spotright");
        var target = Path.Combine(_tempRoot, "Winstinct");

        var missing = LegacyDataMigrator.MigrateIfNeeded(legacy, target);
        Assert.Equal(LegacyMigrationStatus.NotNeeded, missing.Status);
        Assert.False(missing.DidMigrate);
        Assert.False(File.Exists(Path.Combine(target, LegacyDataMigrator.MarkerFileName)));

        // Legacy folder with only transient logs and updates folder is also skipped.
        Directory.CreateDirectory(Path.Combine(legacy, "updates"));
        File.WriteAllText(Path.Combine(legacy, "spotright.log"), "old log");
        File.WriteAllText(Path.Combine(legacy, "updates", "Spotright-Setup.exe"), "stub");

        var transientOnly = LegacyDataMigrator.MigrateIfNeeded(legacy, target);
        Assert.Equal(LegacyMigrationStatus.NotNeeded, transientOnly.Status);
        Assert.False(transientOnly.DidMigrate);
    }

    [Fact]
    public void FailedWritesLeaveMigrationRetryable()
    {
        var legacy = Directory.CreateDirectory(Path.Combine(_tempRoot, "Spotright")).FullName;
        var target = Path.Combine(_tempRoot, "Winstinct");
        const string settings = "launcher-customization.json";
        const string favorites = "favorites.json";
        File.WriteAllText(Path.Combine(legacy, favorites), """["app:test"]""");
        new LauncherCustomizationStore(Path.Combine(legacy, settings)).SetAlias("app:test", "abc");
        var blocks = new[] { settings, favorites }.Select(name => Directory.CreateDirectory(Path.Combine(target, name))).ToArray();

        var failed = LegacyDataMigrator.MigrateIfNeeded(legacy, target);
        Assert.Equal(LegacyMigrationStatus.PartialWithWarnings, failed.Status);
        Assert.Empty(failed.MigratedItems);
        Assert.False(File.Exists(Path.Combine(target, LegacyDataMigrator.MarkerFileName)));
        Assert.Empty(Directory.GetFiles(target, "*.tmp"));

        foreach (var block in blocks) block.Delete();
        var retry = LegacyDataMigrator.MigrateIfNeeded(legacy, target);
        Assert.Equal(LegacyMigrationStatus.Migrated, retry.Status);
        Assert.Equal("abc", new LauncherCustomizationStore(Path.Combine(target, settings)).GetAlias("app:test"));
        Assert.Equal("""["app:test"]""", File.ReadAllText(Path.Combine(target, favorites)));
    }

    [Theory]
    [InlineData("quicklinks.json", "[]", "[null]")]
    [InlineData("quicklinks.json", "[]", """{"quicklinks":null}""")]
    [InlineData("custom-commands.json", "[]", "[null]")]
    [InlineData("settings.json", "{}", "{")]
    [InlineData("launcher-customization.json", """{"aliases":{"app:test":"alias"}}""", "{")]
    [InlineData("favorites.json", """["app:test"]""", "{")]
    [InlineData("launcher-ranking.json", """{"app:test":{}}""", "{")]
    [InlineData("support-state.json", "{}", "{")]
    [InlineData("onboarding.json", "{}", "{")]
    [InlineData("cloud-sync-state.json", """{"deviceId":"old"}""", "{")]
    [InlineData("cloud-sync-state.json", """{"deviceId":"old"}""", """{"syncedKeys":null}""")]
    public void UnreadableDataLeavesBothFilesUntouchedAndMigrationRetryable(string filename, string valid, string invalid)
    {
        var legacy = Directory.CreateDirectory(Path.Combine(_tempRoot, "Spotright")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(_tempRoot, "Winstinct")).FullName;
        foreach (var (source, destination) in new[] { (valid, invalid), (invalid, valid) })
        {
            File.WriteAllText(Path.Combine(legacy, filename), source);
            File.WriteAllText(Path.Combine(target, filename), destination);

            var result = LegacyDataMigrator.MigrateIfNeeded(legacy, target);
            Assert.Equal(LegacyMigrationStatus.PartialWithWarnings, result.Status);
            Assert.Equal(source, File.ReadAllText(Path.Combine(legacy, filename)));
            Assert.Equal(destination, File.ReadAllText(Path.Combine(target, filename)));
            Assert.False(File.Exists(Path.Combine(target, LegacyDataMigrator.MarkerFileName)));
        }
    }

    [Fact]
    public void FutureVisitsNormalizeNullTermsAtStartupAndDuringMigration()
    {
        var legacy = Directory.CreateDirectory(Path.Combine(_tempRoot, "Spotright")).FullName;
        var target = Path.Combine(_tempRoot, "Winstinct");
        const string filename = "launcher-ranking.json";
        File.WriteAllText(Path.Combine(legacy, filename), """
            {
              "empty":{"Anchor":"2027-01-01T00:00:00Z","OpenedAt":"2026-12-28T12:00:00Z","SearchTerms":null},
              "mixed":{"Anchor":"2027-01-01T00:00:00Z","OpenedAt":"2026-12-28T12:00:00Z","SearchTerms":[null,"find"]}
            }
            """);
        var store = new LauncherRankingStore(Path.Combine(legacy, filename), () => FixedNow);
        Assert.Empty(store.Visits["empty"].SearchTerms);
        Assert.Equal(["find"], store.Visits["mixed"].SearchTerms);
        var result = LegacyDataMigrator.MigrateIfNeeded(legacy, target);
        Assert.Equal(LegacyMigrationStatus.Migrated, result.Status);
        var visits = JsonSerializer.Deserialize<Dictionary<string, LauncherVisit>>(File.ReadAllText(Path.Combine(target, filename)))!;
        Assert.Empty(visits["empty"].SearchTerms);
        Assert.Equal(["find"], visits["mixed"].SearchTerms);
    }

    [Fact]
    public async Task CleanUpgradeMigratesAllUserStoresSubfoldersDatabasesAndIsIdempotent()
    {
        var legacy = Path.Combine(_tempRoot, "Spotright");
        var target = Path.Combine(_tempRoot, "Winstinct");
        var externalNotesDir = Path.Combine(_tempRoot, "MyExternalNotes");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(externalNotesDir);

        // 1. Settings with custom hotkeys, legacy command ID, internal & external paths, and unknown JSON key.
        var legacySettings = new WinstinctSettings
        {
            Hotkey = "Ctrl+Space",
            LaunchAtLogin = true,
            WindowMode = WindowMode.Expanded,
            CommandHotkeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["command:ClipboardHistory"] = "Alt+C",
                ["command:SupportSpotright"] = "Alt+S",
            },
            CompactBarCommands = ["command:SupportSpotright", "command:SearchFiles"],
        };
        legacySettings.Clipboard.OcrEnabled = true;
        legacySettings.Snippets.Enabled = true;
        legacySettings.Snippets.AutoExpandEnabled = true;
        legacySettings.Snippets.FolderPath = Path.Combine(legacy, "snippets");
        legacySettings.Notes.FolderPath = externalNotesDir;
        legacySettings.Emoji.SkinTone = Core.Emoji.EmojiSkinTone.Light;

        var rawSettingsJson = SettingsSerializer.Serialize(legacySettings);
        // Inject an unknown custom key to verify round-trip preservation.
        var injectedSettingsJson = rawSettingsJson.TrimEnd()[^1] == '}'
            ? rawSettingsJson.TrimEnd()[..^1] + ", \"customExperimentalFlag\": true\n}\n"
            : rawSettingsJson;
        File.WriteAllText(Path.Combine(legacy, "settings.json"), injectedSettingsJson);

        // 2. Launcher customization, favorites, ranking.
        var customStore = new LauncherCustomizationStore(Path.Combine(legacy, "launcher-customization.json"));
        customStore.SetAlias("command:SearchSnippets", "ss");
        customStore.SetAlias("command:SupportSpotright", "sup");
        customStore.SetHotkey("command:ClipboardHistory", "Alt+C");
        customStore.SetHidden("command:SupportSpotright", true);

        File.WriteAllText(
            Path.Combine(legacy, "favorites.json"),
            JsonSerializer.Serialize(new[] { "command:SupportSpotright", "app:wechat" }));

        var rankingStore = new LauncherRankingStore(Path.Combine(legacy, "launcher-ranking.json"), () => FixedNow);
        rankingStore.Visit("command:SupportSpotright", "sup");
        rankingStore.Visit("app:wechat", "wx");
        await rankingStore.FlushAsync();

        // 3. Quicklinks & Custom Commands (including legacy SPOTRIGHT_ARG_1 example).
        var qlStore = new QuicklinkStore(Path.Combine(legacy, "quicklinks.json"), () => FixedNow);
        qlStore.Add(new QuicklinkEntry
        {
            Id = "custom-jira",
            Name = "Jira Issue",
            Link = "https://jira.example.com/browse/{argument name=\"Key\"}",
            Keyword = "jira",
        });

        var ccStore = new CustomCommandStore(Path.Combine(legacy, "custom-commands.json"), () => FixedNow);
        ccStore.Add(new CustomCommandEntry(
            Id: "example-stop-process",
            Name: "Stop Process by Name",
            Command: "Stop-Process -Name $env:SPOTRIGHT_ARG_1 -Force",
            Shell: CustomCommandShell.PowerShell,
            OutputMode: CustomCommandOutputMode.Toast,
            WorkingDirectory: null,
            Arguments: [new CustomCommandArgument("Process", "notepad")],
            RequiresConfirmation: true,
            Alias: "killp",
            IconGlyph: "\uE711",
            IconTint: "#EF4444",
            IsEnabled: true,
            IsPinned: false,
            CreatedAt: FixedNow,
            UpdatedAt: FixedNow));
        ccStore.Add(new CustomCommandEntry(
            Id: "user-deploy",
            Name: "Deploy Staging",
            Command: "echo deploy",
            Shell: CustomCommandShell.Cmd,
            OutputMode: CustomCommandOutputMode.FullOutput,
            WorkingDirectory: null,
            Arguments: [],
            RequiresConfirmation: false,
            Alias: "dep",
            IconGlyph: null,
            IconTint: null,
            IsEnabled: true,
            IsPinned: true,
            CreatedAt: FixedNow,
            UpdatedAt: FixedNow));

        // 4. Snippets, notes, clipboard images, extensions, dictionary, extra files, secrets, transient files.
        var legacySnippets = new SnippetStore(Path.Combine(legacy, "snippets"), () => FixedNow);
        legacySnippets.Save(new SnippetEntry
        {
            Id = "snip-1",
            Name = "Work Email",
            Keyword = ";mail",
            Content = "alice@example.com",
            Enabled = true,
        });
        Directory.CreateDirectory(Path.Combine(legacy, "notes"));
        File.WriteAllText(Path.Combine(legacy, "notes", "todo.md"), "# Legacy Todo");
        Directory.CreateDirectory(Path.Combine(legacy, "clipboard-images"));
        File.WriteAllBytes(Path.Combine(legacy, "clipboard-images", "img1.png"), [1, 2, 3, 4]);
        Directory.CreateDirectory(Path.Combine(legacy, "extensions", "ext-a"));
        File.WriteAllText(Path.Combine(legacy, "extensions", "ext-a", "manifest.json"), "{}");
        Directory.CreateDirectory(Path.Combine(legacy, "updates"));
        File.WriteAllText(Path.Combine(legacy, "updates", "staged.exe"), "ignore-me");
        File.WriteAllText(Path.Combine(legacy, "spotright.log"), "ignore-log");
        File.WriteAllText(Path.Combine(legacy, "emoji-usage.json"), """{"recent":["🔥"]}""");
        File.WriteAllBytes(Path.Combine(legacy, "secrets.dpapi"), [9, 8, 7, 6]);

        // 5. Onboarding, Support, CloudSync state.
        var legacyOnboarding = new OnboardingStore(Path.Combine(legacy, "onboarding.json"));
        legacyOnboarding.MarkOnboardingCompleted("1.1.0");
        legacyOnboarding.RecordUpdateCheck(FixedNow.AddHours(-2));

        var legacySupport = new SupportReminderState(FixedNow.AddDays(-30), 42, 1, FixedNow.AddDays(-5), false, true);
        File.WriteAllText(Path.Combine(legacy, "support-state.json"), JsonSerializer.Serialize(legacySupport));

        var legacySync = new SyncStateStore(Path.Combine(legacy, "cloud-sync-state.json"), initialDeviceId: "spotright-device-001");
        legacySync.RecordSyncCompleted(FixedNow.AddMinutes(-10));

        // 6. SQLite databases (clipboard.db & ai-chats.db).
        using (var clip = new ClipboardStore(Path.Combine(legacy, "clipboard.db"), () => FixedNow.AddMinutes(-30)))
        {
            var e1 = clip.AddOrBump(ClipboardCapture.FromText("legacy-secret-snippet", "notepad"));
            clip.TogglePin(e1.Id);
            clip.AddOrBump(ClipboardCapture.FromImage("img1.png", 100, 50, [1, 2, 3, 4], "hashimg1", "SnippingTool"));
        }

        using (var ai = new AIChatStore(Path.Combine(legacy, "ai-chats.db"), () => FixedNow.AddHours(-1)))
        {
            var session = ai.CreateSession("Architecture Review", "gpt-4o", id: "sess-1");
            ai.AppendMessage(session.Id, new AIChatMessage("msg-1", AIRole.User, "How does migration work?", null, [], [], "gpt-4o", 10, 20, FixedNow));
            ai.SavePreset(new AIChatPreset("preset-1", "Code Reviewer", "Review cleanly.", "gpt-4o", 0.2, false));
            ai.RecordUsage("openai", "gpt-4o", 10, 20, 0.001, session.Id, FixedNow);
        }

        // Act: run migration.
        var result = LegacyDataMigrator.MigrateIfNeeded(legacy, target, clock: () => FixedNow);

        // Assert: full fidelity restoration.
        Assert.Equal(LegacyMigrationStatus.Migrated, result.Status);
        Assert.True(result.DidMigrate);
        Assert.Empty(result.Warnings);
        Assert.True(File.Exists(Path.Combine(target, LegacyDataMigrator.MarkerFileName)));

        var loadedSettings = SettingsSerializer.LoadFromFile(Path.Combine(target, "settings.json"));
        Assert.Equal("Ctrl+Space", loadedSettings.Settings.Hotkey);
        Assert.True(loadedSettings.Settings.LaunchAtLogin);
        Assert.Equal(WindowMode.Expanded, loadedSettings.Settings.WindowMode);
        Assert.True(loadedSettings.Settings.Clipboard.OcrEnabled);
        Assert.True(loadedSettings.Settings.Snippets.Enabled);
        Assert.True(loadedSettings.Settings.Snippets.AutoExpandEnabled);
        Assert.Equal(Path.Combine(target, "snippets"), loadedSettings.Settings.Snippets.FolderPath);
        Assert.Equal(externalNotesDir, loadedSettings.Settings.Notes.FolderPath);
        Assert.Equal("Alt+C", loadedSettings.Settings.CommandHotkeys["command:ClipboardHistory"]);
        Assert.Equal("Alt+S", loadedSettings.Settings.CommandHotkeys["command:SupportWinstinct"]);
        Assert.False(loadedSettings.Settings.CommandHotkeys.ContainsKey("command:SupportSpotright"));
        Assert.Contains("command:SupportWinstinct", loadedSettings.Settings.CompactBarCommands);
        Assert.Equal(true, loadedSettings.PreservedDocument?["customExperimentalFlag"]?.GetValue<bool>());

        var migratedCustom = new LauncherCustomizationStore(Path.Combine(target, "launcher-customization.json"));
        Assert.Equal("ss", migratedCustom.GetAlias("command:SearchSnippets"));
        Assert.Equal("sup", migratedCustom.GetAlias("command:SupportWinstinct"));
        Assert.True(migratedCustom.IsHidden("command:SupportWinstinct"));
        Assert.Equal("Alt+C", migratedCustom.GetHotkey("command:ClipboardHistory"));

        var migratedFavs = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(target, "favorites.json")));
        Assert.Equal(["command:SupportWinstinct", "app:wechat"], migratedFavs);

        var migratedRanking = new LauncherRankingStore(Path.Combine(target, "launcher-ranking.json"), () => FixedNow);
        Assert.True(migratedRanking.HasRanking("command:SupportWinstinct"));
        Assert.True(migratedRanking.HasRanking("app:wechat"));

        var migratedQl = new QuicklinkStore(Path.Combine(target, "quicklinks.json"), () => FixedNow);
        Assert.Single(migratedQl.All);
        Assert.Equal("custom-jira", migratedQl.All[0].Id);

        var migratedCc = new CustomCommandStore(Path.Combine(target, "custom-commands.json"), () => FixedNow);
        Assert.Equal(2, migratedCc.All.Count);
        Assert.Contains("WINSTINCT_ARG_1", migratedCc.Find("example-stop-process")!.Command);
        Assert.NotNull(migratedCc.Find("user-deploy"));

        var migratedSnippets = new SnippetStore(Path.Combine(target, "snippets"), () => FixedNow).LoadAll();
        Assert.Single(migratedSnippets);
        Assert.Equal(";mail", migratedSnippets[0].Keyword);

        Assert.Equal("# Legacy Todo", File.ReadAllText(Path.Combine(target, "notes", "todo.md")));
        Assert.True(File.Exists(Path.Combine(target, "clipboard-images", "img1.png")));
        Assert.True(File.Exists(Path.Combine(target, "extensions", "ext-a", "manifest.json")));
        Assert.True(File.Exists(Path.Combine(target, "emoji-usage.json")));
        Assert.Equal(new byte[] { 9, 8, 7, 6 }, File.ReadAllBytes(Path.Combine(target, "secrets.dpapi")));
        Assert.False(File.Exists(Path.Combine(target, "spotright.log")));
        Assert.False(Directory.Exists(Path.Combine(target, "updates")));

        var migratedOnboarding = new OnboardingStore(Path.Combine(target, "onboarding.json"));
        Assert.True(migratedOnboarding.HasCompletedOnboarding);
        Assert.Equal("1.1.0", migratedOnboarding.CompletedVersion);

        var migratedSync = new SyncStateStore(Path.Combine(target, "cloud-sync-state.json"));
        Assert.Equal("spotright-device-001", migratedSync.DeviceId);

        using (var migratedClip = new ClipboardStore(Path.Combine(target, "clipboard.db"), () => FixedNow))
        {
            Assert.Equal(2, migratedClip.Count);
            var hits = migratedClip.Search("legacy-secret");
            Assert.Single(hits);
            Assert.True(hits[0].IsPinned);
        }

        using (var migratedAi = new AIChatStore(Path.Combine(target, "ai-chats.db"), () => FixedNow))
        {
            var sess = migratedAi.GetSession("sess-1");
            Assert.NotNull(sess);
            Assert.Single(sess!.Messages);
            Assert.NotNull(migratedAi.GetPreset("preset-1"));
            Assert.Equal(1, migratedAi.GetUsageSummary(FixedNow.AddDays(-1)).TotalRequests);
        }

        // Legacy folder remains untouched (non-destructive).
        Assert.True(File.Exists(Path.Combine(legacy, "settings.json")));
        Assert.True(File.Exists(Path.Combine(legacy, "clipboard.db")));

        // Second call is an idempotent no-op.
        var second = LegacyDataMigrator.MigrateIfNeeded(legacy, target, clock: () => FixedNow);
        Assert.Equal(LegacyMigrationStatus.AlreadyMigrated, second.Status);
        Assert.False(second.DidMigrate);
    }

    [Fact]
    public void PostV120RecoveryRestoresLegacyDataAndMergesNewWinstinctChangesLosslessly()
    {
        var legacy = Path.Combine(_tempRoot, "Spotright");
        var target = Path.Combine(_tempRoot, "Winstinct");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(target);

        // Legacy Spotright state (user's original configuration before updating to v1.2.0).
        var legacySettings = new WinstinctSettings
        {
            LaunchAtLogin = true,
            WindowMode = WindowMode.Expanded,
            CommandHotkeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["command:ClipboardHistory"] = "Alt+C",
                ["command:PasteSequentially"] = "Alt+V",
                ["command:SearchFiles"] = "Alt+F",
            },
        };
        legacySettings.Clipboard.OcrEnabled = true;
        legacySettings.Snippets.Enabled = true;
        legacySettings.Snippets.AutoExpandEnabled = true;
        SettingsSerializer.SaveToFile(Path.Combine(legacy, "settings.json"), legacySettings, preserveUnknownFields: false);

        var legacyCustom = new LauncherCustomizationStore(Path.Combine(legacy, "launcher-customization.json"));
        legacyCustom.SetAlias("app:weixin", "wx");
        legacyCustom.SetHotkey("command:ClipboardHistory", "Alt+C");

        var legacySnippets = new SnippetStore(Path.Combine(legacy, "snippets"), () => FixedNow.AddDays(-2));
        legacySnippets.Save(new SnippetEntry { Id = "leg-1", Name = "Gmail", Keyword = ";gm", Content = "me@gmail.com" });

        var legacyQl = new QuicklinkStore(Path.Combine(legacy, "quicklinks.json"), () => FixedNow.AddDays(-2));
        legacyQl.Add(new QuicklinkEntry { Id = "my-docs", Name = "Internal Docs", Link = "https://docs.internal/{argument name=\"q\"}" });

        var legacyCc = new CustomCommandStore(Path.Combine(legacy, "custom-commands.json"), () => FixedNow.AddDays(-2));
        legacyCc.Add(new CustomCommandEntry("my-cmd", "Check Port", "netstat -ano", CustomCommandShell.Cmd, CustomCommandOutputMode.FullOutput, null, [], false, "port", null, null, true, false, FixedNow, FixedNow));

        var legacySync = new SyncStateStore(Path.Combine(legacy, "cloud-sync-state.json"), initialDeviceId: "legacy-sync-id");
        legacySync.RecordSyncCompleted(FixedNow.AddDays(-1));

        var legacyOnboard = new OnboardingStore(Path.Combine(legacy, "onboarding.json"));
        legacyOnboard.MarkOnboardingCompleted("1.1.0");

        File.WriteAllBytes(Path.Combine(legacy, "secrets.dpapi"), [1, 1, 1]);

        using (var legacyClip = new ClipboardStore(Path.Combine(legacy, "clipboard.db"), () => FixedNow.AddHours(-5)))
        {
            var pinned = legacyClip.AddOrBump(ClipboardCapture.FromText("shared-item", "Code"));
            legacyClip.TogglePin(pinned.Id);
            legacyClip.UpdateOcrText(pinned.Id, "recognized-ocr");
            legacyClip.AddOrBump(ClipboardCapture.FromText("old-spotright-only-item", "Edge"));
        }

        using (var legacyAi = new AIChatStore(Path.Combine(legacy, "ai-chats.db"), () => FixedNow.AddHours(-4)))
        {
            var s = legacyAi.CreateSession("Old Chat", "gpt-4o", id: "old-sess");
            legacyAi.AppendMessage(s.Id, new AIChatMessage("m1", AIRole.User, "Hello from Spotright", null, [], [], "gpt-4o", 5, 10, FixedNow));
        }

        // Target Winstinct v1.2.0 state (auto-created defaults + a few new changes made in v1.2.0).
        var targetSettings = new WinstinctSettings
        {
            ThemeMode = ThemeMode.Dark, // User changed theme in v1.2.0
            CommandHotkeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["command:QuickAI"] = "Alt+Q", // User added one new hotkey in v1.2.0
            },
        };
        SettingsSerializer.SaveToFile(Path.Combine(target, "settings.json"), targetSettings, preserveUnknownFields: false);

        // Auto-seeded defaults created on v1.2.0 first run:
        new QuicklinkStore(Path.Combine(target, "quicklinks.json"), () => FixedNow).SeedDefaultsIfEmpty();
        new CustomCommandStore(Path.Combine(target, "custom-commands.json"), () => FixedNow).SeedExamplesIfEmpty();
        new SyncStateStore(Path.Combine(target, "cloud-sync-state.json"), initialDeviceId: "fresh-unused-v120-id");
        new OnboardingStore(Path.Combine(target, "onboarding.json")).RecordUpdateCheck(FixedNow);
        using (new AIChatStore(Path.Combine(target, "ai-chats.db"), () => FixedNow)) { } // Empty DB created on startup

        // User also created one new snippet & copied 2 clipboard entries while running v1.2.0:
        var targetSnippets = new SnippetStore(Path.Combine(target, "snippets"), () => FixedNow);
        targetSnippets.Save(new SnippetEntry { Id = "v120-1", Name = "New V120", Keyword = ";v12", Content = "new snippet" });

        using (var targetClip = new ClipboardStore(Path.Combine(target, "clipboard.db"), () => FixedNow))
        {
            targetClip.AddOrBump(ClipboardCapture.FromText("shared-item", "Code"));
            targetClip.AddOrBump(ClipboardCapture.FromText("brand-new-v120-copy", "Terminal"));
        }

        File.WriteAllBytes(Path.Combine(target, "secrets.dpapi"), [2, 2, 2]);
        var secretsMergeCalled = false;

        // Act
        var result = LegacyDataMigrator.MigrateIfNeeded(
            legacy,
            target,
            secretsMerger: (src, dst) =>
            {
                Assert.Equal(Path.Combine(legacy, "secrets.dpapi"), src);
                Assert.Equal(Path.Combine(target, "secrets.dpapi"), dst);
                secretsMergeCalled = true;
            },
            clock: () => FixedNow);

        // Assert
        Assert.Equal(LegacyMigrationStatus.Migrated, result.Status);
        Assert.True(secretsMergeCalled);

        // Settings: 3-way merged! Legacy restored + v1.2.0 edits preserved.
        var mergedSettings = SettingsSerializer.LoadFromFile(Path.Combine(target, "settings.json")).Settings;
        Assert.True(mergedSettings.LaunchAtLogin);
        Assert.Equal(WindowMode.Expanded, mergedSettings.WindowMode);
        Assert.True(mergedSettings.Clipboard.OcrEnabled);
        Assert.True(mergedSettings.Snippets.Enabled);
        Assert.True(mergedSettings.Snippets.AutoExpandEnabled);
        Assert.Equal(ThemeMode.Dark, mergedSettings.ThemeMode);
        Assert.Equal("Alt+C", mergedSettings.CommandHotkeys["command:ClipboardHistory"]);
        Assert.Equal("Alt+V", mergedSettings.CommandHotkeys["command:PasteSequentially"]);
        Assert.Equal("Alt+F", mergedSettings.CommandHotkeys["command:SearchFiles"]);
        Assert.Equal("Alt+Q", mergedSettings.CommandHotkeys["command:QuickAI"]);

        // Aliases restored.
        var mergedCustom = new LauncherCustomizationStore(Path.Combine(target, "launcher-customization.json"));
        Assert.Equal("wx", mergedCustom.GetAlias("app:weixin"));
        Assert.Equal("Alt+C", mergedCustom.GetHotkey("command:ClipboardHistory"));

        // Snippets: BOTH legacy and new v1.2.0 snippets exist!
        var allSnippets = new SnippetStore(Path.Combine(target, "snippets"), () => FixedNow).LoadAll();
        Assert.Equal(2, allSnippets.Count);
        Assert.Contains(allSnippets, s => s.Keyword == ";gm");
        Assert.Contains(allSnippets, s => s.Keyword == ";v12");

        // Unmodified v1.2.0 seeded quicklinks & custom commands replaced by user's legacy libraries!
        var mergedQl = new QuicklinkStore(Path.Combine(target, "quicklinks.json"), () => FixedNow);
        Assert.Single(mergedQl.All);
        Assert.Equal("my-docs", mergedQl.All[0].Id);

        var mergedCc = new CustomCommandStore(Path.Combine(target, "custom-commands.json"), () => FixedNow);
        Assert.Single(mergedCc.All);
        Assert.Equal("my-cmd", mergedCc.All[0].Id);

        // Clipboard: merged both DBs without duplicates, preserved pin + OCR, and FTS5 indexed!
        using (var mergedClip = new ClipboardStore(Path.Combine(target, "clipboard.db"), () => FixedNow))
        {
            Assert.Equal(3, mergedClip.Count);
            var oldHit = mergedClip.Search("spotright-only");
            Assert.Single(oldHit);
            var newHit = mergedClip.Search("brand-new-v120");
            Assert.Single(newHit);
            var sharedHit = mergedClip.Search("shared-item");
            Assert.Single(sharedHit);
            Assert.True(sharedHit[0].IsPinned);
            Assert.Equal("recognized-ocr", sharedHit[0].OcrText);
        }

        // Empty v1.2.0 AI DB replaced by legacy AI DB!
        using (var mergedAi = new AIChatStore(Path.Combine(target, "ai-chats.db"), () => FixedNow))
        {
            var sess = mergedAi.GetSession("old-sess");
            Assert.NotNull(sess);
            Assert.Equal("Hello from Spotright", sess!.Messages[0].Content);
        }

        // Sync device ID & onboarding restored!
        Assert.Equal("legacy-sync-id", new SyncStateStore(Path.Combine(target, "cloud-sync-state.json")).DeviceId);
        Assert.True(new OnboardingStore(Path.Combine(target, "onboarding.json")).HasCompletedOnboarding);
    }

    [Fact]
    public void BothSidesCustomQuicklinksCustomCommandsAndAIChatsAreMergedWithoutLoss()
    {
        var legacy = Path.Combine(_tempRoot, "Spotright");
        var target = Path.Combine(_tempRoot, "Winstinct");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(target);

        var legQl = new QuicklinkStore(Path.Combine(legacy, "quicklinks.json"), () => FixedNow.AddDays(-1));
        legQl.Add(new QuicklinkEntry { Id = "leg-ql", Name = "Legacy Link", Link = "https://legacy.example.com" });

        var curQl = new QuicklinkStore(Path.Combine(target, "quicklinks.json"), () => FixedNow);
        curQl.SeedDefaultsIfEmpty();
        curQl.Add(new QuicklinkEntry { Id = "new-ql", Name = "New Link", Link = "https://new.example.com" });

        using (var legAi = new AIChatStore(Path.Combine(legacy, "ai-chats.db"), () => FixedNow.AddDays(-1)))
        {
            var s = legAi.CreateSession("Legacy Session", "gpt-4o", id: "sess-leg");
            legAi.AppendMessage(s.Id, new AIChatMessage("m-leg", AIRole.User, "old q", null, [], [], "gpt-4o", 3, 4, FixedNow.AddDays(-1)));
            legAi.RecordUsage("openai", "gpt-4o", 3, 4, 0.001, s.Id, FixedNow.AddDays(-1));
        }

        using (var curAi = new AIChatStore(Path.Combine(target, "ai-chats.db"), () => FixedNow))
        {
            var s = curAi.CreateSession("New Session", "claude-sonnet-4-5", id: "sess-new");
            curAi.AppendMessage(s.Id, new AIChatMessage("m-new", AIRole.User, "new q", null, [], [], "claude-sonnet-4-5", 5, 6, FixedNow));
            curAi.RecordUsage("anthropic", "claude-sonnet-4-5", 5, 6, 0.002, s.Id, FixedNow);
        }

        var res = LegacyDataMigrator.MigrateIfNeeded(legacy, target, clock: () => FixedNow);
        Assert.Equal(LegacyMigrationStatus.Migrated, res.Status);

        var mergedQl = new QuicklinkStore(Path.Combine(target, "quicklinks.json"), () => FixedNow);
        Assert.NotNull(mergedQl.Find("leg-ql"));
        Assert.NotNull(mergedQl.Find("new-ql"));
        Assert.Null(mergedQl.Find("builtin-google")); // Unmodified default seed wasn't resurrected over legacy

        using var mergedAi = new AIChatStore(Path.Combine(target, "ai-chats.db"), () => FixedNow);
        Assert.NotNull(mergedAi.GetSession("sess-leg"));
        Assert.NotNull(mergedAi.GetSession("sess-new"));
        Assert.Equal(2, mergedAi.GetUsageSummary(FixedNow.AddDays(-2)).TotalRequests);
    }

    [Fact]
    public void LegacySpotrightDeepLinksContinueToParseWhileBuildEmitsWinstinctScheme()
    {
        Assert.True(DeepLinkParser.TryParse("spotright://settings/clipboard", out var req, out var err));
        Assert.Null(err);
        Assert.NotNull(req);
        Assert.Equal(DeepLinkTargetKind.Settings, req!.Kind);
        Assert.Equal("clipboard", req.TargetId);

        Assert.True(DeepLinkParser.TryParse("SPOTRIGHT://command/clipboard-history?fallbackText=hello", out var cmdReq, out _));
        Assert.Equal(DeepLinkTargetKind.Command, cmdReq!.Kind);
        Assert.Equal("clipboard-history", cmdReq.TargetId);
        Assert.Equal("hello", cmdReq.FallbackText);

        var canonical = DeepLinkParser.Build(cmdReq);
        Assert.StartsWith("winstinct://", canonical, StringComparison.Ordinal);
    }
}
