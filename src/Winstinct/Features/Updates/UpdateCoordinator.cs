using Avalonia.Threading;
using Winstinct.Core.Settings;
using Winstinct.Core.Updates;
using Winstinct.Services;

namespace Winstinct.Features.Updates;

/// <summary>
/// Single owner of Winstinct's automatic background update loop, persisted check cache,
/// Tinycast-style inline <see cref="UpdatePillControl"/> state machine, and in-pill
/// download/verification lifecycle.
/// </summary>
public sealed class UpdateCoordinator : IDisposable
{
    public static readonly TimeSpan DefaultStartupDelay = TimeSpan.FromSeconds(15);

    private readonly UpdateCheckCacheStore _cache;
    private readonly UpdateBannerStateMachine _state = new();
    private readonly UpdateSchedule _schedule;
    private readonly TimeSpan _startupDelay;
    private readonly string _architectureRid;

    private readonly Func<bool> _isAutomaticEnabled;
    private readonly Func<AppVersion> _currentVersionProvider;
    private readonly Func<UpdateInstallMode> _installModeProvider;
    private readonly Func<AppVersion, bool> _isVersionSkipped;
    private readonly Func<DateTimeOffset?> _getLegacyLastCheckUtc;
    private readonly Action<DateTimeOffset> _recordLegacyCheckUtc;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<AppVersion, string, CancellationToken, Task<UpdateCheckOutcome>> _fetchLatestAsync;
    private readonly Func<UpdateReleaseManifest, IProgress<UpdateDownloadProgress>?, CancellationToken, Task<VerifiedUpdatePackage>> _downloadAndVerifyAsync;
    private readonly Action<VerifiedUpdatePackage> _launchInstall;
    private readonly Action<UpdateReleaseManifest, AppVersion, string?, VerifiedUpdatePackage?> _openDetailsWindow;
    private readonly Action<string, string, string?, bool> _showStatusNotice;
    private readonly Action _revealPalette;
    private readonly AppCore? _core;

    private readonly Lock _loopGate = new();
    private readonly Lock _downloadGate = new();

    private CancellationTokenSource? _autoCts;
    private Task? _autoTask;
    private CancellationTokenSource? _downloadCts;
    private volatile VerifiedUpdatePackage? _stagedPackage;
    private int _checksInFlight;
    private bool _started;
    private volatile bool _disposed;

    public UpdateCoordinator(AppCore core, UpdateCheckCacheStore cache)
        : this(
            core: core ?? throw new ArgumentNullException(nameof(core)),
            cache: cache ?? throw new ArgumentNullException(nameof(cache)),
            schedule: new UpdateSchedule(),
            startupDelay: DefaultStartupDelay,
            architectureRid: UpdateService.GetCurrentRid(),
            isAutomaticEnabled: () => core.Settings.CheckForUpdates,
            currentVersionProvider: UpdateService.GetCurrentVersion,
            installModeProvider: AuthenticodeVerifier.DetectCurrentInstallMode,
            isVersionSkipped: v => core.Onboarding.IsUpdateDismissed(v),
            getLegacyLastCheckUtc: () => core.Onboarding.LastUpdateCheckUtc,
            recordLegacyCheckUtc: ts => core.Onboarding.RecordUpdateCheck(ts),
            utcNow: () => DateTimeOffset.UtcNow,
            delayAsync: static (d, ct) => Task.Delay(d, ct),
            fetchLatestAsync: UpdateService.FetchLatestReleaseAsync,
            downloadAndVerifyAsync: UpdateService.DownloadAndVerifyInstallerAsync,
            launchInstall: pkg => UpdateService.LaunchSilentInstallAndRestart(core, pkg),
            openDetailsWindow: (manifest, current, err, staged) =>
                PostOnUiThread(() => UpdateWindow.ShowOrFocus(core, manifest, current, initialError: err, preverifiedPackage: staged)),
            showStatusNotice: (glyph, title, sub, isError) =>
                PostOnUiThread(() =>
                {
                    if (core.Palette is { IsShown: true } palette)
                    {
                        palette.ShowStatusNotice(glyph, title, sub, isError);
                    }
                }),
            revealPalette: () =>
                PostOnUiThread(() =>
                {
                    if (core.Palette is { IsShown: false } palette)
                    {
                        palette.Toggle(forceShow: true);
                    }
                }))
    {
    }

    internal UpdateCoordinator(
        AppCore? core,
        UpdateCheckCacheStore cache,
        UpdateSchedule schedule,
        TimeSpan startupDelay,
        string architectureRid,
        Func<bool> isAutomaticEnabled,
        Func<AppVersion> currentVersionProvider,
        Func<UpdateInstallMode> installModeProvider,
        Func<AppVersion, bool> isVersionSkipped,
        Func<DateTimeOffset?> getLegacyLastCheckUtc,
        Action<DateTimeOffset> recordLegacyCheckUtc,
        Func<DateTimeOffset> utcNow,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        Func<AppVersion, string, CancellationToken, Task<UpdateCheckOutcome>> fetchLatestAsync,
        Func<UpdateReleaseManifest, IProgress<UpdateDownloadProgress>?, CancellationToken, Task<VerifiedUpdatePackage>> downloadAndVerifyAsync,
        Action<VerifiedUpdatePackage> launchInstall,
        Action<UpdateReleaseManifest, AppVersion, string?, VerifiedUpdatePackage?> openDetailsWindow,
        Action<string, string, string?, bool> showStatusNotice,
        Action revealPalette)
    {
        _core = core;
        _cache = cache;
        _schedule = schedule;
        _startupDelay = startupDelay;
        _architectureRid = architectureRid;
        _isAutomaticEnabled = isAutomaticEnabled;
        _currentVersionProvider = currentVersionProvider;
        _installModeProvider = installModeProvider;
        _isVersionSkipped = isVersionSkipped;
        _getLegacyLastCheckUtc = getLegacyLastCheckUtc;
        _recordLegacyCheckUtc = recordLegacyCheckUtc;
        _utcNow = utcNow;
        _delayAsync = delayAsync;
        _fetchLatestAsync = fetchLatestAsync;
        _downloadAndVerifyAsync = downloadAndVerifyAsync;
        _launchInstall = launchInstall;
        _openDetailsWindow = openDetailsWindow;
        _showStatusNotice = showStatusNotice;
        _revealPalette = revealPalette;
    }

    /// <summary>Current immutable state of the inline update pill.</summary>
    public UpdateBannerSnapshot Snapshot => _state.Snapshot;

    /// <summary>Most recent eligible release newer than the running version (live or cached).</summary>
    public UpdateReleaseManifest? AvailableRelease =>
        _state.Snapshot.Release is { } active && UpdateCheckCacheStore.IsReleaseEligible(active, _currentVersionProvider(), _architectureRid)
            ? active
            : _cache.GetOfferableRelease(_currentVersionProvider(), _architectureRid);

    /// <summary>UTC timestamp of the last successful check (from cache or legacy onboarding store).</summary>
    public DateTimeOffset? LastCheckedUtc => _cache.LastCheckedUtc ?? _getLegacyLastCheckUtc();

    /// <summary>True while either a manual or automatic GitHub Releases check is currently in flight.</summary>
    public bool IsChecking => _state.Snapshot.Stage == UpdateBannerStage.Checking || Volatile.Read(ref _checksInFlight) > 0;

    /// <summary>Verified installer staged locally and ready for silent restart, if any.</summary>
    public VerifiedUpdatePackage? StagedPackage => _stagedPackage;

    /// <summary>Raised whenever <see cref="Snapshot"/> changes.</summary>
    public event Action<UpdateBannerSnapshot>? StateChanged;

    /// <summary>Raised whenever check status metadata (<see cref="IsChecking"/>, <see cref="LastCheckedUtc"/>, <see cref="AvailableRelease"/>) changes.</summary>
    public event Action? StatusChanged;

    /// <summary>Starts listening to settings changes and enables automatic background checking if configured.</summary>
    public void Start()
    {
        if (_disposed || _started) return;
        _started = true;

        // Seed UpdateService.LatestAvailable from persisted cache immediately so tray & Settings stay synced.
        var cached = _cache.GetOfferableRelease(_currentVersionProvider(), _architectureRid);
        UpdateService.SetLatestAvailable(cached);

        if (_core is not null)
        {
            _core.SettingsChanged += OnCoreSettingsChanged;
        }

        ApplyAutomaticChecking();
    }

    /// <summary>
    /// Starts or immediately cancels the automatic background check loop to match
    /// <c>Settings.CheckForUpdates</c>. Safe to call repeatedly when settings change.
    /// </summary>
    public void ApplyAutomaticChecking()
    {
        CancellationTokenSource? toCancel = null;
        var shouldStart = false;

        lock (_loopGate)
        {
            if (_disposed || !_isAutomaticEnabled())
            {
                toCancel = _autoCts;
                _autoCts = null;
                _autoTask = null;
            }
            else if (_autoTask is null || _autoTask.IsCompleted)
            {
                var cts = new CancellationTokenSource();
                _autoCts = cts;
                _autoTask = RunBackgroundLoopAsync(cts);
                shouldStart = true;
            }
        }

        if (toCancel is not null)
        {
            // Only signal cancellation here; each RunBackgroundLoopAsync owns disposing its own CTS in finally.
            try { toCancel.Cancel(); } catch { /* ignored */ }
        }

        if (shouldStart)
        {
            // Offer an already-cached newer release right away without waiting for network startup delay.
            OfferCachedReleaseIfEligible();
        }
    }

    /// <summary>
    /// Runs an update check. Manual checks ignore the 12-hour freshness window and immediately show
    /// the inline pill when a newer release is available (or reveal an active download/ready pill).
    /// </summary>
    public async Task<UpdateCheckOutcome> CheckForUpdatesAsync(
        bool manual,
        bool showPaletteOnUpdate = true,
        CancellationToken ct = default)
    {
        var current = _currentVersionProvider();
        if (!manual)
        {
            return await RunAutomaticStepAsync(ct).ConfigureAwait(false);
        }

        var (startAction, startChanged, startSnap) = _state.BeginManualCheck();
        if (startChanged) EmitStateChanged(startSnap);

        if (startAction == ManualCheckStartAction.RevealActivePill)
        {
            if (showPaletteOnUpdate) _revealPalette();
            return new UpdateCheckOutcome(
                Succeeded: true,
                UpdateAvailable: startSnap.Release is not null,
                CurrentVersion: current,
                LatestRelease: startSnap.Release);
        }

        if (startAction == ManualCheckStartAction.AlreadyChecking)
        {
            return new UpdateCheckOutcome(Succeeded: true, UpdateAvailable: false, CurrentVersion: current);
        }

        _showStatusNotice("\uE895", L.T("Checking for updates…", "正在检查更新…"), null, false);
        EmitStatusChanged();

        Interlocked.Increment(ref _checksInFlight);
        try
        {
            var outcome = await _fetchLatestAsync(current, _architectureRid, ct).ConfigureAwait(false);
            var now = _utcNow();

            if (!outcome.Succeeded)
            {
                _cache.RecordFailure(now);
                var (failChanged, failSnap) = _state.CompleteManualCheck(newerRelease: null);
                if (failChanged) EmitStateChanged(failSnap);

                if (!ct.IsCancellationRequested)
                {
                    var subtitle = string.IsNullOrWhiteSpace(outcome.Error)
                        ? L.T("Could not check for updates while offline.", "当前离线或网络超时，暂时无法检查更新。")
                        : outcome.Error.StartsWith("HTTP ", StringComparison.OrdinalIgnoreCase)
                            ? L.T($"Could not reach GitHub Releases ({outcome.Error}).", $"无法连接更新服务器（{outcome.Error}）。")
                            : L.T("Could not check for updates while offline.", "当前离线或网络超时，暂时无法检查更新。");
                    _showStatusNotice("\uE7BA", L.CheckForUpdates, subtitle, true);
                }
                return outcome;
            }

            _cache.RecordSuccess(now, outcome.LatestRelease);
            _recordLegacyCheckUtc(now);

            if (outcome.UpdateAvailable && outcome.LatestRelease is { } manifest)
            {
                UpdateService.SetLatestAvailable(manifest);
                var (availChanged, availSnap) = _state.CompleteManualCheck(manifest);
                if (availChanged) EmitStateChanged(availSnap);
                if (showPaletteOnUpdate) _revealPalette();
            }
            else
            {
                UpdateService.SetLatestAvailable(null);
                var (idleChanged, idleSnap) = _state.CompleteManualCheck(newerRelease: null);
                if (idleChanged) EmitStateChanged(idleSnap);
                _showStatusNotice(
                    "\uE73E",
                    L.T("Winstinct is up to date", "Winstinct 已是最新版本"),
                    $"v{current}",
                    false);
            }

            return outcome;
        }
        finally
        {
            Interlocked.Decrement(ref _checksInFlight);
            EmitStatusChanged();
        }
    }

    /// <summary>
    /// Starts downloading and verifying the offered release inline inside <see cref="UpdatePillControl"/>.
    /// Portable builds or releases missing installer/checksums open <see cref="UpdateWindow"/> instead.
    /// </summary>
    public void StartInlineUpdate()
    {
        var manifest = AvailableRelease;
        if (manifest is null) return;

        var installMode = _installModeProvider();
        var canSilentInstall = manifest.InstallerAsset is not null && manifest.ChecksumsAsset is not null;
        if (installMode == UpdateInstallMode.Portable || !canSilentInstall)
        {
            _openDetailsWindow(manifest, _currentVersionProvider(), null, _stagedPackage);
            return;
        }

        if (_stagedPackage is { } existing
            && existing.Manifest.Version.Equals(manifest.Version)
            && File.Exists(existing.InstallerPath))
        {
            var (readyChanged, readySnap) = _state.MarkReadyToRestart(manifest);
            if (readyChanged) EmitStateChanged(readySnap);
            return;
        }

        CancellationTokenSource cts;
        lock (_downloadGate)
        {
            if (_downloadCts is not null || _disposed) return;
            cts = new CancellationTokenSource();
            _downloadCts = cts;
        }

        _stagedPackage = null;
        var (startChanged, startSnap) = _state.BeginDownload(manifest);
        if (startChanged) EmitStateChanged(startSnap);

        _ = RunInlineDownloadAsync(manifest, cts);
    }

    /// <summary>Launches the staged silent installer and exits Winstinct cleanly for restart.</summary>
    public void RestartToApplyUpdate()
    {
        if (_stagedPackage is not { } pkg)
        {
            StartInlineUpdate();
            return;
        }

        try
        {
            _launchInstall(pkg);
        }
        catch (Exception ex)
        {
            Log.Write($"Failed to launch staged update installer: {ex.Message}");
            _stagedPackage = null;
            _state.ClearStagedPackage();
            var (changed, snap) = _state.MarkFailed(pkg.Manifest, ex.Message);
            if (changed) EmitStateChanged(snap);
        }
    }

    /// <summary>
    /// Handles clicking <c>×</c> on the pill: cancels active download back to <c>Available</c>,
    /// or hides the pill for the current session ("Later") without recording a permanent skip.
    /// </summary>
    public void DismissPill()
    {
        var (shouldCancel, changed, snap) = _state.DismissPill();
        if (shouldCancel)
        {
            CancelActiveDownload();
            return;
        }

        if (changed) EmitStateChanged(snap);
    }

    /// <summary>Opens <see cref="UpdateWindow"/> to view release notes, Skip Version, or failure details.</summary>
    public void ShowDetails()
    {
        var snap = _state.Snapshot;
        var manifest = snap.Release ?? AvailableRelease;
        if (manifest is null) return;

        var error = snap.Stage == UpdateBannerStage.Failed ? snap.ErrorMessage : null;
        _openDetailsWindow(manifest, _currentVersionProvider(), error, _stagedPackage);
    }

    /// <summary>Hides the pill if the user permanently skipped <paramref name="version"/> in <see cref="UpdateWindow"/>.</summary>
    public void NotifyVersionSkipped(AppVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var (changed, snap) = _state.NotifyVersionSkipped(version);
        if (changed) EmitStateChanged(snap);
    }

    /// <summary>Forces a specific pill snapshot for deterministic visual verification and headless tests.</summary>
    internal void SetPreviewSnapshot(UpdateBannerSnapshot snapshot)
    {
        var (changed, snap) = _state.SetSnapshotForPreview(snapshot);
        if (changed) EmitStateChanged(snap);
    }

    internal async Task<UpdateCheckOutcome> RunAutomaticStepAsync(CancellationToken ct)
    {
        var current = _currentVersionProvider();
        if (!_isAutomaticEnabled() || ct.IsCancellationRequested)
        {
            return new UpdateCheckOutcome(Succeeded: true, UpdateAvailable: false, CurrentVersion: current);
        }

        var now = _utcNow();
        var anchor = _cache.GetScheduleAnchorUtc(_getLegacyLastCheckUtc());
        var wait = _schedule.TimeUntilNextCheck(anchor, _cache.LastCheckSucceeded, now);
        UpdateCheckOutcome outcome;

        if (wait <= TimeSpan.Zero)
        {
            Interlocked.Increment(ref _checksInFlight);
            EmitStatusChanged();
            try
            {
                outcome = await _fetchLatestAsync(current, _architectureRid, ct).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _checksInFlight);
                EmitStatusChanged();
            }

            if (ct.IsCancellationRequested || !_isAutomaticEnabled())
            {
                return outcome;
            }

            var checkedAt = _utcNow();
            if (outcome.Succeeded)
            {
                _cache.RecordSuccess(checkedAt, outcome.LatestRelease);
                _recordLegacyCheckUtc(checkedAt);
            }
            else
            {
                _cache.RecordFailure(checkedAt);
            }
        }
        else
        {
            var cached = _cache.GetOfferableRelease(current, _architectureRid);
            outcome = new UpdateCheckOutcome(
                Succeeded: true,
                UpdateAvailable: cached is not null,
                CurrentVersion: current,
                LatestRelease: cached);
        }

        if (!ct.IsCancellationRequested && _isAutomaticEnabled())
        {
            OfferCachedReleaseIfEligible();
        }

        return outcome;
    }

    private async Task RunBackgroundLoopAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            if (_startupDelay > TimeSpan.Zero)
            {
                await _delayAsync(_startupDelay, ct).ConfigureAwait(false);
            }

            while (!ct.IsCancellationRequested && !_disposed && _isAutomaticEnabled())
            {
                var outcome = await RunAutomaticStepAsync(ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || _disposed || !_isAutomaticEnabled()) break;

                var anchor = _cache.GetScheduleAnchorUtc(_getLegacyLastCheckUtc());
                var wait = _schedule.TimeUntilNextCheck(anchor, _cache.LastCheckSucceeded, _utcNow());
                if (wait <= TimeSpan.Zero)
                {
                    wait = outcome.Succeeded ? _schedule.Cadence : _schedule.RetryCadence;
                }

                await _delayAsync(wait, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Clean stop or shutdown.
        }
        catch (Exception ex)
        {
            Log.Write($"Background update loop stopped unexpectedly: {ex.Message}");
        }
        finally
        {
            lock (_loopGate)
            {
                if (ReferenceEquals(_autoCts, cts))
                {
                    _autoCts = null;
                    _autoTask = null;
                }
            }
            try { cts.Dispose(); } catch { /* ignored */ }
        }
    }

    private async Task RunInlineDownloadAsync(UpdateReleaseManifest manifest, CancellationTokenSource cts)
    {
        var progress = new SynchronousProgress<UpdateDownloadProgress>(p =>
        {
            if (cts.IsCancellationRequested || _disposed) return;
            switch (p.Stage)
            {
                case UpdateDownloadStage.FetchingChecksums:
                case UpdateDownloadStage.DownloadingInstaller:
                {
                    var (changed, snap) = _state.ReportDownloadProgress(p.BytesReceived, p.TotalBytes);
                    if (changed) EmitStateChanged(snap);
                    break;
                }
                case UpdateDownloadStage.VerifyingChecksum:
                case UpdateDownloadStage.VerifyingSignature:
                {
                    var (changed, snap) = _state.ReportVerifying(p.StatusText);
                    if (changed) EmitStateChanged(snap);
                    break;
                }
            }
        });

        try
        {
            var verified = await _downloadAndVerifyAsync(manifest, progress, cts.Token).ConfigureAwait(false);
            if (_disposed) return;
            if (cts.IsCancellationRequested)
            {
                var (cancelChanged, cancelSnap) = _state.MarkDownloadCancelled(manifest);
                if (cancelChanged) EmitStateChanged(cancelSnap);
                return;
            }

            _stagedPackage = verified;
            var (readyChanged, readySnap) = _state.MarkReadyToRestart(manifest);
            if (readyChanged) EmitStateChanged(readySnap);
        }
        catch (OperationCanceledException)
        {
            if (_disposed) return;
            var (cancelChanged, cancelSnap) = _state.MarkDownloadCancelled(manifest);
            if (cancelChanged) EmitStateChanged(cancelSnap);
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            Log.Write($"Inline update failed: {ex.Message}");
            var (failChanged, failSnap) = _state.MarkFailed(manifest, ex.Message);
            if (failChanged) EmitStateChanged(failSnap);
        }
        finally
        {
            lock (_downloadGate)
            {
                if (ReferenceEquals(_downloadCts, cts))
                {
                    _downloadCts = null;
                }
            }
            cts.Dispose();
        }
    }

    private void OfferCachedReleaseIfEligible()
    {
        if (!_isAutomaticEnabled()) return;
        var current = _currentVersionProvider();
        var offerable = _cache.GetOfferableRelease(current, _architectureRid);
        UpdateService.SetLatestAvailable(offerable);
        if (offerable is null) return;

        var skipped = _isVersionSkipped(offerable.Version);
        var (changed, snap) = _state.OfferBackgroundRelease(offerable, automaticChecksEnabled: true, permanentlySkipped: skipped);
        if (changed) EmitStateChanged(snap);
        EmitStatusChanged();
    }

    private void CancelActiveDownload()
    {
        CancellationTokenSource? cts;
        lock (_downloadGate)
        {
            cts = _downloadCts;
        }
        if (cts is null) return;
        try { cts.Cancel(); } catch { /* ignored */ }
    }

    private void OnCoreSettingsChanged(SettingsDiff diff)
    {
        if (diff.Affects(SettingsSection.General))
        {
            ApplyAutomaticChecking();
        }
    }

    private void EmitStateChanged(UpdateBannerSnapshot snapshot)
    {
        if (_disposed) return;
        StateChanged?.Invoke(snapshot);
        StatusChanged?.Invoke();
    }

    private void EmitStatusChanged()
    {
        if (_disposed) return;
        StatusChanged?.Invoke();
    }

    private static void PostOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_core is not null)
        {
            _core.SettingsChanged -= OnCoreSettingsChanged;
        }

        ApplyAutomaticChecking();
        CancelActiveDownload();
    }

    /// <summary>Synchronous <see cref="IProgress{T}"/> preserving exact stage ordering before returning.</summary>
    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
