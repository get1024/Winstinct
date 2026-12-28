using System.Text;
using Spotright.Core.Updates;

namespace Spotright.Core.Tests.Updates;

public class UpdatesTests : IDisposable
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public UpdatesTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"spotright-updates-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void AppVersionFollowsFullSemVer2PrecedenceOrdering()
    {
        // Official SemVer 2.0 §11 precedence ladder.
        string[] ordered =
        [
            "1.0.0-alpha",
            "1.0.0-alpha.1",
            "1.0.0-alpha.beta",
            "1.0.0-beta",
            "1.0.0-beta.2",
            "1.0.0-beta.11",
            "1.0.0-rc.1",
            "1.0.0",
            "1.2.0-1",
            "1.2.0-alpha",
            "1.2.0-beta.1",
            "1.2.0-beta.10",
            "1.2.0",
            "1.2.1",
            "2.0.0-alpha.1",
            "2.0.0",
        ];

        var versions = ordered.Select(AppVersion.Parse).ToList();
        for (var i = 0; i < versions.Count; i++)
        {
            Assert.Equal(0, versions[i].CompareTo(versions[i]));
            for (var j = i + 1; j < versions.Count; j++)
            {
                Assert.True(versions[i] < versions[j], $"Expected {versions[i]} < {versions[j]}");
                Assert.True(versions[j] > versions[i], $"Expected {versions[j]} > {versions[i]}");
                Assert.True(versions[i].CompareTo(versions[j]) < 0);
                Assert.True(versions[j].CompareTo(versions[i]) > 0);
            }
        }

        // Verify v-prefix, IsPreRelease, and BuildMetadata precedence rules.
        var withBuildA = AppVersion.Parse("v1.2.0-beta.1+build.001");
        var withBuildB = AppVersion.Parse("1.2.0-beta.1+sha.abcdef");
        var stable = AppVersion.Parse("1.2.0");

        Assert.Equal(1, withBuildA.Major);
        Assert.Equal(2, withBuildA.Minor);
        Assert.Equal(0, withBuildA.Patch);
        Assert.Equal("beta.1", withBuildA.PreRelease);
        Assert.Equal("build.001", withBuildA.BuildMetadata);
        Assert.True(withBuildA.IsPreRelease);
        Assert.False(stable.IsPreRelease);
        Assert.Equal("1.2.0-beta.1+build.001", withBuildA.ToString());

        Assert.Equal(0, withBuildA.CompareTo(withBuildB));
        Assert.True(withBuildA == withBuildB);
        Assert.False(withBuildA.EqualsExact(withBuildB));
        Assert.True(withBuildA < stable);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("01.2.3")]
    [InlineData("1.02.3")]
    [InlineData("1.2.03")]
    [InlineData("1.2.3-01")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3+")]
    [InlineData("1.2.3-alpha..1")]
    [InlineData("1.2.3+build..1")]
    [InlineData("1.2.3-bad_char")]
    [InlineData("-1.2.3")]
    public void AppVersionRejectsInvalidSemVerStrings(string invalid)
    {
        Assert.False(AppVersion.TryParse(invalid, out var version));
        Assert.Null(version);
    }

    [Theory]
    [InlineData("win-x64", "Spotright-v1.3.0-win-x64-Setup.exe", "Spotright-v1.3.0-win-x64.zip")]
    [InlineData("x64", "Spotright-v1.3.0-win-x64-Setup.exe", "Spotright-v1.3.0-win-x64.zip")]
    [InlineData("win-arm64", "Spotright-v1.3.0-win-arm64-Setup.exe", "Spotright-v1.3.0-win-arm64.zip")]
    [InlineData("arm64", "Spotright-v1.3.0-win-arm64-Setup.exe", "Spotright-v1.3.0-win-arm64.zip")]
    public void GitHubReleaseParserSelectsArchitectureAssetsAndChecksums(
        string rid,
        string expectedInstaller,
        string expectedPortable)
    {
        const string releaseJson = """
        {
          "tag_name": "v1.3.0",
          "name": "Spotright v1.3.0",
          "body": "Wave 2 release notes",
          "html_url": "https://github.com/get1024/Spotright/releases/tag/v1.3.0",
          "published_at": "2026-12-28T10:00:00Z",
          "prerelease": false,
          "draft": false,
          "assets": [
            {
              "name": "Spotright-v1.3.0-win-x64-Setup.exe",
              "browser_download_url": "https://github.com/get1024/Spotright/releases/download/v1.3.0/Spotright-v1.3.0-win-x64-Setup.exe",
              "size": 31457280,
              "content_type": "application/x-msdownload"
            },
            {
              "name": "Spotright-v1.3.0-win-x64.zip",
              "browser_download_url": "https://github.com/get1024/Spotright/releases/download/v1.3.0/Spotright-v1.3.0-win-x64.zip",
              "size": 29360128,
              "content_type": "application/zip"
            },
            {
              "name": "Spotright-v1.3.0-win-arm64-Setup.exe",
              "browser_download_url": "https://github.com/get1024/Spotright/releases/download/v1.3.0/Spotright-v1.3.0-win-arm64-Setup.exe",
              "size": 30408704,
              "content_type": "application/x-msdownload"
            },
            {
              "name": "Spotright-v1.3.0-win-arm64.zip",
              "browser_download_url": "https://github.com/get1024/Spotright/releases/download/v1.3.0/Spotright-v1.3.0-win-arm64.zip",
              "size": 28311552,
              "content_type": "application/zip"
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "https://github.com/get1024/Spotright/releases/download/v1.3.0/SHA256SUMS.txt",
              "size": 512,
              "content_type": "text/plain"
            }
          ]
        }
        """;

        var manifest = GitHubReleaseParser.Parse(releaseJson, rid);

        Assert.Equal(AppVersion.Parse("1.3.0"), manifest.Version);
        Assert.Equal("v1.3.0", manifest.TagName);
        Assert.Equal("Spotright v1.3.0", manifest.Name);
        Assert.Equal("Wave 2 release notes", manifest.ReleaseNotes);
        Assert.False(manifest.IsPreRelease);
        Assert.False(manifest.IsDraft);
        Assert.NotNull(manifest.InstallerAsset);
        Assert.Equal(expectedInstaller, manifest.InstallerAsset!.Name);
        Assert.NotNull(manifest.PortableAsset);
        Assert.Equal(expectedPortable, manifest.PortableAsset!.Name);
        Assert.NotNull(manifest.ChecksumsAsset);
        Assert.Equal("SHA256SUMS.txt", manifest.ChecksumsAsset!.Name);
    }

    [Fact]
    public void GitHubReleaseParserRejectsNonHttpsAssetsAndInvalidInputs()
    {
        const string insecureJson = """
        {
          "tag_name": "v1.3.0-rc.1",
          "assets": [
            {
              "name": "Spotright-v1.3.0-rc.1-win-x64-Setup.exe",
              "browser_download_url": "http://insecure.example.com/setup.exe",
              "size": 100
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "file:///C:/SHA256SUMS.txt",
              "size": 50
            }
          ]
        }
        """;

        var manifest = GitHubReleaseParser.Parse(insecureJson, "win-x64");
        Assert.True(manifest.IsPreRelease);
        Assert.Null(manifest.InstallerAsset);
        Assert.Null(manifest.ChecksumsAsset);

        Assert.False(GitHubReleaseParser.TryParse("{}", "win-x64", out _, out _));
        Assert.False(GitHubReleaseParser.TryParse("{\"tag_name\":\"v1.2.0\"}", "linux-x64", out _, out _));
    }

    [Fact]
    public void Sha256SumsParserFindsHashesAndVerifiesStreams()
    {
        var payload = Encoding.UTF8.GetBytes("Spotright Wave 2 Release Binary");
        using var hashStream = new MemoryStream(payload);
        var expectedHex = Sha256SumsParser.ComputeSha256Hex(hashStream);

        var sums = $"""
        # Spotright release checksums
        {expectedHex.ToUpperInvariant()}  Spotright-v1.3.0-win-x64-Setup.exe
        aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa *./Spotright-v1.3.0-win-arm64-Setup.exe
        not-a-valid-hash  Spotright-v1.3.0-win-x64.zip
        """;

        Assert.True(Sha256SumsParser.TryFindHash(sums, "Spotright-v1.3.0-win-x64-Setup.exe", out var foundX64));
        Assert.Equal(expectedHex, foundX64);

        Assert.True(Sha256SumsParser.TryFindHash(sums, "spotright-v1.3.0-win-arm64-setup.exe", out var foundArm64));
        Assert.Equal(new string('a', 64), foundArm64);

        Assert.False(Sha256SumsParser.TryFindHash(sums, "Spotright-v1.3.0-win-x64.zip", out _));
        Assert.False(Sha256SumsParser.TryFindHash(sums, "missing.exe", out _));

        using var verifyOk = new MemoryStream(payload);
        Assert.True(Sha256SumsParser.VerifySha256(verifyOk, foundX64));

        var tampered = payload.ToArray();
        tampered[0] ^= 0xFF;
        using var verifyTampered = new MemoryStream(tampered);
        Assert.False(Sha256SumsParser.VerifySha256(verifyTampered, foundX64));

        using var verifyMalformed = new MemoryStream(payload);
        Assert.False(Sha256SumsParser.VerifySha256(verifyMalformed, "short"));
    }

    [Fact]
    public void UpdateScheduleRespectsDefault12HourCadenceAndInjectedClock()
    {
        var schedule = new UpdateSchedule();
        Assert.Equal(TimeSpan.FromHours(12), schedule.Cadence);

        Assert.True(schedule.IsCheckDue(lastChecked: null, FixedTime));
        Assert.False(schedule.IsCheckDue(FixedTime - TimeSpan.FromHours(11) - TimeSpan.FromMinutes(59), FixedTime));
        Assert.True(schedule.IsCheckDue(FixedTime - TimeSpan.FromHours(12), FixedTime));
        Assert.True(schedule.IsCheckDue(FixedTime - TimeSpan.FromDays(2), FixedTime));
        Assert.False(schedule.IsCheckDue(FixedTime + TimeSpan.FromMinutes(5), FixedTime));
        Assert.Equal(FixedTime + TimeSpan.FromHours(12), schedule.NextCheckAt(FixedTime));

        Assert.Throws<ArgumentOutOfRangeException>(() => new UpdateSchedule(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UpdateSchedule(TimeSpan.FromMinutes(-1)));
    }

    [Fact]
    public void OnboardingStorePersistsAllFieldsAtomicallyAndRecoversFromCorruption()
    {
        var path = Path.Combine(_tempRoot, "onboarding.json");
        var store = new OnboardingStore(path);

        Assert.Null(store.CompletedVersion);
        Assert.False(store.HasCompletedOnboarding);
        Assert.Null(store.LastUpdateCheckUtc);
        Assert.Null(store.DismissedUpdateVersion);
        Assert.Equal(0, store.SupportPromptCount);

        store.MarkOnboardingCompleted("1.2.0");
        store.RecordUpdateCheck(FixedTime);
        store.DismissUpdateVersion("v1.3.0");
        Assert.Equal(1, store.IncrementSupportPromptCount());
        Assert.Equal(2, store.IncrementSupportPromptCount());

        Assert.True(store.IsUpdateDismissed(AppVersion.Parse("1.3.0")));
        Assert.False(store.IsUpdateDismissed(AppVersion.Parse("1.4.0")));

        // Reload from disk and verify exact state.
        var reloaded = new OnboardingStore(path);
        var snap = reloaded.Snapshot();
        Assert.Equal("1.2.0", snap.CompletedVersion);
        Assert.True(snap.HasCompletedOnboarding);
        Assert.Equal(FixedTime, snap.LastUpdateCheckUtc);
        Assert.Equal("v1.3.0", snap.DismissedUpdateVersion);
        Assert.Equal(2, snap.SupportPromptCount);

        reloaded.ResetOnboarding();
        reloaded.DismissUpdateVersion(null);
        reloaded.ResetSupportPromptCount();

        var afterReset = new OnboardingStore(path);
        Assert.False(afterReset.HasCompletedOnboarding);
        Assert.Null(afterReset.CompletedVersion);
        Assert.Null(afterReset.DismissedUpdateVersion);
        Assert.Equal(0, afterReset.SupportPromptCount);

        // Corrupt file recovery.
        File.WriteAllText(path, "{{corrupt");
        var recovered = new OnboardingStore(path);
        Assert.False(recovered.HasCompletedOnboarding);
        Assert.Equal(0, recovered.SupportPromptCount);
    }
}
