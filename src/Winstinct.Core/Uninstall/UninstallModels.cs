namespace Winstinct.Core.Uninstall;

/// <summary>Metadata describing an installed Windows application discovered from registry or MSIX packages.</summary>
public sealed record InstalledAppInfo(
    string Id,
    string DisplayName,
    string? Publisher,
    string? DisplayVersion,
    string? InstallLocation,
    string? UninstallString,
    string? QuietUninstallString,
    string? PackageFullName,
    string? RegistryKeyPath,
    long? EstimatedSizeBytes,
    bool IsMsix);

/// <summary>Filesystem category of a detected application leftover.</summary>
public enum LeftoverKind
{
    InstallDirectory,
    AppDataRoaming,
    AppDataLocal,
    ProgramData,
    StartMenu,
    DesktopShortcut,
    TempCache,
}

/// <summary>A candidate file or directory leftover associated with an application uninstall plan.</summary>
public sealed record UninstallLeftover(
    string Path,
    LeftoverKind Kind,
    long SizeBytes,
    bool IsProtected,
    string? ProtectionReason,
    bool SelectedByDefault);

/// <summary>Pure uninstall plan listing detected leftovers and safely reclaimable disk space.</summary>
public sealed record UninstallPlan(
    InstalledAppInfo App,
    IReadOnlyList<UninstallLeftover> Leftovers,
    long TotalReclaimableBytes);

/// <summary>An observed candidate path fed into <see cref="UninstallPlanner.BuildPlan"/> without disk I/O.</summary>
public sealed record CandidatePath(
    string Path,
    LeftoverKind Kind,
    long SizeBytes = 0,
    IReadOnlyList<string>? ChildNames = null);

/// <summary>Result of evaluating whether a candidate path is protected against deletion.</summary>
public sealed record ProtectionResult(bool IsProtected, string? Reason)
{
    public static readonly ProtectionResult Allowed = new(false, null);

    public static ProtectionResult Protected(string reason) => new(true, reason);
}

/// <summary>Injected Windows directory layout used to evaluate uninstall safety boundaries purely.</summary>
public sealed record UninstallEnvironment
{
    public string SystemDriveRoot { get; init; } = @"C:\";
    public string WindowsDirectory { get; init; } = @"C:\Windows";
    public string ProgramFiles { get; init; } = @"C:\Program Files";
    public string ProgramFilesX86 { get; init; } = @"C:\Program Files (x86)";
    public string ProgramData { get; init; } = @"C:\ProgramData";
    public string UsersDirectory { get; init; } = @"C:\Users";
    public string UserProfile { get; init; } = @"C:\Users\User";
    public string AppDataRoaming { get; init; } = @"C:\Users\User\AppData\Roaming";
    public string AppDataLocal { get; init; } = @"C:\Users\User\AppData\Local";
    public string StartMenuPrograms { get; init; } = @"C:\Users\User\AppData\Roaming\Microsoft\Windows\Start Menu\Programs";
    public string CommonStartMenuPrograms { get; init; } = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs";
    public string DesktopDirectory { get; init; } = @"C:\Users\User\Desktop";
    public string PublicDesktopDirectory { get; init; } = @"C:\Users\Public\Desktop";
    public string TempDirectory { get; init; } = @"C:\Users\User\AppData\Local\Temp";
    public string? WinstinctDataDirectory { get; init; }
    public string? WinstinctInstallDirectory { get; init; }
    public IReadOnlyList<string> AdditionalProtectedPaths { get; init; } = [];

    /// <summary>Constructs a consistent Windows layout rooted at <paramref name="userProfile"/>.</summary>
    public static UninstallEnvironment ForUser(
        string userProfile,
        string systemDrive = "C:",
        string? winstinctDataDirectory = null,
        string? winstinctInstallDirectory = null,
        IReadOnlyList<string>? additionalProtectedPaths = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userProfile);

        var drive = systemDrive.Trim().TrimEnd('\\', '/');
        if (drive.Length == 1 && char.IsLetter(drive[0]))
        {
            drive += ":";
        }
        var driveRoot = drive + @"\";
        var profile = userProfile.Trim().TrimEnd('\\', '/');
        var usersDir = Path.GetDirectoryName(profile) ?? $@"{driveRoot}Users";
        var appDataRoaming = $@"{profile}\AppData\Roaming";
        var appDataLocal = $@"{profile}\AppData\Local";
        var programFiles = $@"{driveRoot}Program Files";
        var programData = $@"{driveRoot}ProgramData";

        return new UninstallEnvironment
        {
            SystemDriveRoot = driveRoot,
            WindowsDirectory = $@"{driveRoot}Windows",
            ProgramFiles = programFiles,
            ProgramFilesX86 = $@"{driveRoot}Program Files (x86)",
            ProgramData = programData,
            UsersDirectory = usersDir,
            UserProfile = profile,
            AppDataRoaming = appDataRoaming,
            AppDataLocal = appDataLocal,
            StartMenuPrograms = $@"{appDataRoaming}\Microsoft\Windows\Start Menu\Programs",
            CommonStartMenuPrograms = $@"{programData}\Microsoft\Windows\Start Menu\Programs",
            DesktopDirectory = $@"{profile}\Desktop",
            PublicDesktopDirectory = $@"{usersDir}\Public\Desktop",
            TempDirectory = $@"{appDataLocal}\Temp",
            WinstinctDataDirectory = winstinctDataDirectory ?? $@"{appDataLocal}\Winstinct",
            WinstinctInstallDirectory = winstinctInstallDirectory ?? $@"{programFiles}\Winstinct",
            AdditionalProtectedPaths = additionalProtectedPaths ?? [],
        };
    }

    /// <summary>Reads standard Windows special folder paths via .NET runtime APIs (no Win32 P/Invokes).</summary>
    public static UninstallEnvironment FromCurrentSystem(
        string? winstinctDataDirectory = null,
        string? winstinctInstallDirectory = null,
        IReadOnlyList<string>? additionalProtectedPaths = null)
    {
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(windowsDir)) windowsDir = @"C:\Windows";
        var driveRoot = Path.GetPathRoot(windowsDir) ?? @"C:\";
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userProfile)) userProfile = $@"{driveRoot}Users\User";
        var appDataRoaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appDataRoaming)) appDataRoaming = $@"{userProfile}\AppData\Roaming";
        var appDataLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(appDataLocal)) appDataLocal = $@"{userProfile}\AppData\Local";
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (string.IsNullOrWhiteSpace(programFiles)) programFiles = $@"{driveRoot}Program Files";
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (string.IsNullOrWhiteSpace(programFilesX86)) programFilesX86 = $@"{driveRoot}Program Files (x86)";
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(programData)) programData = $@"{driveRoot}ProgramData";
        var usersDir = Path.GetDirectoryName(userProfile.TrimEnd('\\', '/')) ?? $@"{driveRoot}Users";
        var startMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrWhiteSpace(startMenu)) startMenu = $@"{appDataRoaming}\Microsoft\Windows\Start Menu\Programs";
        var commonStartMenu = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        if (string.IsNullOrWhiteSpace(commonStartMenu)) commonStartMenu = $@"{programData}\Microsoft\Windows\Start Menu\Programs";
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop)) desktop = $@"{userProfile}\Desktop";
        var publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        if (string.IsNullOrWhiteSpace(publicDesktop)) publicDesktop = $@"{usersDir}\Public\Desktop";

        return new UninstallEnvironment
        {
            SystemDriveRoot = driveRoot,
            WindowsDirectory = windowsDir,
            ProgramFiles = programFiles,
            ProgramFilesX86 = programFilesX86,
            ProgramData = programData,
            UsersDirectory = usersDir,
            UserProfile = userProfile,
            AppDataRoaming = appDataRoaming,
            AppDataLocal = appDataLocal,
            StartMenuPrograms = startMenu,
            CommonStartMenuPrograms = commonStartMenu,
            DesktopDirectory = desktop,
            PublicDesktopDirectory = publicDesktop,
            TempDirectory = Path.GetTempPath().TrimEnd('\\', '/'),
            WinstinctDataDirectory = winstinctDataDirectory ?? $@"{appDataLocal}\Winstinct",
            WinstinctInstallDirectory = winstinctInstallDirectory ?? $@"{programFiles}\Winstinct",
            AdditionalProtectedPaths = additionalProtectedPaths ?? [],
        };
    }
}
