namespace Winstinct.Core.Updates;

/// <summary>Lifecycle stage of the Tinycast-style inline update pill.</summary>
public enum UpdateBannerStage
{
    Idle,
    Checking,
    Available,
    Downloading,
    Verifying,
    ReadyToRestart,
    Failed,
}

/// <summary>Immutable UI snapshot emitted by <see cref="UpdateBannerStateMachine"/>.</summary>
public sealed record UpdateBannerSnapshot(
    UpdateBannerStage Stage,
    UpdateReleaseManifest? Release = null,
    long BytesReceived = 0,
    long TotalBytes = 0,
    string? PhaseDetail = null,
    string? ErrorMessage = null)
{
    public static readonly UpdateBannerSnapshot Empty = new(UpdateBannerStage.Idle);

    /// <summary>True whenever the inline update pill should be rendered in the palette.</summary>
    public bool IsVisible => Stage is
        UpdateBannerStage.Available
        or UpdateBannerStage.Downloading
        or UpdateBannerStage.Verifying
        or UpdateBannerStage.ReadyToRestart
        or UpdateBannerStage.Failed;

    /// <summary>Download completion ratio in <c>[0, 1]</c> while downloading a known-size installer.</summary>
    public double? DownloadFraction =>
        Stage == UpdateBannerStage.Downloading && TotalBytes > 0
            ? Math.Clamp((double)BytesReceived / TotalBytes, 0.0, 1.0)
            : null;

    /// <summary>Rounded integer download percentage in <c>[0, 100]</c> while downloading a known-size installer.</summary>
    public int? DownloadPercent =>
        DownloadFraction is { } fraction
            ? Math.Clamp((int)Math.Round(fraction * 100.0), 0, 100)
            : null;
}

/// <summary>Result of requesting a manual check against the current banner state.</summary>
public enum ManualCheckStartAction
{
    /// <summary>Proceed with a live GitHub Releases query.</summary>
    StartNetworkCheck,

    /// <summary>An update is already downloading, verifying, or staged — reveal the pill instead of discarding it.</summary>
    RevealActivePill,

    /// <summary>A manual check is already in flight.</summary>
    AlreadyChecking,
}

/// <summary>
/// Pure, thread-safe state machine governing Tinycast-style update pill transitions, per-launch
/// offer deduplication (<see cref="AnnouncedVersion"/>), and session-only dismiss ("Later") semantics.
/// </summary>
public sealed class UpdateBannerStateMachine
{
    private readonly Lock _gate = new();
    private UpdateBannerSnapshot _snapshot = UpdateBannerSnapshot.Empty;
    private AppVersion? _announcedVersion;
    private UpdateReleaseManifest? _stagedRelease;

    public UpdateBannerSnapshot Snapshot { get { lock (_gate) return _snapshot; } }
    public AppVersion? AnnouncedVersion { get { lock (_gate) return _announcedVersion; } }
    public bool HasStagedPackage { get { lock (_gate) return _stagedRelease is not null; } }

    /// <summary>
    /// Evaluates whether a manual "Check for Updates" should hit GitHub or simply reveal an active
    /// download/staged update pill (never discarding work in progress).
    /// </summary>
    public (ManualCheckStartAction Action, bool Changed, UpdateBannerSnapshot Snapshot) BeginManualCheck()
    {
        lock (_gate)
        {
            if (_stagedRelease is { } staged)
            {
                var next = new UpdateBannerSnapshot(UpdateBannerStage.ReadyToRestart, staged);
                var changed = SetUnsafe(next);
                return (ManualCheckStartAction.RevealActivePill, changed, _snapshot);
            }

            switch (_snapshot.Stage)
            {
                case UpdateBannerStage.Downloading:
                case UpdateBannerStage.Verifying:
                case UpdateBannerStage.ReadyToRestart:
                    return (ManualCheckStartAction.RevealActivePill, false, _snapshot);
                case UpdateBannerStage.Checking:
                    return (ManualCheckStartAction.AlreadyChecking, false, _snapshot);
                default:
                    var changed = SetUnsafe(new UpdateBannerSnapshot(UpdateBannerStage.Checking, _snapshot.Release));
                    return (ManualCheckStartAction.StartNetworkCheck, changed, _snapshot);
            }
        }
    }

    /// <summary>Completes a manual check. A newer release always displays the pill even if previously hidden.</summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) CompleteManualCheck(UpdateReleaseManifest? newerRelease)
    {
        lock (_gate)
        {
            if (_stagedRelease is not null
                || _snapshot.Stage is UpdateBannerStage.Downloading or UpdateBannerStage.Verifying or UpdateBannerStage.ReadyToRestart)
            {
                return (false, _snapshot);
            }

            if (newerRelease is not null)
            {
                _announcedVersion = newerRelease.Version;
                var changed = SetUnsafe(new UpdateBannerSnapshot(UpdateBannerStage.Available, newerRelease));
                return (changed, _snapshot);
            }

            var cleared = SetUnsafe(UpdateBannerSnapshot.Empty);
            return (cleared, _snapshot);
        }
    }

    /// <summary>
    /// Offers a release discovered in the background (or loaded from cache). Enforces automatic-check
    /// enablement, permanent skip, active download protection, and once-per-version-per-launch deduplication.
    /// </summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) OfferBackgroundRelease(
        UpdateReleaseManifest release,
        bool automaticChecksEnabled,
        bool permanentlySkipped)
    {
        ArgumentNullException.ThrowIfNull(release);
        lock (_gate)
        {
            if (!automaticChecksEnabled || permanentlySkipped || _stagedRelease is not null)
            {
                return (false, _snapshot);
            }

            if (_announcedVersion is not null && _announcedVersion.Equals(release.Version))
            {
                return (false, _snapshot);
            }

            if (_snapshot.Stage is UpdateBannerStage.Checking
                or UpdateBannerStage.Downloading
                or UpdateBannerStage.Verifying
                or UpdateBannerStage.ReadyToRestart)
            {
                return (false, _snapshot);
            }

            _announcedVersion = release.Version;
            var changed = SetUnsafe(new UpdateBannerSnapshot(UpdateBannerStage.Available, release));
            return (changed, _snapshot);
        }
    }

    /// <summary>Transitions to the inline downloading state for <paramref name="release"/>.</summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) BeginDownload(UpdateReleaseManifest release)
    {
        ArgumentNullException.ThrowIfNull(release);
        lock (_gate)
        {
            _stagedRelease = null;
            var total = release.InstallerAsset?.SizeBytes ?? 0;
            var changed = SetUnsafe(new UpdateBannerSnapshot(
                UpdateBannerStage.Downloading,
                release,
                BytesReceived: 0,
                TotalBytes: total));
            return (changed, _snapshot);
        }
    }

    /// <summary>Updates byte progress while downloading.</summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) ReportDownloadProgress(long bytesReceived, long totalBytes)
    {
        lock (_gate)
        {
            if (_snapshot.Stage != UpdateBannerStage.Downloading)
            {
                return (false, _snapshot);
            }

            var safeReceived = Math.Max(0, bytesReceived);
            var safeTotal = Math.Max(0, totalBytes);
            var changed = SetUnsafe(_snapshot with
            {
                BytesReceived = safeReceived,
                TotalBytes = safeTotal,
            });
            return (changed, _snapshot);
        }
    }

    /// <summary>Transitions from downloading to SHA-256 / Authenticode verification.</summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) ReportVerifying(string? phaseDetail = null)
    {
        lock (_gate)
        {
            if (_snapshot.Stage is not (UpdateBannerStage.Downloading or UpdateBannerStage.Verifying))
            {
                return (false, _snapshot);
            }

            var changed = SetUnsafe(_snapshot with
            {
                Stage = UpdateBannerStage.Verifying,
                PhaseDetail = phaseDetail,
            });
            return (changed, _snapshot);
        }
    }

    /// <summary>Records that the verified installer is staged locally and ready for silent restart.</summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) MarkReadyToRestart(UpdateReleaseManifest release)
    {
        ArgumentNullException.ThrowIfNull(release);
        lock (_gate)
        {
            _stagedRelease = release;
            var changed = SetUnsafe(new UpdateBannerSnapshot(UpdateBannerStage.ReadyToRestart, release));
            return (changed, _snapshot);
        }
    }

    /// <summary>Restores the <see cref="UpdateBannerStage.Available"/> offer after user-initiated download cancellation.</summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) MarkDownloadCancelled(UpdateReleaseManifest release)
    {
        ArgumentNullException.ThrowIfNull(release);
        lock (_gate)
        {
            var changed = SetUnsafe(new UpdateBannerSnapshot(UpdateBannerStage.Available, release));
            return (changed, _snapshot);
        }
    }

    /// <summary>Records an inline download, verification, or launch failure.</summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) MarkFailed(UpdateReleaseManifest? release, string errorMessage)
    {
        lock (_gate)
        {
            var target = release ?? _snapshot.Release;
            var changed = SetUnsafe(new UpdateBannerSnapshot(
                UpdateBannerStage.Failed,
                target,
                ErrorMessage: string.IsNullOrWhiteSpace(errorMessage) ? "Update failed." : errorMessage.Trim()));
            return (changed, _snapshot);
        }
    }

    /// <summary>
    /// Handles clicking the pill's <c>×</c> button:
    /// cancels active download/verification (returning <c>ShouldCancelDownload = true</c>),
    /// or hides <c>Available</c>/<c>ReadyToRestart</c>/<c>Failed</c> for the current session without
    /// permanently skipping the version or discarding a staged package.
    /// </summary>
    public (bool ShouldCancelDownload, bool Changed, UpdateBannerSnapshot Snapshot) DismissPill()
    {
        lock (_gate)
        {
            switch (_snapshot.Stage)
            {
                case UpdateBannerStage.Downloading:
                case UpdateBannerStage.Verifying:
                    return (ShouldCancelDownload: true, Changed: false, _snapshot);
                case UpdateBannerStage.Available:
                case UpdateBannerStage.ReadyToRestart:
                case UpdateBannerStage.Failed:
                    var changed = SetUnsafe(UpdateBannerSnapshot.Empty);
                    return (ShouldCancelDownload: false, changed, _snapshot);
                default:
                    return (ShouldCancelDownload: false, Changed: false, _snapshot);
            }
        }
    }

    /// <summary>Hides the pill if the user permanently skipped <paramref name="skippedVersion"/> in <c>UpdateWindow</c>.</summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) NotifyVersionSkipped(AppVersion skippedVersion)
    {
        ArgumentNullException.ThrowIfNull(skippedVersion);
        lock (_gate)
        {
            if (_snapshot.Release is { } rel
                && rel.Version.Equals(skippedVersion)
                && _snapshot.Stage is UpdateBannerStage.Available or UpdateBannerStage.Failed)
            {
                var changed = SetUnsafe(UpdateBannerSnapshot.Empty);
                return (changed, _snapshot);
            }
            return (false, _snapshot);
        }
    }

    /// <summary>Clears staged-package state if the staged file was removed or failed to launch.</summary>
    public void ClearStagedPackage()
    {
        lock (_gate)
        {
            _stagedRelease = null;
        }
    }

    /// <summary>Forces an explicit snapshot for deterministic visual verification and testing.</summary>
    public (bool Changed, UpdateBannerSnapshot Snapshot) SetSnapshotForPreview(UpdateBannerSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            _stagedRelease = snapshot.Stage == UpdateBannerStage.ReadyToRestart ? snapshot.Release : null;
            var changed = SetUnsafe(snapshot);
            return (changed, _snapshot);
        }
    }

    private bool SetUnsafe(UpdateBannerSnapshot next)
    {
        if (Equals(_snapshot, next)) return false;
        _snapshot = next;
        return true;
    }
}
