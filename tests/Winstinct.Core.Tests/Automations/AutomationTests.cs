using Winstinct.Core.Automations;

namespace Winstinct.Core.Tests.Automations;

public class AutomationTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DiscoveryFromFilesClassifiesScriptsParsesHeadersAndIgnoresUnsupportedFiles()
    {
        var descriptors = new[]
        {
            new DiscoveredScriptFile(
                @"C:\Scripts\backup-db.ps1",
                BaseTime,
                """
                # @winstinct.title Backup Production DB
                # Description: Dumps PostgreSQL database to local archive
                Write-Output "ok"
                """),
            new DiscoveredScriptFile(
                @"C:\Scripts\cleanup.bat",
                BaseTime.AddHours(1),
                """
                @echo off
                REM @winstinct.title Nightly Temp Cleanup
                REM Description: Removes old build logs
                """),
            new DiscoveredScriptFile(@"C:\Scripts\quick-sync.cmd", BaseTime.AddHours(2), null),
            new DiscoveredScriptFile(@"C:\Scripts\readme.txt", BaseTime, "ignored"),
            new DiscoveredScriptFile(@"C:\Scripts\.hidden.ps1", BaseTime, "ignored"),
            new DiscoveredScriptFile(@"C:\Scripts\BACKUP-DB.PS1", BaseTime, "duplicate path"),
        };

        var discovered = AutomationDiscovery.FromFiles(descriptors);

        Assert.Equal(3, discovered.Count);

        var ps = Assert.Single(discovered, e => e.Kind == AutomationKind.PowerShellScript);
        Assert.Equal("Backup Production DB", ps.Name);
        Assert.Equal("Dumps PostgreSQL database to local archive", ps.Description);
        Assert.Equal(@"C:\Scripts\backup-db.ps1", ps.Target);
        Assert.Equal(BaseTime, ps.LastModified);

        var bat = Assert.Single(discovered, e => e.Target.EndsWith("cleanup.bat", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AutomationKind.BatchScript, bat.Kind);
        Assert.Equal("Nightly Temp Cleanup", bat.Name);
        Assert.Equal("Removes old build logs", bat.Description);

        var cmd = Assert.Single(discovered, e => e.Target.EndsWith("quick-sync.cmd", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AutomationKind.BatchScript, cmd.Kind);
        Assert.Equal("quick-sync", cmd.Name);
    }

    [Fact]
    public void DiscoveryFromDirectoryAndNonFileSourcesPopulatesAllAutomationKinds()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winstinct-auto-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tempDir, "deploy.ps1"),
                "<#\n.SYNOPSIS\nDeploys release build\n#>\nWrite-Host 'go'");
            File.WriteAllText(Path.Combine(tempDir, "notes.md"), "not a script");

            var files = AutomationDiscovery.FromDirectory(tempDir);
            var script = Assert.Single(files);
            Assert.Equal(AutomationKind.PowerShellScript, script.Kind);
            Assert.Equal("deploy", script.Name);
            Assert.Equal("Deploys release build", script.Description);
            Assert.NotNull(script.LastModified);

            var tasks = AutomationDiscovery.FromScheduledTasks(
            [
                new DiscoveredScheduledTask(@"\Winstinct\NightlyIndex", "Nightly Index", "Rebuilds local cache", "/quiet", BaseTime, IsEnabled: true),
                new DiscoveredScheduledTask(@"\Winstinct\DisabledJob", "Disabled Job", "Should skip", null, BaseTime, IsEnabled: false),
            ]);
            var task = Assert.Single(tasks);
            Assert.Equal(AutomationKind.ScheduledTask, task.Kind);
            Assert.Equal("Nightly Index", task.Name);

            var flows = AutomationDiscovery.FromPowerAutomateFlows(
            [
                new DiscoveredPowerAutomateFlow("flow-42", "Export Weekly Invoice", "ms-powerautomate:/console/flow/run?workflowid=flow-42", "Exports PDFs", BaseTime),
            ]);
            var flow = Assert.Single(flows);
            Assert.Equal(AutomationKind.PowerAutomate, flow.Kind);
            Assert.Equal("Export Weekly Invoice", flow.Name);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CatalogSearchSupportsFuzzyEnglishPinyinDirectCjkAndKindFilter()
    {
        var catalog = new AutomationCatalog(
        [
            new AutomationEntry("s1", "Backup Database", AutomationKind.PowerShellScript, @"C:\Scripts\backup-db.ps1", "Nightly dump", null, BaseTime),
            new AutomationEntry("s2", "自动备份脚本", AutomationKind.PowerShellScript, @"C:\Scripts\auto-backup.ps1", "定时同步项目资料", null, BaseTime),
            new AutomationEntry("b1", "Clean Temp Files", AutomationKind.BatchScript, @"C:\Scripts\clean.bat", "Clears cache", null, BaseTime),
            new AutomationEntry("t1", "Morning Sync", AutomationKind.ScheduledTask, @"\Custom\MorningSync", "Runs at 9am", null, BaseTime),
            new AutomationEntry("p1", "Send Weekly Report", AutomationKind.PowerAutomate, "ms-powerautomate:/run/1", "Emails stakeholders", null, BaseTime),
        ]);

        // Empty query returns all entries deterministically.
        Assert.Equal(5, catalog.Search("").Count);
        Assert.Equal(2, catalog.Search("", limit: 2).Count);

        // Fuzzy English match.
        var fuzzy = catalog.Search("bkupdb");
        Assert.NotEmpty(fuzzy);
        Assert.Equal("s1", fuzzy[0].Id);

        // Pinyin full word & initials + direct Chinese match.
        Assert.Contains(catalog.Search("beifen"), e => e.Id == "s2");
        Assert.Contains(catalog.Search("zdbf"), e => e.Id == "s2");
        Assert.Contains(catalog.Search("备份"), e => e.Id == "s2");

        // Kind filter restricts results cleanly.
        var batchOnly = catalog.Search("clean", kindFilter: AutomationKind.BatchScript);
        Assert.Single(batchOnly);
        Assert.Equal("b1", batchOnly[0].Id);

        var noBatch = catalog.Search("clean", kindFilter: AutomationKind.ScheduledTask);
        Assert.Empty(noBatch);

        // Keyword search matches kind label.
        Assert.Contains(catalog.Search("power automate"), e => e.Id == "p1");
    }

    [Fact]
    public void CatalogSweepsStaleFileAndKindEntriesCleanly()
    {
        var existingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Scripts\keep.ps1",
        };

        var catalog = new AutomationCatalog(
        [
            new AutomationEntry("ps-keep", "Keep Script", AutomationKind.PowerShellScript, @"C:\Scripts\keep.ps1", null, null, BaseTime),
            new AutomationEntry("ps-gone", "Deleted Script", AutomationKind.PowerShellScript, @"C:\Scripts\deleted.ps1", null, null, BaseTime),
            new AutomationEntry("bat-gone", "Deleted Batch", AutomationKind.BatchScript, @"C:\Scripts\gone.bat", null, null, BaseTime),
            new AutomationEntry("task-1", "Active Task", AutomationKind.ScheduledTask, @"\Task1", null, null, BaseTime),
            new AutomationEntry("task-2", "Old Task", AutomationKind.ScheduledTask, @"\Task2", null, null, BaseTime),
            new AutomationEntry("pa-1", "Active Flow", AutomationKind.PowerAutomate, "ms-powerautomate:/run/1", null, null, BaseTime),
        ]);

        var revBefore = catalog.Revision;
        var fileSweep = catalog.SweepStaleFiles(path => existingFiles.Contains(path));

        Assert.Equal(2, fileSweep.RemovedCount);
        Assert.Contains("ps-gone", fileSweep.RemovedIds);
        Assert.Contains("bat-gone", fileSweep.RemovedIds);
        Assert.Equal(revBefore + 1, catalog.Revision);

        // Non-file kinds remain untouched by SweepStaleFiles.
        Assert.NotNull(catalog.Find("ps-keep"));
        Assert.NotNull(catalog.Find("task-1"));
        Assert.NotNull(catalog.Find("task-2"));
        Assert.NotNull(catalog.Find("pa-1"));
        Assert.Empty(catalog.Search("Deleted Script"));

        // SweepByObservedIds removes only vanished tasks, leaving scripts and flows untouched.
        var taskSweep = catalog.SweepByObservedIds(
            AutomationKind.ScheduledTask,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "task-1" });

        Assert.Equal(1, taskSweep.RemovedCount);
        Assert.Equal(["task-2"], taskSweep.RemovedIds);
        Assert.Null(catalog.Find("task-2"));
        Assert.NotNull(catalog.Find("task-1"));
        Assert.NotNull(catalog.Find("pa-1"));

        // Re-running sweep when nothing is stale does not bump Revision.
        var revAfter = catalog.Revision;
        var noopSweep = catalog.SweepStaleFiles(path => existingFiles.Contains(path));
        Assert.Equal(0, noopSweep.RemovedCount);
        Assert.Empty(noopSweep.RemovedIds);
        Assert.Equal(revAfter, catalog.Revision);
    }
}
