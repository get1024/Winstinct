using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Winstinct.IndexService.Native;

/// <summary>
/// Win32 P/Invoke helpers for creating DACL-hardened local-only Named Pipes, impersonating connected
/// pipe clients to inspect their verified token SID, and querying <c>ProfileList</c> in HKLM.
/// </summary>
internal static unsafe class Win32PipeSecurity
{
    private const uint SDDL_REVISION_1 = 1;

    private const uint PIPE_ACCESS_DUPLEX = 0x00000003;
    private const uint FILE_FLAG_FIRST_PIPE_INSTANCE = 0x00080000;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;

    private const uint PIPE_TYPE_BYTE = 0x00000000;
    private const uint PIPE_READMODE_BYTE = 0x00000000;
    private const uint PIPE_WAIT = 0x00000000;
    private const uint PIPE_REJECT_REMOTE_CLIENTS = 0x00000008;
    private const uint PIPE_UNLIMITED_INSTANCES = 255;

    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenUser = 1;

    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private static readonly IntPtr HKEY_LOCAL_MACHINE = unchecked((IntPtr)0x80000002);
    private const uint RRF_RT_REG_SZ = 0x00000002;
    private const uint RRF_RT_REG_EXPAND_SZ = 0x00000004;

    private const string LocalSystemSid = "S-1-5-18";

    /// <summary>
    /// FILE_GENERIC_READ | FILE_WRITE_DATA | FILE_WRITE_EA | FILE_WRITE_ATTRIBUTES | SYNCHRONIZE,
    /// intentionally omitting FILE_CREATE_PIPE_INSTANCE (0x00000004) so non-admin authenticated users
    /// can connect as clients without being able to squat additional server pipe instances.
    /// </summary>
    public const string AuthenticatedUserPipeAccessMask = "0x0012019B";

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public uint nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SID_AND_ATTRIBUTES
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    /// <summary>
    /// Builds the SDDL DACL for the named pipe: LocalSystem (Full), Administrators (Full),
    /// Authenticated Users (Read/Write without CreatePipeInstance), plus current process owner SID
    /// when running unprivileged (e.g., console debugging or unit tests).
    /// </summary>
    public static string BuildPipeSddl(string? currentProcessUserSid)
    {
        var ownerClause = !string.IsNullOrWhiteSpace(currentProcessUserSid)
                          && !currentProcessUserSid.Equals(LocalSystemSid, StringComparison.OrdinalIgnoreCase)
            ? $"(A;;GA;;;{currentProcessUserSid})"
            : string.Empty;

        return $"D:(A;;GA;;;SY)(A;;GA;;;BA){ownerClause}(A;;{AuthenticatedUserPipeAccessMask};;;AU)";
    }

    /// <summary>Creates an async, local-only (<c>PIPE_REJECT_REMOTE_CLIENTS</c>), DACL-hardened <see cref="NamedPipeServerStream"/>.</summary>
    public static NamedPipeServerStream CreateSecuredServerPipe(
        string pipeName,
        bool isFirstInstance,
        int inBufferSize = 65_536,
        int outBufferSize = 65_536)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

        var fullPipeName = pipeName.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase)
            ? pipeName
            : @"\\.\pipe\" + pipeName;

        var currentSid = TryGetCurrentProcessUserSid();
        var sddl = BuildPipeSddl(currentSid);

        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
                sddl,
                SDDL_REVISION_1,
                out var securityDescriptor,
                out _))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to build named pipe security descriptor.");
        }

        try
        {
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = (uint)sizeof(SECURITY_ATTRIBUTES),
                lpSecurityDescriptor = securityDescriptor,
                bInheritHandle = 0,
            };

            var openMode = PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED;
            if (isFirstInstance) openMode |= FILE_FLAG_FIRST_PIPE_INSTANCE;

            const uint pipeMode = PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS;

            var handle = CreateNamedPipeW(
                fullPipeName,
                openMode,
                pipeMode,
                PIPE_UNLIMITED_INSTANCES,
                (uint)outBufferSize,
                (uint)inBufferSize,
                0,
                &sa);

            if (handle.IsInvalid)
            {
                var err = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(err, $"CreateNamedPipeW failed for '{fullPipeName}' (Win32={err}).");
            }

            try
            {
                return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        finally
        {
            LocalFree(securityDescriptor);
        }
    }

    /// <summary>
    /// Impersonates the connected named pipe client synchronously, extracts its verified Windows user SID,
    /// and immediately reverts to self. Must be called after at least one byte has been read from the pipe.
    /// </summary>
    public static bool TryGetConnectedClientSid(SafePipeHandle pipeHandle, out string? sid)
    {
        sid = null;
        if (pipeHandle.IsInvalid || pipeHandle.IsClosed) return false;

        if (!ImpersonateNamedPipeClient(pipeHandle))
        {
            return false;
        }

        try
        {
            if (!OpenThreadToken(GetCurrentThread(), TOKEN_QUERY, openAsSelf: true, out var tokenHandle))
            {
                return false;
            }

            try
            {
                return TryReadTokenUserSid(tokenHandle, out sid);
            }
            finally
            {
                CloseHandle(tokenHandle);
            }
        }
        finally
        {
            if (!RevertToSelf())
            {
                Environment.FailFast("RevertToSelf failed after named pipe client impersonation.");
            }
        }
    }

    /// <summary>Returns the current process token's user SID string, or null on failure.</summary>
    public static string? TryGetCurrentProcessUserSid()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out var tokenHandle))
        {
            return null;
        }

        try
        {
            return TryReadTokenUserSid(tokenHandle, out var sid) ? sid : null;
        }
        finally
        {
            CloseHandle(tokenHandle);
        }
    }

    /// <summary>
    /// Resolves a user SID's canonical <c>ProfileImagePath</c> directly from
    /// <c>HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\&lt;SID&gt;</c>.
    /// </summary>
    public static bool TryResolveProfileImagePath(string sid, out string? profilePath)
    {
        profilePath = null;
        if (string.IsNullOrWhiteSpace(sid)) return false;

        var subKey = $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}";
        uint byteCount = 0;
        var status = RegGetValueW(
            HKEY_LOCAL_MACHINE,
            subKey,
            "ProfileImagePath",
            RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ,
            out _,
            null,
            ref byteCount);

        if (status != 0 || byteCount <= 2)
        {
            return false;
        }

        var charCount = (int)(byteCount / sizeof(char));
        var buffer = new char[charCount];
        fixed (char* ptr = buffer)
        {
            status = RegGetValueW(
                HKEY_LOCAL_MACHINE,
                subKey,
                "ProfileImagePath",
                RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ,
                out _,
                ptr,
                ref byteCount);
        }

        if (status != 0) return false;

        var nul = Array.IndexOf(buffer, '\0');
        var raw = (nul >= 0 ? new string(buffer, 0, nul) : new string(buffer)).Trim();
        if (raw.Length == 0) return false;

        var expanded = Environment.ExpandEnvironmentVariables(raw).Trim().TrimEnd('\\', '/');
        if (expanded.Length == 0) return false;

        profilePath = expanded;
        return true;
    }

    /// <summary>Checks quickly whether a named pipe server is currently listening.</summary>
    public static bool IsPipeAvailable(string pipeName, uint timeoutMs = 150)
    {
        var fullPipeName = pipeName.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase)
            ? pipeName
            : @"\\.\pipe\" + pipeName;
        return WaitNamedPipeW(fullPipeName, timeoutMs);
    }

    private static bool TryReadTokenUserSid(IntPtr tokenHandle, out string? sid)
    {
        sid = null;
        _ = GetTokenInformation(tokenHandle, TokenUser, null, 0, out var needed);
        var err = Marshal.GetLastWin32Error();
        if (err != ERROR_INSUFFICIENT_BUFFER || needed == 0 || needed > 65_536)
        {
            return false;
        }

        var buffer = new byte[needed];
        fixed (byte* ptr = buffer)
        {
            if (!GetTokenInformation(tokenHandle, TokenUser, ptr, needed, out _))
            {
                return false;
            }

            var user = *(SID_AND_ATTRIBUTES*)ptr;
            if (user.Sid == IntPtr.Zero) return false;

            if (!ConvertSidToStringSidW(user.Sid, out var stringSidPtr) || stringSidPtr == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                sid = Marshal.PtrToStringUni(stringSidPtr);
                return !string.IsNullOrEmpty(sid);
            }
            finally
            {
                LocalFree(stringSidPtr);
            }
        }
    }

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipeW(
        string lpName,
        uint dwOpenMode,
        uint dwPipeMode,
        uint nMaxInstances,
        uint nOutBufferSize,
        uint nInBufferSize,
        uint nDefaultTimeOut,
        SECURITY_ATTRIBUTES* lpSecurityAttributes);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipeW(string lpNamedPipeName, uint nTimeOut);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImpersonateNamedPipeClient(SafePipeHandle hNamedPipe);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RevertToSelf();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenThreadToken(
        IntPtr threadHandle,
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool openAsSelf,
        out IntPtr tokenHandle);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(
        IntPtr processHandle,
        uint desiredAccess,
        out IntPtr tokenHandle);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        void* tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr stringSid);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegGetValueW(
        IntPtr hkey,
        string? lpSubKey,
        string? lpValue,
        uint dwFlags,
        out uint pdwType,
        void* pvData,
        ref uint pcbData);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
