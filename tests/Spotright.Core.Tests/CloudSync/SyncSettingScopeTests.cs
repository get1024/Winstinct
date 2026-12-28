using System.Text.Json;
using System.Text.Json.Nodes;
using Spotright.Core.CloudSync;
using Spotright.Core.Settings;

namespace Spotright.Core.Tests.CloudSync;

public class SyncSettingScopeTests
{
    [Fact]
    public void KnownScopesExhaustivelyClassifiesEverySpotrightSettingsProperty()
    {
        var defaultJson = SettingsSerializer.Serialize(new SpotrightSettings());
        var root = JsonNode.Parse(defaultJson)!.AsObject();

        var leafPaths = new List<string>();
        CollectSettingPaths(root, prefix: string.Empty, leafPaths);

        Assert.NotEmpty(leafPaths);
        foreach (var path in leafPaths)
        {
            Assert.True(
                SyncSettingScope.KnownScopes.ContainsKey(path),
                $"SpotrightSettings key '{path}' is missing from SyncSettingScope.KnownScopes.");
        }
    }

    [Theory]
    [InlineData("launchAtLogin")]
    [InlineData("general.launchAtLogin")]
    [InlineData("snippets.autoExpandEnabled")]
    [InlineData("hyperKeyEnabled")]
    [InlineData("hotkeys.hyperKeyEnabled")]
    [InlineData("clipboard.ocrEnabled")]
    [InlineData("snippets.folderPath")]
    [InlineData("notes.folderPath")]
    [InlineData("customCommands.automationsFolderPath")]
    [InlineData("appSearchScopes")]
    [InlineData("apiKey")]
    [InlineData("ai.apiKey")]
    [InlineData("ai.providers.openai.apiKey")]
    [InlineData("openai_api_key")]
    [InlineData("oauth")]
    [InlineData("oauth.accessToken")]
    [InlineData("oauth.refreshToken")]
    [InlineData("github.oauthToken")]
    [InlineData("deepLinks.consents")]
    [InlineData("deepLinks.allowedRules")]
    [InlineData("deepLinkConsents")]
    [InlineData("mcp.consents")]
    [InlineData("mcp.approvedServers")]
    [InlineData("mcp.approvedTools")]
    [InlineData("mcpConsents")]
    [InlineData("cloudSync")]
    [InlineData("cloudSync.webDavPassword")]
    [InlineData("cloudSync.passphrase")]
    public void ClassifiesRequiredSensitiveAndMachineLocalKeysAsDeviceLocalOnly(string keyPath)
    {
        Assert.Equal(SettingSyncScope.DeviceLocalOnly, SyncSettingScope.Classify(keyPath));
        Assert.True(SyncSettingScope.IsDeviceLocalOnly(keyPath));
        Assert.False(SyncSettingScope.IsSyncable(keyPath));
    }

    [Theory]
    [InlineData("hotkey")]
    [InlineData("language")]
    [InlineData("themeMode")]
    [InlineData("windowMode")]
    [InlineData("hyperKeySource")]
    [InlineData("hyperKeyIncludeShift")]
    [InlineData("commandHotkeys")]
    [InlineData("commandHotkeys.command:search-files")]
    [InlineData("clipboard.enabled")]
    [InlineData("clipboard.retention")]
    [InlineData("snippets.enabled")]
    [InlineData("snippets.defaultAction")]
    [InlineData("quicklinks.enabled")]
    [InlineData("notes.renderMarkdown")]
    [InlineData("windowManagement.gapPx")]
    public void ClassifiesPortableUserPreferencesAsSyncable(string keyPath)
    {
        Assert.Equal(SettingSyncScope.Syncable, SyncSettingScope.Classify(keyPath));
        Assert.True(SyncSettingScope.IsSyncable(keyPath));
        Assert.False(SyncSettingScope.IsDeviceLocalOnly(keyPath));
    }

    [Fact]
    public void StripDeviceLocalKeysRemovesAllSensitiveAndLocalFieldsWhileKeepingSyncablePreferences()
    {
        const string rawJson = """
        {
          "hotkey": "Ctrl+Space",
          "themeMode": "dark",
          "launchAtLogin": true,
          "hyperKeyEnabled": true,
          "hyperKeySource": "capsLock",
          "appSearchScopes": ["D:\\PortableApps"],
          "commandHotkeys": {
            "notes": "Alt+N"
          },
          "clipboard": {
            "enabled": true,
            "retention": "thirtyDays",
            "ocrEnabled": true
          },
          "snippets": {
            "enabled": true,
            "autoExpandEnabled": true,
            "folderPath": "C:\\Users\\Alice\\Snippets",
            "defaultAction": "paste"
          },
          "ai": {
            "defaultModel": "balanced",
            "apiKey": "sk-secret-value"
          },
          "oauth": {
            "accessToken": "tok-access",
            "refreshToken": "tok-refresh"
          },
          "deepLinks": {
            "consents": ["custom:deploy"]
          },
          "mcp": {
            "enabled": true,
            "consents": { "filesystem": true }
          },
          "cloudSync": {
            "transport": "webDav",
            "webDavPassword": "pw"
          }
        }
        """;

        var stripped = SyncSettingScope.StripDeviceLocalKeys(rawJson);
        var obj = JsonNode.Parse(stripped)!.AsObject();

        // Syncable keys preserved.
        Assert.Equal("Ctrl+Space", obj["hotkey"]!.GetValue<string>());
        Assert.Equal("dark", obj["themeMode"]!.GetValue<string>());
        Assert.Equal("capsLock", obj["hyperKeySource"]!.GetValue<string>());
        Assert.Equal("Alt+N", obj["commandHotkeys"]!["notes"]!.GetValue<string>());
        Assert.True(obj["clipboard"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("thirtyDays", obj["clipboard"]!["retention"]!.GetValue<string>());
        Assert.True(obj["snippets"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("paste", obj["snippets"]!["defaultAction"]!.GetValue<string>());
        Assert.Equal("balanced", obj["ai"]!["defaultModel"]!.GetValue<string>());
        Assert.True(obj["mcp"]!["enabled"]!.GetValue<bool>());

        // Device-local keys stripped cleanly.
        Assert.False(obj.ContainsKey("launchAtLogin"));
        Assert.False(obj.ContainsKey("hyperKeyEnabled"));
        Assert.False(obj.ContainsKey("appSearchScopes"));
        Assert.False(obj["clipboard"]!.AsObject().ContainsKey("ocrEnabled"));
        Assert.False(obj["snippets"]!.AsObject().ContainsKey("autoExpandEnabled"));
        Assert.False(obj["snippets"]!.AsObject().ContainsKey("folderPath"));
        Assert.False(obj["ai"]!.AsObject().ContainsKey("apiKey"));
        Assert.False(obj.ContainsKey("oauth"));
        Assert.False(obj.ContainsKey("deepLinks"));
        Assert.False(obj["mcp"]!.AsObject().ContainsKey("consents"));
        Assert.False(obj.ContainsKey("cloudSync"));
    }

    [Fact]
    public void MergeSyncedSettingsAppliesRemotePreferencesAndStrictlyPreservesLocalOnlyKeys()
    {
        const string localJson = """
        {
          "hotkey": "Alt+Space",
          "themeMode": "light",
          "launchAtLogin": true,
          "hyperKeyEnabled": true,
          "commandHotkeys": {
            "old-cmd": "Ctrl+1"
          },
          "clipboard": {
            "enabled": true,
            "retention": "sevenDays",
            "ocrEnabled": true
          },
          "snippets": {
            "enabled": false,
            "autoExpandEnabled": true,
            "folderPath": "C:\\Users\\Local\\Snippets"
          },
          "ai": {
            "defaultModel": "old-model",
            "apiKey": "sk-local-secret"
          },
          "oauth": {
            "accessToken": "local-oauth-token"
          },
          "deepLinks": {
            "consents": ["command:build"]
          },
          "mcp": {
            "enabled": false,
            "consents": { "git": true }
          }
        }
        """;

        // Malicious/stale remote attempts to overwrite device-local flags, API keys, and consents.
        const string remoteJson = """
        {
          "hotkey": "Ctrl+Space",
          "themeMode": "dark",
          "launchAtLogin": false,
          "hyperKeyEnabled": false,
          "commandHotkeys": {
            "new-cmd": "Ctrl+2"
          },
          "clipboard": {
            "enabled": true,
            "retention": "ninetyDays",
            "ocrEnabled": false
          },
          "snippets": {
            "enabled": true,
            "autoExpandEnabled": false,
            "folderPath": "Z:\\Attacker\\Snippets"
          },
          "ai": {
            "defaultModel": "new-model",
            "apiKey": "sk-injected-remote"
          },
          "oauth": {
            "accessToken": "remote-injected-token"
          },
          "deepLinks": {
            "consents": ["shell:dangerous"]
          },
          "mcp": {
            "enabled": true,
            "consents": { "shell": true }
          }
        }
        """;

        var merged = SyncSettingScope.MergeSyncedSettings(localJson, remoteJson);
        var obj = JsonNode.Parse(merged)!.AsObject();

        // Syncable keys updated from remote.
        Assert.Equal("Ctrl+Space", obj["hotkey"]!.GetValue<string>());
        Assert.Equal("dark", obj["themeMode"]!.GetValue<string>());
        Assert.Equal("ninetyDays", obj["clipboard"]!["retention"]!.GetValue<string>());
        Assert.True(obj["snippets"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("new-model", obj["ai"]!["defaultModel"]!.GetValue<string>());
        Assert.True(obj["mcp"]!["enabled"]!.GetValue<bool>());

        // Atomic map (commandHotkeys) replaced cleanly without resurrecting deleted entries.
        var hotkeys = obj["commandHotkeys"]!.AsObject();
        Assert.Single(hotkeys);
        Assert.Equal("Ctrl+2", hotkeys["new-cmd"]!.GetValue<string>());
        Assert.False(hotkeys.ContainsKey("old-cmd"));

        // Every device-local key preserved verbatim from local!
        Assert.True(obj["launchAtLogin"]!.GetValue<bool>());
        Assert.True(obj["hyperKeyEnabled"]!.GetValue<bool>());
        Assert.True(obj["clipboard"]!["ocrEnabled"]!.GetValue<bool>());
        Assert.True(obj["snippets"]!["autoExpandEnabled"]!.GetValue<bool>());
        Assert.Equal(@"C:\Users\Local\Snippets", obj["snippets"]!["folderPath"]!.GetValue<string>());
        Assert.Equal("sk-local-secret", obj["ai"]!["apiKey"]!.GetValue<string>());
        Assert.Equal("local-oauth-token", obj["oauth"]!["accessToken"]!.GetValue<string>());
        Assert.Equal("command:build", obj["deepLinks"]!["consents"]![0]!.GetValue<string>());
        Assert.True(obj["mcp"]!["consents"]!["git"]!.GetValue<bool>());
        Assert.False(obj["mcp"]!["consents"]!.AsObject().ContainsKey("shell"));
    }

    [Fact]
    public void MergeSyncedSettingsHandlesNullRemoteSectionWithoutDroppingDeviceLocalKeysAndRejectsNonObjects()
    {
        const string localJson = """{"snippets":{"enabled":true,"autoExpandEnabled":true}}""";
        const string remoteWithNull = """{"snippets":null}""";

        var merged = SyncSettingScope.MergeSyncedSettings(localJson, remoteWithNull);
        var obj = JsonNode.Parse(merged)!.AsObject();
        Assert.True(obj["snippets"]!["autoExpandEnabled"]!.GetValue<bool>());

        Assert.Throws<JsonException>(() => SyncSettingScope.StripDeviceLocalKeys("[1,2,3]"));
        Assert.Throws<JsonException>(() => SyncSettingScope.MergeSyncedSettings("{}", "123"));
    }

    private static void CollectSettingPaths(JsonObject obj, string prefix, List<string> paths)
    {
        foreach (var (key, value) in obj)
        {
            var path = string.IsNullOrEmpty(prefix) ? key : $"{prefix}.{key}";
            if (value is JsonObject child && !path.Equals("commandHotkeys", StringComparison.OrdinalIgnoreCase))
            {
                CollectSettingPaths(child, path, paths);
            }
            else
            {
                paths.Add(path);
            }
        }
    }
}
