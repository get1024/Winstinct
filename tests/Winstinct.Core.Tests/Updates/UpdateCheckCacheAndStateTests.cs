using Winstinct.Core.Updates;

namespace Winstinct.Core.Tests.Updates;

public sealed class UpdateCheckCacheAndStateTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public UpdateCheckCacheAndStateTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"winstinct-update-cache-tests-{Guid.NewGuid():N}");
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
            // Best-effort temp cleanup.
        }
    }

    private static UpdateReleaseManifest MakeRelease(
        string version,
        string rid = "win-x64",
        bool isPreRelease = false,
        bool isDraft = false,
        bool withInstaller = true) =>
        new(
            Version: AppVersion.Parse(version),
            TagName: $"v{version}",
            Name: $"Winstinct v{version}",
            ReleaseNotes: "Notes",
            HtmlUrl: $"https://github.com/get1024/Winstinct/releases/tag/v{version}",
            PublishedAtUtc: T0,
            IsPreRelease: isPreRelease,
            IsDraft: isDraft,
            ArchitectureRid: rid,
            InstallerAsset: withInstaller
                ? new UpdateAsset($"Winstinct-v{version}-{rid}-Setup.exe", $"https://github.com/get1024/Winstinct/releases/download/v{version}/Winstinct-v{version}-{rid}-Setup.exe", 50_000_000)
                : null,
            PortableAsset: new UpdateAsset($"Winstinct-v{version}-{rid}.zip", $"https://github.com/get1024/Winstinct/releases/download/v{version}/Winstinct-v{version}-{rid}.zip", 52_000_000),
            ChecksumsAsset: withInstaller
                ? new UpdateAsset("SHA256SUMS.txt", $"https://github.com/get1024/Winstinct/releases/download/v{version}/SHA256SUMS.txt", 512)
                : null);

    [Fact]
    public void UpdateScheduleSupportsTwoHourRetryCadenceAndClockSkewClamping()
    {
        var schedule = new UpdateSchedule();
        Assert.Equal(TimeSpan.FromHours(12), schedule.Cadence);
        Assert.Equal(TimeSpan.FromHours(2), schedule.RetryCadence);

        // Failed check retries in 2h, not 12h.
        Assert.False(schedule.IsCheckDue(T0, lastCheckSucceeded: false, T0 + TimeSpan.FromHours(1) + TimeSpan.FromMinutes(59)));
        Assert.True(schedule.IsCheckDue(T0, lastCheckSucceeded: false, T0 + TimeSpan.FromHours(2)));
        Assert.Equal(T0 + TimeSpan.FromHours(2), schedule.NextCheckAt(T0, lastCheckSucceeded: false));

        // TimeUntilNextCheck clamps forward clock skew to one cadence.
        Assert.Equal(TimeSpan.Zero, schedule.TimeUntilNextCheck(null, lastCheckSucceeded: true, T0));
        Assert.Equal(TimeSpan.FromHours(5), schedule.TimeUntilNextCheck(T0, lastCheckSucceeded: true, T0 + TimeSpan.FromHours(7)));
        Assert.Equal(TimeSpan.FromHours(12), schedule.TimeUntilNextCheck(T0 + TimeSpan.FromDays(3), lastCheckSucceeded: true, T0));
        Assert.Equal(TimeSpan.FromHours(2), schedule.TimeUntilNextCheck(T0 + TimeSpan.FromHours(1), lastCheckSucceeded: false, T0));

        Assert.Throws<ArgumentOutOfRangeException>(() => new UpdateSchedule(TimeSpan.FromHours(12), TimeSpan.Zero));
    }

    [Fact]
    public void UpdateCheckCacheStorePersistsManifestAndRetryStateAtomically()
    {
        var path = Path.Combine(_tempRoot, "update-check.json");
        var store = new UpdateCheckCacheStore(path);
        var rel130 = MakeRelease("1.3.0");

        store.RecordSuccess(T0, rel130);
        Assert.True(store.LastCheckSucceeded);
        Assert.Equal(T0, store.LastCheckedUtc);
        Assert.Null(store.LastFailedCheckUtc);

        // Reload from disk and confirm cached release survives restart.
        var reloaded = new UpdateCheckCacheStore(path);
        var offer = reloaded.GetOfferableRelease(AppVersion.Parse("1.2.4"), "win-x64");
        Assert.NotNull(offer);
        Assert.Equal(AppVersion.Parse("1.3.0"), offer!.Version);
        Assert.Equal(rel130.InstallerAsset!.Name, offer.InstallerAsset!.Name);
        Assert.Equal(rel130.ChecksumsAsset!.DownloadUrl, offer.ChecksumsAsset!.DownloadUrl);

        // Already running 1.3.0 or wrong architecture does not offer.
        Assert.Null(reloaded.GetOfferableRelease(AppVersion.Parse("1.3.0"), "win-x64"));
        Assert.Null(reloaded.GetOfferableRelease(AppVersion.Parse("1.2.4"), "win-arm64"));

        // Recording a failure preserves both LastCheckedUtc and CachedRelease while updating retry anchor.
        var failTime = T0 + TimeSpan.FromHours(13);
        reloaded.RecordFailure(failTime);
        var afterFail = new UpdateCheckCacheStore(path);
        Assert.False(afterFail.LastCheckSucceeded);
        Assert.Equal(T0, afterFail.LastCheckedUtc);
        Assert.Equal(failTime, afterFail.LastFailedCheckUtc);
        Assert.Equal(failTime, afterFail.GetScheduleAnchorUtc());
        Assert.NotNull(afterFail.GetOfferableRelease(AppVersion.Parse("1.2.4"), "win-x64"));

        // Corrupt JSON recovers cleanly.
        File.WriteAllText(path, "{corrupt");
        var recovered = new UpdateCheckCacheStore(path);
        Assert.Null(recovered.LastCheckedUtc);
        Assert.Null(recovered.CachedRelease);
        Assert.True(recovered.LastCheckSucceeded);
    }

    [Fact]
    public void UpdateBannerStateMachineEnforcesPerLaunchDedupAndSessionLaterDismiss()
    {
        var sm = new UpdateBannerStateMachine();
        var rel130 = MakeRelease("1.3.0");
        var rel131 = MakeRelease("1.3.1");

        // Disabled auto-checks or permanently skipped release never offers.
        var (c0, _) = sm.OfferBackgroundRelease(rel130, automaticChecksEnabled: false, permanentlySkipped: false);
        Assert.False(c0);
        Assert.Equal(UpdateBannerStage.Idle, sm.Snapshot.Stage);

        var (c1, _) = sm.OfferBackgroundRelease(rel130, automaticChecksEnabled: true, permanentlySkipped: true);
        Assert.False(c1);
        Assert.Equal(UpdateBannerStage.Idle, sm.Snapshot.Stage);

        // First valid background offer shows pill and records AnnouncedVersion.
        var (c2, s2) = sm.OfferBackgroundRelease(rel130, automaticChecksEnabled: true, permanentlySkipped: false);
        Assert.True(c2);
        Assert.Equal(UpdateBannerStage.Available, s2.Stage);
        Assert.True(s2.IsVisible);
        Assert.Equal(rel130.Version, sm.AnnouncedVersion);

        // Clicking X hides pill ("Later"), does not re-offer same version this launch.
        var (cancel0, c3, s3) = sm.DismissPill();
        Assert.False(cancel0);
        Assert.True(c3);
        Assert.Equal(UpdateBannerStage.Idle, s3.Stage);
        Assert.False(s3.IsVisible);

        var (c4, _) = sm.OfferBackgroundRelease(rel130, automaticChecksEnabled: true, permanentlySkipped: false);
        Assert.False(c4);

        // A newer version IS offered in the same launch.
        var (c5, s5) = sm.OfferBackgroundRelease(rel131, automaticChecksEnabled: true, permanentlySkipped: false);
        Assert.True(c5);
        Assert.Equal(UpdateBannerStage.Available, s5.Stage);
        Assert.Equal(rel131.Version, s5.Release!.Version);

        // Manual check always shows the offer again even if dismissed earlier.
        sm.DismissPill();
        var (action, _, _) = sm.BeginManualCheck();
        Assert.Equal(ManualCheckStartAction.StartNetworkCheck, action);
        var (c6, s6) = sm.CompleteManualCheck(rel131);
        Assert.True(c6);
        Assert.Equal(UpdateBannerStage.Available, s6.Stage);
    }

    [Fact]
    public void UpdateBannerStateMachineHandlesInlineDownloadCancelReadyAndFailedFlows()
    {
        var sm = new UpdateBannerStateMachine();
        var rel = MakeRelease("1.3.0");

        var (_, sDown) = sm.BeginDownload(rel);
        Assert.Equal(UpdateBannerStage.Downloading, sDown.Stage);
        Assert.Equal(0, sDown.DownloadPercent);

        var (_, sProg) = sm.ReportDownloadProgress(25_000_000, 50_000_000);
        Assert.Equal(50, sProg.DownloadPercent);
        Assert.Equal(0.5, sProg.DownloadFraction);

        // Clicking X while downloading requests cancellation rather than jumping directly to Idle.
        var (shouldCancel, changed, _) = sm.DismissPill();
        Assert.True(shouldCancel);
        Assert.False(changed);

        // Cancellation returns cleanly to Available.
        var (_, sAvail) = sm.MarkDownloadCancelled(rel);
        Assert.Equal(UpdateBannerStage.Available, sAvail.Stage);

        // Retry -> Verifying -> ReadyToRestart.
        sm.BeginDownload(rel);
        var (_, sVer) = sm.ReportVerifying("Verifying SHA-256…");
        Assert.Equal(UpdateBannerStage.Verifying, sVer.Stage);
        Assert.Null(sVer.DownloadPercent);

        var (_, sReady) = sm.MarkReadyToRestart(rel);
        Assert.Equal(UpdateBannerStage.ReadyToRestart, sReady.Stage);
        Assert.True(sm.HasStagedPackage);

        // Clicking X on ReadyToRestart hides pill but keeps HasStagedPackage.
        var (cancelReady, changedReady, sHidden) = sm.DismissPill();
        Assert.False(cancelReady);
        Assert.True(changedReady);
        Assert.Equal(UpdateBannerStage.Idle, sHidden.Stage);
        Assert.True(sm.HasStagedPackage);

        // Subsequent manual check reveals ReadyToRestart instead of starting a new network check.
        var (manualAction, manualChanged, sRevealed) = sm.BeginManualCheck();
        Assert.Equal(ManualCheckStartAction.RevealActivePill, manualAction);
        Assert.True(manualChanged);
        Assert.Equal(UpdateBannerStage.ReadyToRestart, sRevealed.Stage);

        // Failure state and SkipVersion cleanup.
        sm.ClearStagedPackage();
        var (_, sFail) = sm.MarkFailed(rel, "Checksum mismatch");
        Assert.Equal(UpdateBannerStage.Failed, sFail.Stage);
        Assert.Equal("Checksum mismatch", sFail.ErrorMessage);

        var (skipChanged, sAfterSkip) = sm.NotifyVersionSkipped(rel.Version);
        Assert.True(skipChanged);
        Assert.Equal(UpdateBannerStage.Idle, sAfterSkip.Stage);
    }
}
