namespace Winstinct.Core.Updates;

/// <summary>Immutable snapshot of the persisted GitHub Releases update-check cache.</summary>
public sealed record UpdateCheckCacheState(
    DateTimeOffset? LastCheckedUtc,
    DateTimeOffset? LastFailedCheckUtc,
    bool LastCheckSucceeded,
    UpdateReleaseManifest? CachedRelease);

/// <summary>
/// Atomic JSON cache (<c>update-check.json</c>) persisting the last check timestamp, failure retry
/// state, and the most recently discovered release manifest so relaunches within the 12-hour cadence
/// continue to offer a cached newer version without re-querying GitHub.
/// </summary>
public sealed class UpdateCheckCacheStore
{
    private sealed class PersistedAsset
    {
        public string? Name { get; set; }
        public string? DownloadUrl { get; set; }
        public long SizeBytes { get; set; }
        public string? ContentType { get; set; }
    }

    private sealed class PersistedRelease
    {
        public string? Version { get; set; }
        public string? TagName { get; set; }
        public string? Name { get; set; }
        public string? ReleaseNotes { get; set; }
        public string? HtmlUrl { get; set; }
        public DateTimeOffset? PublishedAtUtc { get; set; }
        public bool IsPreRelease { get; set; }
        public bool IsDraft { get; set; }
        public string? ArchitectureRid { get; set; }
        public PersistedAsset? InstallerAsset { get; set; }
        public PersistedAsset? PortableAsset { get; set; }
        public PersistedAsset? ChecksumsAsset { get; set; }
    }

    private sealed class PersistedDocument
    {
        public DateTimeOffset? LastCheckedUtc { get; set; }
        public DateTimeOffset? LastFailedCheckUtc { get; set; }
        public bool? LastCheckSucceeded { get; set; }
        public PersistedRelease? CachedRelease { get; set; }
    }

    private readonly string? _filePath;
    private readonly Lock _gate = new();

    private DateTimeOffset? _lastCheckedUtc;
    private DateTimeOffset? _lastFailedCheckUtc;
    private bool _lastCheckSucceeded = true;
    private UpdateReleaseManifest? _cachedRelease;

    /// <summary>Increments on every persisted mutation.</summary>
    public int Revision { get; private set; }

    public DateTimeOffset? LastCheckedUtc { get { lock (_gate) return _lastCheckedUtc; } }
    public DateTimeOffset? LastFailedCheckUtc { get { lock (_gate) return _lastFailedCheckUtc; } }
    public bool LastCheckSucceeded { get { lock (_gate) return _lastCheckSucceeded; } }
    public UpdateReleaseManifest? CachedRelease { get { lock (_gate) return _cachedRelease; } }

    public UpdateCheckCacheStore(string? filePath = null)
        : this(filePath, JsonFile.ReadOrDefault<PersistedDocument>(filePath, CoreJsonOptions.Indented))
    {
    }

    private UpdateCheckCacheStore(string? filePath, PersistedDocument? doc)
    {
        _filePath = filePath;
        if (doc is null) return;

        _lastCheckedUtc = doc.LastCheckedUtc?.ToUniversalTime();
        _lastFailedCheckUtc = doc.LastFailedCheckUtc?.ToUniversalTime();
        _lastCheckSucceeded = doc.LastCheckSucceeded ?? (_lastFailedCheckUtc is null);
        _cachedRelease = FromPersisted(doc.CachedRelease);
    }

    /// <summary>Returns an immutable snapshot of all cached fields.</summary>
    public UpdateCheckCacheState Snapshot()
    {
        lock (_gate)
        {
            return new UpdateCheckCacheState(
                _lastCheckedUtc,
                _lastFailedCheckUtc,
                _lastCheckSucceeded,
                _cachedRelease);
        }
    }

    /// <summary>
    /// Returns the timestamp governing the next automatic check: <see cref="LastCheckedUtc"/> when the
    /// last attempt succeeded, or <see cref="LastFailedCheckUtc"/> when retrying after a failure.
    /// </summary>
    public DateTimeOffset? GetScheduleAnchorUtc(DateTimeOffset? legacyLastCheckUtc = null)
    {
        lock (_gate)
        {
            if (!_lastCheckSucceeded)
            {
                return _lastFailedCheckUtc ?? _lastCheckedUtc ?? legacyLastCheckUtc;
            }
            return _lastCheckedUtc ?? legacyLastCheckUtc;
        }
    }

    /// <summary>
    /// Returns the cached release if it is eligible and strictly newer than <paramref name="currentVersion"/>
    /// (and matches <paramref name="architectureRid"/> when supplied).
    /// </summary>
    public UpdateReleaseManifest? GetOfferableRelease(AppVersion currentVersion, string? architectureRid = null)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);
        lock (_gate)
        {
            if (_cachedRelease is not { } release) return null;
            if (!IsReleaseEligible(release, currentVersion, architectureRid)) return null;
            return release;
        }
    }

    /// <summary>Returns true when <paramref name="release"/> is non-draft, channel-eligible, architecture-matched, and newer than <paramref name="currentVersion"/>.</summary>
    public static bool IsReleaseEligible(UpdateReleaseManifest release, AppVersion currentVersion, string? architectureRid = null)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(currentVersion);

        if (release.IsDraft) return false;
        if (release.IsPreRelease && !currentVersion.IsPreRelease) return false;
        if (!string.IsNullOrWhiteSpace(architectureRid)
            && !string.Equals(release.ArchitectureRid, architectureRid.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return release.Version > currentVersion;
    }

    /// <summary>Records a successful GitHub Releases check and caches the parsed release manifest atomically.</summary>
    public void RecordSuccess(DateTimeOffset checkedAtUtc, UpdateReleaseManifest? release)
    {
        var utc = checkedAtUtc.ToUniversalTime();
        lock (_gate)
        {
            _lastCheckedUtc = utc;
            _lastFailedCheckUtc = null;
            _lastCheckSucceeded = true;
            _cachedRelease = release;
            CommitUnsafe();
        }
    }

    /// <summary>
    /// Records a failed or offline check attempt so the background loop backs off to the shorter
    /// retry cadence while preserving any previously cached release and last successful check time.
    /// </summary>
    public void RecordFailure(DateTimeOffset attemptedAtUtc)
    {
        var utc = attemptedAtUtc.ToUniversalTime();
        lock (_gate)
        {
            _lastFailedCheckUtc = utc;
            _lastCheckSucceeded = false;
            CommitUnsafe();
        }
    }

    /// <summary>Clears any cached release manifest while keeping check timestamps intact.</summary>
    public void ClearCachedRelease()
    {
        lock (_gate)
        {
            if (_cachedRelease is null) return;
            _cachedRelease = null;
            CommitUnsafe();
        }
    }

    private void CommitUnsafe()
    {
        Revision++;
        if (string.IsNullOrWhiteSpace(_filePath)) return;

        var doc = new PersistedDocument
        {
            LastCheckedUtc = _lastCheckedUtc,
            LastFailedCheckUtc = _lastFailedCheckUtc,
            LastCheckSucceeded = _lastCheckSucceeded,
            CachedRelease = ToPersisted(_cachedRelease),
        };
        JsonFile.TryWrite(_filePath, doc, CoreJsonOptions.Indented);
    }

    private static PersistedRelease? ToPersisted(UpdateReleaseManifest? manifest) =>
        manifest is null
            ? null
            : new PersistedRelease
            {
                Version = manifest.Version.ToString(),
                TagName = manifest.TagName,
                Name = manifest.Name,
                ReleaseNotes = manifest.ReleaseNotes,
                HtmlUrl = manifest.HtmlUrl,
                PublishedAtUtc = manifest.PublishedAtUtc,
                IsPreRelease = manifest.IsPreRelease,
                IsDraft = manifest.IsDraft,
                ArchitectureRid = manifest.ArchitectureRid,
                InstallerAsset = ToPersistedAsset(manifest.InstallerAsset),
                PortableAsset = ToPersistedAsset(manifest.PortableAsset),
                ChecksumsAsset = ToPersistedAsset(manifest.ChecksumsAsset),
            };

    private static PersistedAsset? ToPersistedAsset(UpdateAsset? asset) =>
        asset is null
            ? null
            : new PersistedAsset
            {
                Name = asset.Name,
                DownloadUrl = asset.DownloadUrl,
                SizeBytes = asset.SizeBytes,
                ContentType = asset.ContentType,
            };

    private static UpdateReleaseManifest? FromPersisted(PersistedRelease? persisted)
    {
        if (persisted is null) return null;
        if (!AppVersion.TryParse(persisted.Version ?? persisted.TagName, out var version) || version is null)
        {
            return null;
        }
        var tagName = string.IsNullOrWhiteSpace(persisted.TagName) ? $"v{version}" : persisted.TagName.Trim();
        var rid = string.IsNullOrWhiteSpace(persisted.ArchitectureRid) ? "win-x64" : persisted.ArchitectureRid.Trim();
        return new UpdateReleaseManifest(
            Version: version,
            TagName: tagName,
            Name: persisted.Name,
            ReleaseNotes: persisted.ReleaseNotes,
            HtmlUrl: IsHttpsUrl(persisted.HtmlUrl) ? persisted.HtmlUrl : null,
            PublishedAtUtc: persisted.PublishedAtUtc?.ToUniversalTime(),
            IsPreRelease: persisted.IsPreRelease || version.IsPreRelease,
            IsDraft: persisted.IsDraft,
            ArchitectureRid: rid,
            InstallerAsset: FromPersistedAsset(persisted.InstallerAsset),
            PortableAsset: FromPersistedAsset(persisted.PortableAsset),
            ChecksumsAsset: FromPersistedAsset(persisted.ChecksumsAsset));
    }

    private static UpdateAsset? FromPersistedAsset(PersistedAsset? persisted)
    {
        if (persisted is null
            || string.IsNullOrWhiteSpace(persisted.Name)
            || !IsHttpsUrl(persisted.DownloadUrl))
        {
            return null;
        }
        return new UpdateAsset(
            persisted.Name.Trim(),
            persisted.DownloadUrl!.Trim(),
            Math.Max(0, persisted.SizeBytes),
            persisted.ContentType);
    }

    private static bool IsHttpsUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrEmpty(uri.Host);
}
