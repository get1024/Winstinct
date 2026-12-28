using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Spotright.Core.CloudSync;

/// <summary>Sync classification for a Spotright settings key path.</summary>
public enum SettingSyncScope
{
    /// <summary>Safe to replicate across devices belonging to the same user.</summary>
    Syncable,

    /// <summary>Must remain strictly local to the current machine and never leave the device.</summary>
    DeviceLocalOnly,
}

/// <summary>
/// Exhaustive classification of Spotright <c>settings.json</c> keys into <see cref="SettingSyncScope.Syncable"/>
/// vs <see cref="SettingSyncScope.DeviceLocalOnly"/>, plus pure JSON stripping and merge helpers.
/// </summary>
public static class SyncSettingScope
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly string[] GroupedRootPrefixes =
    [
        "general.",
        "appearance.",
        "launcher.",
        "hotkeys.",
    ];

    // Leaf dictionary settings whose entire object value represents one atomic setting rather than a section container.
    private static readonly HashSet<string> AtomicMapKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "commandHotkeys",
        "hotkeys.commandHotkeys",
    };

    // Exact segment names (case-insensitive) that must NEVER be synced across machines.
    private static readonly HashSet<string> SensitiveSegmentNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "apikey",
        "apikeys",
        "api_key",
        "api_keys",
        "api-key",
        "api-keys",
        "oauth",
        "oauthtoken",
        "oauthtokens",
        "oauth_token",
        "oauth_tokens",
        "oauth-token",
        "oauth-tokens",
        "accesstoken",
        "access_token",
        "access-token",
        "refreshtoken",
        "refresh_token",
        "refresh-token",
        "idtoken",
        "id_token",
        "id-token",
        "bearertoken",
        "bearer_token",
        "bearer-token",
        "token",
        "tokens",
        "secret",
        "secrets",
        "clientsecret",
        "client_secret",
        "client-secret",
        "password",
        "passwords",
        "passphrase",
        "passphrases",
        "credential",
        "credentials",
        "privatekey",
        "private_key",
        "private-key",
        "secretkey",
        "secret_key",
        "secret-key",
        "encryptionkey",
        "encryption_key",
        "masterkey",
        "master_key",
        "signingkey",
        "signing_key",
        "consent",
        "consents",
        "deeplinkconsents",
        "deeplink_consents",
        "deeplink-consents",
        "mcpconsents",
        "mcp_consents",
        "mcp-consents",
        "cloudsync",
        "cloud_sync",
        "cloud-sync",
        "deviceid",
        "device_id",
        "machineid",
        "machine_id",
    };

    // Suffixes on any key segment that mark credentials, tokens, consents, or machine-local paths.
    private static readonly string[] SensitiveSegmentSuffixes =
    [
        "apikey",
        "apikeys",
        "api_key",
        "api_keys",
        "api-key",
        "api-keys",
        "oauthtoken",
        "oauthtokens",
        "oauth_token",
        "oauth_tokens",
        "token",
        "tokens",
        "secret",
        "secrets",
        "password",
        "passwords",
        "passphrase",
        "passphrases",
        "credential",
        "credentials",
        "privatekey",
        "private_key",
        "secretkey",
        "secret_key",
        "consent",
        "consents",
        "folderpath",
        "folder_path",
        "localpath",
        "local_path",
    ];

    // Segment pairs where a parent section + child key represents device-local approval/trust state.
    private static readonly HashSet<string> SensitiveCompoundPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "deepLinks.allowedRules",
        "deepLinks.approvedTargets",
        "deepLinks.trustedTargets",
        "deepLink.allowedRules",
        "deepLink.approvedTargets",
        "deepLink.trustedTargets",
        "mcp.allowedTools",
        "mcp.approvedTools",
        "mcp.approvedServers",
        "mcp.trustedServers",
        "mcp.allowedServers",
    };

    private static readonly Dictionary<string, SettingSyncScope> KnownScopesMap = BuildKnownScopes();

    /// <summary>
    /// Authoritative classification map covering every known <c>SpotrightSettings</c> key plus security-sensitive
    /// device-local keys.
    /// </summary>
    public static IReadOnlyDictionary<string, SettingSyncScope> KnownScopes => KnownScopesMap;

    /// <summary>Classifies a dotted settings key path (e.g. <c>snippets.autoExpandEnabled</c>) as syncable or device-local.</summary>
    public static SettingSyncScope Classify(string keyPath)
    {
        if (string.IsNullOrWhiteSpace(keyPath))
        {
            return SettingSyncScope.DeviceLocalOnly;
        }

        var normalized = keyPath.Trim().Trim('.');
        if (normalized.Length == 0)
        {
            return SettingSyncScope.DeviceLocalOnly;
        }

        if (KnownScopesMap.TryGetValue(normalized, out var direct))
        {
            return direct;
        }

        // Handle optional hand-authored grouped root sections supported by SettingsSerializer (general.*, appearance.*, launcher.*, hotkeys.*).
        foreach (var prefix in GroupedRootPrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var unprefixed = normalized[prefix.Length..];
                if (KnownScopesMap.TryGetValue(unprefixed, out var grouped))
                {
                    return grouped;
                }
                if (unprefixed.StartsWith("commandHotkeys.", StringComparison.OrdinalIgnoreCase))
                {
                    return SettingSyncScope.Syncable;
                }
            }
        }

        if (normalized.StartsWith("commandHotkeys.", StringComparison.OrdinalIgnoreCase))
        {
            return SettingSyncScope.Syncable;
        }

        if (SensitiveCompoundPaths.Contains(normalized))
        {
            return SettingSyncScope.DeviceLocalOnly;
        }

        // Check if any prefix of the path matches a known DeviceLocalOnly subtree or sensitive compound path.
        var segments = normalized.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return SettingSyncScope.DeviceLocalOnly;
        }

        var prefixAccumulator = string.Empty;
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (IsSensitiveOrLocalSegment(segment))
            {
                return SettingSyncScope.DeviceLocalOnly;
            }

            prefixAccumulator = i == 0 ? segment : $"{prefixAccumulator}.{segment}";
            if (KnownScopesMap.TryGetValue(prefixAccumulator, out var ancestorScope)
                && ancestorScope == SettingSyncScope.DeviceLocalOnly)
            {
                return SettingSyncScope.DeviceLocalOnly;
            }

            if (SensitiveCompoundPaths.Contains(prefixAccumulator))
            {
                return SettingSyncScope.DeviceLocalOnly;
            }
        }

        return SettingSyncScope.Syncable;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="keyPath"/> must stay strictly device-local.</summary>
    public static bool IsDeviceLocalOnly(string keyPath) => Classify(keyPath) == SettingSyncScope.DeviceLocalOnly;

    /// <summary>Returns <see langword="true"/> when <paramref name="keyPath"/> is safe to replicate across devices.</summary>
    public static bool IsSyncable(string keyPath) => Classify(keyPath) == SettingSyncScope.Syncable;

    /// <summary>
    /// Removes all <see cref="SettingSyncScope.DeviceLocalOnly"/> keys from <paramref name="settingsJson"/>,
    /// returning clean indented JSON safe to encrypt and upload.
    /// </summary>
    public static string StripDeviceLocalKeys(string settingsJson)
    {
        var root = ParseObjectOrEmpty(settingsJson, nameof(settingsJson));
        var stripped = StripObject(root, prefix: string.Empty);
        return stripped.ToJsonString(WriteOptions);
    }

    /// <summary>
    /// Merges <paramref name="remoteSyncedJson"/> into <paramref name="localSettingsJson"/> while strictly
    /// preserving all local <see cref="SettingSyncScope.DeviceLocalOnly"/> keys and ignoring any device-local keys
    /// that may have been injected into the remote payload.
    /// </summary>
    public static string MergeSyncedSettings(string localSettingsJson, string remoteSyncedJson)
    {
        var localRoot = ParseObjectOrEmpty(localSettingsJson, nameof(localSettingsJson));
        var remoteRoot = ParseObjectOrEmpty(remoteSyncedJson, nameof(remoteSyncedJson));
        var safeRemote = StripObject(remoteRoot, prefix: string.Empty);

        var merged = MergeObjects(localRoot, safeRemote, prefix: string.Empty);
        return merged.ToJsonString(WriteOptions);
    }

    private static JsonObject ParseObjectOrEmpty(string json, string paramName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new JsonObject();
        }

        var node = JsonNode.Parse(json, documentOptions: ParseOptions);
        if (node is not JsonObject obj)
        {
            throw new JsonException($"Settings JSON parameter '{paramName}' must represent a JSON object.");
        }

        return obj;
    }

    private static JsonObject StripObject(JsonObject source, string prefix)
    {
        var result = new JsonObject();

        foreach (var (key, value) in source)
        {
            var path = CombinePath(prefix, key);
            if (IsDeviceLocalOnly(path))
            {
                continue;
            }

            if (value is JsonObject childObj && !AtomicMapKeys.Contains(path))
            {
                var hadChildren = childObj.Count > 0;
                var strippedChild = StripObject(childObj, path);

                // Prune parent section objects whose children were all stripped as device-local.
                if (hadChildren && strippedChild.Count == 0)
                {
                    continue;
                }

                result[key] = strippedChild;
            }
            else
            {
                result[key] = value?.DeepClone();
            }
        }

        return result;
    }

    private static JsonObject MergeObjects(JsonObject local, JsonObject safeRemote, string prefix)
    {
        var result = new JsonObject();
        var mergedRemoteKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (localKey, localVal) in local)
        {
            var path = CombinePath(prefix, localKey);

            // Always preserve device-local keys exactly as configured on this machine.
            if (IsDeviceLocalOnly(path))
            {
                result[localKey] = localVal?.DeepClone();
                continue;
            }

            if (TryFindProperty(safeRemote, localKey, out var matchedRemoteKey, out var remoteVal))
            {
                mergedRemoteKeys.Add(matchedRemoteKey);

                if (localVal is JsonObject localChild
                    && remoteVal is JsonObject remoteChild
                    && !AtomicMapKeys.Contains(path))
                {
                    result[localKey] = MergeObjects(localChild, remoteChild, path);
                }
                else if (localVal is JsonObject localObjWithPotentialSecrets && !AtomicMapKeys.Contains(path))
                {
                    var localOnlyPreserved = ExtractDeviceLocalOnly(localObjWithPotentialSecrets, path);
                    result[localKey] = localOnlyPreserved.Count > 0
                        ? localOnlyPreserved
                        : remoteVal?.DeepClone();
                }
                else
                {
                    result[localKey] = remoteVal?.DeepClone();
                }
            }
            else
            {
                result[localKey] = localVal?.DeepClone();
            }
        }

        foreach (var (remoteKey, remoteVal) in safeRemote)
        {
            if (mergedRemoteKeys.Contains(remoteKey))
            {
                continue;
            }

            var path = CombinePath(prefix, remoteKey);
            if (IsDeviceLocalOnly(path))
            {
                continue;
            }

            result[remoteKey] = remoteVal?.DeepClone();
        }

        return result;
    }

    private static JsonObject ExtractDeviceLocalOnly(JsonObject source, string prefix)
    {
        var preserved = new JsonObject();

        foreach (var (key, value) in source)
        {
            var path = CombinePath(prefix, key);
            if (IsDeviceLocalOnly(path))
            {
                preserved[key] = value?.DeepClone();
            }
            else if (value is JsonObject childObj && !AtomicMapKeys.Contains(path))
            {
                var nested = ExtractDeviceLocalOnly(childObj, path);
                if (nested.Count > 0)
                {
                    preserved[key] = nested;
                }
            }
        }

        return preserved;
    }

    private static bool TryFindProperty(
        JsonObject obj,
        string key,
        out string matchedKey,
        out JsonNode? value)
    {
        foreach (var kv in obj)
        {
            if (kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                matchedKey = kv.Key;
                value = kv.Value;
                return true;
            }
        }

        matchedKey = string.Empty;
        value = null;
        return false;
    }

    private static string CombinePath(string prefix, string key) =>
        string.IsNullOrEmpty(prefix) ? key : $"{prefix}.{key}";

    private static bool IsSensitiveOrLocalSegment(string segment)
    {
        if (SensitiveSegmentNames.Contains(segment))
        {
            return true;
        }

        foreach (var suffix in SensitiveSegmentSuffixes)
        {
            if (segment.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, SettingSyncScope> BuildKnownScopes() => new(StringComparer.OrdinalIgnoreCase)
    {
        // ==================== General ====================
        ["hotkey"] = SettingSyncScope.Syncable,
        ["language"] = SettingSyncScope.Syncable,
        ["launchAtLogin"] = SettingSyncScope.DeviceLocalOnly,
        ["showTrayIcon"] = SettingSyncScope.Syncable,
        ["checkForUpdates"] = SettingSyncScope.Syncable,
        ["popToRootSeconds"] = SettingSyncScope.Syncable,
        ["escapeBehavior"] = SettingSyncScope.Syncable,
        ["followCursor"] = SettingSyncScope.Syncable,
        ["draggable"] = SettingSyncScope.Syncable,

        // ==================== Appearance ====================
        ["themeMode"] = SettingSyncScope.Syncable,
        ["interfaceSize"] = SettingSyncScope.Syncable,
        ["windowMode"] = SettingSyncScope.Syncable,
        ["liquidGlassIntensity"] = SettingSyncScope.Syncable,
        ["animationsEnabled"] = SettingSyncScope.Syncable,

        // ==================== Launcher ====================
        ["searchSensitivity"] = SettingSyncScope.Syncable,
        ["showSuggestions"] = SettingSyncScope.Syncable,
        ["fileResultsInLauncher"] = SettingSyncScope.Syncable,
        ["compactBarCommands"] = SettingSyncScope.Syncable,
        ["fallbackCommandIds"] = SettingSyncScope.Syncable,
        ["appSearchScopes"] = SettingSyncScope.DeviceLocalOnly,
        ["showWindowsSettings"] = SettingSyncScope.Syncable,
        ["showSystemActions"] = SettingSyncScope.Syncable,
        ["showQuicklinksInLauncher"] = SettingSyncScope.Syncable,
        ["showSnippetsInLauncher"] = SettingSyncScope.Syncable,
        ["showCalculatorInLauncher"] = SettingSyncScope.Syncable,

        // ==================== HotKeys & Hyper Key ====================
        ["hyperKeyEnabled"] = SettingSyncScope.DeviceLocalOnly,
        ["hyperKeySource"] = SettingSyncScope.Syncable,
        ["hyperKeyIncludeShift"] = SettingSyncScope.Syncable,
        ["commandHotkeys"] = SettingSyncScope.Syncable,

        // ==================== Clipboard ====================
        ["clipboard.enabled"] = SettingSyncScope.Syncable,
        ["clipboard.retention"] = SettingSyncScope.Syncable,
        ["clipboard.ocrEnabled"] = SettingSyncScope.DeviceLocalOnly,
        ["clipboard.defaultAction"] = SettingSyncScope.Syncable,
        ["clipboard.excludedApps"] = SettingSyncScope.Syncable,

        // ==================== Snippets ====================
        ["snippets.enabled"] = SettingSyncScope.Syncable,
        ["snippets.autoExpandEnabled"] = SettingSyncScope.DeviceLocalOnly,
        ["snippets.folderPath"] = SettingSyncScope.DeviceLocalOnly,
        ["snippets.defaultAction"] = SettingSyncScope.Syncable,

        // ==================== Quicklinks ====================
        ["quicklinks.enabled"] = SettingSyncScope.Syncable,
        ["quicklinks.confirmDelete"] = SettingSyncScope.Syncable,
        ["quicklinks.openInNewWindow"] = SettingSyncScope.Syncable,
        ["quicklinks.passSelectedTextAsArgument"] = SettingSyncScope.Syncable,

        // ==================== Calculator ====================
        ["calculator.enabled"] = SettingSyncScope.Syncable,
        ["calculator.numberFormat"] = SettingSyncScope.Syncable,
        ["calculator.currencyEnabled"] = SettingSyncScope.Syncable,

        // ==================== Emoji ====================
        ["emoji.enabled"] = SettingSyncScope.Syncable,
        ["emoji.skinTone"] = SettingSyncScope.Syncable,
        ["emoji.gridColumns"] = SettingSyncScope.Syncable,

        // ==================== FileSearch ====================
        ["fileSearch.enabled"] = SettingSyncScope.Syncable,
        ["fileSearch.includeHidden"] = SettingSyncScope.Syncable,
        ["fileSearch.ignorePatterns"] = SettingSyncScope.Syncable,

        // ==================== WindowManagement ====================
        ["windowManagement.enabled"] = SettingSyncScope.Syncable,
        ["windowManagement.showInLauncher"] = SettingSyncScope.Syncable,
        ["windowManagement.gapPx"] = SettingSyncScope.Syncable,
        ["windowManagement.cycling"] = SettingSyncScope.Syncable,
        ["windowManagement.wrapDisplays"] = SettingSyncScope.Syncable,
        ["windowManagement.keepAspectRatio"] = SettingSyncScope.Syncable,
        ["windowManagement.activePreset"] = SettingSyncScope.Syncable,

        // ==================== SystemActions ====================
        ["systemActions.enabled"] = SettingSyncScope.Syncable,
        ["systemActions.showInLauncher"] = SettingSyncScope.Syncable,
        ["systemActions.showHud"] = SettingSyncScope.Syncable,
        ["systemActions.confirmDestructive"] = SettingSyncScope.Syncable,

        // ==================== Notes ====================
        ["notes.enabled"] = SettingSyncScope.Syncable,
        ["notes.renderMarkdown"] = SettingSyncScope.Syncable,
        ["notes.showFormattingBar"] = SettingSyncScope.Syncable,
        ["notes.alwaysOnTop"] = SettingSyncScope.Syncable,
        ["notes.folderPath"] = SettingSyncScope.DeviceLocalOnly,

        // ==================== Dictionary ====================
        ["dictionary.enabled"] = SettingSyncScope.Syncable,
        ["dictionary.showFallback"] = SettingSyncScope.Syncable,
        ["dictionary.defaultScope"] = SettingSyncScope.Syncable,

        // ==================== CustomCommands ====================
        ["customCommands.enabled"] = SettingSyncScope.Syncable,
        ["customCommands.showInLauncher"] = SettingSyncScope.Syncable,
        ["customCommands.showShellFallback"] = SettingSyncScope.Syncable,
        ["customCommands.automationsFolderPath"] = SettingSyncScope.DeviceLocalOnly,

        // ==================== MenuSearch ====================
        ["menuSearch.enabled"] = SettingSyncScope.Syncable,
        ["menuSearch.excludedApps"] = SettingSyncScope.Syncable,

        // ==================== AI & MCP ====================
        ["ai.enabled"] = SettingSyncScope.Syncable,
        ["ai.defaultProviderId"] = SettingSyncScope.Syncable,
        ["ai.defaultModel"] = SettingSyncScope.Syncable,
        ["ai.systemPrompt"] = SettingSyncScope.Syncable,
        ["ai.expandThinking"] = SettingSyncScope.Syncable,
        ["ai.webSearchEnabled"] = SettingSyncScope.Syncable,
        ["ai.quickActionsEnabled"] = SettingSyncScope.Syncable,
        ["ai.translateTargetLanguage"] = SettingSyncScope.Syncable,
        ["ai.monthlyTokenAlertThreshold"] = SettingSyncScope.Syncable,
        ["ai.providers"] = SettingSyncScope.Syncable,
        ["ai.mcpServers"] = SettingSyncScope.DeviceLocalOnly,

        // ==================== Calendar ====================
        ["calendar.enabled"] = SettingSyncScope.Syncable,
        ["calendar.showInLauncher"] = SettingSyncScope.Syncable,
        ["calendar.span"] = SettingSyncScope.Syncable,
        ["calendar.joinWindowMinutes"] = SettingSyncScope.Syncable,
        ["calendar.autoJoinEnabled"] = SettingSyncScope.DeviceLocalOnly,
        ["calendar.autoJoinConfirm"] = SettingSyncScope.Syncable,
        ["calendar.knownServicesOnly"] = SettingSyncScope.Syncable,
        ["calendar.preMeetingCameraPreview"] = SettingSyncScope.DeviceLocalOnly,

        // ==================== Widgets ====================
        ["widgets.enabled"] = SettingSyncScope.Syncable,
        ["widgets.showInRoot"] = SettingSyncScope.Syncable,
        ["widgets.showInCompact"] = SettingSyncScope.Syncable,
        ["widgets.weatherCity"] = SettingSyncScope.Syncable,
        ["widgets.weatherLatitude"] = SettingSyncScope.Syncable,
        ["widgets.weatherLongitude"] = SettingSyncScope.Syncable,
        ["widgets.flightNumber"] = SettingSyncScope.Syncable,
        ["widgets.worldClockZones"] = SettingSyncScope.Syncable,

        // ==================== Dictation ====================
        ["dictation.enabled"] = SettingSyncScope.DeviceLocalOnly,
        ["dictation.triggerMode"] = SettingSyncScope.Syncable,
        ["dictation.modelId"] = SettingSyncScope.DeviceLocalOnly,
        ["dictation.language"] = SettingSyncScope.Syncable,
        ["dictation.destination"] = SettingSyncScope.Syncable,
        ["dictation.duckAudio"] = SettingSyncScope.Syncable,
        ["dictation.adaptCapitalization"] = SettingSyncScope.Syncable,
        ["dictation.playSounds"] = SettingSyncScope.Syncable,

        // ==================== Extensions ====================
        ["extensions.enabled"] = SettingSyncScope.DeviceLocalOnly,
        ["extensions.devModeFolder"] = SettingSyncScope.DeviceLocalOnly,

        // ==================== CloudSync (Strictly Device-Local) ====================
        ["cloudSync"] = SettingSyncScope.DeviceLocalOnly,
        ["cloudSync.enabled"] = SettingSyncScope.DeviceLocalOnly,
        ["cloudSync.transport"] = SettingSyncScope.DeviceLocalOnly,
        ["cloudSync.syncFolderPath"] = SettingSyncScope.DeviceLocalOnly,
        ["cloudSync.webDavUrl"] = SettingSyncScope.DeviceLocalOnly,
        ["cloudSync.webDavUsername"] = SettingSyncScope.DeviceLocalOnly,
        ["cloudSync.categories"] = SettingSyncScope.DeviceLocalOnly,
        ["cloudSync.autoSyncIntervalMinutes"] = SettingSyncScope.DeviceLocalOnly,

        // ==================== Security, Credentials & Consents ====================
        ["apiKey"] = SettingSyncScope.DeviceLocalOnly,
        ["apiKeys"] = SettingSyncScope.DeviceLocalOnly,
        ["oauth"] = SettingSyncScope.DeviceLocalOnly,
        ["oauthTokens"] = SettingSyncScope.DeviceLocalOnly,
        ["deepLinks.consents"] = SettingSyncScope.DeviceLocalOnly,
        ["deepLinks.allowedRules"] = SettingSyncScope.DeviceLocalOnly,
        ["deepLinkConsents"] = SettingSyncScope.DeviceLocalOnly,
        ["mcp.consents"] = SettingSyncScope.DeviceLocalOnly,
        ["mcp.approvedServers"] = SettingSyncScope.DeviceLocalOnly,
        ["mcp.approvedTools"] = SettingSyncScope.DeviceLocalOnly,
        ["mcpConsents"] = SettingSyncScope.DeviceLocalOnly,
    };
}
