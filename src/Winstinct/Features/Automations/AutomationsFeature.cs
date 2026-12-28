using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using Winstinct.Core.Automations;
using Winstinct.Core.CustomCommands;
using Winstinct.Features.CustomCommands;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;

namespace Winstinct.Features.Automations;

/// <summary>
/// Entry point for Winstinct Windows Automations: script folder discovery, safe bounded
/// Windows Task Scheduler scanning, and streaming execution via <see cref="CommandOutputWindow"/>.
/// </summary>
public static class AutomationsFeature
{
    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new AutomationsScreen(core, host);
    }

    /// <summary>Executes an <see cref="AutomationEntry"/> cleanly (scripts &amp; tasks stream in <see cref="CommandOutputWindow"/>).</summary>
    public static void RunAutomation(AppCore core, IPaletteHost? host, AutomationEntry entry)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(entry);

        host?.Dismiss();

        switch (entry.Kind)
        {
            case AutomationKind.PowerShellScript:
            case AutomationKind.BatchScript:
            {
                var shell = entry.Kind == AutomationKind.PowerShellScript
                    ? CustomCommandShell.PowerShell
                    : CustomCommandShell.Cmd;
                var now = DateTimeOffset.UtcNow;
                var tempEntry = new CustomCommandEntry(
                    Id: entry.Id,
                    Name: entry.Name,
                    Command: entry.Target,
                    Shell: shell,
                    OutputMode: CustomCommandOutputMode.FullOutput,
                    WorkingDirectory: Path.GetDirectoryName(entry.Target),
                    Arguments: [],
                    RequiresConfirmation: false,
                    Alias: null,
                    IconGlyph: "\uE756",
                    IconTint: shell == CustomCommandShell.PowerShell ? "Blue" : "Orange",
                    IsEnabled: true,
                    IsPinned: false,
                    CreatedAt: now,
                    UpdatedAt: now);

                var invocation = CommandInvocationBuilder.Build(tempEntry);
                Dispatcher.UIThread.Post(() => CustomCommandsFeature.RunInvocationInWindow(
                    core,
                    entry.Name,
                    entry.Target,
                    "\uE756",
                    shell == CustomCommandShell.PowerShell ? IconTint.Blue : IconTint.Orange,
                    invocation));
                break;
            }

            case AutomationKind.ScheduledTask:
            {
                var invocation = new CommandInvocation(
                    "schtasks.exe",
                    ["/run", "/tn", entry.Target],
                    new Dictionary<string, string>());
                Dispatcher.UIThread.Post(() => CustomCommandsFeature.RunInvocationInWindow(
                    core,
                    entry.Name,
                    $"schtasks /run /tn \"{entry.Target}\"",
                    "\uE823",
                    IconTint.Mint,
                    invocation));
                break;
            }

            case AutomationKind.PowerAutomate:
            {
                try
                {
                    AppLauncher.Open(entry.Target);
                }
                catch (Exception ex)
                {
                    core.ShowHud?.Invoke("\uE7BA", entry.Name, ex.Message);
                }
                break;
            }
        }
    }

    /// <summary>
    /// Queries Windows Task Scheduler via <c>schtasks /query /fo CSV /v</c> with a strict 3-second timeout
    /// and graceful fallback if the utility is unavailable or slow.
    /// </summary>
    public static async Task<IReadOnlyList<AutomationEntry>> DiscoverScheduledTasksAsync(CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            var psi = new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("/query");
            psi.ArgumentList.Add("/fo");
            psi.ArgumentList.Add("CSV");
            psi.ArgumentList.Add("/v");

            using var process = Process.Start(psi);
            if (process is null) return [];

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* timeout cleanup */ }
                _ = stdoutTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                _ = stderrTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                return [];
            }

            var csv = await stdoutTask.ConfigureAwait(false);
            await stderrTask.ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(csv)) return [];
            var discovered = ParseSchtasksCsv(csv);
            return AutomationDiscovery.FromScheduledTasks(discovered, includeDisabled: false);
        }
        catch (Exception ex)
        {
            Log.Write($"Scheduled tasks discovery skipped: {ex.Message}");
            return [];
        }
    }

    internal static IReadOnlyList<DiscoveredScheduledTask> ParseSchtasksCsv(string csv)
    {
        var rows = ReadCsvRows(csv);
        if (rows.Count < 2) return [];

        var header = rows[0];
        var taskNameIdx = FindColumn(header, ["TaskName", "任务名"], fallback: 1);
        var statusIdx = FindColumn(header, ["Status", "状态"], fallback: 3);
        var commandIdx = FindColumn(header, ["Task To Run", "要运行的任务"], fallback: 8);
        var commentIdx = FindColumn(header, ["Comment", "注释"], fallback: 11);

        var results = new List<DiscoveredScheduledTask>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < rows.Count; i++)
        {
            var cols = rows[i];
            if (cols.Count <= taskNameIdx) continue;

            var taskPath = cols[taskNameIdx].Trim();
            if (taskPath.Length == 0 || !taskPath.StartsWith('\\')) continue;

            // Skip noisy internal Windows OS servicing tasks while keeping user and third-party tasks.
            if (taskPath.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(taskPath)) continue;

            var status = statusIdx < cols.Count ? cols[statusIdx].Trim() : "";
            var isDisabled = status.Equals("Disabled", StringComparison.OrdinalIgnoreCase)
                || status.Contains("禁用", StringComparison.OrdinalIgnoreCase);

            var leafName = taskPath.TrimEnd('\\');
            var lastSlash = leafName.LastIndexOf('\\');
            if (lastSlash >= 0 && lastSlash + 1 < leafName.Length)
            {
                leafName = leafName[(lastSlash + 1)..];
            }

            var comment = commentIdx < cols.Count ? cols[commentIdx].Trim() : null;
            var taskToRun = commandIdx < cols.Count ? cols[commandIdx].Trim() : null;
            if (string.Equals(comment, "N/A", StringComparison.OrdinalIgnoreCase)) comment = null;
            if (string.Equals(taskToRun, "N/A", StringComparison.OrdinalIgnoreCase)) taskToRun = null;

            results.Add(new DiscoveredScheduledTask(
                TaskPath: taskPath,
                Name: leafName,
                Description: !string.IsNullOrWhiteSpace(comment) ? comment : taskToRun,
                Arguments: taskToRun,
                LastModified: null,
                IsEnabled: !isDisabled));

            if (results.Count >= 120) break;
        }

        return results;
    }

    private static int FindColumn(IReadOnlyList<string> header, ReadOnlySpan<string> candidates, int fallback)
    {
        for (var i = 0; i < header.Count; i++)
        {
            var col = header[i].Trim();
            foreach (var name in candidates)
            {
                if (col.Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
            }
        }
        return fallback;
    }

    private static List<List<string>> ReadCsvRows(string csv)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < csv.Length; i++)
        {
            var c = csv[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < csv.Length && csv[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else
            {
                switch (c)
                {
                    case '"':
                        inQuotes = true;
                        break;
                    case ',':
                        currentRow.Add(field.ToString());
                        field.Clear();
                        break;
                    case '\r':
                        break;
                    case '\n':
                        currentRow.Add(field.ToString());
                        field.Clear();
                        if (currentRow.Count > 1 || (currentRow.Count == 1 && currentRow[0].Length > 0))
                        {
                            rows.Add(currentRow);
                        }
                        currentRow = [];
                        break;
                    default:
                        field.Append(c);
                        break;
                }
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }
}
