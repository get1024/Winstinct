using Winstinct.Core.Files;

namespace Winstinct.IndexService;

/// <summary>Canonical service identity, paths, and exit codes shared across host, installer, and CLI.</summary>
public static class ServiceConstants
{
    public const string ServiceName = "WinstinctIndexService";
    public const string ServiceDisplayName = "Winstinct File Index Service";
    public const string ServiceDescription = "Maintains a real-time NTFS MFT/USN file index for Winstinct instant file search.";
    public const string ExecutableFileName = "Winstinct.IndexService.exe";
    public const string PipeName = IndexPipeProtocol.PipeName;

    public const int ExitOk = 0;
    public const int ExitNotRunning = 1;
    public const int ExitInvalidArgs = 2;
    public const int ExitNotInstalled = 3;
    public const int ExitAccessDenied = 5;
    public const int ExitError = 10;

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Winstinct", "IndexService");

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Winstinct");

    public static string DefaultSnapshotPath =>
        Path.Combine(DefaultDataDirectory, "ntfs-index.bin");

    public static string DefaultLogPath =>
        Path.Combine(DefaultDataDirectory, "index-service.log");
}
