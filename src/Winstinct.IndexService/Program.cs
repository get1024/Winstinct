using Winstinct.IndexService;
using Winstinct.IndexService.Service;

var options = CliOptions.Parse(args);

return options.Mode switch
{
    CliMode.Service => RunServiceMode(),
    CliMode.Console => await RunConsoleModeAsync(options),
    CliMode.Install => RunInstallMode(options),
    CliMode.Uninstall => RunUninstallMode(options),
    CliMode.Status => ServiceInstaller.QueryStatus(),
    CliMode.Help => PrintHelp(),
    CliMode.Error => PrintError(options.ErrorMessage),
    _ => ServiceConstants.ExitInvalidArgs,
};

static int RunServiceMode()
{
    var logger = new ServiceLogger(writeConsole: false, ServiceConstants.DefaultLogPath);
    return WindowsServiceHost.RunAsWindowsService(logger);
}

static Task<int> RunConsoleModeAsync(CliOptions options)
{
    var logger = new ServiceLogger(writeConsole: true, logFilePath: null);
    var pipeName = string.IsNullOrWhiteSpace(options.PipeName) ? ServiceConstants.PipeName : options.PipeName;
    var snapshotPath = string.IsNullOrWhiteSpace(options.SnapshotPath) ? ServiceConstants.DefaultSnapshotPath : options.SnapshotPath;
    return WindowsServiceHost.RunConsoleAsync(pipeName, snapshotPath, logger);
}

static int RunInstallMode(CliOptions options)
{
    var logger = new ServiceLogger(writeConsole: true, logFilePath: null);
    return ServiceInstaller.Install(options.SourceDirectory, options.InstallDirectory, logger);
}

static int RunUninstallMode(CliOptions options)
{
    var logger = new ServiceLogger(writeConsole: true, logFilePath: null);
    return ServiceInstaller.Uninstall(options.InstallDirectory, options.KeepData, logger);
}

static int PrintHelp()
{
    Console.WriteLine(CliOptions.UsageText);
    return ServiceConstants.ExitOk;
}

static int PrintError(string? message)
{
    if (!string.IsNullOrWhiteSpace(message))
    {
        Console.Error.WriteLine($"Error: {message}");
        Console.Error.WriteLine();
    }
    Console.Error.WriteLine(CliOptions.UsageText);
    return ServiceConstants.ExitInvalidArgs;
}
