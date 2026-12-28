using System.Text;

namespace Winstinct.Core.Updates;

/// <summary>How the currently running Winstinct instance was deployed on this machine.</summary>
public enum UpdateInstallMode
{
    /// <summary>Installed per-user via Inno Setup (no UAC needed for silent upgrades).</summary>
    PerUserInstaller,

    /// <summary>Installed per-machine via Inno Setup (e.g. under Program Files; UAC required).</summary>
    PerMachineInstaller,

    /// <summary>Extracted from a portable .zip archive (or running from a local dev build).</summary>
    Portable,
}

/// <summary>Result of evaluating Authenticode signature trust for a downloaded installer.</summary>
public sealed record SignatureTrustDecision(
    bool Allowed,
    bool RequiresSha256,
    string Reason);

/// <summary>
/// Pure security policy for Winstinct's in-app silent Inno Setup updater:
/// strict HTTPS host allowlist (including redirects), download caps, silent argument builder,
/// and Authenticode anti-downgrade trust evaluation.
/// </summary>
public static class UpdateInstallerPolicy
{
    public const long MaxInstallerSizeBytes = 256L * 1024 * 1024; // 256 MiB
    public const long MaxChecksumsSizeBytes = 64L * 1024; // 64 KiB
    public const string AutoRestartSwitch = "/WINSTINCT_UPDATE";

    private const string GitHubRepoPrefix = "/get1024/winstinct/";

    private static readonly HashSet<string> TrustedCdnHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
    };

    /// <summary>
    /// Validates that <paramref name="url"/> is an HTTPS URL pointing either to the official Winstinct
    /// GitHub repository or GitHub's official release-asset CDN hosts.
    /// </summary>
    public static bool IsTrustedDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;

        var host = uri.Host;
        if (host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return uri.AbsolutePath.StartsWith(GitHubRepoPrefix, StringComparison.OrdinalIgnoreCase);
        }

        return TrustedCdnHosts.Contains(host);
    }

    /// <summary>
    /// Builds Inno Setup silent upgrade command-line arguments that overwrite the current installation
    /// without prompts and relaunch Winstinct via <see cref="AutoRestartSwitch"/>.
    /// </summary>
    public static string BuildSilentInstallArguments(UpdateInstallMode mode, string? installDirectory = null)
    {
        var sb = new StringBuilder();
        sb.Append("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /SP- ");
        sb.Append(AutoRestartSwitch);

        switch (mode)
        {
            case UpdateInstallMode.PerUserInstaller:
                sb.Append(" /CURRENTUSER");
                break;
            case UpdateInstallMode.PerMachineInstaller:
                sb.Append(" /ALLUSERS");
                break;
        }

        if (!string.IsNullOrWhiteSpace(installDirectory))
        {
            var trimmed = installDirectory.Trim().TrimEnd('\\', '/');
            if (trimmed.Length > 0 && trimmed.IndexOfAny(['"', '\r', '\n', '\0']) < 0)
            {
                sb.Append(" /DIR=\"");
                sb.Append(trimmed);
                sb.Append('"');
            }
        }

        return sb.ToString();
    }

    /// <summary>Produces a filesystem-safe folder name for staging a downloaded release (e.g. <c>v1.2.3</c>).</summary>
    public static string SanitizeVersionFolder(AppVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var raw = version.ToString();
        var sb = new StringBuilder("v", raw.Length + 1);
        foreach (var ch in raw)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '.' or '-' ? ch : '_');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Evaluates whether a downloaded installer is trusted to run silently based on the running
    /// binary's signature state and the downloaded installer's Authenticode verification result.
    /// Prevents signed-to-unsigned or rogue-publisher downgrade attacks once SignPath is active.
    /// </summary>
    public static SignatureTrustDecision EvaluateSignatureTrust(
        bool currentAppSigned,
        string? currentPublisherCn,
        bool downloadedSigned,
        bool downloadedValid,
        string? downloadedPublisherCn)
    {
        // Never execute a binary with a broken, tampered, or untrusted signature.
        if (downloadedSigned && !downloadedValid)
        {
            return new SignatureTrustDecision(
                Allowed: false,
                RequiresSha256: true,
                Reason: "Downloaded installer has an invalid or untrusted Authenticode signature.");
        }

        if (currentAppSigned)
        {
            if (!downloadedSigned)
            {
                return new SignatureTrustDecision(
                    Allowed: false,
                    RequiresSha256: true,
                    Reason: "Refusing unsigned installer because the installed Winstinct build is digitally signed.");
            }

            if (!string.IsNullOrWhiteSpace(currentPublisherCn)
                && !string.IsNullOrWhiteSpace(downloadedPublisherCn)
                && !string.Equals(currentPublisherCn.Trim(), downloadedPublisherCn.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new SignatureTrustDecision(
                    Allowed: false,
                    RequiresSha256: true,
                    Reason: $"Installer signer '{downloadedPublisherCn}' does not match installed publisher '{currentPublisherCn}'.");
            }

            return new SignatureTrustDecision(
                Allowed: true,
                RequiresSha256: true,
                Reason: $"Verified digital signature ({downloadedPublisherCn ?? "trusted publisher"}).");
        }

        if (downloadedSigned)
        {
            return new SignatureTrustDecision(
                Allowed: true,
                RequiresSha256: true,
                Reason: $"Verified digital signature ({downloadedPublisherCn ?? "trusted publisher"}).");
        }

        // Transitional pre-SignPath build: allowed strictly when SHA-256 checksum matches SHA256SUMS.txt.
        return new SignatureTrustDecision(
            Allowed: true,
            RequiresSha256: true,
            Reason: "Verified via SHA-256 checksum (unsigned transitional release).");
    }

    /// <summary>Classifies an installation directory using standard Inno Setup markers and Program Files roots.</summary>
    public static UpdateInstallMode ClassifyInstallDirectory(
        string? baseDirectory,
        bool hasInnoUninstaller,
        string? programFilesDir,
        string? programFilesX86Dir)
    {
        if (!hasInnoUninstaller || string.IsNullOrWhiteSpace(baseDirectory))
        {
            return UpdateInstallMode.Portable;
        }

        var normalizedBase = NormalizeDir(baseDirectory);
        if (IsUnderDirectory(normalizedBase, programFilesDir)
            || IsUnderDirectory(normalizedBase, programFilesX86Dir))
        {
            return UpdateInstallMode.PerMachineInstaller;
        }

        return UpdateInstallMode.PerUserInstaller;
    }

    private static bool IsUnderDirectory(string path, string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return false;
        var normalizedRoot = NormalizeDir(root);
        return path.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(normalizedRoot + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDir(string dir) =>
        dir.Trim().Replace('/', '\\').TrimEnd('\\');
}
