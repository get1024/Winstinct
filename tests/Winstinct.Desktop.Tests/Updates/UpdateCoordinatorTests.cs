using Avalonia.Media;
using SkiaSharp;
using Winstinct.Core.Updates;
using Winstinct.Features.Updates;
using Winstinct.UI;
using Winstinct.UI.LiquidGlass;

namespace Winstinct.Desktop.Tests.Updates;

public sealed class UpdateCoordinatorTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public UpdateCoordinatorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"winstinct-update-desktop-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static UpdateReleaseManifest MakeRelease(string version, bool withInstaller = true) =>
        new(
            Version: AppVersion.Parse(version),
            TagName: $"v{version}",
            Name: $"Winstinct v{version}",
            ReleaseNotes: "Release notes",
            HtmlUrl: $"https://github.com/get1024/Winstinct/releases/tag/v{version}",
            PublishedAtUtc: BaseTime,
            IsPreRelease: false,
            IsDraft: false,
            ArchitectureRid: "win-x64",
            InstallerAsset: withInstaller
                ? new UpdateAsset($"Winstinct-v{version}-win-x64-Setup.exe", $"https://github.com/get1024/Winstinct/releases/download/v{version}/Winstinct-v{version}-win-x64-Setup.exe", 50_000_000)
                : null,
            PortableAsset: new UpdateAsset($"Winstinct-v{version}-win-x64.zip", $"https://github.com/get1024/Winstinct/releases/download/v{version}/Winstinct-v{version}-win-x64.zip", 52_000_000),
            ChecksumsAsset: withInstaller
                ? new UpdateAsset("SHA256SUMS.txt", $"https://github.com/get1024/Winstinct/releases/download/v{version}/SHA256SUMS.txt", 512)
                : null);

    [Fact]
    public void StartOffersCachedNewerReleaseImmediatelyWithoutHittingNetworkWithinCadence()
    {
        var cachePath = Path.Combine(_tempRoot, "update-check.json");
        var seeded = new UpdateCheckCacheStore(cachePath);
        var rel = MakeRelease("1.3.0");
        seeded.RecordSuccess(BaseTime - TimeSpan.FromHours(1), rel);

        var cache = new UpdateCheckCacheStore(cachePath);
        var networkCalls = 0;
        var detailsOpened = 0;
        var notices = 0;

        using var coord = new UpdateCoordinator(
            core: null,
            cache: cache,
            schedule: new UpdateSchedule(),
            startupDelay: TimeSpan.FromMinutes(10),
            architectureRid: "win-x64",
            isAutomaticEnabled: () => true,
            currentVersionProvider: () => AppVersion.Parse("1.2.4"),
            installModeProvider: () => UpdateInstallMode.PerUserInstaller,
            isVersionSkipped: _ => false,
            getLegacyLastCheckUtc: () => null,
            recordLegacyCheckUtc: _ => { },
            utcNow: () => BaseTime,
            delayAsync: (_, ct) => Task.Delay(Timeout.Infinite, ct),
            fetchLatestAsync: (_, _, _) =>
            {
                Interlocked.Increment(ref networkCalls);
                return Task.FromResult(new UpdateCheckOutcome(true, true, AppVersion.Parse("1.2.4"), rel));
            },
            downloadAndVerifyAsync: (_, _, _) => throw new NotImplementedException(),
            launchInstall: _ => { },
            openDetailsWindow: (_, _, _, _) => detailsOpened++,
            showStatusNotice: (_, _, _, _) => notices++,
            revealPalette: () => { });

        coord.Start();

        Assert.Equal(UpdateBannerStage.Available, coord.Snapshot.Stage);
        Assert.Equal(rel.Version, coord.Snapshot.Release!.Version);
        Assert.Equal(0, networkCalls);
        Assert.Equal(0, detailsOpened);
        Assert.Equal(0, notices);
    }

    [Fact]
    public async Task TogglingAutomaticCheckingCancelsInFlightAutoCheckAndStartsOnEnable()
    {
        var cache = new UpdateCheckCacheStore(Path.Combine(_tempRoot, "toggle-cache.json"));
        var autoEnabled = true;
        var fetchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fetchCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFetchDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;
        var rel = MakeRelease("1.3.0");

        using var coord = new UpdateCoordinator(
            core: null,
            cache: cache,
            schedule: new UpdateSchedule(),
            startupDelay: TimeSpan.Zero,
            architectureRid: "win-x64",
            isAutomaticEnabled: () => autoEnabled,
            currentVersionProvider: () => AppVersion.Parse("1.2.4"),
            installModeProvider: () => UpdateInstallMode.PerUserInstaller,
            isVersionSkipped: _ => false,
            getLegacyLastCheckUtc: () => null,
            recordLegacyCheckUtc: _ => { },
            utcNow: () => BaseTime,
            delayAsync: (_, ct) => Task.Delay(Timeout.Infinite, ct),
            fetchLatestAsync: async (_, _, ct) =>
            {
                var n = Interlocked.Increment(ref callCount);
                if (n == 1)
                {
                    fetchStarted.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    catch (OperationCanceledException)
                    {
                        fetchCancelled.TrySetResult();
                        throw;
                    }
                }
                secondFetchDone.TrySetResult();
                return new UpdateCheckOutcome(true, true, AppVersion.Parse("1.2.4"), rel);
            },
            downloadAndVerifyAsync: (_, _, _) => throw new NotImplementedException(),
            launchInstall: _ => { },
            openDetailsWindow: (_, _, _, _) => { },
            showStatusNotice: (_, _, _, _) => { },
            revealPalette: () => { });

        var ct = TestContext.Current.CancellationToken;
        coord.Start();
        await fetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // Turn OFF automatic checking while request is in flight.
        autoEnabled = false;
        coord.ApplyAutomaticChecking();
        await fetchCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(UpdateBannerStage.Idle, coord.Snapshot.Stage);

        // Turn ON automatic checking -> starts immediately and offers update.
        var availableTcs = new TaskCompletionSource<UpdateBannerSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        coord.StateChanged += s =>
        {
            if (s.Stage == UpdateBannerStage.Available) availableTcs.TrySetResult(s);
        };
        autoEnabled = true;
        coord.ApplyAutomaticChecking();
        await secondFetchDone.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        var snap = await availableTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(rel.Version, snap.Release!.Version);
    }

    [Fact]
    public async Task FailedAutomaticCheckRetriesAfterTwoHoursInsteadOfTwelve()
    {
        var cache = new UpdateCheckCacheStore(Path.Combine(_tempRoot, "retry-cache.json"));
        var now = BaseTime;
        var attempts = 0;
        var rel = MakeRelease("1.3.0");

        using var coord = new UpdateCoordinator(
            core: null,
            cache: cache,
            schedule: new UpdateSchedule(),
            startupDelay: TimeSpan.Zero,
            architectureRid: "win-x64",
            isAutomaticEnabled: () => true,
            currentVersionProvider: () => AppVersion.Parse("1.2.4"),
            installModeProvider: () => UpdateInstallMode.PerUserInstaller,
            isVersionSkipped: _ => false,
            getLegacyLastCheckUtc: () => null,
            recordLegacyCheckUtc: _ => { },
            utcNow: () => now,
            delayAsync: (_, ct) => Task.Delay(Timeout.Infinite, ct),
            fetchLatestAsync: (_, _, _) =>
            {
                var n = Interlocked.Increment(ref attempts);
                return Task.FromResult(n == 1
                    ? new UpdateCheckOutcome(false, false, AppVersion.Parse("1.2.4"), Error: "offline")
                    : new UpdateCheckOutcome(true, true, AppVersion.Parse("1.2.4"), rel));
            },
            downloadAndVerifyAsync: (_, _, _) => throw new NotImplementedException(),
            launchInstall: _ => { },
            openDetailsWindow: (_, _, _, _) => { },
            showStatusNotice: (_, _, _, _) => { },
            revealPalette: () => { });

        var ct = TestContext.Current.CancellationToken;

        // First attempt fails -> recorded as failure.
        var r1 = await coord.RunAutomaticStepAsync(ct);
        Assert.False(r1.Succeeded);
        Assert.False(cache.LastCheckSucceeded);
        Assert.Equal(1, attempts);

        // 1 hour later -> still inside 2h retry backoff, does not call GitHub.
        now = BaseTime + TimeSpan.FromHours(1);
        await coord.RunAutomaticStepAsync(ct);
        Assert.Equal(1, attempts);

        // 2 hours later -> retries and discovers v1.3.0!
        now = BaseTime + TimeSpan.FromHours(2);
        var r3 = await coord.RunAutomaticStepAsync(ct);
        Assert.True(r3.Succeeded);
        Assert.Equal(2, attempts);
        Assert.Equal(UpdateBannerStage.Available, coord.Snapshot.Stage);
    }

    [Fact]
    public async Task InlineDownloadCancelReadyRestartAndPortableFallbackWorkEndToEnd()
    {
        var cache = new UpdateCheckCacheStore(Path.Combine(_tempRoot, "inline-cache.json"));
        var rel = MakeRelease("1.3.0");
        cache.RecordSuccess(BaseTime, rel);

        var ct = TestContext.Current.CancellationToken;
        var fakeExe = Path.Combine(_tempRoot, "Winstinct-v1.3.0-win-x64-Setup.exe");
        await File.WriteAllTextAsync(fakeExe, "stub", ct);

        var installMode = UpdateInstallMode.PerUserInstaller;
        var downloadAttempt = 0;
        var downloadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelReturnedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launchedCount = 0;
        var openedDetailsCount = 0;
        string? openedDetailsError = null;
        var sawProgress = false;
        var sawVerifying = false;

        using var coord = new UpdateCoordinator(
            core: null,
            cache: cache,
            schedule: new UpdateSchedule(),
            startupDelay: TimeSpan.FromHours(1),
            architectureRid: "win-x64",
            isAutomaticEnabled: () => true,
            currentVersionProvider: () => AppVersion.Parse("1.2.4"),
            installModeProvider: () => installMode,
            isVersionSkipped: _ => false,
            getLegacyLastCheckUtc: () => null,
            recordLegacyCheckUtc: _ => { },
            utcNow: () => BaseTime,
            delayAsync: (_, ct) => Task.Delay(Timeout.Infinite, ct),
            fetchLatestAsync: (_, _, _) => Task.FromResult(new UpdateCheckOutcome(true, true, AppVersion.Parse("1.2.4"), rel)),
            downloadAndVerifyAsync: async (manifest, progress, ct) =>
            {
                var n = Interlocked.Increment(ref downloadAttempt);
                if (n == 1)
                {
                    progress?.Report(new UpdateDownloadProgress(UpdateDownloadStage.DownloadingInstaller, 20_000_000, 50_000_000, "Downloading…"));
                    downloadStarted.TrySetResult();
                    await downloadGate.Task.WaitAsync(ct);
                }

                progress?.Report(new UpdateDownloadProgress(UpdateDownloadStage.DownloadingInstaller, 32_000_000, 50_000_000, "Downloading…"));
                progress?.Report(new UpdateDownloadProgress(UpdateDownloadStage.VerifyingChecksum, 50_000_000, 50_000_000, "Verifying…"));
                await Task.Yield();
                return new VerifiedUpdatePackage(
                    manifest,
                    fakeExe,
                    new string('a', 64),
                    new AuthenticodeResult(true, true, "SignPath Foundation", 0),
                    new SignatureTrustDecision(true, true, "Verified"));
            },
            launchInstall: _ => Interlocked.Increment(ref launchedCount),
            openDetailsWindow: (_, _, err, _) =>
            {
                openedDetailsCount++;
                openedDetailsError = err;
            },
            showStatusNotice: (_, _, _, _) => { },
            revealPalette: () => { });

        coord.StateChanged += s =>
        {
            if (s.Stage == UpdateBannerStage.Downloading && s.DownloadPercent is > 0) sawProgress = true;
            if (s.Stage == UpdateBannerStage.Verifying) sawVerifying = true;
            if (s.Stage == UpdateBannerStage.ReadyToRestart) readyTcs.TrySetResult();
            if (downloadAttempt == 1 && s.Stage == UpdateBannerStage.Available) cancelReturnedTcs.TrySetResult();
        };

        coord.Start();
        Assert.Equal(UpdateBannerStage.Available, coord.Snapshot.Stage);

        // 1. Portable build falls back to UpdateWindow.
        installMode = UpdateInstallMode.Portable;
        coord.StartInlineUpdate();
        Assert.Equal(1, openedDetailsCount);
        Assert.Null(openedDetailsError);
        Assert.Equal(UpdateBannerStage.Available, coord.Snapshot.Stage);

        // 2. Installer build downloads inline; clicking X cancels back to Available.
        installMode = UpdateInstallMode.PerUserInstaller;
        coord.StartInlineUpdate();
        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(UpdateBannerStage.Downloading, coord.Snapshot.Stage);

        coord.DismissPill();
        await cancelReturnedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(UpdateBannerStage.Available, coord.Snapshot.Stage);

        // 3. Second attempt downloads, verifies, and reaches ReadyToRestart.
        coord.StartInlineUpdate();
        await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.True(sawProgress);
        Assert.True(sawVerifying);
        Assert.Equal(UpdateBannerStage.ReadyToRestart, coord.Snapshot.Stage);
        Assert.NotNull(coord.StagedPackage);

        // 4. Clicking X on ReadyToRestart hides pill; manual check reveals ReadyToRestart without discarding staged package.
        coord.DismissPill();
        Assert.Equal(UpdateBannerStage.Idle, coord.Snapshot.Stage);
        await coord.CheckForUpdatesAsync(manual: true, showPaletteOnUpdate: false, ct);
        Assert.Equal(UpdateBannerStage.ReadyToRestart, coord.Snapshot.Stage);

        // 5. Clicking Restart launches silent installer.
        coord.RestartToApplyUpdate();
        Assert.Equal(1, launchedCount);
    }

    [Fact]
    public async Task InlineDownloadFailureTransitionsToFailedAndPassesReasonToDetailsWindow()
    {
        var ct = TestContext.Current.CancellationToken;
        var cache = new UpdateCheckCacheStore(Path.Combine(_tempRoot, "fail-cache.json"));
        var rel = MakeRelease("1.3.0");
        cache.RecordSuccess(BaseTime, rel);

        var failedTcs = new TaskCompletionSource<UpdateBannerSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? detailsError = null;

        using var coord = new UpdateCoordinator(
            core: null,
            cache: cache,
            schedule: new UpdateSchedule(),
            startupDelay: TimeSpan.FromHours(1),
            architectureRid: "win-x64",
            isAutomaticEnabled: () => true,
            currentVersionProvider: () => AppVersion.Parse("1.2.4"),
            installModeProvider: () => UpdateInstallMode.PerUserInstaller,
            isVersionSkipped: _ => false,
            getLegacyLastCheckUtc: () => null,
            recordLegacyCheckUtc: _ => { },
            utcNow: () => BaseTime,
            delayAsync: (_, token) => Task.Delay(Timeout.Infinite, token),
            fetchLatestAsync: (_, _, _) => Task.FromResult(new UpdateCheckOutcome(true, true, AppVersion.Parse("1.2.4"), rel)),
            downloadAndVerifyAsync: (_, _, _) => Task.FromException<VerifiedUpdatePackage>(new InvalidOperationException("SHA-256 mismatch")),
            launchInstall: _ => { },
            openDetailsWindow: (_, _, err, _) => detailsError = err,
            showStatusNotice: (_, _, _, _) => { },
            revealPalette: () => { });

        coord.StateChanged += s =>
        {
            if (s.Stage == UpdateBannerStage.Failed) failedTcs.TrySetResult(s);
        };

        coord.Start();
        coord.StartInlineUpdate();
        var failed = await failedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal("SHA-256 mismatch", failed.ErrorMessage);

        coord.ShowDetails();
        Assert.Equal("SHA-256 mismatch", detailsError);
    }

    [Fact]
    public async Task RapidAutoToggleAndDisposeDuringActiveDownloadNeverThrowOrEmitPostDispose()
    {
        var ct = TestContext.Current.CancellationToken;
        var cache = new UpdateCheckCacheStore(Path.Combine(_tempRoot, "dispose-cache.json"));
        var rel = MakeRelease("1.3.0");
        cache.RecordSuccess(BaseTime - TimeSpan.FromDays(1), rel);

        var autoEnabled = true;
        var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var downloadUnwound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var postDisposeEmits = 0;
        var disposed = false;

        var coord = new UpdateCoordinator(
            core: null,
            cache: cache,
            schedule: new UpdateSchedule(),
            startupDelay: TimeSpan.Zero,
            architectureRid: "win-x64",
            isAutomaticEnabled: () => autoEnabled,
            currentVersionProvider: () => AppVersion.Parse("1.2.4"),
            installModeProvider: () => UpdateInstallMode.PerUserInstaller,
            isVersionSkipped: _ => false,
            getLegacyLastCheckUtc: () => null,
            recordLegacyCheckUtc: _ => { },
            utcNow: () => BaseTime,
            delayAsync: async (_, token) =>
            {
                // Register on the token to prove CTS is never disposed while loop is still unwinding.
                using var reg = token.Register(() => { });
                await Task.Delay(Timeout.Infinite, token);
            },
            fetchLatestAsync: async (_, _, token) =>
            {
                using var reg = token.Register(() => { });
                await Task.Delay(15, token);
                return new UpdateCheckOutcome(true, true, AppVersion.Parse("1.2.4"), rel);
            },
            downloadAndVerifyAsync: async (_, _, token) =>
            {
                downloadStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                    throw new InvalidOperationException("Expected download cancellation.");
                }
                finally
                {
                    downloadUnwound.TrySetResult();
                }
            },
            launchInstall: _ => { },
            openDetailsWindow: (_, _, _, _) => { },
            showStatusNotice: (_, _, _, _) => { },
            revealPalette: () => { });

        coord.StateChanged += _ =>
        {
            if (Volatile.Read(ref disposed)) Interlocked.Increment(ref postDisposeEmits);
        };

        // Rapid ON/OFF/ON toggling must never throw ObjectDisposedException on CTS.
        coord.Start();
        for (var i = 0; i < 12; i++)
        {
            autoEnabled = (i % 2) == 0;
            coord.ApplyAutomaticChecking();
        }
        autoEnabled = true;
        coord.ApplyAutomaticChecking();

        // Start inline download, then Dispose while download is in flight.
        coord.StartInlineUpdate();
        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Volatile.Write(ref disposed, true);
        coord.Dispose();
        await downloadUnwound.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await Task.Delay(50, ct);

        Assert.Equal(0, Volatile.Read(ref postDisposeEmits));
    }

    [Fact]
    public void UpdatePillControlRestartsSpinnerWhenUnsuppressedDuringVerifyingOrIndeterminateDownload()
    {
        var rel = MakeRelease("1.3.0");
        var pill = new UpdatePillControl();
        pill.SetAnimationsEnabled(false);

        // 1. Verifying stage: spinner starts, stops on suppress (e.g. NoticePill or Compact swap), restarts on unsuppress.
        pill.ApplySnapshot(new UpdateBannerSnapshot(UpdateBannerStage.Verifying, rel), instant: true);
        Assert.True(pill.IsVisible);
        Assert.True(pill.IsSpinnerRunning);

        pill.SetSuppressed(true, instant: true);
        Assert.False(pill.IsVisible);
        Assert.False(pill.IsSpinnerRunning);

        pill.SetSuppressed(false, instant: true);
        Assert.True(pill.IsVisible);
        Assert.True(pill.IsSpinnerRunning);

        // 2. Indeterminate download (TotalBytes == 0) also spins and resumes on unsuppress.
        pill.ApplySnapshot(new UpdateBannerSnapshot(UpdateBannerStage.Downloading, rel, BytesReceived: 0, TotalBytes: 0), instant: true);
        Assert.True(pill.IsSpinnerRunning);

        pill.SetSuppressed(true, instant: true);
        Assert.False(pill.IsSpinnerRunning);

        pill.SetSuppressed(false, instant: true);
        Assert.True(pill.IsSpinnerRunning);

        // 3. Determinate download / Available stops the spinner.
        pill.ApplySnapshot(new UpdateBannerSnapshot(UpdateBannerStage.Downloading, rel, BytesReceived: 10_000_000, TotalBytes: 50_000_000), instant: true);
        Assert.False(pill.IsSpinnerRunning);

        pill.ApplySnapshot(new UpdateBannerSnapshot(UpdateBannerStage.Available, rel), instant: true);
        Assert.False(pill.IsSpinnerRunning);
    }

    [Fact]
    public void LiquidGlassSurfacePreservesCustomTintAcrossDarkAndLightThemeSwitches()
    {
        var surface = new LiquidGlassSurface
        {
            GlassVariant = LiquidGlassVariant.Capsule,
            GlassCornerRadius = 18,
            TintColor = Color.FromRgb(77, 163, 255),
            TintAlpha = 0.16,
        };

        // Switching IsDark must keep explicit TintColor, TintAlpha, and GlassCornerRadius intact.
        surface.IsDark = false;
        Assert.Equal(Color.FromRgb(77, 163, 255), surface.TintColor);
        Assert.Equal(0.16, surface.TintAlpha, precision: 4);
        Assert.Equal(18.0, surface.GlassCornerRadius, precision: 4);

        surface.IsDark = true;
        Assert.Equal(Color.FromRgb(77, 163, 255), surface.TintColor);
        Assert.Equal(0.16, surface.TintAlpha, precision: 4);
        Assert.Equal(18.0, surface.GlassCornerRadius, precision: 4);

        // Changing GlassVariant resets custom overrides to the new preset.
        surface.GlassVariant = LiquidGlassVariant.Hud;
        Assert.NotEqual(Color.FromRgb(77, 163, 255), surface.TintColor);
    }

    [Theory]
    [InlineData(UpdateBannerStage.Available, true)]
    [InlineData(UpdateBannerStage.ReadyToRestart, true)]
    [InlineData(UpdateBannerStage.Failed, true)]
    [InlineData(UpdateBannerStage.Available, false)]
    [InlineData(UpdateBannerStage.ReadyToRestart, false)]
    [InlineData(UpdateBannerStage.Failed, false)]
    public void TintedUpdatePillGlassLensProducesDistinctSemanticChroma(UpdateBannerStage stage, bool isDark)
    {
        var theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;
        var (tint, _) = UpdatePillControl.ResolveStageColors(stage, theme);
        var preset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark) with
        {
            TintColor = tint,
            TintAlpha = 0.16,
        };
        var lens = new GlassLens(new SKSize(180, 36), preset, isDark, 1f, 18, 18, 18, 18);

        using var bitmap = new SKBitmap(180, 36);
        bitmap.Erase(isDark ? new SKColor(20, 20, 22, 140) : new SKColor(240, 240, 245, 160));
        using (var canvas = new SKCanvas(bitmap))
        {
            lens.DrawLiveOverlay(canvas);
        }

        var center = bitmap.GetPixel(90, 18);
        switch (stage)
        {
            case UpdateBannerStage.Available:
                Assert.True(center.Blue > center.Red, $"Expected blue-tinted pill, got {center}");
                break;
            case UpdateBannerStage.ReadyToRestart:
                Assert.True(center.Green > center.Red && center.Green > center.Blue, $"Expected green-tinted pill, got {center}");
                break;
            case UpdateBannerStage.Failed:
                Assert.True(center.Red > center.Blue && center.Red > center.Green, $"Expected red-tinted pill, got {center}");
                break;
        }
    }
}
