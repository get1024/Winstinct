using Winstinct.Core.Uninstall;

namespace Winstinct.Core.Tests.Uninstall;

public class UninstallTests
{
    private static readonly UninstallEnvironment Env = UninstallEnvironment.ForUser(
        userProfile: @"C:\Users\Alice",
        systemDrive: "C:",
        winstinctDataDirectory: @"C:\Users\Alice\AppData\Local\Winstinct",
        winstinctInstallDirectory: @"C:\Program Files\Winstinct");

    private static InstalledAppInfo MakeApp(
        string name,
        string? publisher = null,
        string? installLocation = null,
        string? packageFullName = null,
        bool isMsix = false) =>
        new(
            Id: $"app:{name.ToLowerInvariant()}",
            DisplayName: name,
            Publisher: publisher,
            DisplayVersion: "1.0.0",
            InstallLocation: installLocation,
            UninstallString: @"C:\Uninstall.exe",
            QuietUninstallString: null,
            PackageFullName: packageFullName,
            RegistryKeyPath: @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Sample",
            EstimatedSizeBytes: 50_000_000,
            IsMsix: isMsix);

    // ==================== Token Normalization ====================

    [Fact]
    public void NormalizeTokensStripsCorporateNoisePlatformNoiseVersionsAndShortTokens()
    {
        var tokens1 = UninstallPlanner.NormalizeTokens("Adobe Inc. LLC Corp Ltd Software Microsoft Windows AB 2026");
        Assert.Equal(["adobe"], tokens1);

        var tokens2 = UninstallPlanner.NormalizeTokens("Microsoft Visual Studio Code (x64) v1.98");
        Assert.Equal(["visual", "studio", "code"], tokens2);

        var tokens3 = UninstallPlanner.NormalizeTokens("Microsoft Corporation");
        Assert.Empty(tokens3);

        var tokens4 = UninstallPlanner.NormalizeTokens("MyCoolApp2026");
        Assert.Equal(["cool", "app2026"], tokens4);
    }

    // ==================== Strict Protection Engine ====================

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"c:\")]
    [InlineData(@"C:///")]
    [InlineData(@"D:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\")]
    [InlineData(@"c:\wInDoWs\sYsTeM32")]
    [InlineData(@"C:\Windows\System32\drivers\etc")]
    [InlineData(@"C:\Windows\Temp\..\System32")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files\")]
    [InlineData(@"C:\Program Files\Acme\..")]
    [InlineData(@"C:\Program Files (x86)")]
    [InlineData(@"C:\Program Files (x86)\Foo\..\")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\Alice")]
    [InlineData(@"C:\Users\Alice\")]
    [InlineData(@"C:\Users\Alice\AppData")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming\")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming\Acme\..")]
    [InlineData(@"C:\Users\Alice\AppData\Local")]
    [InlineData(@"C:/Users/Alice/AppData/Local/")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Temp")]
    [InlineData(@"C:\Users\Alice\Desktop")]
    [InlineData(@"C:\ProgramData")]
    [InlineData(@"C:\ProgramData\Foo\..\")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Winstinct")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Winstinct\settings.json")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Other\..\Winstinct\snippets")]
    [InlineData(@"C:\Program Files\Winstinct")]
    [InlineData(@"C:\Program Files\Winstinct\Winstinct.exe")]
    [InlineData(@"\\?\C:\Windows")]
    [InlineData(@"\\?\C:\Program Files\")]
    [InlineData(@"C:\Windows. ")]
    [InlineData(@"C:\Program Files.")]
    [InlineData(@"")]
    [InlineData(@"relative\folder")]
    [InlineData(@"..\Windows")]
    [InlineData(@"C:Windows")]
    [InlineData(@"\\server\share")]
    public void ProtectionAlwaysBlocksSystemRootsTraversalEvasionsAndWinstinctDirs(string candidatePath)
    {
        var result = UninstallProtection.Evaluate(candidatePath, Env);
        Assert.True(result.IsProtected, $"Expected '{candidatePath}' to be protected.");
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }

    [Theory]
    [InlineData(@"C:\Program Files\AcmeApp")]
    [InlineData(@"C:\Program Files (x86)\AcmeApp")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming\AcmeApp")]
    [InlineData(@"C:\Users\Alice\AppData\Local\AcmeApp\Cache")]
    [InlineData(@"C:\ProgramData\AcmeApp")]
    [InlineData(@"C:\Users\Alice\Desktop\AcmeApp.lnk")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\AcmeApp.lnk")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Temp\AcmeAppTemp")]
    public void ProtectionAllowsLegitimateApplicationPaths(string candidatePath)
    {
        var result = UninstallProtection.Evaluate(candidatePath, Env);
        Assert.False(result.IsProtected, $"Expected '{candidatePath}' to be allowed, but got: {result.Reason}");
        Assert.Null(result.Reason);
    }

    // ==================== Sibling Guard & BuildPlan ====================

    [Fact]
    public void SiblingGuardProtectsSharedPublisherDirectoryWhenSiblingAppsExist()
    {
        var app = MakeApp(
            name: "Adobe Photoshop 2026",
            publisher: "Adobe Inc.",
            installLocation: @"C:\Program Files\Adobe\Adobe Photoshop 2026");

        var observed = new List<CandidatePath>
        {
            new(@"C:\Program Files\Adobe\Adobe Photoshop 2026", LeftoverKind.InstallDirectory, 1_500_000),
            new(@"C:\Users\Alice\AppData\Roaming\Adobe", LeftoverKind.AppDataRoaming, 900_000, ChildNames: ["Photoshop", "Illustrator", "Premiere Pro"]),
            new(@"C:\Users\Alice\AppData\Roaming\Adobe\Photoshop", LeftoverKind.AppDataRoaming, 200_000),
            new(@"C:\Users\Alice\AppData\Local\Adobe\Photoshop", LeftoverKind.AppDataLocal, 300_000),
            new(@"C:\Users\Alice\Desktop\Photoshop.lnk", LeftoverKind.DesktopShortcut, 2_048),
            new(@"C:\Users\Alice\AppData\Roaming\UnrelatedApp", LeftoverKind.AppDataRoaming, 500_000),
        };

        var plan = UninstallPlanner.BuildPlan(app, observed, Env);

        var sharedAdobe = Assert.Single(plan.Leftovers, l => l.Path.Equals(@"C:\Users\Alice\AppData\Roaming\Adobe", StringComparison.OrdinalIgnoreCase));
        Assert.True(sharedAdobe.IsProtected);
        Assert.False(sharedAdobe.SelectedByDefault);
        Assert.Contains("Illustrator", sharedAdobe.ProtectionReason, StringComparison.OrdinalIgnoreCase);

        var psRoaming = Assert.Single(plan.Leftovers, l => l.Path.Equals(@"C:\Users\Alice\AppData\Roaming\Adobe\Photoshop", StringComparison.OrdinalIgnoreCase));
        Assert.False(psRoaming.IsProtected);
        Assert.True(psRoaming.SelectedByDefault);

        // Unrelated app must not be included at all.
        Assert.DoesNotContain(plan.Leftovers, l => l.Path.Contains("UnrelatedApp", StringComparison.OrdinalIgnoreCase));

        // TotalReclaimableBytes excludes protected Adobe parent and sums only selectable leftovers.
        Assert.Equal(1_500_000 + 200_000 + 300_000 + 2_048, plan.TotalReclaimableBytes);
    }

    [Fact]
    public void SiblingGuardDetectsSiblingsFromFlatObservedPathsWithoutChildNames()
    {
        var app = MakeApp(
            name: "JetBrains Rider",
            publisher: "JetBrains s.r.o.",
            installLocation: @"C:\Program Files\JetBrains\Rider 2026.1");

        var observed = new List<CandidatePath>
        {
            new(@"C:\Users\Alice\AppData\Roaming\JetBrains", LeftoverKind.AppDataRoaming, 800_000),
            new(@"C:\Users\Alice\AppData\Roaming\JetBrains\Rider2026.1", LeftoverKind.AppDataRoaming, 250_000),
            new(@"C:\Users\Alice\AppData\Roaming\JetBrains\IntelliJIdea2026.1", LeftoverKind.AppDataRoaming, 550_000),
        };

        var plan = UninstallPlanner.BuildPlan(app, observed, Env);

        var jetbrainsDir = Assert.Single(plan.Leftovers, l => l.Path.Equals(@"C:\Users\Alice\AppData\Roaming\JetBrains", StringComparison.OrdinalIgnoreCase));
        Assert.True(jetbrainsDir.IsProtected);
        Assert.False(jetbrainsDir.SelectedByDefault);

        var riderDir = Assert.Single(plan.Leftovers, l => l.Path.Equals(@"C:\Users\Alice\AppData\Roaming\JetBrains\Rider2026.1", StringComparison.OrdinalIgnoreCase));
        Assert.False(riderDir.IsProtected);
        Assert.True(riderDir.SelectedByDefault);

        Assert.DoesNotContain(plan.Leftovers, l => l.Path.Contains("IntelliJIdea", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(250_000, plan.TotalReclaimableBytes);
    }

    [Fact]
    public void OwnAppDirectoryAndSoleChildPublisherDirectoryAreNotBlockedBySiblingGuard()
    {
        // App whose own folder has internal subdirectories (Storage, Prefs, Cache) is NOT a shared publisher folder.
        var spotify = MakeApp(
            name: "Spotify",
            publisher: "Spotify AB",
            installLocation: @"C:\Users\Alice\AppData\Roaming\Spotify");

        var spotifyPlan = UninstallPlanner.BuildPlan(
            spotify,
            [new CandidatePath(@"C:\Users\Alice\AppData\Roaming\Spotify", LeftoverKind.AppDataRoaming, 400_000, ChildNames: ["Storage", "Prefs", "Cache"])],
            Env);

        var spotifyDir = Assert.Single(spotifyPlan.Leftovers);
        Assert.False(spotifyDir.IsProtected);
        Assert.True(spotifyDir.SelectedByDefault);
        Assert.Equal(400_000, spotifyPlan.TotalReclaimableBytes);

        // Publisher directory containing ONLY the uninstalled app has no sibling apps.
        var soleApp = MakeApp(name: "Acme Painter", publisher: "Acme Corp.");
        var solePlan = UninstallPlanner.BuildPlan(
            soleApp,
            [new CandidatePath(@"C:\Users\Alice\AppData\Roaming\Acme", LeftoverKind.AppDataRoaming, 120_000, ChildNames: ["Painter"])],
            Env);

        var acmeDir = Assert.Single(solePlan.Leftovers);
        Assert.False(acmeDir.IsProtected);
        Assert.True(acmeDir.SelectedByDefault);
        Assert.Equal(120_000, solePlan.TotalReclaimableBytes);
    }

    [Fact]
    public void BuildPlanRefusesBuggyProtectedInstallLocationAndMatchesMsixPackages()
    {
        // Buggy installer registered C:\Program Files as InstallLocation.
        var buggyApp = MakeApp(
            name: "Contoso Widget",
            publisher: "Microsoft Corporation",
            installLocation: @"C:\Program Files\");

        var plan = UninstallPlanner.BuildPlan(
            buggyApp,
            [
                new CandidatePath(@"C:\Program Files", LeftoverKind.InstallDirectory, 999_999_999),
                new CandidatePath(@"C:\Users\Alice\AppData\Roaming\Microsoft", LeftoverKind.AppDataRoaming, 500_000),
                new CandidatePath(@"C:\Users\Alice\AppData\Local\Contoso Widget", LeftoverKind.AppDataLocal, 10_000),
            ],
            Env);

        var pf = Assert.Single(plan.Leftovers, l => l.Path.Equals(@"C:\Program Files", StringComparison.OrdinalIgnoreCase));
        Assert.True(pf.IsProtected);
        Assert.False(pf.SelectedByDefault);

        // Microsoft noise token must never match AppData\Roaming\Microsoft.
        Assert.DoesNotContain(plan.Leftovers, l => l.Path.EndsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(10_000, plan.TotalReclaimableBytes);

        // MSIX package folder matching.
        var msixApp = MakeApp(
            name: "Canvas Notes",
            publisher: "Canvas Labs",
            packageFullName: "CanvasLabs.CanvasNotes_2.4.0.0_x64__8wekyb3d8bbwe",
            isMsix: true);

        var msixPlan = UninstallPlanner.BuildPlan(
            msixApp,
            [new CandidatePath(@"C:\Users\Alice\AppData\Local\Packages\CanvasLabs.CanvasNotes_8wekyb3d8bbwe", LeftoverKind.AppDataLocal, 75_000)],
            Env);

        var pkg = Assert.Single(msixPlan.Leftovers);
        Assert.False(pkg.IsProtected);
        Assert.True(pkg.SelectedByDefault);
        Assert.Equal(75_000, msixPlan.TotalReclaimableBytes);
    }

    [Fact]
    public void TotalReclaimableBytesDoesNotDoubleCountNestedSelectedFolders()
    {
        var app = MakeApp(name: "Acme Painter", publisher: "Acme Corp.");
        var plan = UninstallPlanner.BuildPlan(
            app,
            [
                new CandidatePath(@"C:\Users\Alice\AppData\Roaming\Acme", LeftoverKind.AppDataRoaming, 500_000, ChildNames: ["Painter"]),
                new CandidatePath(@"C:\Users\Alice\AppData\Roaming\Acme\Painter", LeftoverKind.AppDataRoaming, 500_000),
            ],
            Env);

        Assert.Equal(2, plan.Leftovers.Count);
        Assert.All(plan.Leftovers, l => Assert.False(l.IsProtected));
        Assert.Equal(500_000, plan.TotalReclaimableBytes);
    }
}
