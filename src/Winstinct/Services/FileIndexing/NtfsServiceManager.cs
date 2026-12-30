using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Winstinct.Services.FileIndexing;

/// <summary>Current installation and SCM runtime status of <c>WinstinctIndexService</c>.</summary>
public sealed record NtfsServiceProbe(
    bool IsInstalled,
    bool IsRunning,
    bool IsStarting,
    string? BinaryPath);

public enum ServiceOperationOutcome
{
    Succeeded,
    CancelledByUser,
    BinaryNotFound,
    Failed,
}

public sealed record ServiceOperationResult(
    ServiceOperationOutcome Outcome,
    string? Message = null,
    int? ExitCode = null);

/// <summary>
/// Queries SCM status of <c>WinstinctIndexService</c> as a standard (<c>asInvoker</c>) user and
/// launches elevated one-click <c>--install</c> / <c>--uninstall</c> operations cleanly.
/// </summary>
public sealed partial class NtfsServiceManager
{
    public const string ServiceName = "WinstinctIndexService";
    public const string ServiceExecutableName = "Winstinct.IndexService.exe";

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ScStatusProcessInfo = 0;

    private const uint ServiceStartPending = 0x00000002;
    private const uint ServiceRunning = 0x00000004;
    private const uint ServiceContinuePending = 0x00000005;

    private const int ErrorCancelled = 1223;

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Winstinct", "IndexService");

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatusEx(
        IntPtr hService,
        int infoLevel,
        out SERVICE_STATUS_PROCESS lpBuffer,
        uint cbBufSize,
        out uint pcbBytesNeeded);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(IntPtr hSCObject);

    /// <summary>Queries the Windows Service Control Manager without requiring elevation.</summary>
    public NtfsServiceProbe QueryStatus()
    {
        var binaryPath = FindServiceExecutable();
        var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            return new NtfsServiceProbe(IsInstalled: false, IsRunning: false, IsStarting: false, BinaryPath: binaryPath);
        }

        try
        {
            var svc = OpenServiceW(scm, ServiceName, ServiceQueryStatus);
            if (svc == IntPtr.Zero)
            {
                return new NtfsServiceProbe(IsInstalled: false, IsRunning: false, IsStarting: false, BinaryPath: binaryPath);
            }

            try
            {
                var size = (uint)Marshal.SizeOf<SERVICE_STATUS_PROCESS>();
                if (!QueryServiceStatusEx(svc, ScStatusProcessInfo, out var status, size, out _))
                {
                    return new NtfsServiceProbe(IsInstalled: true, IsRunning: false, IsStarting: false, BinaryPath: binaryPath);
                }

                var isRunning = status.dwCurrentState == ServiceRunning;
                var isStarting = status.dwCurrentState is ServiceStartPending or ServiceContinuePending;
                return new NtfsServiceProbe(IsInstalled: true, IsRunning: isRunning, IsStarting: isStarting, BinaryPath: binaryPath);
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    /// <summary>
    /// Locates <c>Winstinct.IndexService.exe</c> in the bundled app directory or the per-machine Program Files location.
    /// </summary>
    public static string? FindServiceExecutable()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "IndexService", ServiceExecutableName),
            Path.Combine(AppContext.BaseDirectory, ServiceExecutableName),
            Path.Combine(DefaultInstallDirectory, ServiceExecutableName),
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>
    /// Launches <c>Winstinct.IndexService.exe --install</c> with UAC elevation to install and start the
    /// full-disk native NTFS indexing service. Handles UAC cancellation cleanly.
    /// </summary>
    public async Task<ServiceOperationResult> InstallServiceAsync(CancellationToken cancellationToken = default)
    {
        var exePath = FindServiceExecutable();
        if (exePath is null)
        {
            return new ServiceOperationResult(ServiceOperationOutcome.BinaryNotFound, L.NtfsServiceBinaryNotFound);
        }

        var exeDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        var alreadyInProgramFiles = string.Equals(
            exeDir.TrimEnd('\\'),
            DefaultInstallDirectory.TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);

        var arguments = alreadyInProgramFiles
            ? "--install"
            : $"--install --source-dir \"{exeDir.TrimEnd('\\')}\"";

        var result = await RunElevatedAsync(exePath, arguments, cancellationToken).ConfigureAwait(false);
        if (result.Outcome != ServiceOperationOutcome.Succeeded)
        {
            return result;
        }

        // Wait briefly for SCM to report Running so the caller can immediately switch to NTFS search.
        for (var i = 0; i < 20; i++)
        {
            var probe = QueryStatus();
            if (probe.IsRunning)
            {
                return new ServiceOperationResult(ServiceOperationOutcome.Succeeded, L.NtfsServiceEnabledNotice, ExitCode: 0);
            }
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }

        var finalProbe = QueryStatus();
        return finalProbe.IsInstalled
            ? new ServiceOperationResult(ServiceOperationOutcome.Succeeded, L.NtfsServiceEnabledNotice, ExitCode: 0)
            : new ServiceOperationResult(ServiceOperationOutcome.Failed, L.NtfsServiceInstallFailed, ExitCode: result.ExitCode);
    }

    /// <summary>
    /// Launches <c>Winstinct.IndexService.exe --uninstall</c> with UAC elevation to stop and remove
    /// <c>WinstinctIndexService</c>. Handles UAC cancellation cleanly.
    /// </summary>
    public async Task<ServiceOperationResult> UninstallServiceAsync(CancellationToken cancellationToken = default)
    {
        var exePath = FindServiceExecutable();
        if (exePath is null)
        {
            return new ServiceOperationResult(ServiceOperationOutcome.BinaryNotFound, L.NtfsServiceBinaryNotFound);
        }

        var result = await RunElevatedAsync(exePath, "--uninstall", cancellationToken).ConfigureAwait(false);
        if (result.Outcome != ServiceOperationOutcome.Succeeded)
        {
            return result;
        }

        return new ServiceOperationResult(ServiceOperationOutcome.Succeeded, L.NtfsServiceDisabledNotice, ExitCode: 0);
    }

    private static async Task<ServiceOperationResult> RunElevatedAsync(
        string exePath,
        string arguments,
        CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo(exePath, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return new ServiceOperationResult(ServiceOperationOutcome.Failed, L.NtfsServiceInstallFailed);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(45));
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            return process.ExitCode == 0
                ? new ServiceOperationResult(ServiceOperationOutcome.Succeeded, ExitCode: 0)
                : new ServiceOperationResult(
                    ServiceOperationOutcome.Failed,
                    $"{L.NtfsServiceInstallFailed} (code {process.ExitCode})",
                    ExitCode: process.ExitCode);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return new ServiceOperationResult(ServiceOperationOutcome.CancelledByUser, L.NtfsServiceUacCancelled);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ServiceOperationResult(ServiceOperationOutcome.CancelledByUser, L.NtfsServiceUacCancelled);
        }
        catch (Exception ex)
        {
            Log.Write($"NTFS service command failed ({arguments}): {ex.Message}");
            return new ServiceOperationResult(ServiceOperationOutcome.Failed, ex.Message);
        }
    }
}
