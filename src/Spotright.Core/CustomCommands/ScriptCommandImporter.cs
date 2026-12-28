using System.Text.Json;

namespace Spotright.Core.CustomCommands;

/// <summary>
/// Imports <c>.ps1</c>, <c>.bat</c>, <c>.cmd</c>, <c>.sh</c>, and <c>.py</c> script files into
/// <see cref="CustomCommandEntry"/> instances by parsing <c>@spotright.*</c> metadata comments and shebang lines.
/// </summary>
public static class ScriptCommandImporter
{
    private const int MaxMetadataHeaderLines = 60;

    public static readonly IReadOnlySet<string> SupportedExtensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".ps1",
            ".bat",
            ".cmd",
            ".sh",
            ".py",
        };

    /// <summary>True when <paramref name="scriptPath"/> has an extension supported by the script importer.</summary>
    public static bool IsSupportedExtension(string? scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath)) return false;
        var ext = Path.GetExtension(scriptPath.Trim());
        return ext.Length > 0 && SupportedExtensions.Contains(ext);
    }

    /// <summary>Imports a single script file from disk into a <see cref="CustomCommandEntry"/>.</summary>
    public static CustomCommandEntry ImportFile(string scriptPath, DateTimeOffset? timestamp = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);
        var fullPath = Path.GetFullPath(scriptPath);
        if (!IsSupportedExtension(fullPath))
        {
            throw new NotSupportedException($"Unsupported script extension '{Path.GetExtension(fullPath)}'.");
        }

        var content = File.ReadAllText(fullPath);
        return Parse(fullPath, content, timestamp);
    }

    /// <summary>Scans <paramref name="directoryPath"/> for supported script files and imports all readable scripts.</summary>
    public static IReadOnlyList<CustomCommandEntry> ImportDirectory(
        string directoryPath,
        bool recursive = false,
        DateTimeOffset? timestamp = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        if (!Directory.Exists(directoryPath)) return [];

        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var results = new List<CustomCommandEntry>();

        foreach (var file in Directory.EnumerateFiles(directoryPath, "*.*", option)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (!IsSupportedExtension(file)) continue;
            var fileName = Path.GetFileName(file);
            if (fileName.StartsWith('.')) continue;

            try
            {
                results.Add(ImportFile(file, timestamp));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Skip unreadable script files during batch import.
            }
        }

        return results;
    }

    /// <summary>
    /// Pure parser turning a script path and its text content into a <see cref="CustomCommandEntry"/>.
    /// Recognizes <c>#!</c>, <c>@spotright.title</c>, <c>@spotright.mode</c>, <c>@spotright.arg1..3</c>,
    /// <c>@spotright.confirm</c>, <c>@spotright.cwd</c>, <c>@spotright.alias</c>, <c>@spotright.icon</c>,
    /// <c>@spotright.tint</c>, and <c>@spotright.shell</c>.
    /// </summary>
    public static CustomCommandEntry Parse(string scriptPath, string content, DateTimeOffset? timestamp = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);
        ArgumentNullException.ThrowIfNull(content);

        var normalizedPath = scriptPath.Trim();
        var extension = Path.GetExtension(normalizedPath);
        if (!SupportedExtensions.Contains(extension))
        {
            throw new NotSupportedException($"Unsupported script extension '{extension}'.");
        }

        var now = timestamp ?? DateTimeOffset.UtcNow;
        var isBatch = extension.Equals(".bat", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase);

        string? title = null;
        var outputMode = CustomCommandOutputMode.FullOutput;
        var requiresConfirmation = false;
        string? cwd = null;
        string? alias = null;
        string? iconGlyph = null;
        string? iconTint = null;
        CustomCommandShell? explicitShell = null;
        string? shebang = null;
        var args = new CustomCommandArgument?[CustomCommandEntry.MaxArguments];

        using var reader = new StringReader(content);
        var lineNumber = 0;

        while (lineNumber < MaxMetadataHeaderLines && reader.ReadLine() is { } rawLine)
        {
            lineNumber++;
            var trimmed = rawLine.Trim();

            if (lineNumber == 1 && trimmed.StartsWith("#!", StringComparison.Ordinal))
            {
                shebang = trimmed[2..].Trim();
                continue;
            }

            if (trimmed.Length == 0) continue;

            // Batch files commonly begin with `@echo off` before REM/:: metadata comments.
            if (isBatch && trimmed.Equals("@echo off", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryExtractCommentBody(trimmed, isBatch, out var commentBody))
            {
                // Stop scanning metadata once executable script body begins.
                break;
            }

            if (!TryParseDirective(commentBody, out var directive, out var value))
            {
                continue;
            }

            switch (directive)
            {
                case "title":
                    if (value.Length > 0) title = value;
                    break;

                case "mode":
                    if (TryParseOutputMode(value, out var parsedMode))
                    {
                        outputMode = parsedMode;
                    }
                    break;

                case "arg1":
                    args[0] = ParseArgumentSpec(value, fallbackName: "Argument 1");
                    break;

                case "arg2":
                    args[1] = ParseArgumentSpec(value, fallbackName: "Argument 2");
                    break;

                case "arg3":
                    args[2] = ParseArgumentSpec(value, fallbackName: "Argument 3");
                    break;

                case "confirm":
                    requiresConfirmation = ParseConfirmFlag(value);
                    break;

                case "cwd":
                    cwd = value.Length == 0 ? null : value;
                    break;

                case "alias":
                    alias = value.Length == 0 ? null : value;
                    break;

                case "icon":
                    iconGlyph = value.Length == 0 ? null : value;
                    break;

                case "tint":
                    iconTint = value.Length == 0 ? null : value;
                    break;

                case "shell":
                    if (TryParseShell(value, out var parsedShell))
                    {
                        explicitShell = parsedShell;
                    }
                    break;
            }
        }

        var (shell, command) = ResolveShellAndCommand(normalizedPath, extension, shebang, explicitShell);
        var resolvedTitle = !string.IsNullOrWhiteSpace(title)
            ? title
            : Path.GetFileNameWithoutExtension(normalizedPath);

        var orderedArgs = new List<CustomCommandArgument>(CustomCommandEntry.MaxArguments);
        foreach (var arg in args)
        {
            if (arg is not null)
            {
                orderedArgs.Add(arg);
            }
        }

        return new CustomCommandEntry(
            Id: Guid.NewGuid().ToString("N"),
            Name: resolvedTitle,
            Command: command,
            Shell: shell,
            OutputMode: outputMode,
            WorkingDirectory: cwd,
            Arguments: orderedArgs,
            RequiresConfirmation: requiresConfirmation,
            Alias: alias,
            IconGlyph: iconGlyph,
            IconTint: iconTint,
            IsEnabled: true,
            IsPinned: false,
            CreatedAt: now,
            UpdatedAt: now);
    }

    private static (CustomCommandShell Shell, string Command) ResolveShellAndCommand(
        string scriptPath,
        string extension,
        string? shebang,
        CustomCommandShell? explicitShell)
    {
        var shebangInterpreter = ExtractShebangInterpreter(shebang);

        if (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            return (explicitShell ?? CustomCommandShell.PowerShell, scriptPath);
        }

        if (extension.Equals(".bat", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            return (explicitShell ?? CustomCommandShell.Cmd, scriptPath);
        }

        if (extension.Equals(".sh", StringComparison.OrdinalIgnoreCase))
        {
            return (explicitShell ?? CustomCommandShell.Wsl, scriptPath);
        }

        if (extension.Equals(".py", StringComparison.OrdinalIgnoreCase))
        {
            var pythonExe = shebangInterpreter is not null
                && shebangInterpreter.StartsWith("python", StringComparison.OrdinalIgnoreCase)
                ? shebangInterpreter
                : "python";
            return (explicitShell ?? CustomCommandShell.Executable, $"{pythonExe} \"{scriptPath}\"");
        }

        return (explicitShell ?? CustomCommandShell.Executable, $"\"{scriptPath}\"");
    }

    private static string? ExtractShebangInterpreter(string? shebang)
    {
        if (string.IsNullOrWhiteSpace(shebang)) return null;
        var parts = shebang.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;

        var first = Path.GetFileName(parts[0]);
        if (first.Equals("env", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 1; i < parts.Length; i++)
            {
                if (!parts[i].StartsWith('-'))
                {
                    return Path.GetFileName(parts[i]);
                }
            }
            return null;
        }

        return first;
    }

    private static bool TryExtractCommentBody(string trimmedLine, bool isBatch, out string body)
    {
        if (trimmedLine.StartsWith('#'))
        {
            body = trimmedLine[1..].Trim();
            return true;
        }

        if (isBatch)
        {
            if (trimmedLine.StartsWith("::", StringComparison.Ordinal))
            {
                body = trimmedLine[2..].Trim();
                return true;
            }

            if (trimmedLine.StartsWith("REM", StringComparison.OrdinalIgnoreCase)
                && (trimmedLine.Length == 3 || char.IsWhiteSpace(trimmedLine[3])))
            {
                body = trimmedLine.Length > 3 ? trimmedLine[3..].Trim() : string.Empty;
                return true;
            }
        }

        body = string.Empty;
        return false;
    }

    private static bool TryParseDirective(string commentBody, out string directive, out string value)
    {
        directive = string.Empty;
        value = string.Empty;

        const string prefix = "@spotright.";
        if (!commentBody.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = commentBody[prefix.Length..];
        var sepIndex = rest.IndexOfAny([' ', '\t', ':', '=']);
        if (sepIndex < 0)
        {
            directive = rest.Trim().ToLowerInvariant();
            value = string.Empty;
            return directive.Length > 0;
        }

        directive = rest[..sepIndex].Trim().ToLowerInvariant();
        value = rest[(sepIndex + 1)..].Trim();
        if (value.StartsWith(':') || value.StartsWith('='))
        {
            value = value[1..].Trim();
        }

        return directive.Length > 0;
    }

    private static bool TryParseOutputMode(string value, out CustomCommandOutputMode mode)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "full":
            case "fulloutput":
            case "full-output":
            case "full_output":
                mode = CustomCommandOutputMode.FullOutput;
                return true;

            case "toast":
            case "compact":
                mode = CustomCommandOutputMode.Toast;
                return true;

            case "silent":
            case "none":
                mode = CustomCommandOutputMode.Silent;
                return true;

            default:
                mode = CustomCommandOutputMode.FullOutput;
                return false;
        }
    }

    private static bool TryParseShell(string value, out CustomCommandShell shell)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "powershell":
            case "pwsh":
            case "ps":
            case "ps1":
                shell = CustomCommandShell.PowerShell;
                return true;

            case "cmd":
            case "bat":
            case "batch":
                shell = CustomCommandShell.Cmd;
                return true;

            case "wsl":
            case "sh":
            case "bash":
                shell = CustomCommandShell.Wsl;
                return true;

            case "executable":
            case "exe":
            case "direct":
                shell = CustomCommandShell.Executable;
                return true;

            default:
                shell = CustomCommandShell.PowerShell;
                return false;
        }
    }

    private static bool ParseConfirmFlag(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        return value.Trim().ToLowerInvariant() switch
        {
            "true" or "yes" or "y" or "1" or "on" => true,
            "false" or "no" or "n" or "0" or "off" => false,
            _ => false,
        };
    }

    private static CustomCommandArgument? ParseArgumentSpec(string value, string fallbackName)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return null;

        // 1. JSON object form: {"name":"Host","placeholder":"1.1.1.1","default":"localhost","optional":true}
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = doc.RootElement;
                    var name = GetJsonString(root, "name") ?? GetJsonString(root, "placeholder") ?? fallbackName;
                    var placeholder = GetJsonString(root, "placeholder");
                    var defaultValue = GetJsonString(root, "default") ?? GetJsonString(root, "defaultValue");
                    var optional = GetJsonBool(root, "optional");
                    return new CustomCommandArgument(name, placeholder, defaultValue, optional);
                }
            }
            catch (JsonException)
            {
                // Fall back to pipe/plain parsing.
            }
        }

        // 2. Pipe-delimited form: Host | placeholder=example.com | default=1.1.1.1 | optional
        if (trimmed.Contains('|'))
        {
            string? name = null;
            string? placeholder = null;
            string? defaultValue = null;
            var optional = false;

            foreach (var rawPart in trimmed.Split('|'))
            {
                var part = rawPart.Trim();
                if (part.Length == 0) continue;

                var eq = part.IndexOf('=');
                if (eq > 0)
                {
                    var key = part[..eq].Trim().ToLowerInvariant();
                    var val = Unquote(part[(eq + 1)..].Trim());
                    switch (key)
                    {
                        case "name": name = val; break;
                        case "placeholder": placeholder = val; break;
                        case "default":
                        case "defaultvalue": defaultValue = val; break;
                        case "optional": optional = ParseConfirmFlag(val); break;
                    }
                }
                else if (part.Equals("optional", StringComparison.OrdinalIgnoreCase))
                {
                    optional = true;
                }
                else if (name is null)
                {
                    name = Unquote(part);
                }
                else if (placeholder is null)
                {
                    placeholder = Unquote(part);
                }
            }

            return new CustomCommandArgument(
                string.IsNullOrWhiteSpace(name) ? fallbackName : name,
                string.IsNullOrWhiteSpace(placeholder) ? null : placeholder,
                string.IsNullOrWhiteSpace(defaultValue) ? null : defaultValue,
                optional);
        }

        // 3. Simple form: `Hostname` or `Hostname (optional)`
        var isOptional = false;
        var cleanName = trimmed;
        const string optionalSuffix = "(optional)";
        if (cleanName.EndsWith(optionalSuffix, StringComparison.OrdinalIgnoreCase))
        {
            isOptional = true;
            cleanName = cleanName[..^optionalSuffix.Length].Trim();
        }

        cleanName = Unquote(cleanName);
        if (cleanName.Length == 0) cleanName = fallbackName;
        return new CustomCommandArgument(cleanName, null, null, isOptional);
    }

    private static string? GetJsonString(JsonElement obj, string propertyName)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)
                && prop.Value.ValueKind == JsonValueKind.String)
            {
                var text = prop.Value.GetString()?.Trim();
                return string.IsNullOrEmpty(text) ? null : text;
            }
        }
        return null;
    }

    private static bool GetJsonBool(JsonElement obj, string propertyName)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (!prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.True) return true;
            if (prop.Value.ValueKind == JsonValueKind.False) return false;
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                return ParseConfirmFlag(prop.Value.GetString() ?? string.Empty);
            }
        }
        return false;
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1].Trim();
        }
        return value;
    }
}
