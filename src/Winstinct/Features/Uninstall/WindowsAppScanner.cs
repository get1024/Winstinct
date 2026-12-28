using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using Winstinct.Core.Uninstall;
using Winstinct.Launcher;
using Winstinct.Services;

namespace Winstinct.Features.Uninstall;

/// <summary>
/// Scans installed Windows applications from HKLM/HKCU Uninstall registry hives, safely collects
/// shallow leftover candidates with capped directory sizing, and feeds them to <see cref="UninstallPlanner"/>.
/// </summary>
public static class WindowsAppScanner
{
    private const string UninstallSubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const int MaxFilesPerCandidate = 5_000;
    private const int MaxChildNamesToInspect = 128;

    /// <summary>Scans 64-bit HKLM, 32-bit WOW6432Node HKLM, and HKCU Uninstall registry hives.</summary>
    public static IReadOnlyList<InstalledAppInfo> ScanInstalledApps()
    {
        var byName = new Dictionary<string, InstalledAppInfo>(StringComparer.OrdinalIgnoreCase);

        ScanHive(RegistryHive.LocalMachine, RegistryView.Registry64, @"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall", byName);
        ScanHive(RegistryHive.LocalMachine, RegistryView.Registry32, @"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", byName);
        ScanHive(RegistryHive.CurrentUser, RegistryView.Default, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall", byName);

        var list = byName.Values.ToList();
        list.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>
    /// Builds a complete <see cref="UninstallPlan"/> for <paramref name="app"/> using a fast two-pass scan:
    /// lexical matching via <see cref="UninstallPlanner"/> first, followed by capped disk size computation
    /// strictly on matched leftovers.
    /// </summary>
    public static UninstallPlan BuildUninstallPlan(InstalledAppInfo app, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        var env = UninstallEnvironment.FromCurrentSystem(
            winstinctDataDirectory: AppPaths.Root,
            winstinctInstallDirectory: AppContext.BaseDirectory);

        var candidates = CollectShallowCandidates(app, env, ct);
        var initialPlan = UninstallPlanner.BuildPlan(app, candidates, env);

        // If a shared publisher directory was matched and protected due to siblings, also inspect
        // its immediate children so the app's own subfolder inside the publisher directory is found.
        var expanded = new List<CandidatePath>(candidates.Count + 16);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            var key = UninstallProtection.NormalizePath(candidate.Path) ?? candidate.Path;
            if (seenPaths.Add(key))
            {
                expanded.Add(candidate);
            }
        }

        foreach (var leftover in initialPlan.Leftovers)
        {
            if (ct.IsCancellationRequested) break;
            if (!leftover.IsProtected || !Directory.Exists(leftover.Path)) continue;

            foreach (var sub in SafeEnumerateDirectories(leftover.Path))
            {
                if (ct.IsCancellationRequested) break;
                var norm = UninstallProtection.NormalizePath(sub) ?? sub;
                if (seenPaths.Add(norm))
                {
                    expanded.Add(new CandidatePath(sub, leftover.Kind, SizeBytes: 0, ChildNames: SafeGetImmediateChildNames(sub)));
                }
            }
        }

        var secondPass = UninstallPlanner.BuildPlan(app, expanded, env);
        var matchedKeys = new HashSet<string>(
            secondPass.Leftovers.Select(l => UninstallProtection.NormalizePath(l.Path) ?? l.Path),
            StringComparer.OrdinalIgnoreCase);

        // Measure disk sizes ONLY for candidates that matched into the uninstall plan.
        var sizedCandidates = new List<CandidatePath>(matchedKeys.Count);
        foreach (var candidate in expanded)
        {
            if (ct.IsCancellationRequested) break;
            var key = UninstallProtection.NormalizePath(candidate.Path) ?? candidate.Path;
            if (!matchedKeys.Contains(key)) continue;

            var size = ComputePathSizeSafe(candidate.Path, MaxFilesPerCandidate, ct);
            sizedCandidates.Add(candidate with { SizeBytes = size });
        }

        return UninstallPlanner.BuildPlan(app, sizedCandidates, env);
    }

    /// <summary>Matches a launcher <see cref="AppEntry"/> to its registry <see cref="InstalledAppInfo"/> or creates a fallback descriptor.</summary>
    public static InstalledAppInfo MatchAppEntry(AppEntry entry, IReadOnlyList<InstalledAppInfo> installed)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // 1. Exact DisplayName match.
        var exact = installed.FirstOrDefault(a => string.Equals(a.DisplayName, entry.Name, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        // 2. Match via executable InstallLocation containment.
        var targetPath = entry.App?.TargetPath;
        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            var targetNorm = UninstallProtection.NormalizePath(targetPath);
            if (targetNorm is not null)
            {
                var byInstall = installed.FirstOrDefault(a =>
                {
                    var loc = UninstallProtection.NormalizePath(a.InstallLocation);
                    return loc is not null
                        && loc.Length > 3
                        && targetNorm.StartsWith(loc + "\\", StringComparison.OrdinalIgnoreCase);
                });
                if (byInstall is not null) return byInstall;
            }
        }

        // 3. Best token overlap across DisplayName, AlternateTitles, and ExecutableName.
        var queryTokens = new HashSet<string>(UninstallPlanner.NormalizeTokens(entry.Name), StringComparer.OrdinalIgnoreCase);
        if (entry.App is { } appRec)
        {
            foreach (var alt in appRec.AlternateTitles)
            {
                foreach (var t in UninstallPlanner.NormalizeTokens(alt)) queryTokens.Add(t);
            }
            if (!string.IsNullOrWhiteSpace(appRec.ExecutableName))
            {
                foreach (var t in UninstallPlanner.NormalizeTokens(appRec.ExecutableName)) queryTokens.Add(t);
            }
        }

        InstalledAppInfo? best = null;
        var bestScore = 0;
        foreach (var candidate in installed)
        {
            var tokens = UninstallPlanner.NormalizeTokens(candidate.DisplayName);
            var overlap = tokens.Count(t => queryTokens.Contains(t));
            if (overlap > bestScore)
            {
                bestScore = overlap;
                best = candidate;
            }
        }

        if (best is not null && bestScore > 0) return best;

        // 4. Fallback descriptor derived from the Start menu shortcut / executable.
        var installDir = !string.IsNullOrWhiteSpace(targetPath) ? Path.GetDirectoryName(targetPath) : null;
        return new InstalledAppInfo(
            Id: "launcher:" + entry.Id,
            DisplayName: entry.Name,
            Publisher: null,
            DisplayVersion: null,
            InstallLocation: installDir,
            UninstallString: null,
            QuietUninstallString: null,
            PackageFullName: entry.App?.IsPackaged == true ? entry.App.ParsingName : null,
            RegistryKeyPath: null,
            EstimatedSizeBytes: null,
            IsMsix: entry.App?.IsPackaged == true);
    }

    /// <summary>Launches the application's registered official Windows uninstaller safely.</summary>
    public static bool LaunchOfficialUninstaller(InstalledAppInfo app, out string? error)
    {
        error = null;
        var raw = app.UninstallString?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = L.T("This application has no registered uninstaller command.", "此应用没有注册官方卸载程序。");
            return false;
        }

        try
        {
            var (fileName, arguments) = SplitCommandLine(raw);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                error = L.T("Invalid uninstaller command.", "无效的卸载命令。");
                return false;
            }

            var psi = new ProcessStartInfo(fileName)
            {
                Arguments = arguments,
                UseShellExecute = true,
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Formats a byte count into a concise human-readable size string (e.g. <c>142.6 MB</c>).</summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024.0 && unit < units.Length - 1)
        {
            value /= 1024.0;
            unit++;
        }
        return unit == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes} B")
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    private static void ScanHive(
        RegistryHive hive,
        RegistryView view,
        string displayRoot,
        Dictionary<string, InstalledAppInfo> results)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstallKey = baseKey.OpenSubKey(UninstallSubKeyPath, writable: false);
            if (uninstallKey is null) return;

            foreach (var subKeyName in uninstallKey.GetSubKeyNames())
            {
                try
                {
                    using var sub = uninstallKey.OpenSubKey(subKeyName, writable: false);
                    if (sub is null) continue;

                    if (ReadInt(sub, "SystemComponent") == 1) continue;

                    var parentKey = ReadString(sub, "ParentKeyName");
                    if (!string.IsNullOrWhiteSpace(parentKey)) continue;

                    var releaseType = ReadString(sub, "ReleaseType");
                    if (!string.IsNullOrWhiteSpace(releaseType)
                        && (releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase)
                            || releaseType.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var displayName = ReadString(sub, "DisplayName");
                    if (string.IsNullOrWhiteSpace(displayName)) continue;

                    var uninstallString = ReadString(sub, "UninstallString");
                    var quietUninstall = ReadString(sub, "QuietUninstallString");
                    var installLocation = NormalizeInstallLocation(ReadString(sub, "InstallLocation"));

                    if (string.IsNullOrWhiteSpace(uninstallString) && string.IsNullOrWhiteSpace(installLocation))
                    {
                        continue;
                    }

                    var publisher = ReadString(sub, "Publisher");
                    var version = ReadString(sub, "DisplayVersion");
                    var estimatedKb = ReadInt(sub, "EstimatedSize");
                    long? estimatedBytes = estimatedKb is > 0 ? estimatedKb.Value * 1024L : null;

                    var keyPath = $@"{displayRoot}\{subKeyName}";
                    var info = new InstalledAppInfo(
                        Id: keyPath,
                        DisplayName: displayName,
                        Publisher: publisher,
                        DisplayVersion: version,
                        InstallLocation: installLocation,
                        UninstallString: uninstallString,
                        QuietUninstallString: quietUninstall,
                        PackageFullName: null,
                        RegistryKeyPath: keyPath,
                        EstimatedSizeBytes: estimatedBytes,
                        IsMsix: false);

                    var dedupKey = $"{displayName}|{version ?? ""}";
                    if (!results.TryGetValue(dedupKey, out var existing) || ScoreCompleteness(info) > ScoreCompleteness(existing))
                    {
                        results[dedupKey] = info;
                    }
                }
                catch
                {
                    // Skip unreadable subkeys gracefully.
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"WindowsAppScanner failed reading {displayRoot}: {ex.Message}");
        }
    }

    private static List<CandidatePath> CollectShallowCandidates(
        InstalledAppInfo app,
        UninstallEnvironment env,
        CancellationToken ct)
    {
        var list = new List<CandidatePath>(128);

        if (!string.IsNullOrWhiteSpace(app.InstallLocation)
            && (Directory.Exists(app.InstallLocation) || File.Exists(app.InstallLocation)))
        {
            list.Add(new CandidatePath(
                app.InstallLocation,
                LeftoverKind.InstallDirectory,
                SizeBytes: 0,
                ChildNames: Directory.Exists(app.InstallLocation) ? SafeGetImmediateChildNames(app.InstallLocation) : null));
        }

        AddTopLevelDirectories(env.AppDataRoaming, LeftoverKind.AppDataRoaming, list, ct);
        AddTopLevelDirectories(env.AppDataLocal, LeftoverKind.AppDataLocal, list, ct);
        AddTopLevelDirectories(env.ProgramData, LeftoverKind.ProgramData, list, ct);
        AddTopLevelEntries(env.StartMenuPrograms, LeftoverKind.StartMenu, list, ct);
        AddTopLevelEntries(env.CommonStartMenuPrograms, LeftoverKind.StartMenu, list, ct);
        AddTopLevelShortcuts(env.DesktopDirectory, LeftoverKind.DesktopShortcut, list, ct);
        AddTopLevelShortcuts(env.PublicDesktopDirectory, LeftoverKind.DesktopShortcut, list, ct);

        return list;
    }

    private static void AddTopLevelDirectories(string root, LeftoverKind kind, List<CandidatePath> target, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        foreach (var dir in SafeEnumerateDirectories(root))
        {
            if (ct.IsCancellationRequested) break;
            target.Add(new CandidatePath(dir, kind, SizeBytes: 0, ChildNames: SafeGetImmediateChildNames(dir)));
        }
    }

    private static void AddTopLevelEntries(string root, LeftoverKind kind, List<CandidatePath> target, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        foreach (var dir in SafeEnumerateDirectories(root))
        {
            if (ct.IsCancellationRequested) break;
            target.Add(new CandidatePath(dir, kind, SizeBytes: 0, ChildNames: SafeGetImmediateChildNames(dir)));
        }
        foreach (var file in SafeEnumerateFiles(root))
        {
            if (ct.IsCancellationRequested) break;
            target.Add(new CandidatePath(file, kind, SizeBytes: 0));
        }
    }

    private static void AddTopLevelShortcuts(string root, LeftoverKind kind, List<CandidatePath> target, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        foreach (var file in SafeEnumerateFiles(root))
        {
            if (ct.IsCancellationRequested) break;
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            target.Add(new CandidatePath(file, kind, SizeBytes: 0));
        }
    }

    private static long ComputePathSizeSafe(string path, int maxFiles, CancellationToken ct)
    {
        try
        {
            if (File.Exists(path))
            {
                return new FileInfo(path).Length;
            }
            if (!Directory.Exists(path))
            {
                return 0;
            }

            long total = 0;
            var filesSeen = 0;
            var stack = new Stack<string>();
            stack.Push(path);

            while (stack.Count > 0 && filesSeen < maxFiles && !ct.IsCancellationRequested)
            {
                var current = stack.Pop();
                if (IsReparsePoint(current)) continue;

                try
                {
                    foreach (var file in Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly))
                    {
                        if (filesSeen >= maxFiles || ct.IsCancellationRequested) break;
                        filesSeen++;
                        try
                        {
                            total += new FileInfo(file).Length;
                        }
                        catch
                        {
                            // Skip inaccessible file.
                        }
                    }

                    foreach (var sub in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
                    {
                        if (ct.IsCancellationRequested) break;
                        if (!IsReparsePoint(sub)) stack.Push(sub);
                    }
                }
                catch
                {
                    // Skip unreadable directory.
                }
            }

            return total;
        }
        catch
        {
            return 0;
        }
    }

    private static IReadOnlyList<string>? SafeGetImmediateChildNames(string directory)
    {
        try
        {
            if (!Directory.Exists(directory) || IsReparsePoint(directory)) return null;
            var names = new List<string>();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(entry);
                if (!string.IsNullOrEmpty(name))
                {
                    names.Add(name);
                    if (names.Count >= MaxChildNamesToInspect) break;
                }
            }
            return names;
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string root)
    {
        try
        {
            return Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly).ToList();
        }
        catch
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string root)
    {
        try
        {
            return Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly).ToList();
        }
        catch
        {
            return [];
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static string? ReadString(RegistryKey key, string valueName)
    {
        var raw = key.GetValue(valueName)?.ToString()?.Trim();
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }

    private static int? ReadInt(RegistryKey key, string valueName)
    {
        var val = key.GetValue(valueName);
        return val switch
        {
            int i => i,
            long l => (int)Math.Clamp(l, int.MinValue, int.MaxValue),
            string s when int.TryParse(s, out var parsed) => parsed,
            _ => null,
        };
    }

    private static string? NormalizeInstallLocation(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim().Trim('"').TrimEnd('\\', '/');
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static int ScoreCompleteness(InstalledAppInfo info)
    {
        var score = 0;
        if (!string.IsNullOrWhiteSpace(info.UninstallString)) score += 3;
        if (!string.IsNullOrWhiteSpace(info.InstallLocation)) score += 2;
        if (!string.IsNullOrWhiteSpace(info.Publisher)) score += 1;
        if (info.EstimatedSizeBytes is > 0) score += 1;
        return score;
    }

    private static (string FileName, string Arguments) SplitCommandLine(string commandLine)
    {
        var trimmed = commandLine.Trim();
        if (trimmed.Length == 0) return ("", "");

        if (trimmed[0] == '"')
        {
            var close = trimmed.IndexOf('"', 1);
            if (close > 1)
            {
                return (trimmed[1..close].Trim(), trimmed[(close + 1)..].Trim());
            }
        }

        // Handle unquoted paths that contain spaces (e.g. C:\Program Files\App\unins000.exe /SILENT).
        var exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
        {
            var end = exeIdx + 4;
            if (end == trimmed.Length || char.IsWhiteSpace(trimmed[end]))
            {
                return (trimmed[..end].Trim(), trimmed[end..].Trim());
            }
        }

        var space = trimmed.IndexOf(' ');
        return space > 0 ? (trimmed[..space], trimmed[(space + 1)..].Trim()) : (trimmed, "");
    }
}
