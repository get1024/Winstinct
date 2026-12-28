using System.Text;

namespace Spotright.Core.Uninstall;

/// <summary>
/// Strict path protection engine that prevents uninstall cleanup from ever targeting
/// Windows system roots, user profile containers, or Spotright's own data and installation directories.
/// </summary>
public static class UninstallProtection
{
    private static readonly string[] ProtectedUserSubfolders =
    [
        "Documents",
        "Downloads",
        "Pictures",
        "Videos",
        "Music",
        "Favorites",
        "Contacts",
        "Saved Games",
        "OneDrive",
        "Links",
        "Searches",
    ];

    /// <summary>
    /// Evaluates whether <paramref name="candidatePath"/> is protected against deletion.
    /// Handles trailing slashes, mixed case, forward slashes, <c>\\?\</c> prefixes, and <c>..</c> traversal segments.
    /// </summary>
    public static ProtectionResult Evaluate(string? candidatePath, UninstallEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);

        var normalized = NormalizePath(candidatePath);
        if (normalized is null)
        {
            return ProtectionResult.Protected("Path is empty, relative, or malformed.");
        }

        if (IsDriveOrShareRoot(normalized))
        {
            return ProtectionResult.Protected("Drive or network share root cannot be deleted.");
        }

        // 1. Windows directory and everything inside it (including System32 / SysWOW64 / WinSxS).
        var windowsDir = NormalizePath(env.WindowsDirectory);
        if (windowsDir is not null)
        {
            if (IsSameOrDescendant(normalized, windowsDir))
            {
                return ProtectionResult.Protected("Windows system directory is protected.");
            }
            if (IsSameOrDescendant(windowsDir, normalized))
            {
                return ProtectionResult.Protected("Directory contains the Windows system folder.");
            }
        }

        // Defense-in-depth for System32 under any system drive root.
        var systemDrive = NormalizePath(env.SystemDriveRoot);
        if (systemDrive is not null)
        {
            var fallbackWindows = CombineNormalized(systemDrive, "Windows");
            if (IsSameOrDescendant(normalized, fallbackWindows))
            {
                return ProtectionResult.Protected("Windows system directory is protected.");
            }
        }

        // 2. Spotright's own data and installation directories (exact, descendants, and ancestors).
        foreach (var (spotrightPath, label) in EnumerateSpotrightProtectedTrees(env))
        {
            if (IsSameOrDescendant(normalized, spotrightPath) || IsSameOrDescendant(spotrightPath, normalized))
            {
                return ProtectionResult.Protected($"{label} is protected.");
            }
        }

        // 3. Explicit caller-supplied additional protected subtrees.
        foreach (var extra in env.AdditionalProtectedPaths)
        {
            var extraNorm = NormalizePath(extra);
            if (extraNorm is null) continue;
            if (IsSameOrDescendant(normalized, extraNorm) || IsSameOrDescendant(extraNorm, normalized))
            {
                return ProtectionResult.Protected("Path is explicitly protected.");
            }
        }

        // 4. Critical container roots: the container itself and any ancestor are protected,
        // while specific application subdirectories inside them may be cleaned up.
        foreach (var (container, label) in EnumerateProtectedContainers(env))
        {
            if (IsSameOrDescendant(container, normalized))
            {
                return ProtectionResult.Protected($"{label} root directory is protected.");
            }
        }

        return ProtectionResult.Allowed;
    }

    /// <summary>
    /// Lexically canonicalizes a Windows path (resolving <c>.</c>, <c>..</c>, slashes, <c>\\?\</c> prefixes,
    /// and trailing Win32 dots/spaces on segments) without touching the filesystem.
    /// Returns <see langword="null"/> for empty, relative, or malformed paths.
    /// </summary>
    public static string? NormalizePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return null;

        var path = rawPath.Trim();
        if (path.Contains('\0')) return null;

        // Strip extended-length / device prefixes before checking for invalid wildcard characters.
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            path = @"\\" + path[8..];
        }
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            path = path[4..];
        }

        if (path.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0) return null;

        path = path.Replace('/', '\\');

        // Drive-rooted path: C:\... or C:
        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            // Drive-relative paths like "C:Windows" (missing slash after colon) are unsafe/ambiguous.
            if (path.Length > 2 && path[2] != '\\') return null;

            var drivePrefix = $"{char.ToUpperInvariant(path[0])}:";
            var remainder = path.Length > 2 ? path[3..] : string.Empty;
            var resolved = ResolveSegments(remainder);
            return resolved.Count == 0
                ? drivePrefix + @"\"
                : drivePrefix + @"\" + string.Join('\\', resolved);
        }

        // UNC path: \\server\share\...
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var trimmedUnc = path.TrimStart('\\');
            var parts = trimmedUnc.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return parts.Length == 1 ? @"\\" + parts[0] : null;
            }

            var shareRoot = $@"\\{parts[0]}\{parts[1]}";
            var remainder = parts.Length > 2 ? string.Join('\\', parts.Skip(2)) : string.Empty;
            var resolved = ResolveSegments(remainder);
            return resolved.Count == 0
                ? shareRoot
                : shareRoot + @"\" + string.Join('\\', resolved);
        }

        // Reject relative paths.
        return null;
    }

    internal static bool IsSameOrDescendant(string candidate, string ancestor)
    {
        if (candidate.Equals(ancestor, StringComparison.OrdinalIgnoreCase)) return true;

        if (ancestor.EndsWith('\\'))
        {
            return candidate.StartsWith(ancestor, StringComparison.OrdinalIgnoreCase);
        }

        return candidate.Length > ancestor.Length
            && candidate[ancestor.Length] == '\\'
            && candidate.StartsWith(ancestor, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsDirectChild(string candidate, string parent)
    {
        var candidateParent = GetParentNormalized(candidate);
        return candidateParent is not null
            && candidateParent.Equals(parent, StringComparison.OrdinalIgnoreCase);
    }

    internal static string? GetParentNormalized(string normalizedPath)
    {
        if (IsDriveOrShareRoot(normalizedPath)) return null;
        var lastSlash = normalizedPath.LastIndexOf('\\');
        if (lastSlash < 0) return null;
        if (lastSlash == 2 && normalizedPath[1] == ':')
        {
            return normalizedPath[..3];
        }
        return normalizedPath[..lastSlash];
    }

    internal static string GetLeafName(string normalizedPath)
    {
        if (IsDriveOrShareRoot(normalizedPath)) return string.Empty;
        var lastSlash = normalizedPath.LastIndexOf('\\');
        return lastSlash >= 0 ? normalizedPath[(lastSlash + 1)..] : normalizedPath;
    }

    private static bool IsDriveOrShareRoot(string normalized)
    {
        if (normalized.Length == 3 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':' && normalized[2] == '\\')
        {
            return true;
        }

        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = normalized[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length <= 2;
        }

        return false;
    }

    private static List<string> ResolveSegments(string remainder)
    {
        var stack = new List<string>();
        if (string.IsNullOrEmpty(remainder)) return stack;

        foreach (var raw in remainder.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw == ".") continue;
            if (raw == "..")
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                continue;
            }

            // Win32 strips trailing spaces and dots on path segments (e.g. "Windows." -> "Windows").
            var cleaned = raw.TrimEnd(' ', '.');
            if (cleaned.Length == 0) continue;
            stack.Add(cleaned);
        }

        return stack;
    }

    private static string CombineNormalized(string root, string segment) =>
        root.EndsWith('\\') ? root + segment : root + @"\" + segment;

    private static IEnumerable<(string Path, string Label)> EnumerateSpotrightProtectedTrees(UninstallEnvironment env)
    {
        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (NormalizePath(env.SpotrightDataDirectory) is { } dataDir && yielded.Add(dataDir))
        {
            yield return (dataDir, "Spotright data directory");
        }

        if (NormalizePath(env.SpotrightInstallDirectory) is { } installDir && yielded.Add(installDir))
        {
            yield return (installDir, "Spotright installation directory");
        }

        // Defense-in-depth: protect standard Spotright folders even if explicit paths were not populated.
        string?[] defaultRoots =
        [
            env.AppDataLocal,
            env.AppDataRoaming,
            env.ProgramData,
            env.ProgramFiles,
            env.ProgramFilesX86,
        ];

        foreach (var root in defaultRoots)
        {
            var normRoot = NormalizePath(root);
            if (normRoot is null) continue;
            var candidate = CombineNormalized(normRoot, "Spotright");
            if (yielded.Add(candidate))
            {
                yield return (candidate, "Spotright directory");
            }
        }
    }

    private static IEnumerable<(string Path, string Label)> EnumerateProtectedContainers(UninstallEnvironment env)
    {
        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? raw, string label, List<(string, string)> target)
        {
            var norm = NormalizePath(raw);
            if (norm is not null && yielded.Add(norm))
            {
                target.Add((norm, label));
            }
        }

        var list = new List<(string, string)>();

        Add(env.SystemDriveRoot, "System drive", list);
        Add(env.ProgramFiles, "Program Files", list);
        Add(env.ProgramFilesX86, "Program Files (x86)", list);
        Add(env.ProgramData, "ProgramData", list);
        Add(env.UsersDirectory, "Users", list);
        Add(env.UserProfile, "User profile", list);
        Add(env.AppDataRoaming, "AppData\\Roaming", list);
        Add(env.AppDataLocal, "AppData\\Local", list);
        Add(env.StartMenuPrograms, "Start Menu\\Programs", list);
        Add(env.CommonStartMenuPrograms, "Common Start Menu\\Programs", list);
        Add(env.DesktopDirectory, "Desktop", list);
        Add(env.PublicDesktopDirectory, "Public Desktop", list);
        Add(env.TempDirectory, "Temp", list);

        if (NormalizePath(env.UserProfile) is { } profile)
        {
            Add(CombineNormalized(profile, "AppData"), "AppData", list);
            Add(CombineNormalized(CombineNormalized(profile, "AppData"), "LocalLow"), "AppData\\LocalLow", list);

            foreach (var folder in ProtectedUserSubfolders)
            {
                Add(CombineNormalized(profile, folder), $"User {folder}", list);
            }
        }

        if (NormalizePath(env.UsersDirectory) is { } usersDir)
        {
            Add(CombineNormalized(usersDir, "Public"), "Public profile", list);
            Add(CombineNormalized(usersDir, "Default"), "Default profile", list);
        }

        if (NormalizePath(env.AppDataRoaming) is { } roaming)
        {
            if (GetParentNormalized(roaming) is { } appDataParent)
            {
                Add(appDataParent, "AppData", list);
            }
            Add(CombineNormalized(roaming, "Microsoft"), "AppData\\Roaming\\Microsoft", list);
            Add(CombineNormalized(CombineNormalized(roaming, "Microsoft"), "Windows"), "AppData\\Roaming\\Microsoft\\Windows", list);
        }

        if (NormalizePath(env.AppDataLocal) is { } local)
        {
            if (GetParentNormalized(local) is { } appDataParent)
            {
                Add(appDataParent, "AppData", list);
            }
            Add(CombineNormalized(local, "Microsoft"), "AppData\\Local\\Microsoft", list);
            Add(CombineNormalized(CombineNormalized(local, "Microsoft"), "Windows"), "AppData\\Local\\Microsoft\\Windows", list);
            Add(CombineNormalized(local, "Packages"), "AppData\\Local\\Packages", list);
        }

        if (NormalizePath(env.ProgramData) is { } programData)
        {
            Add(CombineNormalized(programData, "Microsoft"), "ProgramData\\Microsoft", list);
            Add(CombineNormalized(CombineNormalized(programData, "Microsoft"), "Windows"), "ProgramData\\Microsoft\\Windows", list);
        }

        if (NormalizePath(env.ProgramFiles) is { } pf)
        {
            Add(CombineNormalized(pf, "Common Files"), "Program Files\\Common Files", list);
            Add(CombineNormalized(pf, "WindowsApps"), "Program Files\\WindowsApps", list);
            Add(CombineNormalized(pf, "Windows Defender"), "Program Files\\Windows Defender", list);
            Add(CombineNormalized(pf, "Windows NT"), "Program Files\\Windows NT", list);
            Add(CombineNormalized(pf, "WindowsPowerShell"), "Program Files\\WindowsPowerShell", list);
        }

        if (NormalizePath(env.ProgramFilesX86) is { } pf86)
        {
            Add(CombineNormalized(pf86, "Common Files"), "Program Files (x86)\\Common Files", list);
        }

        if (NormalizePath(env.StartMenuPrograms) is { } startMenu && GetParentNormalized(startMenu) is { } startMenuRoot)
        {
            Add(startMenuRoot, "Start Menu", list);
        }

        if (NormalizePath(env.CommonStartMenuPrograms) is { } commonStartMenu && GetParentNormalized(commonStartMenu) is { } commonRoot)
        {
            Add(commonRoot, "Common Start Menu", list);
        }

        return list;
    }
}

/// <summary>
/// Pure leftover candidate matcher, token normalizer, and sibling-guarded uninstall planner.
/// </summary>
public static class UninstallPlanner
{
    private const int MinTokenLength = 3;

    private static readonly HashSet<string> NoiseTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        // Corporate / legal entity suffixes
        "inc", "incorporated", "llc", "llp", "corp", "corporation", "ltd", "limited",
        "company", "gmbh", "plc", "pty", "sarl", "foundation", "organization", "org",
        "group", "holdings", "international", "global",
        // Generic software / OS / architecture noise
        "software", "microsoft", "windows", "technologies", "technology", "systems",
        "solutions", "application", "applications", "apps", "app", "program", "programs",
        "desktop", "client", "edition", "version", "ver", "setup", "installer", "updater",
        "update", "win32", "win64", "x64", "x86", "arm64", "64bit", "32bit", "bit",
        "the", "for", "and", "with", "free", "pro", "professional", "community",
        "enterprise", "standard", "home", "personal", "ultimate", "runtime", "redistributable",
    };

    private enum CandidateMatchKind
    {
        None,
        ExactInstallLocation,
        DirectApp,
        PublisherDirectory,
    }

    /// <summary>
    /// Normalizes an application or publisher name into lowercase meaningful tokens,
    /// stripping corporate/OS noise (<c>Inc</c>, <c>LLC</c>, <c>Corp</c>, <c>Ltd</c>, <c>Software</c>,
    /// <c>Microsoft</c>, <c>Windows</c>), pure numbers/versions, and short tokens (&lt; 3 chars).
    /// </summary>
    public static IReadOnlyList<string> NormalizeTokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        var tokens = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in SplitIdentifierWords(text))
        {
            var lower = part.ToLowerInvariant();
            if (lower.Length < MinTokenLength) continue;
            if (IsVersionOrNumericToken(lower)) continue;
            if (NoiseTokens.Contains(lower)) continue;
            if (seen.Add(lower))
            {
                tokens.Add(lower);
            }
        }

        return tokens;
    }

    /// <summary>
    /// Builds a pure <see cref="UninstallPlan"/> for <paramref name="app"/> from <paramref name="observedPaths"/>,
    /// applying strict system-root protection and shared publisher sibling guards.
    /// </summary>
    public static UninstallPlan BuildPlan(
        InstalledAppInfo app,
        IReadOnlyList<CandidatePath> observedPaths,
        UninstallEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(observedPaths);
        ArgumentNullException.ThrowIfNull(env);

        var matcher = AppMatcher.Create(app, env);

        // Pre-index observed immediate children by parent directory so the sibling guard works
        // whether callers populate CandidatePath.ChildNames or supply flat observed paths.
        var observedChildrenByParent = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in observedPaths)
        {
            var norm = UninstallProtection.NormalizePath(candidate.Path);
            if (norm is null) continue;

            var parent = UninstallProtection.GetParentNormalized(norm);
            var leaf = UninstallProtection.GetLeafName(norm);
            if (parent is not null && leaf.Length > 0)
            {
                if (!observedChildrenByParent.TryGetValue(parent, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    observedChildrenByParent[parent] = set;
                }
                set.Add(leaf);
            }
        }

        var matchedByPath = new Dictionary<string, UninstallLeftover>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in observedPaths)
        {
            var normalizedPath = UninstallProtection.NormalizePath(candidate.Path);
            var matchKind = matcher.Match(candidate, normalizedPath);
            if (matchKind == CandidateMatchKind.None) continue;

            var size = Math.Max(0L, candidate.SizeBytes);
            var canonicalKey = normalizedPath ?? candidate.Path.Trim();

            var protection = UninstallProtection.Evaluate(candidate.Path, env);
            if (protection.IsProtected)
            {
                UpsertLeftover(
                    matchedByPath,
                    canonicalKey,
                    new UninstallLeftover(
                        Path: canonicalKey,
                        Kind: candidate.Kind,
                        SizeBytes: size,
                        IsProtected: true,
                        ProtectionReason: protection.Reason,
                        SelectedByDefault: false));
                continue;
            }

            if (matchKind == CandidateMatchKind.PublisherDirectory && normalizedPath is not null)
            {
                var siblings = FindUnrelatedSiblings(candidate, normalizedPath, observedChildrenByParent, matcher);
                if (siblings.Count > 0)
                {
                    var sample = string.Join(", ", siblings.Take(3));
                    var suffix = siblings.Count > 3 ? ", ..." : string.Empty;
                    UpsertLeftover(
                        matchedByPath,
                        canonicalKey,
                        new UninstallLeftover(
                            Path: canonicalKey,
                            Kind: candidate.Kind,
                            SizeBytes: size,
                            IsProtected: true,
                            ProtectionReason: $"Shared publisher directory contains sibling applications ({sample}{suffix}).",
                            SelectedByDefault: false));
                    continue;
                }
            }

            UpsertLeftover(
                matchedByPath,
                canonicalKey,
                new UninstallLeftover(
                    Path: canonicalKey,
                    Kind: candidate.Kind,
                    SizeBytes: size,
                    IsProtected: false,
                    ProtectionReason: null,
                    SelectedByDefault: true));
        }

        var leftovers = matchedByPath.Values.ToList();
        leftovers.Sort(CompareLeftovers);

        var totalReclaimable = CalculateReclaimableBytes(leftovers);
        return new UninstallPlan(app, leftovers, totalReclaimable);
    }

    private static List<string> FindUnrelatedSiblings(
        CandidatePath candidate,
        string normalizedPath,
        Dictionary<string, HashSet<string>> observedChildrenByParent,
        AppMatcher matcher)
    {
        var allChildren = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (candidate.ChildNames is not null)
        {
            foreach (var child in candidate.ChildNames)
            {
                var trimmed = child?.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    allChildren.Add(trimmed);
                }
            }
        }

        if (observedChildrenByParent.TryGetValue(normalizedPath, out var observedChildren))
        {
            foreach (var child in observedChildren)
            {
                allChildren.Add(child);
            }
        }

        var unrelated = new List<string>();
        foreach (var child in allChildren.OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
        {
            if (!matcher.ChildBelongsToTargetApp(child))
            {
                unrelated.Add(child);
            }
        }

        return unrelated;
    }

    private static void UpsertLeftover(
        Dictionary<string, UninstallLeftover> map,
        string key,
        UninstallLeftover incoming)
    {
        if (!map.TryGetValue(key, out var existing))
        {
            map[key] = incoming;
            return;
        }

        // Protection always wins when duplicate candidate entries refer to the same canonical path.
        if (existing.IsProtected && !incoming.IsProtected)
        {
            return;
        }

        if (!existing.IsProtected && incoming.IsProtected)
        {
            map[key] = incoming;
            return;
        }

        map[key] = existing with
        {
            SizeBytes = Math.Max(existing.SizeBytes, incoming.SizeBytes),
        };
    }

    private static long CalculateReclaimableBytes(IReadOnlyList<UninstallLeftover> leftovers)
    {
        var selected = leftovers
            .Where(l => !l.IsProtected && l.SelectedByDefault)
            .ToList();

        long total = 0;
        for (var i = 0; i < selected.Count; i++)
        {
            var current = selected[i];
            var coveredBySelectedAncestor = false;

            for (var j = 0; j < selected.Count; j++)
            {
                if (i == j) continue;
                var other = selected[j];
                if (!current.Path.Equals(other.Path, StringComparison.OrdinalIgnoreCase)
                    && UninstallProtection.IsSameOrDescendant(current.Path, other.Path))
                {
                    coveredBySelectedAncestor = true;
                    break;
                }
            }

            if (!coveredBySelectedAncestor)
            {
                total += Math.Max(0L, current.SizeBytes);
            }
        }

        return total;
    }

    private static int CompareLeftovers(UninstallLeftover left, UninstallLeftover right)
    {
        if (left.IsProtected != right.IsProtected) return left.IsProtected ? 1 : -1;
        var kindCmp = left.Kind.CompareTo(right.Kind);
        if (kindCmp != 0) return kindCmp;
        return string.Compare(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> SplitIdentifierWords(string text)
    {
        var sb = new StringBuilder();
        char prev = '\0';

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!char.IsLetterOrDigit(c))
            {
                if (sb.Length > 0)
                {
                    yield return sb.ToString();
                    sb.Clear();
                }
                prev = '\0';
                continue;
            }

            var isCamelBoundary = sb.Length > 0
                && ((char.IsLower(prev) && char.IsUpper(c))
                    || (char.IsUpper(prev) && char.IsUpper(c) && i + 1 < text.Length && char.IsLower(text[i + 1])));

            if (isCamelBoundary)
            {
                yield return sb.ToString();
                sb.Clear();
            }

            sb.Append(c);
            prev = c;
        }

        if (sb.Length > 0)
        {
            yield return sb.ToString();
        }
    }

    private static bool IsVersionOrNumericToken(string token)
    {
        var allDigits = true;
        foreach (var c in token)
        {
            if (!char.IsAsciiDigit(c))
            {
                allDigits = false;
                break;
            }
        }
        if (allDigits) return true;

        // Matches version tags like "v1", "v2026", "r2".
        if (token.Length >= 2 && (token[0] == 'v' || token[0] == 'r') && token[1..].All(char.IsAsciiDigit))
        {
            return true;
        }

        return false;
    }

    private static string CompactAlphaNumeric(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }
        return sb.ToString();
    }

    private static string StripShortcutExtension(string leaf)
    {
        if (leaf.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            || leaf.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
        {
            return leaf[..^4];
        }
        return leaf;
    }

    private sealed class AppMatcher
    {
        private readonly string? _installLocationNormalized;
        private readonly string? _installLeafName;
        private readonly string? _msixPackageNamePrefix;
        private readonly IReadOnlyList<string> _appTokens;
        private readonly IReadOnlyList<string> _publisherTokens;
        private readonly IReadOnlyList<string> _appSpecificTokens;
        private readonly string _appCompactStem;
        private readonly string _appSpecificCompact;
        private readonly string _publisherCompact;

        private AppMatcher(
            string? installLocationNormalized,
            string? installLeafName,
            string? msixPackageNamePrefix,
            IReadOnlyList<string> appTokens,
            IReadOnlyList<string> publisherTokens,
            IReadOnlyList<string> appSpecificTokens,
            string appCompactStem)
        {
            _installLocationNormalized = installLocationNormalized;
            _installLeafName = installLeafName;
            _msixPackageNamePrefix = msixPackageNamePrefix;
            _appTokens = appTokens;
            _publisherTokens = publisherTokens;
            _appSpecificTokens = appSpecificTokens;
            _appCompactStem = appCompactStem;
            _appSpecificCompact = string.Concat(appSpecificTokens);
            _publisherCompact = string.Concat(publisherTokens);
        }

        public static AppMatcher Create(InstalledAppInfo app, UninstallEnvironment env)
        {
            var appTokens = NormalizeTokens(app.DisplayName);
            var publisherTokens = NormalizeTokens(app.Publisher);
            var publisherSet = new HashSet<string>(publisherTokens, StringComparer.OrdinalIgnoreCase);
            var appSpecificTokens = appTokens.Where(t => !publisherSet.Contains(t)).ToList();

            var installNorm = UninstallProtection.NormalizePath(app.InstallLocation);
            string? installLeaf = null;
            if (installNorm is not null && !UninstallProtection.Evaluate(installNorm, env).IsProtected)
            {
                var leaf = UninstallProtection.GetLeafName(installNorm);
                if (leaf.Length >= MinTokenLength && !NoiseTokens.Contains(leaf))
                {
                    installLeaf = leaf;
                }
            }

            string? msixPrefix = null;
            if (app.IsMsix && !string.IsNullOrWhiteSpace(app.PackageFullName))
            {
                var underscore = app.PackageFullName.IndexOf('_');
                if (underscore >= MinTokenLength)
                {
                    msixPrefix = app.PackageFullName[..underscore] + "_";
                }
            }

            var compactStem = BuildCompactStem(app.DisplayName);

            return new AppMatcher(
                installNorm,
                installLeaf,
                msixPrefix,
                appTokens,
                publisherTokens,
                appSpecificTokens,
                compactStem);
        }

        public CandidateMatchKind Match(CandidatePath candidate, string? normalizedPath)
        {
            if (_installLocationNormalized is not null && normalizedPath is not null
                && normalizedPath.Equals(_installLocationNormalized, StringComparison.OrdinalIgnoreCase))
            {
                return CandidateMatchKind.ExactInstallLocation;
            }

            if (normalizedPath is null)
            {
                return CandidateMatchKind.None;
            }

            var rawLeaf = UninstallProtection.GetLeafName(normalizedPath);
            if (rawLeaf.Length == 0) return CandidateMatchKind.None;

            var leaf = StripShortcutExtension(rawLeaf);
            var leafCompact = CompactAlphaNumeric(leaf);
            var leafTokens = NormalizeTokens(leaf);

            var parentPath = UninstallProtection.GetParentNormalized(normalizedPath);
            var parentLeaf = parentPath is not null ? UninstallProtection.GetLeafName(parentPath) : string.Empty;
            var parentMatchesPublisher = parentLeaf.Length > 0 && MatchesPublisherName(parentLeaf);

            // 1. MSIX package folder match (e.g. AppData\Local\Packages\Vendor.App_hash)
            if (_msixPackageNamePrefix is not null
                && rawLeaf.StartsWith(_msixPackageNamePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return CandidateMatchKind.DirectApp;
            }

            // 2. Exact InstallLocation leaf name match (e.g. "7-Zip", "Notepad++", "Code")
            if (_installLeafName is not null
                && leaf.Equals(_installLeafName, StringComparison.OrdinalIgnoreCase))
            {
                return CandidateMatchKind.DirectApp;
            }

            // 3. Exact compact stem match (e.g. "7-Zip 24.08 (x64)" -> "7zip" matches "7-Zip")
            if (_appCompactStem.Length >= MinTokenLength
                && leafCompact.Equals(_appCompactStem, StringComparison.OrdinalIgnoreCase))
            {
                return CandidateMatchKind.DirectApp;
            }

            // 4. App-specific tokens match (e.g. "Photoshop" in "Adobe\Photoshop" or "Photoshop 2026")
            if (_appSpecificTokens.Count > 0)
            {
                if (TokensMatchLeaf(_appSpecificTokens, _appSpecificCompact, leafTokens, leafCompact, parentMatchesPublisher))
                {
                    return CandidateMatchKind.DirectApp;
                }
            }
            else if (_appTokens.Count > 0)
            {
                // App name and publisher share the same core token(s), e.g. "Spotify" / "Spotify AB".
                if (TokensMatchLeaf(_appTokens, string.Concat(_appTokens), leafTokens, leafCompact, allowPrefix: true))
                {
                    return CandidateMatchKind.DirectApp;
                }
            }

            // 5. Shared publisher container match (subject to Sibling Guard!)
            if (_publisherTokens.Count > 0
                && _appSpecificTokens.Count > 0
                && candidate.Kind is LeftoverKind.AppDataRoaming or LeftoverKind.AppDataLocal
                    or LeftoverKind.ProgramData or LeftoverKind.StartMenu
                    or LeftoverKind.InstallDirectory or LeftoverKind.TempCache
                && MatchesPublisherName(leaf))
            {
                return CandidateMatchKind.PublisherDirectory;
            }

            return CandidateMatchKind.None;
        }

        public bool ChildBelongsToTargetApp(string childName)
        {
            var leaf = StripShortcutExtension(childName.Trim());
            if (leaf.Length == 0) return false;

            var leafCompact = CompactAlphaNumeric(leaf);
            var leafTokens = NormalizeTokens(leaf);

            if (_installLeafName is not null && leaf.Equals(_installLeafName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (_appCompactStem.Length >= MinTokenLength
                && leafCompact.Equals(_appCompactStem, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (_appSpecificTokens.Count > 0)
            {
                return TokensMatchLeaf(_appSpecificTokens, _appSpecificCompact, leafTokens, leafCompact, allowPrefix: true);
            }

            return _appTokens.Count > 0
                && TokensMatchLeaf(_appTokens, string.Concat(_appTokens), leafTokens, leafCompact, allowPrefix: true);
        }

        private bool MatchesPublisherName(string name)
        {
            if (_publisherTokens.Count == 0) return false;
            var compact = CompactAlphaNumeric(name);
            if (_publisherCompact.Length >= MinTokenLength
                && compact.Equals(_publisherCompact, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var tokens = NormalizeTokens(name);
            return tokens.Count == _publisherTokens.Count
                && _publisherTokens.All(pt => tokens.Contains(pt, StringComparer.OrdinalIgnoreCase));
        }

        private static bool TokensMatchLeaf(
            IReadOnlyList<string> expectedTokens,
            string expectedCompact,
            IReadOnlyList<string> leafTokens,
            string leafCompact,
            bool allowPrefix)
        {
            if (expectedTokens.Count == 0 || leafCompact.Length == 0) return false;

            if (expectedCompact.Length >= MinTokenLength
                && leafCompact.Equals(expectedCompact, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Every expected token appears as an exact normalized token in the candidate leaf.
            if (leafTokens.Count > 0 && expectedTokens.All(et => leafTokens.Contains(et, StringComparer.OrdinalIgnoreCase)))
            {
                return true;
            }

            // Prefix/contains match for versioned or suffixed folders (e.g. "Rider2026.1", "Photoshop2026", "DiscordCache").
            if (expectedTokens.Count == 1)
            {
                var single = expectedTokens[0];
                if ((allowPrefix || single.Length >= 4)
                    && leafCompact.StartsWith(single, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (expectedCompact.Length >= 5 && leafCompact.StartsWith(expectedCompact, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static string BuildCompactStem(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName)) return string.Empty;

            // Keep leading alphanumeric segments while dropping trailing version/arch/noise tokens.
            var kept = new List<string>();
            foreach (var segment in displayName.Split([' ', '(', ')', '[', ']'], StringSplitOptions.RemoveEmptyEntries))
            {
                var compact = CompactAlphaNumeric(segment);
                if (compact.Length == 0) continue;
                if (IsVersionOrNumericToken(compact)) continue;
                if (NoiseTokens.Contains(compact)) continue;
                kept.Add(compact);
            }

            return string.Concat(kept);
        }
    }
}
