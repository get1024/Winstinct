using System.Runtime.InteropServices;
using Winstinct.IndexService.Native;

namespace Winstinct.IndexService.Service;

/// <summary>
/// Idempotent SCM installer, uninstaller, and unprivileged status reporter for <c>WinstinctIndexService</c>.
/// Copies the service payload to <c>%ProgramFiles%\Winstinct\IndexService\</c> so per-user UI installs in
/// <c>%LocalAppData%\Programs\Winstinct</c> stay completely unlocked during silent auto-updates.
/// </summary>
internal static unsafe class ServiceInstaller
{
    private static readonly TimeSpan ServiceTransitionTimeout = TimeSpan.FromSeconds(15);

    public static int Install(string? sourceDirArg, string? installDirArg, ServiceLogger logger)
    {
        var sourceDir = NormalizeDirectoryPath(string.IsNullOrWhiteSpace(sourceDirArg)
            ? AppContext.BaseDirectory
            : sourceDirArg);
        var installDir = NormalizeDirectoryPath(string.IsNullOrWhiteSpace(installDirArg)
            ? ServiceConstants.DefaultInstallDirectory
            : installDirArg);

        var sourceExe = Path.Combine(sourceDir, ServiceConstants.ExecutableFileName);
        if (!File.Exists(sourceExe))
        {
            logger.Error($"Source service executable not found: '{sourceExe}'.");
            return ServiceConstants.ExitInvalidArgs;
        }

        var scm = Win32Service.OpenSCManagerW(null, null, Win32Service.SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == Win32Service.ERROR_ACCESS_DENIED)
            {
                logger.Error("Administrator privileges are required to install WinstinctIndexService.");
                return ServiceConstants.ExitAccessDenied;
            }
            logger.Error($"OpenSCManagerW failed (Win32={err}).");
            return ServiceConstants.ExitError;
        }

        try
        {
            var existingService = Win32Service.OpenServiceW(scm, ServiceConstants.ServiceName, Win32Service.SERVICE_ALL_ACCESS);
            if (existingService != IntPtr.Zero)
            {
                try
                {
                    if (!StopServiceAndWait(existingService, logger))
                    {
                        logger.Warn("Existing service did not reach Stopped state before timeout; continuing installation.");
                    }
                }
                finally
                {
                    Win32Service.CloseServiceHandle(existingService);
                }
            }

            if (!PathsEqual(sourceDir, installDir))
            {
                logger.Info($"Copying service payload '{sourceDir}' -> '{installDir}'...");
                CopyPayloadIdempotently(sourceDir, installDir, removeStaleFiles: true);
            }

            var targetExe = Path.Combine(installDir, ServiceConstants.ExecutableFileName);
            var quotedBinaryPath = FormatServiceBinaryPath(targetExe);

            var service = Win32Service.OpenServiceW(scm, ServiceConstants.ServiceName, Win32Service.SERVICE_ALL_ACCESS);
            if (service == IntPtr.Zero)
            {
                var openErr = Marshal.GetLastWin32Error();
                if (openErr != Win32Service.ERROR_SERVICE_DOES_NOT_EXIST)
                {
                    logger.Error($"OpenServiceW failed (Win32={openErr}).");
                    return ServiceConstants.ExitError;
                }

                service = Win32Service.CreateServiceW(
                    scm,
                    ServiceConstants.ServiceName,
                    ServiceConstants.ServiceDisplayName,
                    Win32Service.SERVICE_ALL_ACCESS,
                    Win32Service.SERVICE_WIN32_OWN_PROCESS,
                    Win32Service.SERVICE_AUTO_START,
                    Win32Service.SERVICE_ERROR_NORMAL,
                    quotedBinaryPath,
                    lpLoadOrderGroup: null,
                    lpdwTagId: IntPtr.Zero,
                    lpDependencies: null,
                    lpServiceStartName: null, // LocalSystem
                    lpPassword: null);

                if (service == IntPtr.Zero)
                {
                    var createErr = Marshal.GetLastWin32Error();
                    logger.Error($"CreateServiceW failed (Win32={createErr}).");
                    return ServiceConstants.ExitError;
                }

                logger.Info($"Registered Windows Service '{ServiceConstants.ServiceName}' -> {quotedBinaryPath}.");
            }
            else
            {
                if (!Win32Service.ChangeServiceConfigW(
                        service,
                        Win32Service.SERVICE_WIN32_OWN_PROCESS,
                        Win32Service.SERVICE_AUTO_START,
                        Win32Service.SERVICE_ERROR_NORMAL,
                        quotedBinaryPath,
                        lpLoadOrderGroup: null,
                        lpdwTagId: IntPtr.Zero,
                        lpDependencies: null,
                        lpServiceStartName: null,
                        lpPassword: null,
                        lpDisplayName: ServiceConstants.ServiceDisplayName))
                {
                    var changeErr = Marshal.GetLastWin32Error();
                    Win32Service.CloseServiceHandle(service);
                    logger.Error($"ChangeServiceConfigW failed (Win32={changeErr}).");
                    return ServiceConstants.ExitError;
                }

                logger.Info($"Updated Windows Service '{ServiceConstants.ServiceName}' -> {quotedBinaryPath}.");
            }

            try
            {
                ConfigureServiceMetadataAndRecovery(service, logger);

                if (!StartServiceAndWait(service, logger))
                {
                    logger.Error($"Failed to start '{ServiceConstants.ServiceName}'.");
                    return ServiceConstants.ExitError;
                }

                logger.Info($"Service '{ServiceConstants.ServiceName}' is installed and running.");
                return ServiceConstants.ExitOk;
            }
            finally
            {
                Win32Service.CloseServiceHandle(service);
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.Error("Access denied during service installation", ex);
            return ServiceConstants.ExitAccessDenied;
        }
        catch (Exception ex)
        {
            logger.Error("Service installation failed", ex);
            return ServiceConstants.ExitError;
        }
        finally
        {
            Win32Service.CloseServiceHandle(scm);
        }
    }

    public static int Uninstall(string? installDirArg, bool keepData, ServiceLogger logger)
    {
        var installDir = NormalizeDirectoryPath(string.IsNullOrWhiteSpace(installDirArg)
            ? ServiceConstants.DefaultInstallDirectory
            : installDirArg);

        var scm = Win32Service.OpenSCManagerW(null, null, Win32Service.SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == Win32Service.ERROR_ACCESS_DENIED)
            {
                logger.Error("Administrator privileges are required to uninstall WinstinctIndexService.");
                return ServiceConstants.ExitAccessDenied;
            }
            logger.Error($"OpenSCManagerW failed (Win32={err}).");
            return ServiceConstants.ExitError;
        }

        try
        {
            var service = Win32Service.OpenServiceW(scm, ServiceConstants.ServiceName, Win32Service.SERVICE_ALL_ACCESS);
            if (service != IntPtr.Zero)
            {
                try
                {
                    StopServiceAndWait(service, logger);

                    if (!Win32Service.DeleteService(service))
                    {
                        var delErr = Marshal.GetLastWin32Error();
                        if (delErr != Win32Service.ERROR_SERVICE_MARKED_FOR_DELETE)
                        {
                            logger.Error($"DeleteService failed (Win32={delErr}).");
                            return ServiceConstants.ExitError;
                        }
                    }

                    logger.Info($"Removed Windows Service registration '{ServiceConstants.ServiceName}'.");
                }
                finally
                {
                    Win32Service.CloseServiceHandle(service);
                }
            }
            else
            {
                var openErr = Marshal.GetLastWin32Error();
                if (openErr != Win32Service.ERROR_SERVICE_DOES_NOT_EXIST)
                {
                    logger.Error($"OpenServiceW failed (Win32={openErr}).");
                    return ServiceConstants.ExitError;
                }
                logger.Info($"Service '{ServiceConstants.ServiceName}' is not registered; cleaning leftover files.");
            }
        }
        finally
        {
            Win32Service.CloseServiceHandle(scm);
        }

        if (!keepData)
        {
            CleanServiceDataFiles(ServiceConstants.DefaultDataDirectory, logger);
        }

        CleanInstallDirectory(installDir, Environment.ProcessPath, logger);
        logger.Info("Uninstall completed.");
        return ServiceConstants.ExitOk;
    }

    public static int QueryStatus()
    {
        var scm = Win32Service.OpenSCManagerW(null, null, Win32Service.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            Console.Error.WriteLine($"Error: OpenSCManagerW failed (Win32={err}).");
            return ServiceConstants.ExitInvalidArgs;
        }

        try
        {
            var service = Win32Service.OpenServiceW(
                scm,
                ServiceConstants.ServiceName,
                Win32Service.SERVICE_QUERY_STATUS | Win32Service.SERVICE_QUERY_CONFIG);

            if (service == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                if (err == Win32Service.ERROR_SERVICE_DOES_NOT_EXIST)
                {
                    Console.WriteLine($"Service: {ServiceConstants.ServiceName}");
                    Console.WriteLine("Installed: false");
                    Console.WriteLine("State: NotInstalled");
                    Console.WriteLine($"PipeReachable: {Win32PipeSecurity.IsPipeAvailable(ServiceConstants.PipeName)}");
                    return ServiceConstants.ExitNotInstalled;
                }

                Console.Error.WriteLine($"Error: OpenServiceW failed (Win32={err}).");
                return ServiceConstants.ExitError;
            }

            try
            {
                Win32Service.SERVICE_STATUS_PROCESS ssp = default;
                if (!Win32Service.QueryServiceStatusEx(
                        service,
                        Win32Service.SC_STATUS_PROCESS_INFO,
                        &ssp,
                        (uint)sizeof(Win32Service.SERVICE_STATUS_PROCESS),
                        out _))
                {
                    Console.Error.WriteLine($"Error: QueryServiceStatusEx failed (Win32={Marshal.GetLastWin32Error()}).");
                    return ServiceConstants.ExitError;
                }

                var binaryPath = TryQueryBinaryPath(service);
                var pipeReachable = Win32PipeSecurity.IsPipeAvailable(ServiceConstants.PipeName);

                Console.WriteLine($"Service: {ServiceConstants.ServiceName}");
                Console.WriteLine("Installed: true");
                Console.WriteLine($"State: {MapServiceStateName(ssp.dwCurrentState)}");
                if (ssp.dwProcessId != 0) Console.WriteLine($"ProcessId: {ssp.dwProcessId}");
                if (!string.IsNullOrWhiteSpace(binaryPath)) Console.WriteLine($"BinaryPath: {binaryPath}");
                Console.WriteLine($"PipeReachable: {pipeReachable}");

                return ssp.dwCurrentState == Win32Service.SERVICE_RUNNING
                    ? ServiceConstants.ExitOk
                    : ServiceConstants.ExitNotRunning;
            }
            finally
            {
                Win32Service.CloseServiceHandle(service);
            }
        }
        finally
        {
            Win32Service.CloseServiceHandle(scm);
        }
    }

    internal static string FormatServiceBinaryPath(string executablePath) =>
        $"\"{Path.GetFullPath(executablePath)}\"";

    internal static string NormalizeDirectoryPath(string path) =>
        Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\', '/');

    internal static bool PathsEqual(string left, string right) =>
        string.Equals(NormalizeDirectoryPath(left), NormalizeDirectoryPath(right), StringComparison.OrdinalIgnoreCase);

    internal static bool IsPathInsideDirectory(string? filePath, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(directoryPath)) return false;
        var fullFile = Path.GetFullPath(filePath);
        var fullDir = NormalizeDirectoryPath(directoryPath) + Path.DirectorySeparatorChar;
        return fullFile.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase);
    }

    internal static string MapServiceStateName(uint currentState) => currentState switch
    {
        Win32Service.SERVICE_STOPPED => "Stopped",
        Win32Service.SERVICE_START_PENDING => "StartPending",
        Win32Service.SERVICE_STOP_PENDING => "StopPending",
        Win32Service.SERVICE_RUNNING => "Running",
        Win32Service.SERVICE_CONTINUE_PENDING => "ContinuePending",
        Win32Service.SERVICE_PAUSE_PENDING => "PausePending",
        Win32Service.SERVICE_PAUSED => "Paused",
        _ => $"Unknown({currentState})",
    };

    internal static void CopyPayloadIdempotently(string sourceDir, string destinationDir, bool removeStaleFiles)
    {
        var normalizedSource = NormalizeDirectoryPath(sourceDir);
        var normalizedDest = NormalizeDirectoryPath(destinationDir);
        if (PathsEqual(normalizedSource, normalizedDest)) return;

        Directory.CreateDirectory(normalizedDest);

        var copiedRelativeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var srcFile in Directory.EnumerateFiles(normalizedSource, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(normalizedSource, srcFile);
            copiedRelativeFiles.Add(rel);
            var dstFile = Path.Combine(normalizedDest, rel);
            var dstSubDir = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrEmpty(dstSubDir)) Directory.CreateDirectory(dstSubDir);

            CopyFileWithRetry(srcFile, dstFile);
        }

        if (!removeStaleFiles) return;

        foreach (var existingFile in Directory.EnumerateFiles(normalizedDest, "*", SearchOption.AllDirectories).ToArray())
        {
            var rel = Path.GetRelativePath(normalizedDest, existingFile);
            if (copiedRelativeFiles.Contains(rel)) continue;
            try { File.Delete(existingFile); }
            catch { }
        }

        foreach (var subDir in Directory.EnumerateDirectories(normalizedDest, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(subDir).Any())
                {
                    Directory.Delete(subDir, recursive: false);
                }
            }
            catch { }
        }
    }

    private static void CopyFileWithRetry(string sourceFile, string destinationFile)
    {
        const int maxAttempts = 15;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                File.Copy(sourceFile, destinationFile, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                Thread.Sleep(200);
            }
            catch (UnauthorizedAccessException) when (attempt < maxAttempts)
            {
                Thread.Sleep(200);
            }
        }
    }

    private static void ConfigureServiceMetadataAndRecovery(IntPtr service, ServiceLogger logger)
    {
        // Description
        var descPtr = Marshal.StringToHGlobalUni(ServiceConstants.ServiceDescription);
        try
        {
            var desc = new Win32Service.SERVICE_DESCRIPTIONW { lpDescription = descPtr };
            if (!Win32Service.ChangeServiceConfig2W(service, Win32Service.SERVICE_CONFIG_DESCRIPTION, &desc))
            {
                logger.Warn($"Failed to set service description (Win32={Marshal.GetLastWin32Error()}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(descPtr);
        }

        // Automatic (Delayed Start)
        var delayed = new Win32Service.SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = 1 };
        if (!Win32Service.ChangeServiceConfig2W(service, Win32Service.SERVICE_CONFIG_DELAYED_AUTO_START_INFO, &delayed))
        {
            logger.Warn($"Failed to enable Delayed Auto-Start (Win32={Marshal.GetLastWin32Error()}).");
        }

        // Crash recovery: restart after 5s, 15s, 60s (reset counter after 24h)
        var actions = stackalloc Win32Service.SC_ACTION[3];
        actions[0] = new Win32Service.SC_ACTION { Type = Win32Service.SC_ACTION_RESTART, Delay = 5_000 };
        actions[1] = new Win32Service.SC_ACTION { Type = Win32Service.SC_ACTION_RESTART, Delay = 15_000 };
        actions[2] = new Win32Service.SC_ACTION { Type = Win32Service.SC_ACTION_RESTART, Delay = 60_000 };

        var failureActions = new Win32Service.SERVICE_FAILURE_ACTIONSW
        {
            dwResetPeriod = 86_400,
            lpRebootMsg = IntPtr.Zero,
            lpCommand = IntPtr.Zero,
            cActions = 3,
            lpsaActions = (IntPtr)actions,
        };

        if (!Win32Service.ChangeServiceConfig2W(service, Win32Service.SERVICE_CONFIG_FAILURE_ACTIONS, &failureActions))
        {
            logger.Warn($"Failed to configure crash recovery actions (Win32={Marshal.GetLastWin32Error()}).");
        }

        var failureFlag = new Win32Service.SERVICE_FAILURE_ACTIONS_FLAG { fFailureActionsOnNonCrashFailures = 1 };
        _ = Win32Service.ChangeServiceConfig2W(service, Win32Service.SERVICE_CONFIG_FAILURE_ACTIONS_FLAG, &failureFlag);
    }

    private static bool StopServiceAndWait(IntPtr service, ServiceLogger logger)
    {
        if (!TryQueryServiceState(service, out var state)) return false;
        if (state == Win32Service.SERVICE_STOPPED) return true;

        if (state != Win32Service.SERVICE_STOP_PENDING)
        {
            if (!Win32Service.ControlService(service, Win32Service.SERVICE_CONTROL_STOP, out _))
            {
                var err = Marshal.GetLastWin32Error();
                if (err == Win32Service.ERROR_SERVICE_NOT_ACTIVE) return true;
                logger.Warn($"ControlService(STOP) returned Win32={err}.");
                return false;
            }
        }

        var deadline = DateTimeOffset.UtcNow + ServiceTransitionTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            Thread.Sleep(200);
            if (TryQueryServiceState(service, out state) && state == Win32Service.SERVICE_STOPPED)
            {
                // Brief pause so OS fully releases executable image mappings before file overwrite/delete.
                Thread.Sleep(250);
                return true;
            }
        }

        return false;
    }

    private static bool StartServiceAndWait(IntPtr service, ServiceLogger logger)
    {
        if (!Win32Service.StartServiceW(service, 0, IntPtr.Zero))
        {
            var err = Marshal.GetLastWin32Error();
            if (err != Win32Service.ERROR_SERVICE_ALREADY_RUNNING)
            {
                logger.Error($"StartServiceW failed (Win32={err}).");
                return false;
            }
        }

        var deadline = DateTimeOffset.UtcNow + ServiceTransitionTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (TryQueryServiceState(service, out var state))
            {
                if (state == Win32Service.SERVICE_RUNNING) return true;
                if (state == Win32Service.SERVICE_STOPPED) return false;
            }
            Thread.Sleep(200);
        }

        return TryQueryServiceState(service, out var finalState) && finalState == Win32Service.SERVICE_RUNNING;
    }

    private static bool TryQueryServiceState(IntPtr service, out uint currentState)
    {
        Win32Service.SERVICE_STATUS_PROCESS ssp = default;
        if (Win32Service.QueryServiceStatusEx(
                service,
                Win32Service.SC_STATUS_PROCESS_INFO,
                &ssp,
                (uint)sizeof(Win32Service.SERVICE_STATUS_PROCESS),
                out _))
        {
            currentState = ssp.dwCurrentState;
            return true;
        }
        currentState = 0;
        return false;
    }

    private static string? TryQueryBinaryPath(IntPtr service)
    {
        _ = Win32Service.QueryServiceConfigW(service, null, 0, out var needed);
        if (Marshal.GetLastWin32Error() != Win32Service.ERROR_INSUFFICIENT_BUFFER || needed == 0 || needed > 65_536)
        {
            return null;
        }

        var buf = new byte[needed];
        fixed (byte* ptr = buf)
        {
            if (!Win32Service.QueryServiceConfigW(service, ptr, needed, out _))
            {
                return null;
            }
            var cfg = *(Win32Service.QUERY_SERVICE_CONFIGW*)ptr;
            return cfg.lpBinaryPathName != IntPtr.Zero ? Marshal.PtrToStringUni(cfg.lpBinaryPathName) : null;
        }
    }

    private static void CleanServiceDataFiles(string dataDir, ServiceLogger logger)
    {
        if (!Directory.Exists(dataDir)) return;

        var patterns = new[] { "ntfs-index.bin", "ntfs-index.bin.*.tmp", "index-service.log", "index-service.log.old" };
        foreach (var pattern in patterns)
        {
            foreach (var file in Directory.EnumerateFiles(dataDir, pattern))
            {
                try { File.Delete(file); }
                catch (Exception ex) { logger.Warn($"Could not delete '{file}': {ex.Message}"); }
            }
        }

        TryDeleteEmptyDirectory(dataDir);
    }

    private static void CleanInstallDirectory(string installDir, string? currentProcessPath, ServiceLogger logger)
    {
        if (!Directory.Exists(installDir)) return;

        if (!IsPathInsideDirectory(currentProcessPath, installDir))
        {
            for (var attempt = 1; attempt <= 15; attempt++)
            {
                try
                {
                    Directory.Delete(installDir, recursive: true);
                    logger.Info($"Removed service directory '{installDir}'.");
                    break;
                }
                catch (Exception) when (attempt < 15)
                {
                    Thread.Sleep(200);
                }
                catch (Exception ex)
                {
                    logger.Warn($"Could not fully remove '{installDir}': {ex.Message}");
                }
            }

            var parentDir = Path.GetDirectoryName(installDir);
            if (!string.IsNullOrEmpty(parentDir))
            {
                TryDeleteEmptyDirectory(parentDir);
            }
            return;
        }

        // Running from inside installDir (e.g. per-machine uninstall): remove unlocked files now and schedule locked files.
        foreach (var file in Directory.EnumerateFiles(installDir, "*", SearchOption.AllDirectories).ToArray())
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                _ = Win32Service.MoveFileExW(file, null, Win32Service.MOVEFILE_DELAY_UNTIL_REBOOT);
            }
        }

        foreach (var subDir in Directory.EnumerateDirectories(installDir, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
        {
            if (!TryDeleteEmptyDirectory(subDir))
            {
                _ = Win32Service.MoveFileExW(subDir, null, Win32Service.MOVEFILE_DELAY_UNTIL_REBOOT);
            }
        }

        if (!TryDeleteEmptyDirectory(installDir))
        {
            _ = Win32Service.MoveFileExW(installDir, null, Win32Service.MOVEFILE_DELAY_UNTIL_REBOOT);
        }
    }

    private static bool TryDeleteEmptyDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir, recursive: false);
                return true;
            }
        }
        catch { }
        return false;
    }
}
