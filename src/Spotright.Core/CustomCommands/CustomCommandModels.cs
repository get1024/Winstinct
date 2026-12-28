using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Spotright.Core.CustomCommands;

/// <summary>Execution shell or runtime used to launch a custom command.</summary>
public enum CustomCommandShell
{
    PowerShell,
    Cmd,
    Wsl,
    Executable,
}

/// <summary>How command output is presented after execution.</summary>
public enum CustomCommandOutputMode
{
    FullOutput,
    Toast,
    Silent,
}

/// <summary>A single positional argument accepted by a custom command (up to 3 per command).</summary>
public sealed record CustomCommandArgument(
    string Name,
    string? Placeholder = null,
    string? DefaultValue = null,
    bool Optional = false)
{
    /// <summary>True when the user must supply a value because no default is available and the argument is not optional.</summary>
    [JsonIgnore]
    public bool IsRequired => !Optional && string.IsNullOrEmpty(DefaultValue);
}

/// <summary>A user-authored shell or script command exposed in Spotright.</summary>
public sealed record CustomCommandEntry(
    string Id,
    string Name,
    string Command,
    CustomCommandShell Shell,
    CustomCommandOutputMode OutputMode,
    string? WorkingDirectory,
    IReadOnlyList<CustomCommandArgument> Arguments,
    bool RequiresConfirmation,
    string? Alias,
    string? IconGlyph,
    string? IconTint,
    bool IsEnabled,
    bool IsPinned,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    private static readonly CompareInfo Collation = CultureInfo.InvariantCulture.CompareInfo;

    /// <summary>Maximum number of positional arguments supported by a custom command.</summary>
    public const int MaxArguments = 3;

    /// <summary>Canonical launcher entry identifier.</summary>
    [JsonIgnore]
    public string EntryId => $"custom-command:{Id}";

    /// <summary>Trimmed alias or null when blank.</summary>
    [JsonIgnore]
    public string? EffectiveAlias => string.IsNullOrWhiteSpace(Alias) ? null : Alias.Trim();

    /// <summary>Canonical display order: pinned first, then numeric case-insensitive name, then id.</summary>
    public static int CompareDisplayOrder(CustomCommandEntry left, CustomCommandEntry right)
    {
        if (left.IsPinned != right.IsPinned) return left.IsPinned ? -1 : 1;

        var nameOrder = Collation.Compare(
            left.Name, right.Name, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        return nameOrder != 0
            ? Math.Sign(nameOrder)
            : string.Compare(left.Id, right.Id, StringComparison.Ordinal);
    }
}

/// <summary>Configurable shell executable names used by <see cref="CommandInvocationBuilder"/>.</summary>
public sealed record CommandShellOptions(
    string PowerShellExecutable = "powershell.exe",
    string CmdExecutable = "cmd.exe",
    string WslExecutable = "wsl.exe")
{
    public static readonly CommandShellOptions Default = new();
}

/// <summary>Safe, shell-injection-free process invocation specification.</summary>
public sealed record CommandInvocation(
    string FileName,
    IReadOnlyList<string> ArgumentList,
    IDictionary<string, string> EnvironmentVars,
    string? WorkingDirectory = null);

/// <summary>
/// Pure safe argument builder for custom commands.
/// Never splices untrusted user arguments raw into shell command strings; passes them via
/// discrete positional arguments and <c>SPOTRIGHT_ARG_1..3</c> environment variables.
/// </summary>
public static class CommandInvocationBuilder
{
    public const int MaxArguments = CustomCommandEntry.MaxArguments;

    private static readonly char[] CmdUnsafePathChars = ['&', '|', '<', '>', '^', '%', '!', '\r', '\n'];
    private static readonly char[] ShUnsafePathChars = [';', '&', '|', '`', '$', '(', ')', '<', '>', '\r', '\n'];

    /// <summary>Builds a safe process invocation using positional argument values.</summary>
    public static CommandInvocation Build(
        CustomCommandEntry entry,
        IReadOnlyList<string?>? argumentValues = null,
        CommandShellOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var shellOptions = options ?? CommandShellOptions.Default;

        var command = (entry.Command ?? string.Empty).Trim();
        if (command.Length == 0)
        {
            throw new ArgumentException("Custom command cannot be empty.", nameof(entry));
        }
        EnsureNoNullChars(command, nameof(entry));

        var workingDirectory = string.IsNullOrWhiteSpace(entry.WorkingDirectory)
            ? null
            : entry.WorkingDirectory.Trim();
        if (workingDirectory is not null)
        {
            EnsureNoNullChars(workingDirectory, nameof(entry));
        }

        var resolvedArgs = ResolveArguments(entry.Arguments ?? [], argumentValues);
        var env = BuildEnvironment(resolvedArgs, entry.Shell);

        return entry.Shell switch
        {
            CustomCommandShell.PowerShell => BuildPowerShell(command, resolvedArgs, env, workingDirectory, shellOptions),
            CustomCommandShell.Cmd => BuildCmd(command, resolvedArgs, env, workingDirectory, shellOptions),
            CustomCommandShell.Wsl => BuildWsl(command, resolvedArgs, env, workingDirectory, shellOptions),
            CustomCommandShell.Executable => BuildExecutable(command, resolvedArgs, env, workingDirectory),
            _ => throw new ArgumentOutOfRangeException(nameof(entry), entry.Shell, "Unsupported custom command shell."),
        };
    }

    /// <summary>Builds a safe process invocation using named argument values matched to declared argument names.</summary>
    public static CommandInvocation Build(
        CustomCommandEntry entry,
        IReadOnlyDictionary<string, string?>? namedArguments,
        CommandShellOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var declared = entry.Arguments ?? [];
        if (namedArguments is null || namedArguments.Count == 0)
        {
            return Build(entry, (IReadOnlyList<string?>?)null, options);
        }

        var lookup = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in namedArguments)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                lookup[key.Trim()] = value;
            }
        }

        var positional = new string?[declared.Count];
        for (var i = 0; i < declared.Count; i++)
        {
            var argName = declared[i].Name.Trim();
            if (lookup.TryGetValue(argName, out var byName))
            {
                positional[i] = byName;
            }
            else if (lookup.TryGetValue($"arg{i + 1}", out var byIndex))
            {
                positional[i] = byIndex;
            }
        }

        return Build(entry, positional, options);
    }

    /// <summary>
    /// Splits an executable command line into discrete tokens, respecting double quotes while
    /// preserving Windows backslash paths cleanly.
    /// </summary>
    public static IReadOnlyList<string> TokenizeCommandLine(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return [];

        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;

        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];

            if (c == '\\')
            {
                var slashCount = 0;
                while (i < commandLine.Length && commandLine[i] == '\\')
                {
                    slashCount++;
                    i++;
                }

                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    current.Append('\\', slashCount / 2);
                    hasToken = true;
                    if (slashCount % 2 == 1)
                    {
                        current.Append('"');
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else
                {
                    current.Append('\\', slashCount);
                    hasToken = true;
                    i--;
                }
                continue;
            }

            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }

            current.Append(c);
            hasToken = true;
        }

        if (hasToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static List<string> ResolveArguments(
        IReadOnlyList<CustomCommandArgument> declared,
        IReadOnlyList<string?>? supplied)
    {
        if (declared.Count > MaxArguments)
        {
            throw new ArgumentException($"A custom command supports at most {MaxArguments} positional arguments.");
        }

        var suppliedCount = supplied?.Count ?? 0;
        if (suppliedCount > MaxArguments)
        {
            throw new ArgumentException($"At most {MaxArguments} positional argument values may be provided.");
        }

        var resolved = new List<string>(Math.Max(declared.Count, suppliedCount));

        for (var i = 0; i < declared.Count; i++)
        {
            var spec = declared[i];
            var provided = supplied is not null && i < supplied.Count ? supplied[i] : null;
            var value = !string.IsNullOrEmpty(provided) ? provided : spec.DefaultValue;

            if (string.IsNullOrEmpty(value))
            {
                if (!spec.Optional)
                {
                    throw new ArgumentException(
                        $"Missing required argument '{spec.Name}' (position {i + 1}).");
                }
                value = string.Empty;
            }

            EnsureNoNullChars(value, nameof(supplied));
            resolved.Add(value);
        }

        // Allow passing up to 3 ad-hoc positional arguments when none were explicitly declared.
        if (declared.Count == 0 && supplied is not null)
        {
            for (var i = 0; i < supplied.Count; i++)
            {
                var value = supplied[i] ?? string.Empty;
                EnsureNoNullChars(value, nameof(supplied));
                resolved.Add(value);
            }
        }

        return resolved;
    }

    private static Dictionary<string, string> BuildEnvironment(
        IReadOnlyList<string> resolvedArgs,
        CustomCommandShell shell)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var wslNames = shell == CustomCommandShell.Wsl ? new List<string>(resolvedArgs.Count) : null;

        for (var i = 0; i < resolvedArgs.Count; i++)
        {
            var varName = $"SPOTRIGHT_ARG_{i + 1}";
            env[varName] = resolvedArgs[i];
            wslNames?.Add(varName);
        }

        if (wslNames is { Count: > 0 })
        {
            env["WSLENV"] = string.Join(':', wslNames);
        }

        return env;
    }

    private static CommandInvocation BuildPowerShell(
        string command,
        IReadOnlyList<string> resolvedArgs,
        Dictionary<string, string> env,
        string? workingDirectory,
        CommandShellOptions options)
    {
        if (TryExtractScriptFilePath(command, [".ps1"], ['\r', '\n'], out var scriptPath))
        {
            var args = new List<string>(6 + resolvedArgs.Count)
            {
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "Bypass",
                "-File",
                scriptPath,
            };
            // Under -File, PowerShell binds subsequent ArgumentList tokens as literal strings, never code.
            args.AddRange(resolvedArgs);
            return new CommandInvocation(options.PowerShellExecutable, args, env, workingDirectory);
        }

        // For inline PowerShell commands, never interpolate raw user arguments into the script string.
        // Pass values via SPOTRIGHT_ARG_1..3 and forward them to the script block as typed string expressions.
        var script = resolvedArgs.Count == 0
            ? command
            : BuildPowerShellWrapper(command, resolvedArgs.Count);

        return new CommandInvocation(
            options.PowerShellExecutable,
            ["-NoProfile", "-NonInteractive", "-Command", script],
            env,
            workingDirectory);
    }

    private static string BuildPowerShellWrapper(string command, int argCount)
    {
        var sb = new StringBuilder(command.Length + 64);
        sb.Append("& {\n");
        sb.Append(command);
        sb.Append("\n}");
        for (var i = 1; i <= argCount; i++)
        {
            sb.Append(" $env:SPOTRIGHT_ARG_");
            sb.Append(i);
        }
        return sb.ToString();
    }

    private static CommandInvocation BuildCmd(
        string command,
        IReadOnlyList<string> resolvedArgs,
        Dictionary<string, string> env,
        string? workingDirectory,
        CommandShellOptions options)
    {
        if (TryExtractScriptFilePath(command, [".bat", ".cmd"], CmdUnsafePathChars, out var scriptPath))
        {
            if (resolvedArgs.Count == 0)
            {
                return new CommandInvocation(
                    options.CmdExecutable,
                    ["/D", "/S", "/C", $"call \"{scriptPath}\""],
                    env,
                    workingDirectory);
            }

            // Delayed expansion (!SPOTRIGHT_ARG_n!) is evaluated AFTER cmd.exe parses operators (&, |, >, <),
            // preventing metacharacter injection while passing %1..%3 to the batch script cleanly.
            var callBuilder = new StringBuilder();
            callBuilder.Append("call \"");
            callBuilder.Append(scriptPath);
            callBuilder.Append('"');
            for (var i = 1; i <= resolvedArgs.Count; i++)
            {
                callBuilder.Append(" \"!SPOTRIGHT_ARG_");
                callBuilder.Append(i);
                callBuilder.Append("!\"");
            }

            return new CommandInvocation(
                options.CmdExecutable,
                ["/D", "/V:ON", "/S", "/C", callBuilder.ToString()],
                env,
                workingDirectory);
        }

        // Inline cmd.exe commands read user values from %SPOTRIGHT_ARG_1..3%; never splice raw args.
        return new CommandInvocation(
            options.CmdExecutable,
            ["/D", "/S", "/C", command],
            env,
            workingDirectory);
    }

    private static CommandInvocation BuildWsl(
        string command,
        IReadOnlyList<string> resolvedArgs,
        Dictionary<string, string> env,
        string? workingDirectory,
        CommandShellOptions options)
    {
        if (TryExtractScriptFilePath(command, [".sh"], ShUnsafePathChars, out var scriptPath))
        {
            var args = new List<string>(3 + resolvedArgs.Count)
            {
                "--",
                "sh",
                scriptPath,
            };
            args.AddRange(resolvedArgs);
            return new CommandInvocation(options.WslExecutable, args, env, workingDirectory);
        }

        // POSIX `sh -c <script> <arg0> <arg1> <arg2> <arg3>` binds $1..$3 without ever parsing user args as shell syntax.
        var inlineArgs = new List<string>(5 + resolvedArgs.Count)
        {
            "--",
            "sh",
            "-c",
            command,
            "spotright",
        };
        inlineArgs.AddRange(resolvedArgs);

        return new CommandInvocation(options.WslExecutable, inlineArgs, env, workingDirectory);
    }

    private static CommandInvocation BuildExecutable(
        string command,
        IReadOnlyList<string> resolvedArgs,
        Dictionary<string, string> env,
        string? workingDirectory)
    {
        var tokens = TokenizeCommandLine(command);
        if (tokens.Count == 0 || string.IsNullOrWhiteSpace(tokens[0]))
        {
            throw new ArgumentException("Executable command must specify a file name.", nameof(command));
        }

        var fileName = tokens[0];
        var args = new List<string>(tokens.Count - 1 + resolvedArgs.Count);
        for (var i = 1; i < tokens.Count; i++)
        {
            args.Add(tokens[i]);
        }
        args.AddRange(resolvedArgs);

        return new CommandInvocation(fileName, args, env, workingDirectory);
    }

    private static bool TryExtractScriptFilePath(
        string command,
        ReadOnlySpan<string> extensions,
        ReadOnlySpan<char> disallowedChars,
        out string scriptPath)
    {
        scriptPath = string.Empty;
        var candidate = command.Trim();
        if (candidate.Length >= 2 && candidate[0] == '"' && candidate[^1] == '"')
        {
            var inner = candidate[1..^1];
            if (inner.Contains('"')) return false;
            candidate = inner.Trim();
        }
        else if (candidate.Contains('"'))
        {
            return false;
        }

        if (candidate.Length == 0) return false;
        foreach (var bad in disallowedChars)
        {
            if (candidate.Contains(bad)) return false;
        }

        foreach (var ext in extensions)
        {
            if (candidate.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && candidate.Length > ext.Length)
            {
                // Avoid misclassifying inline commands like `pwsh foo.ps1` as a bare script path.
                var lastSeparator = candidate.LastIndexOfAny(['\\', '/']);
                var hasDrivePrefix = candidate.Length >= 3 && char.IsLetter(candidate[0]) && candidate[1] == ':';
                if (lastSeparator < 0 && !hasDrivePrefix && candidate.Any(char.IsWhiteSpace))
                {
                    return false;
                }

                scriptPath = candidate;
                return true;
            }
        }

        return false;
    }

    private static void EnsureNoNullChars(string value, string paramName)
    {
        if (value.Contains('\0'))
        {
            throw new ArgumentException("Command inputs cannot contain NUL characters.", paramName);
        }
    }
}
