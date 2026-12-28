using Avalonia.Threading;
using Winstinct.Core.CustomCommands;
using Winstinct.Features.TextInjection;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;

namespace Winstinct.Features.CustomCommands;

/// <summary>
/// Entry point wiring Winstinct Custom Commands execution hooks, streaming ANSI output windows,
/// and palette screens into <see cref="AppCore"/>.
/// </summary>
public static class CustomCommandsFeature
{
    private static readonly Lock WindowGate = new();
    private static readonly List<CommandOutputWindow> OpenWindows = [];

    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.RunCustomCommandById = (id, host) => RunById(core, id, host);
        core.RunShellCommandHandler = (commandText, host) => RunAdHocShell(core, commandText, host);
        core.RegisterDisposable(() =>
        {
            List<CommandOutputWindow> snapshot;
            lock (WindowGate)
            {
                snapshot = [.. OpenWindows];
                OpenWindows.Clear();
            }

            foreach (var win in snapshot)
            {
                if (win.IsOpen)
                {
                    Dispatcher.UIThread.Post(() => win.Close());
                }
            }
        });
    }

    public static IPaletteScreen CreateSearchScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new CustomCommandsScreen(core, host);
    }

    public static IPaletteScreen CreateEditorScreen(AppCore core, IPaletteHost host, CustomCommandEntry? existing = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new CustomCommandEditorScreen(core, host, existing);
    }

    public static void RunById(AppCore core, string id, IPaletteHost? host = null, IReadOnlyList<string?>? suppliedArgs = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        var entry = core.CustomCommands.Find(id) ?? core.CustomCommands.FindByAlias(id);
        if (entry is null)
        {
            NotifyError(core, host, L.SearchCustomCommands, L.T($"Custom command \"{id}\" was not found.", $"未找到自定义命令“{id}”。"));
            return;
        }

        ExecuteCommand(core, host, entry, suppliedArgs);
    }

    public static void RunAdHocShell(AppCore core, string commandText, IPaletteHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        var trimmed = (commandText ?? "").Trim();
        if (trimmed.Length == 0)
        {
            if (host is not null)
            {
                host.PushScreen(CreateSearchScreen(core, host));
            }
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var adHoc = new CustomCommandEntry(
            Id: "adhoc-shell",
            Name: L.RunShellCommand,
            Command: trimmed,
            Shell: CustomCommandShell.PowerShell,
            OutputMode: CustomCommandOutputMode.FullOutput,
            WorkingDirectory: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Arguments: [],
            RequiresConfirmation: false,
            Alias: null,
            IconGlyph: "\uE756",
            IconTint: "Orange",
            IsEnabled: true,
            IsPinned: false,
            CreatedAt: now,
            UpdatedAt: now);

        ExecuteCommand(core, host, adHoc, skipPrompt: true);
    }

    public static void ExecuteCommand(
        AppCore core,
        IPaletteHost? host,
        CustomCommandEntry entry,
        IReadOnlyList<string?>? suppliedArgs = null,
        bool skipPrompt = false)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(entry);

        if (!skipPrompt && (entry.RequiresConfirmation || NeedsArgumentPrompt(entry, suppliedArgs)))
        {
            Dispatcher.UIThread.Post(() =>
            {
                var targetHost = host ?? core.Palette;
                if (host is null)
                {
                    core.Palette.Toggle(forceShow: true);
                }
                targetHost.PushScreen(new CustomCommandArgScreen(core, targetHost, entry, suppliedArgs));
            });
            return;
        }

        CommandInvocation invocation;
        try
        {
            invocation = CommandInvocationBuilder.Build(entry, suppliedArgs);
        }
        catch (Exception ex)
        {
            NotifyError(core, host, entry.Name, ex.Message);
            return;
        }

        host?.Dismiss();

        switch (entry.OutputMode)
        {
            case CustomCommandOutputMode.FullOutput:
                Dispatcher.UIThread.Post(() =>
                {
                    var subtitle = $"{DescribeShell(entry.Shell)} · {entry.Command}";
                    RunInvocationInWindow(core, entry.Name, subtitle, ResolveGlyph(entry), ResolveTint(entry), invocation);
                });
                break;

            case CustomCommandOutputMode.Toast:
                core.ShowHud?.Invoke(ResolveGlyph(entry), entry.Name, L.T("Running…", "运行中…"));
                _ = RunHeadlessAsync(core, entry, invocation, showToast: true);
                break;

            case CustomCommandOutputMode.Silent:
                _ = RunHeadlessAsync(core, entry, invocation, showToast: false);
                break;
        }
    }

    /// <summary>Opens a Liquid Glass streaming ANSI output window for any <see cref="CommandInvocation"/>.</summary>
    public static CommandOutputWindow RunInvocationInWindow(
        AppCore core,
        string title,
        string subtitle,
        string glyph,
        IconTint tint,
        CommandInvocation invocation)
    {
        var window = new CommandOutputWindow(core, title, subtitle, glyph, tint, invocation);
        lock (WindowGate)
        {
            OpenWindows.Add(window);
        }
        window.Closed += (_, _) =>
        {
            lock (WindowGate)
            {
                OpenWindows.Remove(window);
            }
        };
        window.Show();
        window.Activate();
        window.StartExecution();
        return window;
    }

    private static async Task RunHeadlessAsync(
        AppCore core,
        CustomCommandEntry entry,
        CommandInvocation invocation,
        bool showToast)
    {
        using var runner = new JobProcessRunner();
        var result = await runner.StartAsync(invocation).ConfigureAwait(false);

        if (!showToast && result.ExitCode == 0 && result.LaunchError is null)
        {
            return;
        }

        var firstLine = result.PlainOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0);

        var summary = result.LaunchError
            ?? (firstLine is { Length: > 0 }
                ? (firstLine.Length > 72 ? firstLine[..72] + "…" : firstLine)
                : result.ExitCode == 0
                    ? L.T("Completed successfully", "执行成功")
                    : L.T($"Exited with code {result.ExitCode}", $"退出码 {result.ExitCode}"));

        var glyph = result.ExitCode == 0 ? ResolveGlyph(entry) : "\uE7BA";
        Dispatcher.UIThread.Post(() => core.ShowHud?.Invoke(glyph, entry.Name, summary));
    }

    private static bool NeedsArgumentPrompt(CustomCommandEntry entry, IReadOnlyList<string?>? supplied)
    {
        if (entry.Arguments.Count == 0) return false;
        if (supplied is null || supplied.Count == 0) return true;
        for (var i = 0; i < entry.Arguments.Count; i++)
        {
            var spec = entry.Arguments[i];
            var provided = i < supplied.Count ? supplied[i] : null;
            if (spec.IsRequired && string.IsNullOrWhiteSpace(provided))
            {
                return true;
            }
        }
        return false;
    }

    private static void NotifyError(AppCore core, IPaletteHost? host, string hudTitle, string message)
    {
        if (host is not null) host.ShowNotice(message, isError: true);
        else core.ShowHud?.Invoke("\uE7BA", hudTitle, message);
    }

    internal static string ResolveGlyph(CustomCommandEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.IconGlyph)) return entry.IconGlyph;
        return entry.Shell switch
        {
            CustomCommandShell.Wsl => "\uE977",
            CustomCommandShell.Executable => "\uE768",
            _ => "\uE756",
        };
    }

    internal static IconTint ResolveTint(CustomCommandEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.IconTint))
        {
            var raw = entry.IconTint.Trim();
            if (Enum.TryParse<IconTint>(raw, ignoreCase: true, out var parsed)) return parsed;
            if (raw.StartsWith('#') && raw.Length >= 7)
            {
                return raw.ToUpperInvariant() switch
                {
                    "#3B82F6" => IconTint.Blue,
                    "#10B981" => IconTint.Green,
                    "#06B6D4" => IconTint.Cyan,
                    "#F97316" => IconTint.Orange,
                    "#EF4444" => IconTint.Red,
                    "#8B5CF6" => IconTint.Purple,
                    _ => IconTint.Orange,
                };
            }
        }

        return entry.Shell switch
        {
            CustomCommandShell.PowerShell => IconTint.Blue,
            CustomCommandShell.Cmd => IconTint.Orange,
            CustomCommandShell.Wsl => IconTint.Purple,
            CustomCommandShell.Executable => IconTint.Teal,
            _ => IconTint.Orange,
        };
    }

    internal static string DescribeShell(CustomCommandShell shell) => shell switch
    {
        CustomCommandShell.PowerShell => "PowerShell",
        CustomCommandShell.Cmd => "CMD",
        CustomCommandShell.Wsl => "WSL (sh)",
        CustomCommandShell.Executable => L.T("Executable", "可执行文件"),
        _ => shell.ToString(),
    };

    internal static string ShortShellLabel(CustomCommandShell shell) => shell switch
    {
        CustomCommandShell.PowerShell => "PS",
        CustomCommandShell.Cmd => "CMD",
        CustomCommandShell.Wsl => "WSL",
        CustomCommandShell.Executable => "EXE",
        _ => shell.ToString(),
    };

    internal static string DescribeOutputMode(CustomCommandOutputMode mode) => mode switch
    {
        CustomCommandOutputMode.FullOutput => L.T("Full Output", "完整终端输出"),
        CustomCommandOutputMode.Toast => L.T("Toast HUD", "悬浮提示"),
        CustomCommandOutputMode.Silent => L.T("Silent", "静默执行"),
        _ => mode.ToString(),
    };
}
