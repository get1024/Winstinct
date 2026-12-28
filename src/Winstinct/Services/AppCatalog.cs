using System.Diagnostics;
using System.Runtime.InteropServices;
using Winstinct.Native;

namespace Winstinct.Services;

/// <summary>One launchable app, as the Start menu lists it.</summary>
/// <param name="ParsingName">The item's name inside shell:AppsFolder: an AUMID or a known-folder path.</param>
/// <param name="TargetPath">The executable a desktop shortcut points at; null for packaged apps.</param>
public sealed record AppRecord(
    string Name,
    string ParsingName,
    string? TargetPath,
    bool IsPackaged,
    IReadOnlyList<string> AlternateTitles,
    IReadOnlyList<string> Keywords)
{
    public string Id => "app:" + ParsingName.ToLowerInvariant();
    public string ShellPath => @"shell:AppsFolder\" + ParsingName;
    public bool IsExecutable => TargetPath?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true;
    public string? ExecutableName => IsExecutable ? Path.GetFileNameWithoutExtension(TargetPath) : null;
}

/// <summary>
/// Enumerates shell:AppsFolder, the list the Start menu itself draws: desktop shortcuts and packaged
/// apps alike. Runs on its own STA thread because the shell's enumerators are apartment-bound.
/// </summary>
public static class AppCatalog
{
    /// <summary>
    /// English names for stock Windows packaged apps, so a non-English display language still finds
    /// Notepad (<c>记事本</c>), Terminal (<c>终端</c>), Settings (<c>设置</c>) and Calculator (<c>计算器</c>)
    /// by their English names regardless of system locale.
    /// </summary>
    private static readonly (string Prefix, string[] Names)[] PackagedAliases =
    [
        ("windows.immersivecontrolpanel", ["Settings", "System Settings", "Control"]),
        ("Microsoft.WindowsNotepad", ["Notepad"]),
        ("Microsoft.WindowsTerminal", ["Windows Terminal", "Terminal", "wt"]),
        ("Microsoft.WindowsCalculator", ["Calculator", "calc"]),
        ("Microsoft.Paint", ["Paint", "mspaint"]),
        ("Microsoft.ScreenSketch", ["Snipping Tool", "Screenshot"]),
        ("Microsoft.WindowsStore", ["Microsoft Store", "Store"]),
        ("Microsoft.Windows.Photos", ["Photos"]),
        ("Microsoft.WindowsCamera", ["Camera"]),
        ("Microsoft.WindowsAlarms", ["Clock", "Alarms"]),
        ("Microsoft.WindowsSoundRecorder", ["Sound Recorder", "Voice Recorder"]),
        ("Microsoft.Windows.Explorer", ["File Explorer", "Explorer"]),
        ("Microsoft.SecHealthUI", ["Windows Security", "Defender"]),
    ];

    public static Task<IReadOnlyList<AppRecord>> ScanAsync()
    {
        var completion = new TaskCompletionSource<IReadOnlyList<AppRecord>>();
        var thread = new Thread(() =>
        {
            try { completion.SetResult(Scan()); }
            catch (Exception e) { completion.SetException(e); }
        })
        { IsBackground = true, Name = "Winstinct app scan" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static List<AppRecord> Scan()
    {
        var stopwatch = Stopwatch.StartNew();
        object? folderObject = null;
        object? enumObject = null;
        try
        {
            var iidItem = Shell.IID_IShellItem;
            Shell.SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref iidItem, out folderObject);
            var folder = (Shell.IShellItem)folderObject;
            var bhid = Shell.BHID_EnumItems;
            var iidEnum = Shell.IID_IEnumShellItems;
            folder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out enumObject);
            var items = (Shell.IEnumShellItems)enumObject;

            var records = new List<AppRecord>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (items.Next(1, out var child, out var fetched) == 0 && fetched == 1)
            {
                try
                {
                    var name = Shell.DisplayName(child, Shell.SIGDN.NORMALDISPLAY);
                    var parsing = Shell.DisplayName(child, Shell.SIGDN.PARENTRELATIVEPARSING);
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(parsing)) continue;
                    string? target = null;
                    var packaged = false;
                    if (child is Shell.IShellItem2 item2)
                    {
                        target = Shell.StringProperty(item2, Shell.PKEY_Link_TargetParsingPath);
                        packaged = Shell.StringProperty(item2, Shell.PKEY_AppUserModel_PackageFullName) is { Length: > 0 };
                    }
                    target ??= LooksLikePath(parsing) ? parsing : null;
                    if (IsNoise(name, target, packaged)) continue;
                    if (!seen.Add(name + "|" + (target ?? parsing))) continue;

                    var (alternates, keywords) = NamesFor(parsing, target, packaged);
                    records.Add(new AppRecord(name.Trim(), parsing, target, packaged, alternates, keywords));
                }
                finally
                {
                    if (child is not null) Marshal.ReleaseComObject(child);
                }
            }
            Debug.WriteLine($"[AppCatalog] {records.Count} apps in {stopwatch.ElapsedMilliseconds} ms");
            return records;
        }
        finally
        {
            if (enumObject is not null) Marshal.ReleaseComObject(enumObject);
            if (folderObject is not null) Marshal.ReleaseComObject(folderObject);
        }
    }

    private static (IReadOnlyList<string> Alternates, IReadOnlyList<string> Keywords) NamesFor(
        string parsing, string? target, bool packaged)
    {
        var alternates = new List<string>();
        var keywords = new List<string>();

        if (packaged || target is null)
        {
            foreach (var (prefix, names) in PackagedAliases)
            {
                if (parsing.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    alternates.AddRange(names);
                    break;
                }
            }
            // Package family stem before `_publisherId!App`, e.g. `SpotifyAB.SpotifyMusic` -> `SpotifyMusic`.
            var bang = parsing.IndexOf('_');
            if (bang > 0)
            {
                var family = parsing[..bang];
                var dot = family.LastIndexOf('.');
                var stem = dot >= 0 ? family[(dot + 1)..] : family;
                if (stem.Length >= 3) keywords.Add(stem);
            }
        }

        if (target is not null && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var exe = Path.GetFileNameWithoutExtension(target);
            if (!string.IsNullOrWhiteSpace(exe))
            {
                // A clean executable name (`WeChat`, `chrome`, `pwsh`, `cmd`) ranks as an alternate title.
                if (exe.Length >= 2 && !exe.Equals("app", StringComparison.OrdinalIgnoreCase)
                    && !exe.Equals("launcher", StringComparison.OrdinalIgnoreCase))
                {
                    alternates.Add(exe);
                }
                else
                {
                    keywords.Add(exe);
                }
            }
        }

        return (alternates, keywords);
    }

    private static bool LooksLikePath(string value) => value.Length > 2 && value[1] == ':' && value[2] == '\\';

    /// <summary>Start menu folders carry uninstallers, readmes, web links and sample folders next to apps.</summary>
    private static bool IsNoise(string name, string? target, bool packaged)
    {
        if (target is not null)
        {
            var extension = Path.GetExtension(target).ToLowerInvariant();
            if (extension is ".url" or ".txt" or ".chm" or ".pdf" or ".html" or ".htm" or ".ini" or ".log" or ".md" or ".doc" or ".docx")
            {
                return true;
            }
            if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return true;
            if (!packaged && extension.Length == 0 && Directory.Exists(target)) return true;
            var file = Path.GetFileName(target);
            if (file.StartsWith("unins", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) || name.Contains("卸载");
    }
}
