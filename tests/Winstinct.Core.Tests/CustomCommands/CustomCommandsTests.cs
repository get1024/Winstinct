using Winstinct.Core.CustomCommands;
using Winstinct.Core.Search;

namespace Winstinct.Core.Tests.CustomCommands;

public class CustomCommandsTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);

    private static CustomCommandEntry MakeCommand(
        string id,
        string name,
        string command,
        CustomCommandShell shell = CustomCommandShell.PowerShell,
        CustomCommandOutputMode outputMode = CustomCommandOutputMode.FullOutput,
        string? workingDirectory = null,
        IReadOnlyList<CustomCommandArgument>? arguments = null,
        bool requiresConfirmation = false,
        string? alias = null,
        bool isEnabled = true,
        bool isPinned = false) =>
        new(
            Id: id,
            Name: name,
            Command: command,
            Shell: shell,
            OutputMode: outputMode,
            WorkingDirectory: workingDirectory,
            Arguments: arguments ?? [],
            RequiresConfirmation: requiresConfirmation,
            Alias: alias,
            IconGlyph: "\uE756",
            IconTint: "#3B82F6",
            IsEnabled: isEnabled,
            IsPinned: isPinned,
            CreatedAt: BaseTime,
            UpdatedAt: BaseTime);

    // ==================== CommandInvocationBuilder ====================

    [Fact]
    public void InvocationBuilderNeverSplicesUntrustedArgsIntoPowerShellInlineCommand()
    {
        const string malicious1 = "hello; Start-Process calc.exe; $(whoami)";
        const string malicious2 = "`id` | Out-File pwn.txt";

        var entry = MakeCommand(
            id: "ps-inline",
            name: "Greet",
            command: "Write-Output $args[0] $args[1] # trailing comment",
            shell: CustomCommandShell.PowerShell,
            workingDirectory: @"C:\Work",
            arguments:
            [
                new CustomCommandArgument("First"),
                new CustomCommandArgument("Second"),
            ]);

        var invocation = CommandInvocationBuilder.Build(entry, [malicious1, malicious2]);

        Assert.Equal("powershell.exe", invocation.FileName);
        Assert.Equal(@"C:\Work", invocation.WorkingDirectory);
        Assert.Equal(malicious1, invocation.EnvironmentVars["WINSTINCT_ARG_1"]);
        Assert.Equal(malicious2, invocation.EnvironmentVars["WINSTINCT_ARG_2"]);

        // Untrusted payloads must NEVER appear anywhere inside ArgumentList.
        Assert.All(invocation.ArgumentList, arg =>
        {
            Assert.DoesNotContain(malicious1, arg, StringComparison.Ordinal);
            Assert.DoesNotContain(malicious2, arg, StringComparison.Ordinal);
            Assert.DoesNotContain("calc.exe", arg, StringComparison.Ordinal);
        });

        var scriptArg = invocation.ArgumentList[^1];
        Assert.Contains("$env:WINSTINCT_ARG_1", scriptArg);
        Assert.Contains("$env:WINSTINCT_ARG_2", scriptArg);
        // Trailing comment must not swallow the closing brace.
        Assert.Contains("# trailing comment\n}", scriptArg);
    }

    [Fact]
    public void InvocationBuilderUsesFileFlagForPowerShellScriptPath()
    {
        var entry = MakeCommand(
            id: "ps-file",
            name: "Deploy Script",
            command: @"C:\My Scripts\deploy.ps1",
            shell: CustomCommandShell.PowerShell,
            arguments: [new CustomCommandArgument("Env")]);

        var invocation = CommandInvocationBuilder.Build(entry, ["prod; whoami"]);

        Assert.Equal("powershell.exe", invocation.FileName);
        Assert.Equal(
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", @"C:\My Scripts\deploy.ps1", "prod; whoami"],
            invocation.ArgumentList);
        Assert.Equal("prod; whoami", invocation.EnvironmentVars["WINSTINCT_ARG_1"]);
    }

    [Fact]
    public void InvocationBuilderNeverSplicesUntrustedArgsIntoCmdCommandOrBatchFile()
    {
        const string malicious = "test & calc.exe | dir > C:\\pwn.txt";

        var inlineCmd = MakeCommand(
            id: "cmd-inline",
            name: "Echo",
            command: "echo %WINSTINCT_ARG_1%",
            shell: CustomCommandShell.Cmd,
            arguments: [new CustomCommandArgument("Message")]);

        var inlineInv = CommandInvocationBuilder.Build(inlineCmd, [malicious]);
        Assert.Equal("cmd.exe", inlineInv.FileName);
        Assert.Equal(["/D", "/S", "/C", "echo %WINSTINCT_ARG_1%"], inlineInv.ArgumentList);
        Assert.Equal(malicious, inlineInv.EnvironmentVars["WINSTINCT_ARG_1"]);
        Assert.All(inlineInv.ArgumentList, a => Assert.DoesNotContain("calc.exe", a, StringComparison.Ordinal));

        var batCmd = MakeCommand(
            id: "cmd-bat",
            name: "Build Batch",
            command: @"C:\Scripts\build.bat",
            shell: CustomCommandShell.Cmd,
            arguments: [new CustomCommandArgument("Target")]);

        var batInv = CommandInvocationBuilder.Build(batCmd, [malicious]);
        Assert.Equal("cmd.exe", batInv.FileName);
        Assert.Contains("/V:ON", batInv.ArgumentList);
        Assert.Contains("\"!WINSTINCT_ARG_1!\"", batInv.ArgumentList[^1]);
        Assert.All(batInv.ArgumentList, a => Assert.DoesNotContain(malicious, a, StringComparison.Ordinal));
        Assert.Equal(malicious, batInv.EnvironmentVars["WINSTINCT_ARG_1"]);
    }

    [Fact]
    public void InvocationBuilderPassesWslArgsPositionallyAndSetsWslEnv()
    {
        const string payload = "foo; rm -rf / #";
        var inlineWsl = MakeCommand(
            id: "wsl-inline",
            name: "Search Logs",
            command: "grep -F \"$1\" /var/log/syslog",
            shell: CustomCommandShell.Wsl,
            arguments: [new CustomCommandArgument("Pattern")]);

        var inv = CommandInvocationBuilder.Build(inlineWsl, [payload]);
        Assert.Equal("wsl.exe", inv.FileName);
        Assert.Equal(["--", "sh", "-c", "grep -F \"$1\" /var/log/syslog", "winstinct", payload], inv.ArgumentList);
        Assert.Equal(payload, inv.EnvironmentVars["WINSTINCT_ARG_1"]);
        Assert.Equal("WINSTINCT_ARG_1", inv.EnvironmentVars["WSLENV"]);

        var shWsl = MakeCommand(
            id: "wsl-sh",
            name: "Sync Shell",
            command: "/home/dev/sync.sh",
            shell: CustomCommandShell.Wsl,
            arguments: [new CustomCommandArgument("Branch")]);

        var shInv = CommandInvocationBuilder.Build(shWsl, ["main"]);
        Assert.Equal(["--", "sh", "/home/dev/sync.sh", "main"], shInv.ArgumentList);
    }

    [Fact]
    public void InvocationBuilderTokenizesQuotedExecutableAndHandlesDefaultsAndValidation()
    {
        var entry = MakeCommand(
            id: "exe-git",
            name: "Git Log",
            command: "\"C:\\Program Files\\Git\\bin\\git.exe\" log --oneline",
            shell: CustomCommandShell.Executable,
            arguments:
            [
                new CustomCommandArgument("Range", DefaultValue: "-n 5"),
                new CustomCommandArgument("Path", Optional: true),
            ]);

        var inv = CommandInvocationBuilder.Build(entry, [null, "src/Winstinct.Core"]);
        Assert.Equal(@"C:\Program Files\Git\bin\git.exe", inv.FileName);
        Assert.Equal(["log", "--oneline", "-n 5", "src/Winstinct.Core"], inv.ArgumentList);
        Assert.Equal("-n 5", inv.EnvironmentVars["WINSTINCT_ARG_1"]);
        Assert.Equal("src/Winstinct.Core", inv.EnvironmentVars["WINSTINCT_ARG_2"]);

        // Named argument overload works case-insensitively.
        var namedInv = CommandInvocationBuilder.Build(entry, new Dictionary<string, string?> { ["range"] = "-n 10" });
        Assert.Equal(["log", "--oneline", "-n 10", ""], namedInv.ArgumentList);

        // Missing required argument throws.
        var requiredEntry = MakeCommand(
            id: "req",
            name: "Required",
            command: "ping",
            shell: CustomCommandShell.Executable,
            arguments: [new CustomCommandArgument("Host")]);
        Assert.Throws<ArgumentException>(() => CommandInvocationBuilder.Build(requiredEntry));

        // More than 3 arguments throws.
        var tooMany = MakeCommand(
            id: "too-many",
            name: "Too Many",
            command: "echo",
            shell: CustomCommandShell.Executable,
            arguments:
            [
                new CustomCommandArgument("A", DefaultValue: "1"),
                new CustomCommandArgument("B", DefaultValue: "2"),
                new CustomCommandArgument("C", DefaultValue: "3"),
                new CustomCommandArgument("D", DefaultValue: "4"),
            ]);
        Assert.Throws<ArgumentException>(() => CommandInvocationBuilder.Build(tooMany));

        // NUL byte injection throws.
        Assert.Throws<ArgumentException>(() => CommandInvocationBuilder.Build(requiredEntry, ["host\0evil"]));
    }

    // ==================== CustomCommandStore ====================

    [Fact]
    public void StoreSupportsAtomicPersistenceCrudPinDuplicateAndSearch()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winstinct-cmds-{Guid.NewGuid():N}.json");
        var now = BaseTime;
        try
        {
            var store = new CustomCommandStore(path, () => now);
            Assert.True(store.IsAvailable);

            var dns = store.Add(MakeCommand("cmd-dns", "Flush DNS", "ipconfig /flushdns", CustomCommandShell.Cmd, CustomCommandOutputMode.Toast, alias: "dns"));

            now = now.AddMinutes(1);
            var clean = store.Add(MakeCommand("cmd-clean", "清理缓存", "Remove-Item $env:TEMP\\*", CustomCommandShell.PowerShell, CustomCommandOutputMode.Toast, requiresConfirmation: true, alias: "clean"));

            now = now.AddMinutes(1);
            var disabled = store.Add(MakeCommand("cmd-off", "Disabled Tool", "echo off", CustomCommandShell.Cmd, isEnabled: false));

            // TogglePin moves Clean ahead of Flush DNS.
            now = now.AddMinutes(1);
            var pinned = store.TogglePin(clean.Id);
            Assert.True(pinned.IsPinned);
            Assert.Equal(clean.Id, store.All[0].Id);

            // Update preserves CreatedAt and updates UpdatedAt.
            now = now.AddMinutes(5);
            var updated = store.Update(dns with { Name = "Flush Windows DNS" });
            Assert.Equal(dns.CreatedAt, updated.CreatedAt);
            Assert.Equal(now, updated.UpdatedAt);

            Assert.Throws<KeyNotFoundException>(() =>
                store.Update(MakeCommand("missing", "Ghost", "echo hi")));

            // Duplicate gets fresh ID and unpinned state.
            var copy = store.Duplicate(clean.Id);
            Assert.NotEqual(clean.Id, copy.Id);
            Assert.Equal("清理缓存 Copy", copy.Name);
            Assert.False(copy.IsPinned);

            // Search: alias, fuzzy English, direct CJK, and Pinyin.
            Assert.Equal(dns.Id, store.Search("dns")[0].Id);
            Assert.Equal(dns.Id, store.Search("flshdns")[0].Id);
            Assert.Contains(store.Search("清理"), c => c.Id == clean.Id);
            Assert.Contains(store.Search("qingli"), c => c.Id == clean.Id);

            // Disabled command excluded by default, included when requested.
            Assert.DoesNotContain(store.Search("Disabled"), c => c.Id == disabled.Id);
            Assert.Contains(store.Search("Disabled", includeDisabled: true), c => c.Id == disabled.Id);

            // Reload from disk via static Load and instance Load.
            var reloaded = CustomCommandStore.Load(path, () => now);
            Assert.True(reloaded.IsAvailable);
            Assert.Equal(store.All.Count, reloaded.All.Count);
            Assert.Equal("Flush Windows DNS", reloaded.Find(dns.Id)!.Name);
            Assert.True(reloaded.Find(clean.Id)!.IsPinned);

            // Delete removes and persists.
            Assert.True(reloaded.Delete(copy.Id));
            Assert.Null(reloaded.Find(copy.Id));
            Assert.Equal(reloaded.All.Count, store.Load().Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void StorePreservesCorruptFileAndRefusesMutations()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winstinct-cmds-corrupt-{Guid.NewGuid():N}.json");
        const string corrupt = "{ definitely not valid json";
        try
        {
            File.WriteAllText(path, corrupt);
            var store = CustomCommandStore.Load(path, () => BaseTime);

            Assert.False(store.IsAvailable);
            Assert.NotNull(store.LoadError);
            Assert.Empty(store.All);

            Assert.Throws<CustomCommandStorageException>(() =>
                store.Add(MakeCommand("x", "Test", "echo 1")));

            Assert.Equal(corrupt, File.ReadAllText(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void BuiltInExamplesAreValidAndBuildable()
    {
        var examples = CustomCommandStore.BuiltInExamples(BaseTime);
        Assert.True(examples.Count >= 5);
        Assert.Contains(examples, e => e.Shell == CustomCommandShell.PowerShell);
        Assert.Contains(examples, e => e.Shell == CustomCommandShell.Cmd);
        Assert.Contains(examples, e => e.Shell == CustomCommandShell.Wsl);
        Assert.Contains(examples, e => e.Shell == CustomCommandShell.Executable);
        Assert.Contains(examples, e => e.RequiresConfirmation);

        foreach (var example in examples)
        {
            var args = example.Arguments.Select(a => a.DefaultValue ?? "sample").ToList();
            var inv = CommandInvocationBuilder.Build(example, args);
            Assert.False(string.IsNullOrWhiteSpace(inv.FileName));
        }
    }

    // ==================== AnsiInterpreter ====================

    [Fact]
    public void AnsiInterpreterParses16Color256ColorAnd24BitRgbForegroundAndBackground()
    {
        const string input =
            "\x1b[31;42m16c\x1b[91;104mbright\x1b[38;5;196;48;5;240m256c\x1b[38;2;12;34;56;48;2;200;150;100mrgb\x1b[0mplain";

        var lines = AnsiInterpreter.Parse(input);
        var line = Assert.Single(lines);
        Assert.Equal("16cbright256crgbplain", line.PlainText);
        Assert.Equal(5, line.Spans.Count);

        // 16-color normal
        Assert.Equal("16c", line.Spans[0].Text);
        Assert.Equal(AnsiInterpreter.GetPaletteColor(1), line.Spans[0].ForegroundArgb);
        Assert.Equal(AnsiInterpreter.GetPaletteColor(2), line.Spans[0].BackgroundArgb);

        // 16-color bright
        Assert.Equal("bright", line.Spans[1].Text);
        Assert.Equal(AnsiInterpreter.GetPaletteColor(9), line.Spans[1].ForegroundArgb);
        Assert.Equal(AnsiInterpreter.GetPaletteColor(12), line.Spans[1].BackgroundArgb);

        // 256-color (196 = cube red 255,0,0; 240 = grayscale 8 + 8*10 = 88)
        Assert.Equal("256c", line.Spans[2].Text);
        Assert.Equal(0xFFFF0000u, line.Spans[2].ForegroundArgb);
        Assert.Equal(0xFF585858u, line.Spans[2].BackgroundArgb);

        // 24-bit RGB
        Assert.Equal("rgb", line.Spans[3].Text);
        Assert.Equal(0xFF0C2238u, line.Spans[3].ForegroundArgb);
        Assert.Equal(0xFFC89664u, line.Spans[3].BackgroundArgb);

        // Reset
        Assert.Equal("plain", line.Spans[4].Text);
        Assert.Null(line.Spans[4].ForegroundArgb);
        Assert.Null(line.Spans[4].BackgroundArgb);
    }

    [Fact]
    public void AnsiInterpreterHandlesBoldDimItalicUnderlineInverseAndReset()
    {
        const string input =
            "\x1b[1;3;4mBIU\x1b[22;23;24mOff\x1b[2;31mDimRed\x1b[22;39m\x1b[7mInvDef\x1b[27m\x1b[32;44;7mInvCol\x1b[mEnd";

        var line = Assert.Single(AnsiInterpreter.Parse(input));
        Assert.Equal("BIUOffDimRedInvDefInvColEnd", line.PlainText);

        var biu = line.Spans[0];
        Assert.Equal("BIU", biu.Text);
        Assert.True(biu.Bold);
        Assert.True(biu.Italic);
        Assert.True(biu.Underline);

        var off = line.Spans[1];
        Assert.Equal("Off", off.Text);
        Assert.False(off.Bold);
        Assert.False(off.Italic);
        Assert.False(off.Underline);

        var dimRed = line.Spans[2];
        Assert.Equal("DimRed", dimRed.Text);
        Assert.True(dimRed.Dim);
        Assert.Equal((AnsiInterpreter.GetPaletteColor(1) & 0x00FFFFFFu) | 0x99000000u, dimRed.ForegroundArgb);

        var invDef = line.Spans[3];
        Assert.Equal("InvDef", invDef.Text);
        Assert.Equal(AnsiInterpreter.DefaultBackgroundArgb, invDef.ForegroundArgb);
        Assert.Equal(AnsiInterpreter.DefaultForegroundArgb, invDef.BackgroundArgb);

        var invCol = line.Spans[4];
        Assert.Equal("InvCol", invCol.Text);
        Assert.Equal(AnsiInterpreter.GetPaletteColor(4), invCol.ForegroundArgb);
        Assert.Equal(AnsiInterpreter.GetPaletteColor(2), invCol.BackgroundArgb);

        var end = line.Spans[5];
        Assert.Equal("End", end.Text);
        Assert.Null(end.ForegroundArgb);
        Assert.Null(end.BackgroundArgb);
        Assert.False(end.Bold);
        Assert.False(end.Dim);
    }

    [Fact]
    public void AnsiInterpreterHandlesCarriageReturnProgressBarsBackspaceEraseAndCrlf()
    {
        const string progress =
            "Building...\r\n" +
            "[==>   ] 25%\r[====> ] 75%\r[======] 100%\r\n" +
            "Long status text\r\x1b[KDone!\n" +
            "ab\bc\x1b[32m!\x1b[0m";

        var lines = AnsiInterpreter.Parse(progress);
        Assert.Equal(4, lines.Count);
        Assert.Equal("Building...", lines[0].PlainText);
        Assert.Equal("[======] 100%", lines[1].PlainText);
        Assert.Equal("Done!", lines[2].PlainText);
        Assert.Equal("ac!", lines[3].PlainText);
        Assert.Equal(2, lines[3].Spans.Count);
        Assert.Equal("ac", lines[3].Spans[0].Text);
        Assert.Equal("!", lines[3].Spans[1].Text);
        Assert.Equal(AnsiInterpreter.GetPaletteColor(2), lines[3].Spans[1].ForegroundArgb);
    }

    [Fact]
    public void AnsiInterpreterStripsUnsupportedOscCsiAndStreamsAcrossChunkBoundaries()
    {
        const string raw =
            "\x1b]0;Window Title\x07" +
            "\x1b[?25l" +
            "\x1b]8;;https://winstinct.dev\x1b\\Winstinct\x1b]8;;\x1b\\ " +
            "\x1b[38;2;255;128;0mOK\x1b[0m\r\n" +
            "\x1b[2A\x1b[38;2;255mTruncatedSafe";

        // Feed 1 character at a time to exercise every streaming state transition.
        var streaming = new AnsiInterpreter();
        foreach (var ch in raw)
        {
            streaming.Write(ch.ToString());
        }

        var lines = streaming.GetLines();
        Assert.Equal(2, lines.Count);
        Assert.Equal("Winstinct OK", lines[0].PlainText);
        Assert.Equal(0xFFFF8000u, lines[0].Spans[1].ForegroundArgb);
        Assert.Equal("TruncatedSafe", lines[1].PlainText);
        Assert.Equal("Winstinct OK\nTruncatedSafe", AnsiInterpreter.StripAnsi(raw));
    }

    // ==================== ScriptCommandImporter ====================

    [Fact]
    public void ScriptImporterParsesPowerShellMetadataCommentsAndArguments()
    {
        const string ps1 = """
            # @winstinct.title Deploy Service
            # @winstinct.mode toast
            # @winstinct.arg1 {"name":"Environment","placeholder":"staging|prod","default":"staging","optional":false}
            # @winstinct.arg2 Tag | placeholder=v1.0.0 | optional
            # @winstinct.arg3 DryRun (optional)
            # @winstinct.confirm true
            # @winstinct.cwd C:\Repos\Winstinct
            # @winstinct.alias deploy

            param($Env, $Tag, $DryRun)
            Write-Host "Deploying $Env"
            """;

        var entry = ScriptCommandImporter.Parse(@"C:\Scripts\deploy-service.ps1", ps1, BaseTime);

        Assert.Equal("Deploy Service", entry.Name);
        Assert.Equal(CustomCommandShell.PowerShell, entry.Shell);
        Assert.Equal(CustomCommandOutputMode.Toast, entry.OutputMode);
        Assert.Equal(@"C:\Scripts\deploy-service.ps1", entry.Command);
        Assert.Equal(@"C:\Repos\Winstinct", entry.WorkingDirectory);
        Assert.True(entry.RequiresConfirmation);
        Assert.Equal("deploy", entry.Alias);
        Assert.Equal(3, entry.Arguments.Count);

        Assert.Equal("Environment", entry.Arguments[0].Name);
        Assert.Equal("staging|prod", entry.Arguments[0].Placeholder);
        Assert.Equal("staging", entry.Arguments[0].DefaultValue);
        Assert.False(entry.Arguments[0].Optional);

        Assert.Equal("Tag", entry.Arguments[1].Name);
        Assert.Equal("v1.0.0", entry.Arguments[1].Placeholder);
        Assert.True(entry.Arguments[1].Optional);

        Assert.Equal("DryRun", entry.Arguments[2].Name);
        Assert.True(entry.Arguments[2].Optional);
    }

    [Fact]
    public void ScriptImporterHandlesBatchWslAndPythonWithShebangs()
    {
        const string bat = """
            @echo off
            REM @winstinct.title Clean Build Artifacts
            :: @winstinct.mode silent
            REM @winstinct.confirm
            rmdir /s /q bin obj
            """;
        var batEntry = ScriptCommandImporter.Parse(@"C:\Tools\clean.bat", bat, BaseTime);
        Assert.Equal("Clean Build Artifacts", batEntry.Name);
        Assert.Equal(CustomCommandShell.Cmd, batEntry.Shell);
        Assert.Equal(CustomCommandOutputMode.Silent, batEntry.OutputMode);
        Assert.True(batEntry.RequiresConfirmation);

        const string sh = """
            #!/usr/bin/env bash
            # @winstinct.title Sync Dotfiles
            # @winstinct.mode full
            rsync -av ~/.config /mnt/c/Backup
            """;
        var shEntry = ScriptCommandImporter.Parse(@"C:\Tools\sync.sh", sh, BaseTime);
        Assert.Equal("Sync Dotfiles", shEntry.Name);
        Assert.Equal(CustomCommandShell.Wsl, shEntry.Shell);
        Assert.Equal(CustomCommandOutputMode.FullOutput, shEntry.OutputMode);

        const string py = """
            #!/usr/bin/env python3
            # @winstinct.title Format JSON
            # @winstinct.arg1 InputFile
            import sys
            """;
        var pyEntry = ScriptCommandImporter.Parse(@"C:\My Tools\fmt.py", py, BaseTime);
        Assert.Equal("Format JSON", pyEntry.Name);
        Assert.Equal(CustomCommandShell.Executable, pyEntry.Shell);
        Assert.Equal("python3 \"C:\\My Tools\\fmt.py\"", pyEntry.Command);
        Assert.Single(pyEntry.Arguments);

        var pyInv = CommandInvocationBuilder.Build(pyEntry, ["data.json"]);
        Assert.Equal("python3", pyInv.FileName);
        Assert.Equal([@"C:\My Tools\fmt.py", "data.json"], pyInv.ArgumentList);
    }

    [Fact]
    public void ScriptImporterReadsDirectoryAndRejectsUnsupportedExtensions()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winstinct-scripts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "hello.ps1"), "# @winstinct.title Hello PS\nWrite-Host Hi");
            File.WriteAllText(Path.Combine(tempDir, "run.cmd"), "REM @winstinct.title Run Cmd\necho hi");
            File.WriteAllText(Path.Combine(tempDir, "notes.txt"), "ignored text file");

            var imported = ScriptCommandImporter.ImportDirectory(tempDir, timestamp: BaseTime);
            Assert.Equal(2, imported.Count);
            Assert.Contains(imported, e => e.Name == "Hello PS" && e.Shell == CustomCommandShell.PowerShell);
            Assert.Contains(imported, e => e.Name == "Run Cmd" && e.Shell == CustomCommandShell.Cmd);

            Assert.Throws<NotSupportedException>(() =>
                ScriptCommandImporter.ImportFile(Path.Combine(tempDir, "notes.txt")));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
