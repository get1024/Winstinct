using System.Text.Json.Serialization;

namespace Winstinct.Core.Automations;

/// <summary>Category of an automation discovered by Winstinct.</summary>
public enum AutomationKind
{
    PowerShellScript,
    BatchScript,
    ScheduledTask,
    PowerAutomate,
}

/// <summary>A runnable Windows automation surfaced in the Winstinct catalog.</summary>
public sealed record AutomationEntry(
    string Id,
    string Name,
    AutomationKind Kind,
    string Target,
    string? Description,
    string? Arguments,
    DateTimeOffset? LastModified)
{
    /// <summary>Canonical launcher entry identifier.</summary>
    [JsonIgnore]
    public string EntryId => $"automation:{Id}";

    /// <summary>Human-readable kind label used as a search keyword and fallback subtitle.</summary>
    [JsonIgnore]
    public string KindLabel => Kind switch
    {
        AutomationKind.PowerShellScript => "PowerShell Script",
        AutomationKind.BatchScript => "Batch Script",
        AutomationKind.ScheduledTask => "Scheduled Task",
        AutomationKind.PowerAutomate => "Power Automate",
        _ => Kind.ToString(),
    };

    /// <summary>True when this automation is backed by a local script file on disk.</summary>
    [JsonIgnore]
    public bool IsFileBacked => Kind is AutomationKind.PowerShellScript or AutomationKind.BatchScript;
}

/// <summary>Pure file descriptor input for <see cref="AutomationDiscovery.FromFiles(IEnumerable{DiscoveredScriptFile})"/>.</summary>
public sealed record DiscoveredScriptFile(
    string FullPath,
    DateTimeOffset? LastModified = null,
    string? HeaderContent = null);

/// <summary>Pure Windows Task Scheduler entry input for <see cref="AutomationDiscovery.FromScheduledTasks"/>.</summary>
public sealed record DiscoveredScheduledTask(
    string TaskPath,
    string Name,
    string? Description = null,
    string? Arguments = null,
    DateTimeOffset? LastModified = null,
    bool IsEnabled = true);

/// <summary>Pure Power Automate Desktop flow descriptor for <see cref="AutomationDiscovery.FromPowerAutomateFlows"/>.</summary>
public sealed record DiscoveredPowerAutomateFlow(
    string FlowId,
    string Name,
    string LaunchUri,
    string? Description = null,
    DateTimeOffset? LastModified = null);

/// <summary>Summary returned after sweeping stale entries from an <see cref="AutomationCatalog"/>.</summary>
public sealed record StaleSweepResult(int RemovedCount, IReadOnlyList<string> RemovedIds);
