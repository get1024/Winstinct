using System.Text.Json;
using Winstinct.Core.Extensions;

namespace Winstinct.Core.Tests.Extensions;

public class ExtensionsTests : IDisposable
{
    private readonly string _tempRoot;

    public ExtensionsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"winstinct-extensions-tests-{Guid.NewGuid():N}");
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

    // MARK: - Manifest Parsing & Validation

    [Fact]
    public void ManifestCodecParsesValidManifestAndRoundTripsCleanly()
    {
        var extDir = Path.Combine(_tempRoot, "github-search");
        Directory.CreateDirectory(extDir);

        const string json = """
        {
          "id": "github-search",
          "name": "GitHub Search",
          "version": "1.2.3-beta.1",
          "author": "Winstinct Community",
          "description": "Search repositories and pull requests directly from Winstinct.",
          "entryPoint": "dist/index.mjs",
          "runtime": "node",
          "permissions": ["network", "clipboard", "ai"],
          "commands": [
            {
              "name": "search-repos",
              "title": "Search Repositories",
              "subtitle": "GitHub",
              "mode": "view",
              "arguments": [
                { "name": "query", "placeholder": "owner/repo", "required": true },
                { "name": "org", "placeholder": "optional organization" }
              ]
            },
            {
              "name": "copy-token-status",
              "title": "Copy Auth Status",
              "mode": "noView"
            },
            {
              "name": "pr-counter",
              "title": "Open PR Counter",
              "mode": "widget"
            }
          ]
        }
        """;

        var ok = ExtensionManifestCodec.TryParse(json, extDir, out var manifest, out var errors);
        Assert.True(ok, string.Join("; ", errors));
        Assert.Empty(errors);
        Assert.NotNull(manifest);

        Assert.Equal("github-search", manifest.Id);
        Assert.Equal("GitHub Search", manifest.Name);
        Assert.Equal("1.2.3-beta.1", manifest.Version);
        Assert.Equal("Winstinct Community", manifest.Author);
        Assert.Equal("dist/index.mjs", manifest.EntryPoint);
        Assert.Equal(ExtensionRuntimeKind.Node, manifest.Runtime);
        Assert.Equal(ExtensionPermission.Network | ExtensionPermission.Clipboard | ExtensionPermission.AI, manifest.Permissions);
        Assert.Equal(Path.GetFullPath(extDir), manifest.DirectoryPath);
        Assert.Equal(3, manifest.Commands.Count);
        Assert.Equal(ExtensionCommandMode.View, manifest.Commands[0].Mode);
        Assert.Equal(ExtensionCommandMode.NoView, manifest.Commands[1].Mode);
        Assert.Equal(ExtensionCommandMode.Widget, manifest.Commands[2].Mode);
        Assert.Equal(2, manifest.Commands[0].Arguments.Count);
        Assert.True(manifest.Commands[0].Arguments[0].Required);
        Assert.False(manifest.Commands[0].Arguments[1].Required);

        // Round-trip via Serialize -> TryParse.
        var serialized = ExtensionManifestCodec.Serialize(manifest);
        Assert.True(ExtensionManifestCodec.TryParse(serialized, extDir, out var reparsed, out var reErrors));
        Assert.Empty(reErrors);
        Assert.NotNull(reparsed);
        Assert.Equal(manifest.Id, reparsed.Id);
        Assert.Equal(manifest.Version, reparsed.Version);
        Assert.Equal(manifest.Permissions, reparsed.Permissions);
        Assert.Equal(manifest.Commands.Count, reparsed.Commands.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("My-Extension")]
    [InlineData("bad_underscore")]
    [InlineData("has space")]
    [InlineData("-leading-dash")]
    [InlineData("trailing-dash-")]
    [InlineData("double--dash")]
    [InlineData("dot.not.allowed")]
    [InlineData("../escape")]
    public void ManifestCodecRejectsInvalidIdSlugs(string badId)
    {
        var json = BuildManifestJson(id: badId);
        Assert.False(ExtensionManifestCodec.TryParse(json, _tempRoot, out var manifest, out var errors));
        Assert.Null(manifest);
        Assert.NotEmpty(errors);
    }

    [Theory]
    [InlineData("../escape.js")]
    [InlineData("dist/../../secret.js")]
    [InlineData(@"..\windows\evil.exe")]
    [InlineData("/etc/passwd")]
    [InlineData(@"\absolute\path.js")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData("C:relative.js")]
    [InlineData("index.js:alternate-stream")]
    [InlineData("file://index.js")]
    [InlineData("~/home/index.js")]
    [InlineData("dist/")]
    [InlineData("dist//index.js")]
    [InlineData(".")]
    [InlineData("..")]
    public void ManifestCodecRejectsEntryPointTraversalAndUnsafePaths(string badEntryPoint)
    {
        var json = BuildManifestJson(entryPoint: badEntryPoint);
        Assert.False(ExtensionManifestCodec.TryParse(json, _tempRoot, out var manifest, out var errors));
        Assert.Null(manifest);
        Assert.NotEmpty(errors);
    }

    [Theory]
    [InlineData("v1.0.0")]
    [InlineData("1.0")]
    [InlineData("1.2.3.4")]
    [InlineData("01.2.3")]
    [InlineData("latest")]
    [InlineData("")]
    public void ManifestCodecRejectsInvalidSemVerVersions(string badVersion)
    {
        var json = BuildManifestJson(version: badVersion);
        Assert.False(ExtensionManifestCodec.TryParse(json, _tempRoot, out var manifest, out var errors));
        Assert.Null(manifest);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void ManifestCodecRejectsEmptyCommandsDuplicateCommandsAndUnknownPermissionsOrRuntimes()
    {
        // Empty commands
        var emptyCommands = BuildManifestJson(commandsJson: "[]");
        Assert.False(ExtensionManifestCodec.TryParse(emptyCommands, _tempRoot, out _, out var emptyErr));
        Assert.Contains(emptyErr, e => e.Contains("commands", StringComparison.OrdinalIgnoreCase));

        // Duplicate command names
        const string dupCommands = """
        [
          { "name": "run", "title": "Run One" },
          { "name": "run", "title": "Run Two" }
        ]
        """;
        Assert.False(ExtensionManifestCodec.TryParse(BuildManifestJson(commandsJson: dupCommands), _tempRoot, out _, out var dupErr));
        Assert.Contains(dupErr, e => e.Contains("Duplicate", StringComparison.OrdinalIgnoreCase));

        // Unknown permission fails closed
        Assert.False(ExtensionManifestCodec.TryParse(BuildManifestJson(permissionsJson: "[\"clipboard\", \"kernel\"]"), _tempRoot, out _, out var permErr));
        Assert.Contains(permErr, e => e.Contains("kernel", StringComparison.OrdinalIgnoreCase));

        // Unknown runtime
        Assert.False(ExtensionManifestCodec.TryParse(BuildManifestJson(runtime: "python"), _tempRoot, out _, out var rtErr));
        Assert.Contains(rtErr, e => e.Contains("runtime", StringComparison.OrdinalIgnoreCase));

        // All valid runtimes succeed
        foreach (var rt in new[] { "node", "deno", "executable", "powershell" })
        {
            Assert.True(ExtensionManifestCodec.TryParse(BuildManifestJson(runtime: rt), _tempRoot, out var m, out _));
            Assert.NotNull(m);
        }
    }

    // MARK: - JSON-RPC 2.0 NDJSON Wire Protocol & Declarative UI Trees

    [Fact]
    public void WireProtocolRoundTripsRequestsResponsesAndNotificationsAsSingleLineNdjson()
    {
        var reqLine = ExtensionWireProtocol.EncodeRequest("req-42", "command/run", new { command = "search-repos", query = "winstinct" });
        Assert.DoesNotContain('\n', reqLine);
        Assert.DoesNotContain('\r', reqLine);

        Assert.True(ExtensionWireProtocol.TryDecodeLine(reqLine, out var decodedReq, out var reqErr));
        Assert.Null(reqErr);
        var req = Assert.IsType<ExtRpcRequest>(decodedReq);
        Assert.Equal("req-42", req.Id);
        Assert.Equal("command/run", req.Method);
        Assert.True(req.Params.HasValue);
        Assert.Equal("winstinct", req.Params.Value.GetProperty("query").GetString());

        // Success response
        var okResult = JsonSerializer.SerializeToElement(new { ok = true, count = 3 });
        var respLine = ExtensionWireProtocol.EncodeResponse(new ExtRpcResponse("req-42", Result: okResult));
        Assert.True(ExtensionWireProtocol.TryDecodeLine(respLine, out var decodedResp, out _));
        var resp = Assert.IsType<ExtRpcResponse>(decodedResp);
        Assert.Equal("req-42", resp.Id);
        Assert.False(resp.IsError);
        Assert.Equal(3, resp.Result!.Value.GetProperty("count").GetInt32());

        // Error response
        var errLine = ExtensionWireProtocol.EncodeResponse(
            new ExtRpcResponse("req-42", Error: new ExtRpcError(-32601, "Method not found")));
        Assert.True(ExtensionWireProtocol.TryDecodeLine(errLine, out var decodedErrResp, out _));
        var errResp = Assert.IsType<ExtRpcResponse>(decodedErrResp);
        Assert.True(errResp.IsError);
        Assert.Equal(-32601, errResp.Error!.Code);
        Assert.Equal("Method not found", errResp.Error.Message);

        // Notification (no id)
        var notifLine = ExtensionWireProtocol.EncodeNotification("ui/toast", new { message = "Copied!" });
        Assert.True(ExtensionWireProtocol.TryDecodeLine(notifLine, out var decodedNotif, out _));
        var notif = Assert.IsType<ExtRpcNotification>(decodedNotif);
        Assert.Equal("ui/toast", notif.Method);
        Assert.Equal("Copied!", notif.Params!.Value.GetProperty("message").GetString());

        // Numeric JSON-RPC ID decodes cleanly
        Assert.True(ExtensionWireProtocol.TryDecodeLine("""{"jsonrpc":"2.0","id":99,"method":"ping"}""", out var numMsg));
        var numReq = Assert.IsType<ExtRpcRequest>(numMsg);
        Assert.Equal("99", numReq.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"jsonrpc":"1.0","id":"1","method":"ping"}""")]
    [InlineData("""{"jsonrpc":"2.0","id":"1"}""")]
    [InlineData("""{"jsonrpc":"2.0","id":"1","result":1,"error":{"code":-1,"message":"both"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":"1","method":"ping","result":1}""")]
    [InlineData("""{"jsonrpc":"2.0","id":"1","method":"ping","params":"scalar-not-allowed"}""")]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"method\":\"ping\"}\n{\"jsonrpc\":\"2.0\"}")]
    public void WireProtocolRejectsMalformedJsonRpcFrames(string badLine)
    {
        Assert.False(ExtensionWireProtocol.TryDecodeLine(badLine, out var msg, out var error));
        Assert.Null(msg);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void WireProtocolParsesAndRoundTripsAllDeclarativeViewKindsAndSupportsSearch()
    {
        var listTree = new ExtViewTree(
            Kind: ExtViewKind.List,
            Title: "Repositories",
            Placeholder: "Filter repositories...",
            Items:
            [
                new ExtListItem(
                    Id: "repo-1",
                    Title: "Winstinct",
                    Subtitle: "Fast Windows command palette",
                    Accessory: "C# · ★ 1.2k",
                    Glyph: "\uE943",
                    DetailMarkdown: "# Winstinct\nPure WinUI 3 launcher",
                    Actions:
                    [
                        new ExtAction("open", "Open in Browser", "\uE774", "Enter"),
                        new ExtAction("delete", "Delete Fork", "\uE74D", "Ctrl+Shift+D", IsDestructive: true),
                    ]),
                new ExtListItem(
                    Id: "repo-2",
                    Title: "语音笔记助手",
                    Subtitle: "Dictation notes helper",
                    Accessory: "TypeScript",
                    Glyph: "\uE720",
                    DetailMarkdown: null,
                    Actions: []),
            ],
            DetailMarkdown: null,
            Fields: [],
            Actions: [new ExtAction("refresh", "Refresh", "\uE72C", "Ctrl+R")]);

        var listJson = ExtensionWireProtocol.SerializeViewTree(listTree);
        var parsedList = ExtensionWireProtocol.ParseViewTree(listJson);
        Assert.Equal(ExtViewKind.List, parsedList.Kind);
        Assert.Equal("Repositories", parsedList.Title);
        Assert.Equal(2, parsedList.Items.Count);
        Assert.True(parsedList.Items[0].Actions[1].IsDestructive);
        Assert.Single(parsedList.Actions);

        // Local palette search across English and CJK items
        var winstHits = parsedList.SearchItems("winst");
        Assert.Equal("repo-1", Assert.Single(winstHits).Id);
        var cjkHits = parsedList.SearchItems("语音");
        Assert.Equal("repo-2", Assert.Single(cjkHits).Id);

        // Form view tree with fields + dropdown options
        const string formJson = """
        {
          "kind": "form",
          "title": "Create Issue",
          "fields": [
            { "id": "title", "label": "Title", "kind": "text", "placeholder": "Bug summary" },
            { "id": "priority", "label": "Priority", "kind": "dropdown", "defaultValue": "High", "options": ["Low", "Medium", "High"] }
          ],
          "actions": [
            { "id": "submit", "title": "Submit Issue", "shortcut": "Ctrl+Enter" }
          ]
        }
        """;

        var formTree = ExtensionWireProtocol.ParseViewTree(formJson);
        Assert.Equal(ExtViewKind.Form, formTree.Kind);
        Assert.Empty(formTree.Items);
        Assert.Equal(2, formTree.Fields.Count);
        Assert.Equal(["Low", "Medium", "High"], formTree.Fields[1].Options);
        Assert.Equal("High", formTree.Fields[1].DefaultValue);

        // Grid and Detail kinds
        var gridTree = ExtensionWireProtocol.ParseViewTree("""{"kind":"grid","title":"Icons"}""");
        Assert.Equal(ExtViewKind.Grid, gridTree.Kind);
        var detailTree = ExtensionWireProtocol.ParseViewTree("""{"kind":"detail","detailMarkdown":"**Ready**"}""");
        Assert.Equal(ExtViewKind.Detail, detailTree.Kind);
        Assert.Equal("**Ready**", detailTree.DetailMarkdown);

        // Invalid view tree rejected
        Assert.Throws<FormatException>(() => ExtensionWireProtocol.ParseViewTree("""{"kind":"unknown"}"""));
    }

    // MARK: - Permission Policy

    [Fact]
    public void PermissionPolicyEnforcesDualGateDeclarationPlusGrantAndFailsClosed()
    {
        var manifest = CreateManifest("net-clip", ExtensionPermission.Network | ExtensionPermission.Clipboard);

        // None is always allowed.
        Assert.True(ExtensionPermissionPolicy.IsAllowed(manifest, ExtensionPermission.None, ExtensionPermission.None));

        // Declared in manifest, NOT granted -> denied.
        Assert.False(ExtensionPermissionPolicy.IsAllowed(manifest, ExtensionPermission.None, ExtensionPermission.Network));

        // Granted by user, NOT declared in manifest -> denied!
        Assert.False(ExtensionPermissionPolicy.IsAllowed(manifest, ExtensionPermission.Shell, ExtensionPermission.Shell));
        Assert.False(ExtensionPermissionPolicy.IsAllowed(
            manifest,
            ExtensionPermission.Network | ExtensionPermission.Shell,
            ExtensionPermission.Shell));

        // Both declared AND granted -> allowed.
        var grants = ExtensionPermission.Network;
        Assert.True(ExtensionPermissionPolicy.IsAllowed(manifest, grants, ExtensionPermission.Network));
        Assert.False(ExtensionPermissionPolicy.IsAllowed(manifest, grants, ExtensionPermission.Clipboard));
        Assert.False(ExtensionPermissionPolicy.IsAllowed(manifest, grants, ExtensionPermission.Network | ExtensionPermission.Clipboard));

        Assert.Equal(ExtensionPermission.Network, ExtensionPermissionPolicy.EffectivePermissions(manifest, grants | ExtensionPermission.Shell));
        Assert.Equal(ExtensionPermission.Clipboard, ExtensionPermissionPolicy.MissingPermissions(manifest, grants, ExtensionPermission.Network | ExtensionPermission.Clipboard));

        // Unrecognized / forged permission bits fail closed even when present in both manifest & grant masks.
        var forgedBit = (ExtensionPermission)(1 << 14);
        var forgedManifest = manifest with { Permissions = manifest.Permissions | forgedBit };
        Assert.False(ExtensionPermissionPolicy.IsAllowed(forgedManifest, forgedBit, forgedBit));
    }

    // MARK: - Registry Store

    [Fact]
    public void RegistryStoreScansInstalledAndDevDirsIsolatesBrokenManifestsAndPersistsStateAtomically()
    {
        var installedDir = Path.Combine(_tempRoot, "installed");
        var devDir = Path.Combine(_tempRoot, "dev");
        var stateFile = Path.Combine(_tempRoot, "extensions-state.json");

        // 1. Valid installed extension
        WriteExtensionPackage(installedDir, "weather", BuildManifestJson(
            id: "weather",
            name: "Weather Forecast",
            permissionsJson: "[\"network\", \"notifications\"]"));

        // 2. Installed extension that will be overridden by dev mode
        WriteExtensionPackage(installedDir, "notes-sync", BuildManifestJson(
            id: "notes-sync",
            name: "Notes Sync (Installed)",
            version: "1.0.0",
            permissionsJson: "[\"filesystem\"]"));

        // 3. Broken manifest (invalid JSON) — must be isolated in Diagnostics
        var brokenJsonDir = Path.Combine(installedDir, "broken-json");
        Directory.CreateDirectory(brokenJsonDir);
        File.WriteAllText(Path.Combine(brokenJsonDir, "manifest.json"), "{ invalid json");

        // 4. Broken manifest (path traversal entryPoint) — must be isolated in Diagnostics
        WriteExtensionPackage(installedDir, "evil-ext", BuildManifestJson(
            id: "evil-ext",
            name: "Evil Traversal",
            entryPoint: "../../system32/cmd.exe"));

        // 5. Directory missing manifest.json — recorded in Diagnostics
        Directory.CreateDirectory(Path.Combine(installedDir, "empty-folder"));

        // 6. Hidden directory — silently ignored
        Directory.CreateDirectory(Path.Combine(installedDir, ".cache"));

        // 7. Dev mode extension overriding notes-sync with newer version + brand-new dev extension
        WriteExtensionPackage(devDir, "notes-sync-dev", BuildManifestJson(
            id: "notes-sync",
            name: "Notes Sync (Dev)",
            version: "2.0.0-dev.1",
            permissionsJson: "[\"filesystem\", \"network\"]"));

        WriteExtensionPackage(devDir, "ai-helper", BuildManifestJson(
            id: "ai-helper",
            name: "AI Helper",
            permissionsJson: "[\"ai\", \"clipboard\"]"));

        var store = new ExtensionRegistryStore(installedDir, stateFile, devDir);

        // 3 valid unique extensions (weather, notes-sync overridden by dev, ai-helper)
        Assert.Equal(3, store.Extensions.Count);
        Assert.Equal(3, store.Diagnostics.Count); // broken-json, evil-ext, empty-folder

        var notesExt = store.Find("notes-sync");
        Assert.NotNull(notesExt);
        Assert.True(notesExt.IsDevMode);
        Assert.Equal("2.0.0-dev.1", notesExt.Manifest.Version);

        var weatherExt = store.Find("weather");
        Assert.NotNull(weatherExt);
        Assert.False(weatherExt.IsDevMode);
        Assert.True(weatherExt.IsEnabled);
        Assert.Equal(ExtensionPermission.None, weatherExt.GrantedPermissions);

        // Permissions fail closed until granted
        Assert.False(store.IsPermissionAllowed("weather", ExtensionPermission.Network));

        // Mutate enabled flag, permissions, and preferences -> persisted atomically
        store.GrantPermission("weather", ExtensionPermission.Network | ExtensionPermission.Shell);
        Assert.True(store.IsPermissionAllowed("weather", ExtensionPermission.Network));
        Assert.False(store.IsPermissionAllowed("weather", ExtensionPermission.Shell)); // not declared in manifest

        store.SetPreference("weather", "units", "metric");
        store.SetPreference("weather", "city", "Shanghai");
        store.SetEnabled("ai-helper", false);
        Assert.False(store.IsPermissionAllowed("ai-helper", ExtensionPermission.None)); // disabled extension denied

        Assert.True(File.Exists(stateFile));

        // Reload fresh store from disk and verify full persistence
        var reloaded = new ExtensionRegistryStore(installedDir, stateFile, devDir);
        var reloadedWeather = reloaded.Find("weather");
        Assert.NotNull(reloadedWeather);
        Assert.True(reloadedWeather.IsEnabled);
        Assert.True(reloadedWeather.GrantedPermissions.HasFlag(ExtensionPermission.Network));
        Assert.Equal("metric", reloadedWeather.Preferences["units"]);
        Assert.Equal("Shanghai", reloadedWeather.Preferences["city"]);

        var reloadedAi = reloaded.Find("ai-helper");
        Assert.NotNull(reloadedAi);
        Assert.False(reloadedAi.IsEnabled);

        // Search excludes disabled by default and includes when requested
        Assert.DoesNotContain(reloaded.Search("AI Helper", includeDisabled: false), e => e.Manifest.Id == "ai-helper");
        Assert.Contains(reloaded.Search("AI Helper", includeDisabled: true), e => e.Manifest.Id == "ai-helper");

        // Revoke permission & remove preference
        reloaded.RevokePermission("weather", ExtensionPermission.Network);
        Assert.False(reloaded.IsPermissionAllowed("weather", ExtensionPermission.Network));
        Assert.True(reloaded.RemovePreference("weather", "city"));
        Assert.False(reloaded.RemovePreference("weather", "city"));
        Assert.False(reloaded.Find("weather")!.Preferences.ContainsKey("city"));
    }

    [Fact]
    public void RegistryStoreSupportsSinglePackageDevDirectoryAndRecoversFromCorruptStateFile()
    {
        var installedDir = Path.Combine(_tempRoot, "missing-installed"); // does not exist yet
        var singleDevDir = Path.Combine(_tempRoot, "my-dev-package");
        var stateFile = Path.Combine(_tempRoot, "corrupt-state.json");

        Directory.CreateDirectory(singleDevDir);
        File.WriteAllText(
            Path.Combine(singleDevDir, "manifest.json"),
            BuildManifestJson(id: "single-dev", name: "Single Dev Package"));
        File.WriteAllText(stateFile, "{{{ corrupt state");

        var store = new ExtensionRegistryStore(installedDir, stateFile, singleDevDir);
        var ext = Assert.Single(store.Extensions);
        Assert.Equal("single-dev", ext.Manifest.Id);
        Assert.True(ext.IsDevMode);
        Assert.Empty(store.Diagnostics);

        store.SetPreference("single-dev", "theme", "dark");
        var reloaded = new ExtensionRegistryStore(installedDir, stateFile, singleDevDir);
        Assert.Equal("dark", reloaded.Find("single-dev")!.Preferences["theme"]);
    }

    // MARK: - Helpers

    private static void WriteExtensionPackage(string rootDir, string folderName, string manifestJson)
    {
        var dir = Path.Combine(rootDir, folderName);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), manifestJson);
    }

    private static ExtensionManifest CreateManifest(string id, ExtensionPermission permissions) =>
        new(
            Id: id,
            Name: id,
            Version: "1.0.0",
            Author: "Winstinct",
            Description: "Test extension",
            EntryPoint: "index.js",
            Runtime: ExtensionRuntimeKind.Node,
            Permissions: permissions,
            Commands: [new ExtensionCommandManifest("run", "Run", null, ExtensionCommandMode.View, [])]);

    private static string BuildManifestJson(
        string id = "sample-ext",
        string name = "Sample Extension",
        string version = "1.0.0",
        string entryPoint = "dist/index.js",
        string runtime = "node",
        string permissionsJson = "[]",
        string commandsJson = """[{ "name": "open", "title": "Open Sample", "mode": "view" }]""") =>
        $$"""
        {
          "id": {{JsonSerializer.Serialize(id)}},
          "name": {{JsonSerializer.Serialize(name)}},
          "version": {{JsonSerializer.Serialize(version)}},
          "author": "Winstinct",
          "description": "Unit test manifest",
          "entryPoint": {{JsonSerializer.Serialize(entryPoint)}},
          "runtime": {{JsonSerializer.Serialize(runtime)}},
          "permissions": {{permissionsJson}},
          "commands": {{commandsJson}}
        }
        """;
}
