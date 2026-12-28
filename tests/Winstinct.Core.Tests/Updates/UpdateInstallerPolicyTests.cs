using Winstinct.Core.Updates;

namespace Winstinct.Core.Tests.Updates;

public class UpdateInstallerPolicyTests
{
    [Theory]
    [InlineData("https://github.com/get1024/Winstinct/releases/download/v1.1.0/Winstinct-v1.1.0-win-x64-Setup.exe")]
    [InlineData("https://github.com/get1024/Winstinct/releases/download/v1.1.0/SHA256SUMS.txt")]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-2e65be/12345/asset")]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset-2e65be/12345/asset")]
    [InlineData("https://github-releases.githubusercontent.com/12345/asset")]
    public void IsTrustedDownloadUrlAllowsOfficialGitHubAndCdnHttpsUrls(string url)
    {
        Assert.True(UpdateInstallerPolicy.IsTrustedDownloadUrl(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://github.com/get1024/Winstinct/releases/download/v1.1.0/Winstinct-Setup.exe")]
    [InlineData("https://github.com/evil/Winstinct/releases/download/v1.1.0/Winstinct-Setup.exe")]
    [InlineData("https://evil.example.com/Winstinct-Setup.exe")]
    [InlineData("https://user:pass@github.com/get1024/Winstinct/releases/download/v1.1.0/Winstinct-Setup.exe")]
    [InlineData("file:///C:/Temp/Winstinct-Setup.exe")]
    public void IsTrustedDownloadUrlRejectsUntrustedOrNonHttpsUrls(string? url)
    {
        Assert.False(UpdateInstallerPolicy.IsTrustedDownloadUrl(url));
    }

    [Fact]
    public void BuildSilentInstallArgumentsIncludesAutoRestartAndScopeFlags()
    {
        var perUser = UpdateInstallerPolicy.BuildSilentInstallArguments(
            UpdateInstallMode.PerUserInstaller,
            @"C:\Users\Alice\AppData\Local\Programs\Winstinct\");
        Assert.Contains("/VERYSILENT", perUser);
        Assert.Contains("/SUPPRESSMSGBOXES", perUser);
        Assert.Contains("/NORESTART", perUser);
        Assert.Contains("/CLOSEAPPLICATIONS", perUser);
        Assert.Contains("/SP-", perUser);
        Assert.Contains(UpdateInstallerPolicy.AutoRestartSwitch, perUser);
        Assert.Contains("/CURRENTUSER", perUser);
        Assert.Contains(@"/DIR=""C:\Users\Alice\AppData\Local\Programs\Winstinct""", perUser);

        var perMachine = UpdateInstallerPolicy.BuildSilentInstallArguments(
            UpdateInstallMode.PerMachineInstaller,
            @"C:\Program Files\Winstinct");
        Assert.Contains("/ALLUSERS", perMachine);
        Assert.DoesNotContain("/CURRENTUSER", perMachine);
    }

    [Fact]
    public void BuildSilentInstallArgumentsDropsUnsafeDirectoryWithQuotes()
    {
        var args = UpdateInstallerPolicy.BuildSilentInstallArguments(
            UpdateInstallMode.PerUserInstaller,
            @"C:\Bad""Path\Winstinct");
        Assert.DoesNotContain("/DIR=", args);
    }

    [Fact]
    public void EvaluateSignatureTrustBlocksDowngradeAndTamperedSignatures()
    {
        // Signed installed app rejects unsigned download.
        var downgrade = UpdateInstallerPolicy.EvaluateSignatureTrust(
            currentAppSigned: true,
            currentPublisherCn: "SignPath Foundation",
            downloadedSigned: false,
            downloadedValid: false,
            downloadedPublisherCn: null);
        Assert.False(downgrade.Allowed);

        // Signed installed app rejects different publisher.
        var rogue = UpdateInstallerPolicy.EvaluateSignatureTrust(
            currentAppSigned: true,
            currentPublisherCn: "SignPath Foundation",
            downloadedSigned: true,
            downloadedValid: true,
            downloadedPublisherCn: "Unknown Corp");
        Assert.False(rogue.Allowed);

        // Any tampered/invalid signature is always rejected even if current app is unsigned.
        var tampered = UpdateInstallerPolicy.EvaluateSignatureTrust(
            currentAppSigned: false,
            currentPublisherCn: null,
            downloadedSigned: true,
            downloadedValid: false,
            downloadedPublisherCn: "SignPath Foundation");
        Assert.False(tampered.Allowed);

        // Matching SignPath Foundation signature passes.
        var validSigned = UpdateInstallerPolicy.EvaluateSignatureTrust(
            currentAppSigned: true,
            currentPublisherCn: "SignPath Foundation",
            downloadedSigned: true,
            downloadedValid: true,
            downloadedPublisherCn: "SignPath Foundation");
        Assert.True(validSigned.Allowed);
        Assert.True(validSigned.RequiresSha256);

        // Transitional unsigned->unsigned allowed strictly with SHA-256 requirement.
        var transitional = UpdateInstallerPolicy.EvaluateSignatureTrust(
            currentAppSigned: false,
            currentPublisherCn: null,
            downloadedSigned: false,
            downloadedValid: false,
            downloadedPublisherCn: null);
        Assert.True(transitional.Allowed);
        Assert.True(transitional.RequiresSha256);
    }

    [Fact]
    public void ClassifyInstallDirectoryDistinguishesPortablePerUserAndPerMachine()
    {
        Assert.Equal(
            UpdateInstallMode.Portable,
            UpdateInstallerPolicy.ClassifyInstallDirectory(@"D:\Portable\Winstinct", hasInnoUninstaller: false, @"C:\Program Files", @"C:\Program Files (x86)"));

        Assert.Equal(
            UpdateInstallMode.PerUserInstaller,
            UpdateInstallerPolicy.ClassifyInstallDirectory(@"C:\Users\Alice\AppData\Local\Programs\Winstinct", hasInnoUninstaller: true, @"C:\Program Files", @"C:\Program Files (x86)"));

        Assert.Equal(
            UpdateInstallMode.PerMachineInstaller,
            UpdateInstallerPolicy.ClassifyInstallDirectory(@"C:\Program Files\Winstinct", hasInnoUninstaller: true, @"C:\Program Files", @"C:\Program Files (x86)"));
    }

    [Fact]
    public void SanitizeVersionFolderCreatesSafePathName()
    {
        var ver = AppVersion.Parse("1.2.3-beta.1+build.45");
        var folder = UpdateInstallerPolicy.SanitizeVersionFolder(ver);
        Assert.StartsWith("v1.2.3-beta.1", folder);
        Assert.DoesNotContain('+', folder);
        Assert.DoesNotContain('/', folder);
        Assert.DoesNotContain('\\', folder);
    }
}
