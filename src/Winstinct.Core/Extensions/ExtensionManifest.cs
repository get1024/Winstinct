using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Winstinct.Core.Updates;

namespace Winstinct.Core.Extensions;

/// <summary>Capabilities an out-of-process Winstinct extension may declare and request at runtime.</summary>
[Flags]
public enum ExtensionPermission
{
    None = 0,
    Clipboard = 1 << 0,
    Network = 1 << 1,
    Filesystem = 1 << 2,
    Shell = 1 << 3,
    Notifications = 1 << 4,
    AI = 1 << 5,
}

/// <summary>Host runtime used to spawn an extension process.</summary>
public enum ExtensionRuntimeKind
{
    Node,
    Deno,
    Executable,
    PowerShell,
}

/// <summary>Presentation mode of an extension command inside Winstinct.</summary>
public enum ExtensionCommandMode
{
    View,
    NoView,
    Widget,
}

/// <summary>Input argument accepted by an extension command.</summary>
public sealed record ExtensionArgumentDef(
    string Name,
    string Placeholder,
    bool Required = false);

/// <summary>Metadata for a single command exported by an extension manifest.</summary>
public sealed record ExtensionCommandManifest(
    string Name,
    string Title,
    string? Subtitle,
    ExtensionCommandMode Mode,
    IReadOnlyList<ExtensionArgumentDef> Arguments);

/// <summary>Validated manifest describing an installable or dev-mode Winstinct extension.</summary>
public sealed record ExtensionManifest(
    string Id,
    string Name,
    string Version,
    string Author,
    string Description,
    string EntryPoint,
    ExtensionRuntimeKind Runtime,
    ExtensionPermission Permissions,
    IReadOnlyList<ExtensionCommandManifest> Commands,
    string? DirectoryPath = null);

/// <summary>
/// Strict JSON codec and security validator for Winstinct extension manifests.
/// </summary>
public static class ExtensionManifestCodec
{
    /// <summary>Maximum permitted length of an extension or command slug identifier.</summary>
    public const int MaxSlugLength = 64;

    private static readonly JsonSerializerOptions SerializeOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Parses and strictly validates an extension manifest JSON document.
    /// Enforces slug-formatted IDs, strict SemVer 2.0 versions, traversal-free relative entry points,
    /// known runtimes/permissions, and a non-empty list of valid commands.
    /// </summary>
    public static bool TryParse(
        string? json,
        string? dir,
        out ExtensionManifest? manifest,
        out IReadOnlyList<string> errors)
    {
        manifest = null;
        var errorList = new List<string>();

        if (string.IsNullOrWhiteSpace(json))
        {
            errorList.Add("Manifest JSON cannot be empty.");
            errors = errorList;
            return false;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            errorList.Add($"Invalid manifest JSON: {ex.Message}");
            errors = errorList;
            return false;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                errorList.Add("Manifest root must be a JSON object.");
                errors = errorList;
                return false;
            }

            var root = doc.RootElement;
            string? normalizedDir = null;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                try
                {
                    normalizedDir = Path.GetFullPath(dir);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    errorList.Add($"Invalid extension directory path: {ex.Message}");
                }
            }

            // 1. id (strict lowercase kebab-case slug)
            var id = ReadRequiredString(root, "id", errorList);
            if (id is not null && !IsValidSlug(id))
            {
                errorList.Add($"Invalid extension id '{id}'. Expected a lowercase slug matching [a-z0-9] and single hyphens (max {MaxSlugLength} chars).");
            }

            // 2. name
            var name = ReadRequiredString(root, "name", errorList);

            // 3. version (strict SemVer 2.0 without leading 'v')
            var version = ReadRequiredString(root, "version", errorList);
            if (version is not null && !IsValidStrictSemVer(version))
            {
                errorList.Add($"Invalid semantic version '{version}'. Expected strict SemVer 2.0 (e.g. 1.0.0 or 1.2.3-beta.1).");
            }

            // 4. author & description (optional strings; reject non-string types if present)
            var author = ReadOptionalString(root, "author", errorList) ?? string.Empty;
            var description = ReadOptionalString(root, "description", errorList) ?? string.Empty;

            // 5. entryPoint (strict relative path, no traversal or rooted paths)
            var entryPoint = ReadRequiredString(root, "entryPoint", errorList);
            if (entryPoint is not null && !ValidateEntryPoint(entryPoint, normalizedDir, out var entryError))
            {
                errorList.Add(entryError!);
            }

            // 6. runtime
            var runtime = ExtensionRuntimeKind.Node;
            if (!TryReadProperty(root, "runtime", out var runtimeProp) || runtimeProp.ValueKind != JsonValueKind.String)
            {
                errorList.Add("Missing or non-string required field 'runtime'.");
            }
            else if (!TryParseRuntime(runtimeProp.GetString(), out runtime))
            {
                errorList.Add($"Unsupported extension runtime '{runtimeProp.GetString()}'. Expected one of: node, deno, executable, powershell.");
            }

            // 7. permissions (optional, fail closed on unknown permission names)
            var permissions = ExtensionPermission.None;
            if (TryReadProperty(root, "permissions", out var permProp) && permProp.ValueKind != JsonValueKind.Null)
            {
                if (!TryParsePermissions(permProp, out permissions, out var permError))
                {
                    errorList.Add(permError!);
                }
            }

            // 8. commands (required non-empty array)
            var commands = ParseCommands(root, errorList);

            if (errorList.Count > 0)
            {
                errors = errorList;
                return false;
            }

            manifest = new ExtensionManifest(
                Id: id!,
                Name: name!,
                Version: version!,
                Author: author,
                Description: description,
                EntryPoint: NormalizeRelativeEntryPoint(entryPoint!),
                Runtime: runtime,
                Permissions: permissions,
                Commands: commands,
                DirectoryPath: normalizedDir);

            errors = [];
            return true;
        }
    }

    /// <summary>Serializes an <see cref="ExtensionManifest"/> into canonical camelCase JSON.</summary>
    public static string Serialize(ExtensionManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var payload = new
        {
            id = manifest.Id,
            name = manifest.Name,
            version = manifest.Version,
            author = manifest.Author,
            description = manifest.Description,
            entryPoint = manifest.EntryPoint,
            runtime = FormatRuntime(manifest.Runtime),
            permissions = FormatPermissions(manifest.Permissions),
            commands = manifest.Commands.Select(c => new
            {
                name = c.Name,
                title = c.Title,
                subtitle = c.Subtitle,
                mode = FormatCommandMode(c.Mode),
                arguments = c.Arguments.Select(a => new
                {
                    name = a.Name,
                    placeholder = a.Placeholder,
                    required = a.Required,
                }).ToList(),
            }).ToList(),
        };

        return JsonSerializer.Serialize(payload, SerializeOptions);
    }

    /// <summary>Returns true when <paramref name="value"/> is a strict lowercase slug (`a-z`, `0-9`, single `-` separators).</summary>
    public static bool IsValidSlug(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxSlugLength) return false;
        if (value[0] == '-' || value[^1] == '-') return false;

        var prevHyphen = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '-')
            {
                if (prevHyphen) return false;
                prevHyphen = true;
                continue;
            }

            if (!(c is >= 'a' and <= 'z' || c is >= '0' and <= '9'))
            {
                return false;
            }

            prevHyphen = false;
        }

        return true;
    }

    /// <summary>Returns true when <paramref name="version"/> is a strict SemVer 2.0 string (no leading <c>v</c>).</summary>
    public static bool IsValidStrictSemVer(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return false;
        var trimmed = version.Trim();
        if (!string.Equals(trimmed, version, StringComparison.Ordinal)) return false;
        if (trimmed[0] is 'v' or 'V') return false;
        return AppVersion.TryParse(trimmed, out _);
    }

    internal static bool TryParsePermissions(JsonElement element, out ExtensionPermission permissions, out string? error)
    {
        permissions = ExtensionPermission.None;
        error = null;

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    error = "Each entry in 'permissions' must be a string.";
                    return false;
                }

                var token = item.GetString();
                if (!TryParseSinglePermission(token, out var single))
                {
                    error = $"Unknown extension permission '{token}'.";
                    return false;
                }

                permissions |= single;
            }

            return true;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var raw = element.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(raw)) return true;

            foreach (var part in raw.Split(',', StringSplitOptions.TrimEntries))
            {
                if (part.Length == 0) continue;
                if (!TryParseSinglePermission(part, out var single))
                {
                    error = $"Unknown extension permission '{part}'.";
                    return false;
                }
                permissions |= single;
            }

            return true;
        }

        error = "Field 'permissions' must be an array of permission names or a comma-separated string.";
        return false;
    }

    internal static IReadOnlyList<string> FormatPermissions(ExtensionPermission permissions)
    {
        var list = new List<string>();
        if (permissions.HasFlag(ExtensionPermission.Clipboard)) list.Add("clipboard");
        if (permissions.HasFlag(ExtensionPermission.Network)) list.Add("network");
        if (permissions.HasFlag(ExtensionPermission.Filesystem)) list.Add("filesystem");
        if (permissions.HasFlag(ExtensionPermission.Shell)) list.Add("shell");
        if (permissions.HasFlag(ExtensionPermission.Notifications)) list.Add("notifications");
        if (permissions.HasFlag(ExtensionPermission.AI)) list.Add("ai");
        return list;
    }

    internal static bool TryReadProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static List<ExtensionCommandManifest> ParseCommands(JsonElement root, List<string> errors)
    {
        var result = new List<ExtensionCommandManifest>();
        if (!TryReadProperty(root, "commands", out var commandsProp) || commandsProp.ValueKind != JsonValueKind.Array)
        {
            errors.Add("Missing or invalid required field 'commands' (must be a non-empty array).");
            return result;
        }

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;

        foreach (var cmdElem in commandsProp.EnumerateArray())
        {
            var prefix = $"commands[{index}]";
            index++;

            if (cmdElem.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{prefix} must be a JSON object.");
                continue;
            }

            var cmdName = ReadRequiredString(cmdElem, "name", errors, prefix);
            if (cmdName is not null)
            {
                if (!IsValidSlug(cmdName))
                {
                    errors.Add($"{prefix}.name '{cmdName}' must be a valid lowercase slug.");
                }
                else if (!seenNames.Add(cmdName))
                {
                    errors.Add($"Duplicate command name '{cmdName}'.");
                }
            }

            var cmdTitle = ReadRequiredString(cmdElem, "title", errors, prefix);
            var cmdSubtitle = ReadOptionalString(cmdElem, "subtitle", errors, prefix);

            var mode = ExtensionCommandMode.View;
            if (TryReadProperty(cmdElem, "mode", out var modeProp) && modeProp.ValueKind != JsonValueKind.Null)
            {
                if (modeProp.ValueKind != JsonValueKind.String || !TryParseCommandMode(modeProp.GetString(), out mode))
                {
                    errors.Add($"{prefix}.mode has invalid value. Expected one of: view, noView, widget.");
                }
            }

            var args = ParseArguments(cmdElem, prefix, errors);

            if (cmdName is not null && cmdTitle is not null)
            {
                result.Add(new ExtensionCommandManifest(
                    Name: cmdName,
                    Title: cmdTitle,
                    Subtitle: string.IsNullOrWhiteSpace(cmdSubtitle) ? null : cmdSubtitle,
                    Mode: mode,
                    Arguments: args));
            }
        }

        if (index == 0)
        {
            errors.Add("Field 'commands' must contain at least one command.");
        }

        return result;
    }

    private static List<ExtensionArgumentDef> ParseArguments(JsonElement cmdElem, string prefix, List<string> errors)
    {
        var result = new List<ExtensionArgumentDef>();
        if (!TryReadProperty(cmdElem, "arguments", out var argsProp) || argsProp.ValueKind == JsonValueKind.Null)
        {
            return result;
        }

        if (argsProp.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{prefix}.arguments must be an array.");
            return result;
        }

        var argIdx = 0;
        foreach (var argElem in argsProp.EnumerateArray())
        {
            var argPrefix = $"{prefix}.arguments[{argIdx}]";
            argIdx++;

            if (argElem.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{argPrefix} must be a JSON object.");
                continue;
            }

            var argName = ReadRequiredString(argElem, "name", errors, argPrefix);
            var placeholder = ReadOptionalString(argElem, "placeholder", errors, argPrefix) ?? string.Empty;

            var required = false;
            if (TryReadProperty(argElem, "required", out var reqProp) && reqProp.ValueKind != JsonValueKind.Null)
            {
                if (reqProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    required = reqProp.GetBoolean();
                }
                else
                {
                    errors.Add($"{argPrefix}.required must be a boolean.");
                }
            }

            if (argName is not null)
            {
                result.Add(new ExtensionArgumentDef(argName, placeholder, required));
            }
        }

        return result;
    }

    private static bool ValidateEntryPoint(string entryPoint, string? normalizedDir, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(entryPoint))
        {
            error = "Entry point cannot be empty.";
            return false;
        }

        for (var i = 0; i < entryPoint.Length; i++)
        {
            var c = entryPoint[i];
            if (c < 0x20 || c == 0x7F)
            {
                error = "Entry point cannot contain control characters.";
                return false;
            }
        }

        if (entryPoint.Contains(':', StringComparison.Ordinal))
        {
            error = $"Entry point '{entryPoint}' must be a relative file path without drive prefixes or colons.";
            return false;
        }

        if (entryPoint[0] is '/' or '\\' or '~' || Path.IsPathRooted(entryPoint) || Path.IsPathFullyQualified(entryPoint))
        {
            error = $"Entry point '{entryPoint}' must be a relative path inside the extension directory.";
            return false;
        }

        if (entryPoint[^1] is '/' or '\\')
        {
            error = $"Entry point '{entryPoint}' must reference a file, not a directory.";
            return false;
        }

        var segments = entryPoint.Split(['/', '\\']);
        var hasFileSegment = false;
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length == 0)
            {
                error = $"Entry point '{entryPoint}' contains an empty path segment.";
                return false;
            }

            if (segment == "..")
            {
                error = $"Entry point '{entryPoint}' cannot contain '..' path traversal segments.";
                return false;
            }

            if (segment != ".")
            {
                hasFileSegment = true;
            }
        }

        if (!hasFileSegment || segments[^1] == ".")
        {
            error = $"Entry point '{entryPoint}' must reference a valid file.";
            return false;
        }

        if (normalizedDir is not null)
        {
            try
            {
                var dirWithSep = normalizedDir.EndsWith(Path.DirectorySeparatorChar)
                    ? normalizedDir
                    : normalizedDir + Path.DirectorySeparatorChar;
                var resolved = Path.GetFullPath(Path.Combine(normalizedDir, entryPoint));
                if (!resolved.StartsWith(dirWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"Entry point '{entryPoint}' escapes the extension directory.";
                    return false;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                error = $"Invalid entry point path '{entryPoint}': {ex.Message}";
                return false;
            }
        }

        return true;
    }

    private static string NormalizeRelativeEntryPoint(string entryPoint)
    {
        var normalized = entryPoint.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }
        return normalized;
    }

    private static string? ReadRequiredString(JsonElement obj, string field, List<string> errors, string? prefix = null)
    {
        var label = prefix is null ? field : $"{prefix}.{field}";
        if (!TryReadProperty(obj, field, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            errors.Add($"Missing or non-string required field '{label}'.");
            return null;
        }

        var value = prop.GetString()?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            errors.Add($"Required field '{label}' cannot be blank.");
            return null;
        }

        return value;
    }

    private static string? ReadOptionalString(JsonElement obj, string field, List<string> errors, string? prefix = null)
    {
        if (!TryReadProperty(obj, field, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            var label = prefix is null ? field : $"{prefix}.{field}";
            errors.Add($"Optional field '{label}' must be a string.");
            return null;
        }

        return prop.GetString()?.Trim();
    }

    private static bool TryParseRuntime(string? raw, out ExtensionRuntimeKind runtime)
    {
        runtime = ExtensionRuntimeKind.Node;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        switch (raw.Trim().ToLowerInvariant())
        {
            case "node":
            case "nodejs":
                runtime = ExtensionRuntimeKind.Node;
                return true;
            case "deno":
                runtime = ExtensionRuntimeKind.Deno;
                return true;
            case "executable":
            case "exe":
            case "binary":
                runtime = ExtensionRuntimeKind.Executable;
                return true;
            case "powershell":
            case "pwsh":
                runtime = ExtensionRuntimeKind.PowerShell;
                return true;
            default:
                return false;
        }
    }

    private static bool TryParseCommandMode(string? raw, out ExtensionCommandMode mode)
    {
        mode = ExtensionCommandMode.View;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        switch (raw.Trim().ToLowerInvariant())
        {
            case "view":
                mode = ExtensionCommandMode.View;
                return true;
            case "noview":
            case "no-view":
            case "no_view":
                mode = ExtensionCommandMode.NoView;
                return true;
            case "widget":
                mode = ExtensionCommandMode.Widget;
                return true;
            default:
                return false;
        }
    }

    internal static bool TryParseSinglePermission(string? raw, out ExtensionPermission permission)
    {
        permission = ExtensionPermission.None;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        switch (raw.Trim().ToLowerInvariant())
        {
            case "none":
                permission = ExtensionPermission.None;
                return true;
            case "clipboard":
                permission = ExtensionPermission.Clipboard;
                return true;
            case "network":
                permission = ExtensionPermission.Network;
                return true;
            case "filesystem":
                permission = ExtensionPermission.Filesystem;
                return true;
            case "shell":
                permission = ExtensionPermission.Shell;
                return true;
            case "notifications":
                permission = ExtensionPermission.Notifications;
                return true;
            case "ai":
                permission = ExtensionPermission.AI;
                return true;
            default:
                return false;
        }
    }

    private static string FormatRuntime(ExtensionRuntimeKind runtime) => runtime switch
    {
        ExtensionRuntimeKind.Node => "node",
        ExtensionRuntimeKind.Deno => "deno",
        ExtensionRuntimeKind.Executable => "executable",
        ExtensionRuntimeKind.PowerShell => "powershell",
        _ => "node",
    };

    private static string FormatCommandMode(ExtensionCommandMode mode) => mode switch
    {
        ExtensionCommandMode.View => "view",
        ExtensionCommandMode.NoView => "noView",
        ExtensionCommandMode.Widget => "widget",
        _ => "view",
    };
}
