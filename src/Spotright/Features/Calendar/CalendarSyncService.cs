using System.ComponentModel;
using System.Net.Http;
using System.Text;
using Avalonia.Threading;
using Spotright.Core.Calendar;
using Spotright.Core.Launcher;
using Spotright.Core.Settings;
using Spotright.Services;

namespace Spotright.Features.Calendar;

/// <summary>
/// Coordinates local Spotright calendar events, local <c>.ics</c> file feeds, and cached remote
/// <c>.ics</c> subscriptions (15-minute refresh, 6-second timeout, silent offline fallback), and
/// evaluates <see cref="AutoJoinPolicy"/> every 30 seconds.
/// </summary>
public sealed class CalendarSyncService : IDisposable
{
    private static readonly TimeSpan RemoteRefreshInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan AutoJoinTickInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(6);
    private const int MaxRemoteFeedBytes = 5 * 1024 * 1024;

    private readonly AppCore _core;
    private readonly AutoJoinPolicy _autoJoinPolicy;
    private readonly HttpClient _httpClient;
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _disposeToken;
    private readonly DispatcherTimer _timer;
    private readonly Lock _cacheGate = new();
    private readonly Dictionary<string, string> _remoteIcsCache = new(StringComparer.OrdinalIgnoreCase);

    private DateTimeOffset _lastRemoteRefreshUtc = DateTimeOffset.MinValue;
    private int _refreshInFlight;
    private int _disposed;
    private bool _started;

    /// <summary>Raised on the UI thread whenever local events or subscribed feeds change.</summary>
    public event Action? EventsChanged;

    /// <summary>Directory storing cached remote <c>.ics</c> feed payloads for offline startup.</summary>
    public static string FeedCacheDirectory => Path.Combine(AppPaths.Root, "calendar-feeds");

    public CalendarSyncService(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _core = core;
        _disposeToken = _cts.Token;

        var cal = core.Settings.Calendar;
        _autoJoinPolicy = new AutoJoinPolicy(
            joinWindowMinutes: Math.Clamp(cal.JoinWindowMinutes, 1, 30),
            knownServicesOnly: cal.KnownServicesOnly,
            enabled: cal.Enabled && cal.AutoJoinEnabled);

        _httpClient = new HttpClient
        {
            Timeout = HttpTimeout,
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Spotright/1.0");

        _timer = new DispatcherTimer
        {
            Interval = AutoJoinTickInterval,
        };
        _timer.Tick += OnTimerTick;
    }

    /// <summary>Loads disk-cached remote feeds, starts the 30-second scheduler, and triggers an initial background refresh.</summary>
    public void Start()
    {
        if (_started || Volatile.Read(ref _disposed) != 0) return;
        _started = true;

        LoadDiskCache();
        _core.SettingsChanged += OnSettingsChanged;
        _timer.Start();

        if (_core.Settings.Calendar.Enabled)
        {
            _ = RefreshRemoteFeedsAsync(force: false);
        }
    }

    /// <summary>
    /// Combines user-created local events, enabled local <c>.ics</c> files, and cached remote
    /// <c>.ics</c> subscriptions overlapping <c>[windowStartUtc, windowEndUtc]</c>.
    /// </summary>
    public IReadOnlyList<CalendarEvent> GetCombinedEvents(
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc,
        TimeZoneInfo? timeZone = null)
    {
        var tz = timeZone ?? TimeZoneInfo.Local;
        var start = windowStartUtc.ToUniversalTime();
        var end = windowEndUtc.ToUniversalTime();
        if (end < start)
        {
            (start, end) = (end, start);
        }

        var combined = new List<CalendarEvent>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        // 1. User-created local events from LocalCalendarStore
        foreach (var ev in _core.Calendar.GetEvents())
        {
            var overlaps = ev.EndUtc > ev.StartUtc
                ? ev.EndUtc > start && ev.StartUtc < end
                : ev.StartUtc >= start && ev.StartUtc <= end;
            if (overlaps && seenIds.Add(ev.Id))
            {
                combined.Add(ev);
            }
        }

        // 2. Enabled local file-backed .ics feeds
        foreach (var ev in _core.Calendar.LoadLocalIcsFeedEvents(start, end, tz))
        {
            if (seenIds.Add(ev.Id))
            {
                combined.Add(ev);
            }
        }

        // 3. Enabled remote .ics feeds from memory/disk cache
        var remoteFeeds = _core.Calendar.GetFeeds().Where(f => f.IsEnabled && f.IsRemoteUrl).ToArray();
        foreach (var feed in remoteFeeds)
        {
            var rawIcs = GetCachedRemoteIcs(feed.Id);
            if (string.IsNullOrWhiteSpace(rawIcs)) continue;

            try
            {
                var parsed = IcsParser.Parse(
                    rawIcs,
                    start,
                    end,
                    calendarName: feed.Name,
                    colorHex: feed.ColorHex,
                    defaultTimeZone: tz);

                foreach (var ev in parsed)
                {
                    if (seenIds.Add(ev.Id))
                    {
                        combined.Add(ev);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write($"calendar: failed to parse cached feed '{feed.Name}': {ex.Message}");
            }
        }

        combined.Sort(static (a, b) =>
        {
            var cmp = a.StartUtc.CompareTo(b.StartUtc);
            if (cmp != 0) return cmp;
            cmp = a.EndUtc.CompareTo(b.EndUtc);
            if (cmp != 0) return cmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title);
        });

        return combined;
    }

    /// <summary>Returns all combined events spanning the requested <see cref="CalendarSpan"/> with timezone padding.</summary>
    public IReadOnlyList<CalendarEvent> GetEventsForSpan(CalendarSpan span, DateTimeOffset? nowUtc = null)
    {
        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var days = span switch
        {
            CalendarSpan.Today => 1,
            CalendarSpan.TwoDays => 2,
            CalendarSpan.SevenDays => 7,
            _ => 2,
        };

        var windowStart = now.AddDays(-1);
        var windowEnd = now.AddDays(days + 1);
        return GetCombinedEvents(windowStart, windowEnd, TimeZoneInfo.Local);
    }

    /// <summary>Finds the best currently joinable or starting-soon meeting across local and subscribed calendars.</summary>
    public CalendarEvent? GetJoinableMeeting(DateTimeOffset? nowUtc = null)
    {
        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var events = GetCombinedEvents(now.AddHours(-12), now.AddHours(24), TimeZoneInfo.Local);
        var windowMinutes = Math.Clamp(_core.Settings.Calendar.JoinWindowMinutes, 1, 30);
        return CalendarScheduleEngine.GetJoinableMeeting(events, now, windowMinutes);
    }

    /// <summary>Returns true when <paramref name="eventId"/> belongs to the user-editable local calendar store.</summary>
    public bool IsLocalEvent(string eventId) =>
        !string.IsNullOrWhiteSpace(eventId) && _core.Calendar.GetEventById(eventId) is not null;

    /// <summary>Marks an event as already joined so auto-join will not trigger again for it.</summary>
    public void MarkJoined(string eventId)
    {
        if (!string.IsNullOrWhiteSpace(eventId))
        {
            _autoJoinPolicy.MarkJoined(eventId);
        }
    }

    /// <summary>Notifies listeners (such as an open Schedule screen) that events or feeds have changed.</summary>
    public void NotifyEventsChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (Dispatcher.UIThread.CheckAccess())
        {
            EventsChanged?.Invoke();
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (Volatile.Read(ref _disposed) == 0)
                {
                    EventsChanged?.Invoke();
                }
            });
        }
    }

    /// <summary>
    /// Refreshes all enabled remote <c>.ics</c> feeds asynchronously with a 6-second timeout per feed
    /// and silent offline fallback to disk/memory cache. Returns the count of feeds refreshed.
    /// </summary>
    public async Task<int> RefreshRemoteFeedsAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return 0;

        var remoteFeeds = _core.Calendar.GetFeeds().Where(f => f.IsEnabled && f.IsRemoteUrl).ToArray();
        if (remoteFeeds.Length == 0)
        {
            _lastRemoteRefreshUtc = DateTimeOffset.UtcNow;
            if (force) NotifyEventsChanged();
            return 0;
        }

        if (!force && DateTimeOffset.UtcNow - _lastRemoteRefreshUtc < RemoteRefreshInterval)
        {
            return 0;
        }

        if (Interlocked.Exchange(ref _refreshInFlight, 1) != 0)
        {
            return 0;
        }

        var updatedCount = 0;
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeToken, cancellationToken);
            var token = linkedCts.Token;

            foreach (var feed in remoteFeeds)
            {
                if (token.IsCancellationRequested) break;
                var content = await FetchRemoteIcsSafeAsync(feed, token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(content)) continue;

                lock (_cacheGate)
                {
                    _remoteIcsCache[feed.Id] = content;
                }

                WriteDiskCacheSafe(feed.Id, content);
                updatedCount++;
            }

            _lastRemoteRefreshUtc = DateTimeOffset.UtcNow;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Shutting down or cancelled.
        }
        finally
        {
            Interlocked.Exchange(ref _refreshInFlight, 0);
        }

        if (updatedCount > 0 || force)
        {
            NotifyEventsChanged();
        }

        return updatedCount;
    }

    /// <summary>
    /// Joins <paramref name="calendarEvent"/> by launching <c>NativeLaunchUri ?? Url</c> via
    /// <see cref="AppLauncher.Open"/>, optionally opening the Camera preview window first when
    /// <see cref="CalendarSettings.PreMeetingCameraPreview"/> is enabled, and showing a Liquid Glass HUD toast.
    /// </summary>
    public static bool JoinMeeting(AppCore core, CalendarEvent calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(calendarEvent);

        if (calendarEvent.MeetingLink is not { } link)
        {
            return false;
        }

        CalendarFeature.GetSyncService(core)?.MarkJoined(calendarEvent.Id);

        if (core.Settings.Calendar.PreMeetingCameraPreview)
        {
            try
            {
                core.OpenCameraWindow?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Write($"calendar: pre-meeting camera preview failed: {ex.Message}");
            }
        }

        var primaryUri = !string.IsNullOrWhiteSpace(link.NativeLaunchUri) ? link.NativeLaunchUri : link.Url;
        var opened = false;
        try
        {
            AppLauncher.Open(primaryUri);
            opened = true;
        }
        catch (Win32Exception ex) when (!string.Equals(primaryUri, link.Url, StringComparison.OrdinalIgnoreCase))
        {
            Log.Write($"calendar: native URI '{primaryUri}' failed ({ex.Message}); falling back to web URL.");
            try
            {
                AppLauncher.Open(link.Url);
                opened = true;
            }
            catch (Exception fallbackEx)
            {
                Log.Write($"calendar: web fallback join failed: {fallbackEx.Message}");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"calendar: join meeting failed: {ex.Message}");
        }

        if (opened)
        {
            core.ShowHud?.Invoke(
                "\uE717",
                L.T($"Joining {link.DisplayName}", $"正在加入 {link.DisplayName}"),
                calendarEvent.Title);
        }

        return opened;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _core.SettingsChanged -= OnSettingsChanged;

        if (Dispatcher.UIThread.CheckAccess())
        {
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                _timer.Stop();
                _timer.Tick -= OnTimerTick;
            });
        }

        try { _cts.Cancel(); }
        catch { /* shutting down */ }

        _cts.Dispose();
        _httpClient.Dispose();
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (!diff.Affects(SettingsSection.Calendar)) return;

        SyncPolicyFromSettings();
        NotifyEventsChanged();

        if (_core.Settings.Calendar.Enabled)
        {
            _ = RefreshRemoteFeedsAsync(force: false);
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var cal = _core.Settings.Calendar;
        if (!cal.Enabled) return;

        if (DateTimeOffset.UtcNow - _lastRemoteRefreshUtc >= RemoteRefreshInterval)
        {
            _ = RefreshRemoteFeedsAsync(force: false);
        }

        SyncPolicyFromSettings();
        if (!cal.AutoJoinEnabled) return;

        var nowUtc = DateTimeOffset.UtcNow;
        var events = GetCombinedEvents(nowUtc.AddHours(-4), nowUtc.AddHours(2), TimeZoneInfo.Local);
        var dueMeeting = _autoJoinPolicy.SelectNextAutoJoin(events, nowUtc, markAsJoined: true);
        if (dueMeeting is null) return;

        if (cal.AutoJoinConfirm)
        {
            var provider = dueMeeting.MeetingLink?.DisplayName ?? L.T("Meeting", "会议");
            _core.ShowHud?.Invoke(
                "\uE717",
                L.T("Meeting Starting Soon", "会议即将开始"),
                $"{dueMeeting.Title} · {provider}");
        }
        else
        {
            JoinMeeting(_core, dueMeeting);
        }
    }

    private void SyncPolicyFromSettings()
    {
        var cal = _core.Settings.Calendar;
        _autoJoinPolicy.Enabled = cal.Enabled && cal.AutoJoinEnabled;
        _autoJoinPolicy.KnownServicesOnly = cal.KnownServicesOnly;
        _autoJoinPolicy.JoinWindowMinutes = Math.Clamp(cal.JoinWindowMinutes, 1, 30);
    }

    private async Task<string?> FetchRemoteIcsSafeAsync(CalendarFeedSubscription feed, CancellationToken cancellationToken)
    {
        var normalizedUrl = NormalizeFeedUrl(feed.Source);
        if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd("text/calendar, text/plain, */*");

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxRemoteFeedBytes)
            {
                Log.Write($"calendar: skipped oversized remote feed '{feed.Name}'");
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (ms.Length + read > MaxRemoteFeedBytes)
                {
                    Log.Write($"calendar: remote feed '{feed.Name}' exceeded size limit");
                    return null;
                }
                ms.Write(buffer, 0, read);
            }

            var text = Encoding.UTF8.GetString(ms.ToArray());
            if (!text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return text;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
        {
            // Silent offline fallback: preserve previously cached .ics content.
            return null;
        }
    }

    private string? GetCachedRemoteIcs(string feedId)
    {
        lock (_cacheGate)
        {
            if (_remoteIcsCache.TryGetValue(feedId, out var cached))
            {
                return cached;
            }
        }

        var path = CachePathForFeed(feedId);
        if (!File.Exists(path)) return null;

        try
        {
            var text = File.ReadAllText(path);
            lock (_cacheGate)
            {
                _remoteIcsCache[feedId] = text;
            }
            return text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void LoadDiskCache()
    {
        try
        {
            if (!Directory.Exists(FeedCacheDirectory)) return;

            foreach (var feed in _core.Calendar.GetFeeds())
            {
                if (!feed.IsRemoteUrl) continue;
                var path = CachePathForFeed(feed.Id);
                if (!File.Exists(path)) continue;

                try
                {
                    var text = File.ReadAllText(path);
                    lock (_cacheGate)
                    {
                        _remoteIcsCache[feed.Id] = text;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable cache entry.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"calendar: cache preload skipped ({ex.Message})");
        }
    }

    private static void WriteDiskCacheSafe(string feedId, string content)
    {
        try
        {
            Directory.CreateDirectory(FeedCacheDirectory);
            AtomicFile.WriteAllText(CachePathForFeed(feedId), content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"calendar: cache write skipped ({ex.Message})");
        }
    }

    private static string CachePathForFeed(string feedId)
    {
        var sb = new StringBuilder(feedId.Length);
        foreach (var ch in feedId)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        }
        var safeName = sb.Length > 0 ? sb.ToString() : "feed";
        return Path.Combine(FeedCacheDirectory, safeName + ".ics");
    }

    private static string NormalizeFeedUrl(string source)
    {
        var trimmed = source.Trim();
        if (trimmed.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
        {
            return "https://" + trimmed["webcal://".Length..];
        }
        return trimmed;
    }
}
