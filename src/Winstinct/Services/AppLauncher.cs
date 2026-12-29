using System.ComponentModel;
using System.Runtime.InteropServices;
using Winstinct.Native;

namespace Winstinct.Services;

/// <summary>Every way Winstinct hands something to Windows: launch, elevate, reveal and open.</summary>
public static class AppLauncher
{
    /// <summary>Through the Start menu's own item, so packaged and desktop apps launch the same way.</summary>
    public static void Launch(AppRecord app) => Execute(app.ShellPath, verb: null);

    /// <summary>Only an executable can be elevated; the shell prompts for consent.</summary>
    public static void LaunchAsAdministrator(AppRecord app)
    {
        if (app.TargetPath is { } target) Execute(target, "runas");
    }

    public static void Open(string pathOrUri, string? arguments = null) => Execute(pathOrUri, verb: null, parameters: arguments);

    public static void OpenWith(string path) => Execute(path, "openas");

    public static void ShowProperties(string path) => Execute(path, "properties", invokeIdList: true);

    /// <summary>Opens Explorer with the item selected, as Explorer's own "Open file location" does.</summary>
    public static void Reveal(string path)
    {
        if (Win32.SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
        {
            Execute("explorer.exe", null, $"/select,\"{path}\"");
            return;
        }
        try { Win32.SHOpenFolderAndSelectItems(pidl, 0, null, 0); }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    /// <summary>
    /// Resolves an executable name against PATH (probing .exe/.cmd/.bat/.com when extensionless).
    /// Returns the trimmed input unchanged if no matching file is found.
    /// </summary>
    public static string ResolveExecutable(string executable)
    {
        var trimmed = executable.Trim().Trim('"');
        if (Path.IsPathRooted(trimmed) && File.Exists(trimmed)) return trimmed;

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return trimmed;

        string[] exts = Path.HasExtension(trimmed) ? [""] : [".exe", ".cmd", ".bat", ".com"];
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var cleanDir = dir.Trim().Trim('"');
            if (cleanDir.Length == 0) continue;
            foreach (var ext in exts)
            {
                try
                {
                    var candidate = Path.Combine(cleanDir, trimmed + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
        }
        return trimmed;
    }

    private static void Execute(string file, string? verb, string? parameters = null, bool invokeIdList = false)
    {
        Win32.AllowSetForegroundWindow(-1 /* ASFW_ANY */);
        var info = new Win32.SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<Win32.SHELLEXECUTEINFO>(),
            fMask = Win32.SEE_MASK_FLAG_NO_UI | (invokeIdList ? Win32.SEE_MASK_INVOKEIDLIST : 0),
            lpVerb = verb,
            lpFile = file,
            lpParameters = parameters,
            nShow = Win32.SW_SHOWNORMAL,
        };
        if (!Win32.ShellExecuteEx(ref info))
        {
            var error = Marshal.GetLastWin32Error();
            // ERROR_CANCELLED: the user declined the consent prompt, which is no failure to report.
            if (error != 1223) throw new Win32Exception(error);
        }
    }
}
