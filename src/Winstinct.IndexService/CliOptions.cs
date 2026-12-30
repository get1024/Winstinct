namespace Winstinct.IndexService;

public enum CliMode
{
    Service,
    Console,
    Install,
    Uninstall,
    Status,
    Help,
    Error,
}

public sealed record CliOptions(
    CliMode Mode,
    string? SourceDirectory = null,
    string? InstallDirectory = null,
    string? SnapshotPath = null,
    string? PipeName = null,
    bool KeepData = false,
    string? ErrorMessage = null)
{
    public static CliOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0)
        {
            return new CliOptions(CliMode.Service);
        }

        CliMode? mode = null;
        string? sourceDir = null;
        string? installDir = null;
        string? snapshotPath = null;
        string? pipeName = null;
        var keepData = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg)) continue;

            if (arg.Equals("--console", StringComparison.OrdinalIgnoreCase))
            {
                if (mode is not null && mode != CliMode.Console)
                {
                    return Error($"Conflicting mode option '{arg}'.");
                }
                mode = CliMode.Console;
            }
            else if (arg.Equals("--install", StringComparison.OrdinalIgnoreCase))
            {
                if (mode is not null && mode != CliMode.Install)
                {
                    return Error($"Conflicting mode option '{arg}'.");
                }
                mode = CliMode.Install;
            }
            else if (arg.Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
            {
                if (mode is not null && mode != CliMode.Uninstall)
                {
                    return Error($"Conflicting mode option '{arg}'.");
                }
                mode = CliMode.Uninstall;
            }
            else if (arg.Equals("--status", StringComparison.OrdinalIgnoreCase))
            {
                if (mode is not null && mode != CliMode.Status)
                {
                    return Error($"Conflicting mode option '{arg}'.");
                }
                mode = CliMode.Status;
            }
            else if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase)
                     || arg.Equals("-h", StringComparison.OrdinalIgnoreCase)
                     || arg.Equals("-?", StringComparison.OrdinalIgnoreCase)
                     || arg.Equals("/?", StringComparison.OrdinalIgnoreCase))
            {
                return new CliOptions(CliMode.Help);
            }
            else if (TryReadValueOption(args, ref i, "--source-dir", out var srcVal, out var srcErr))
            {
                if (srcErr is not null) return Error(srcErr);
                sourceDir = srcVal;
            }
            else if (TryReadValueOption(args, ref i, "--install-dir", out var instVal, out var instErr))
            {
                if (instErr is not null) return Error(instErr);
                installDir = instVal;
            }
            else if (TryReadValueOption(args, ref i, "--snapshot", out var snapVal, out var snapErr))
            {
                if (snapErr is not null) return Error(snapErr);
                snapshotPath = snapVal;
            }
            else if (TryReadValueOption(args, ref i, "--pipe-name", out var pipeVal, out var pipeErr))
            {
                if (pipeErr is not null) return Error(pipeErr);
                pipeName = pipeVal;
            }
            else if (arg.Equals("--keep-data", StringComparison.OrdinalIgnoreCase))
            {
                keepData = true;
            }
            else
            {
                return Error($"Unknown argument '{arg}'.");
            }
        }

        if (mode is null)
        {
            return Error("Specify one of --console, --install, --uninstall, --status, or run with no arguments as a Windows Service.");
        }

        if (sourceDir is not null && mode != CliMode.Install)
        {
            return Error("--source-dir is only valid with --install.");
        }

        if (installDir is not null && mode is not (CliMode.Install or CliMode.Uninstall))
        {
            return Error("--install-dir is only valid with --install or --uninstall.");
        }

        if (keepData && mode != CliMode.Uninstall)
        {
            return Error("--keep-data is only valid with --uninstall.");
        }

        if ((snapshotPath is not null || pipeName is not null) && mode != CliMode.Console)
        {
            return Error("--snapshot and --pipe-name are only valid with --console.");
        }

        return new CliOptions(mode.Value, sourceDir, installDir, snapshotPath, pipeName, keepData);
    }

    public static string UsageText =>
        """
        Winstinct File Index Service (WinstinctIndexService)

        Usage:
          Winstinct.IndexService.exe                               Run as Windows Service (SCM)
          Winstinct.IndexService.exe --console [--pipe-name <n>] [--snapshot <path>]
                                                                   Run interactively for debugging
          Winstinct.IndexService.exe --install [--source-dir <dir>] [--install-dir <dir>]
                                                                   Copy payload, register & start service (requires elevation)
          Winstinct.IndexService.exe --uninstall [--install-dir <dir>] [--keep-data]
                                                                   Stop, unregister & clean service files (requires elevation)
          Winstinct.IndexService.exe --status                      Print service status (exit 0 if running)
        """;

    private static CliOptions Error(string message) => new(CliMode.Error, ErrorMessage: message);

    private static bool TryReadValueOption(
        string[] args,
        ref int index,
        string optionName,
        out string? value,
        out string? error)
    {
        value = null;
        error = null;
        var current = args[index];

        if (current.Equals(optionName, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Option '{optionName}' requires a value.";
                return true;
            }
            value = args[++index].Trim().Trim('"');
            return true;
        }

        var prefix = optionName + "=";
        if (current.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var inline = current[prefix.Length..].Trim().Trim('"');
            if (inline.Length == 0)
            {
                error = $"Option '{optionName}' requires a non-empty value.";
                return true;
            }
            value = inline;
            return true;
        }

        return false;
    }
}
