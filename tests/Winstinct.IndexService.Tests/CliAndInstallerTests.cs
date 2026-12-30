using Winstinct.IndexService.Native;
using Winstinct.IndexService.Service;

namespace Winstinct.IndexService.Tests;

public sealed class CliAndInstallerTests
{
    [Fact]
    public void ParsesAllCliModesAndOptions()
    {
        Assert.Equal(CliMode.Service, CliOptions.Parse([]).Mode);

        var console = CliOptions.Parse(["--console", "--pipe-name", "Custom.Pipe", "--snapshot=C:\\Temp\\snap.bin"]);
        Assert.Equal(CliMode.Console, console.Mode);
        Assert.Equal("Custom.Pipe", console.PipeName);
        Assert.Equal(@"C:\Temp\snap.bin", console.SnapshotPath);

        var install = CliOptions.Parse(["--install", "--source-dir", @"C:\Stage\IndexService", "--install-dir", @"C:\Program Files\Winstinct\IndexService"]);
        Assert.Equal(CliMode.Install, install.Mode);
        Assert.Equal(@"C:\Stage\IndexService", install.SourceDirectory);
        Assert.Equal(@"C:\Program Files\Winstinct\IndexService", install.InstallDirectory);

        var uninstall = CliOptions.Parse(["--uninstall", "--keep-data", "--install-dir=C:\\Custom\\Svc"]);
        Assert.Equal(CliMode.Uninstall, uninstall.Mode);
        Assert.True(uninstall.KeepData);
        Assert.Equal(@"C:\Custom\Svc", uninstall.InstallDirectory);

        Assert.Equal(CliMode.Status, CliOptions.Parse(["--status"]).Mode);
        Assert.Equal(CliMode.Help, CliOptions.Parse(["--help"]).Mode);
        Assert.Equal(CliMode.Help, CliOptions.Parse(["-h"]).Mode);
        Assert.Equal(CliMode.Help, CliOptions.Parse(["/?"]).Mode);
    }

    [Theory]
    [InlineData("--unknown")]
    [InlineData("--install", "--uninstall")]
    [InlineData("--install", "--source-dir")]
    [InlineData("--status", "--source-dir", @"C:\Foo")]
    [InlineData("--install", "--keep-data")]
    [InlineData("--status", "--pipe-name", "X")]
    [InlineData("--source-dir", @"C:\OnlyDir")]
    public void RejectsInvalidCliCombinations(params string[] args)
    {
        var parsed = CliOptions.Parse(args);
        Assert.Equal(CliMode.Error, parsed.Mode);
        Assert.False(string.IsNullOrWhiteSpace(parsed.ErrorMessage));
    }

    [Fact]
    public void CopiesServicePayloadIdempotentlyAndRemovesStaleFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstinct-svc-test-{Guid.NewGuid():N}");
        var src = Path.Combine(root, "src");
        var dst = Path.Combine(root, "dst");
        try
        {
            Directory.CreateDirectory(Path.Combine(src, "sub"));
            File.WriteAllText(Path.Combine(src, "Winstinct.IndexService.exe"), "v2-exe");
            File.WriteAllText(Path.Combine(src, "sub", "helper.dll"), "v2-helper");

            Directory.CreateDirectory(Path.Combine(dst, "old-sub"));
            File.WriteAllText(Path.Combine(dst, "Winstinct.IndexService.exe"), "v1-exe");
            File.WriteAllText(Path.Combine(dst, "stale.dll"), "old");
            File.WriteAllText(Path.Combine(dst, "old-sub", "orphan.dll"), "old");

            ServiceInstaller.CopyPayloadIdempotently(src, dst, removeStaleFiles: true);

            Assert.Equal("v2-exe", File.ReadAllText(Path.Combine(dst, "Winstinct.IndexService.exe")));
            Assert.Equal("v2-helper", File.ReadAllText(Path.Combine(dst, "sub", "helper.dll")));
            Assert.False(File.Exists(Path.Combine(dst, "stale.dll")));
            Assert.False(Directory.Exists(Path.Combine(dst, "old-sub")));

            // Re-running is idempotent and self-copy is a safe no-op.
            ServiceInstaller.CopyPayloadIdempotently(src, dst, removeStaleFiles: true);
            ServiceInstaller.CopyPayloadIdempotently(dst, dst, removeStaleFiles: true);
            Assert.Equal("v2-exe", File.ReadAllText(Path.Combine(dst, "Winstinct.IndexService.exe")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch { }
        }
    }

    [Fact]
    public void FormatsServicePathsAndMapsScmStates()
    {
        var quoted = ServiceInstaller.FormatServiceBinaryPath(@"C:\Program Files\Winstinct\IndexService\Winstinct.IndexService.exe");
        Assert.Equal("\"C:\\Program Files\\Winstinct\\IndexService\\Winstinct.IndexService.exe\"", quoted);

        Assert.True(ServiceInstaller.IsPathInsideDirectory(
            @"C:\Program Files\Winstinct\IndexService\Winstinct.IndexService.exe",
            @"C:\Program Files\Winstinct\IndexService\"));
        Assert.False(ServiceInstaller.IsPathInsideDirectory(
            @"C:\Users\Alice\AppData\Local\Programs\Winstinct\IndexService\Winstinct.IndexService.exe",
            @"C:\Program Files\Winstinct\IndexService"));

        Assert.Equal("Running", ServiceInstaller.MapServiceStateName(Win32Service.SERVICE_RUNNING));
        Assert.Equal("Stopped", ServiceInstaller.MapServiceStateName(Win32Service.SERVICE_STOPPED));
        Assert.Equal("StartPending", ServiceInstaller.MapServiceStateName(Win32Service.SERVICE_START_PENDING));
        Assert.Equal("StopPending", ServiceInstaller.MapServiceStateName(Win32Service.SERVICE_STOP_PENDING));
    }
}
