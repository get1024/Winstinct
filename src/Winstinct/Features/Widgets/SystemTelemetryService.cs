using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Winstinct.Core.Settings;
using Winstinct.Core.Widgets;
using Windows.Media.Control;

namespace Winstinct.Features.Widgets;

/// <summary>Point-in-time snapshot of system playback state from Windows GSMTC.</summary>
public sealed record NowPlayingSnapshot(
    string Title,
    string Artist,
    bool IsPlaying,
    bool HasSession)
{
    public static readonly NowPlayingSnapshot Empty = new(string.Empty, string.Empty, false, false);
}

/// <summary>Immutable telemetry snapshot rendered by <see cref="WidgetRowView"/> without locking on the UI thread.</summary>
public sealed record TelemetrySnapshot(
    double CpuPercent,
    IReadOnlyList<double> CpuNormalized,
    double MemoryPercent,
    double MemoryUsedGb,
    double MemoryTotalGb,
    IReadOnlyList<double> MemoryNormalized,
    double NetworkDownKBps,
    double NetworkUpKBps,
    IReadOnlyList<double> NetworkNormalized,
    NowPlayingSnapshot NowPlaying,
    WeatherForecast? Weather,
    string WeatherCity);

/// <summary>
/// Lightweight background telemetry collector driving Winstinct's 12-track Liquid Glass widgets:
/// Win32 CPU/Memory/Network 61-sample rolling buffers, WinRT GSMTC Now Playing, and 30-minute cached
/// MET Norway Locationforecast 2.0 weather with graceful offline fallback.
/// </summary>
public sealed class SystemTelemetryService : IDisposable
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan WeatherCacheDuration = TimeSpan.FromMinutes(30);

    private readonly AppCore _core;
    private readonly Lock _gate = new();
    private readonly RollingMetricBuffer _cpuBuffer = new(RollingMetricBuffer.DefaultCapacity);
    private readonly RollingMetricBuffer _memoryBuffer = new(RollingMetricBuffer.DefaultCapacity);
    private readonly RollingMetricBuffer _networkBuffer = new(RollingMetricBuffer.DefaultCapacity);
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _cts = new();
    private readonly Timer _timer;

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    private long _prevNetRx;
    private long _prevNetTx;
    private long _prevNetTicks;
    private bool _hasNetBaseline;

    private double _cpuPercent;
    private double _memoryPercent;
    private double _memoryUsedGb;
    private double _memoryTotalGb;
    private double _netDownKBps;
    private double _netUpKBps;

    private NowPlayingSnapshot _nowPlaying = NowPlayingSnapshot.Empty;
    private WeatherForecast? _weather;
    private string _weatherKey = string.Empty;
    private DateTimeOffset _weatherFetchedUtc = DateTimeOffset.MinValue;
    private int _weatherInFlight;
    private int _mediaInFlight;
    private int _tickCount;
    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Raised whenever fresh telemetry, media, or weather data arrives.</summary>
    public event Action? Updated;

    public SystemTelemetryService(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));

        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Winstinct/1.0 (+https://github.com/get1024/Winstinct)");

        // Capture initial baselines immediately so the very first render has real Memory and CPU/Net readiness.
        SampleCpuAndMemoryAndNetwork();
        _core.SettingsChanged += OnSettingsChanged;

        _timer = new Timer(OnTimerTick, null, TimeSpan.FromMilliseconds(450), SampleInterval);
    }

    public TelemetrySnapshot TakeSnapshot()
    {
        var city = _core.Settings.Widgets.WeatherCity;
        lock (_gate)
        {
            var netPeak = Math.Max(128.0, _networkBuffer.Max * 1.15);
            return new TelemetrySnapshot(
                CpuPercent: _cpuPercent,
                CpuNormalized: _cpuBuffer.NormalizedSamples(0.0, 100.0),
                MemoryPercent: _memoryPercent,
                MemoryUsedGb: _memoryUsedGb,
                MemoryTotalGb: _memoryTotalGb,
                MemoryNormalized: _memoryBuffer.NormalizedSamples(0.0, 100.0),
                NetworkDownKBps: _netDownKBps,
                NetworkUpKBps: _netUpKBps,
                NetworkNormalized: _networkBuffer.NormalizedSamples(0.0, netPeak),
                NowPlaying: _nowPlaying,
                Weather: _weather,
                WeatherCity: string.IsNullOrWhiteSpace(city) ? "Shanghai" : city);
        }
    }

    public async Task<bool> TogglePlayPauseAsync()
    {
        if (IsDisposed) return false;
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager?.GetCurrentSession();
            if (session is null) return false;

            var ok = await session.TryTogglePlayPauseAsync();
            if (ok)
            {
                _ = PollMediaAsync();
            }
            return ok;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _core.SettingsChanged -= OnSettingsChanged;
        try { _timer.Dispose(); } catch { }
        try { _cts.Cancel(); } catch { }
        try { _cts.Dispose(); } catch { }
        try { _http.Dispose(); } catch { }
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (IsDisposed) return;
        var key = BuildWeatherKey(_core.Settings.Widgets);
        bool changed;
        lock (_gate)
        {
            changed = !string.Equals(key, _weatherKey, StringComparison.OrdinalIgnoreCase);
            if (changed) _weatherFetchedUtc = DateTimeOffset.MinValue;
        }
        if (changed)
        {
            _ = RefreshWeatherIfNeededAsync();
        }
    }

    private void OnTimerTick(object? _)
    {
        if (IsDisposed) return;
        if (!_core.Settings.Widgets.Enabled) return;

        SampleCpuAndMemoryAndNetwork();

        var tick = Interlocked.Increment(ref _tickCount);
        if (tick == 1 || tick % 2 == 0)
        {
            _ = PollMediaAsync();
        }

        DateTimeOffset lastWeatherUtc;
        lock (_gate) lastWeatherUtc = _weatherFetchedUtc;
        if (tick == 1 || DateTimeOffset.UtcNow - lastWeatherUtc >= WeatherCacheDuration)
        {
            _ = RefreshWeatherIfNeededAsync();
        }

        NotifyUpdated();
    }

    private void SampleCpuAndMemoryAndNetwork()
    {
        var cpu = SampleCpuPercent();
        var (memPct, memUsedGb, memTotalGb) = SampleMemory();
        var (downKBps, upKBps) = SampleNetworkKBps();

        lock (_gate)
        {
            if (cpu.HasValue)
            {
                _cpuPercent = cpu.Value;
                _cpuBuffer.Push(cpu.Value);
            }

            if (memTotalGb > 0)
            {
                _memoryPercent = memPct;
                _memoryUsedGb = memUsedGb;
                _memoryTotalGb = memTotalGb;
                _memoryBuffer.Push(memPct);
            }

            if (downKBps.HasValue && upKBps.HasValue)
            {
                _netDownKBps = downKBps.Value;
                _netUpKBps = upKBps.Value;
                _networkBuffer.Push(downKBps.Value + upKBps.Value);
            }
        }
    }

    private double? SampleCpuPercent()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return null;
        }

        var idle = ToUInt64(idleFt);
        var kernel = ToUInt64(kernelFt);
        var user = ToUInt64(userFt);

        if (!_hasCpuBaseline)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasCpuBaseline = true;
            return null;
        }

        var idleDelta = idle >= _prevIdle ? idle - _prevIdle : 0UL;
        var kernelDelta = kernel >= _prevKernel ? kernel - _prevKernel : 0UL;
        var userDelta = user >= _prevUser ? user - _prevUser : 0UL;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        var total = kernelDelta + userDelta;
        if (total == 0) return _cpuPercent;

        var busy = total > idleDelta ? total - idleDelta : 0UL;
        return Math.Clamp(100.0 * busy / total, 0.0, 100.0);
    }

    private static (double Percent, double UsedGb, double TotalGb) SampleMemory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
        {
            return (0, 0, 0);
        }

        const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
        var totalGb = status.ullTotalPhys / bytesPerGb;
        var availGb = status.ullAvailPhys / bytesPerGb;
        var usedGb = Math.Max(0.0, totalGb - availGb);
        var pct = Math.Clamp(usedGb / totalGb * 100.0, 0.0, 100.0);
        return (pct, usedGb, totalGb);
    }

    private (double? DownKBps, double? UpKBps) SampleNetworkKBps()
    {
        try
        {
            long rx = 0;
            long tx = 0;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var stats = nic.GetIPStatistics();
                rx += stats.BytesReceived;
                tx += stats.BytesSent;
            }

            var nowTicks = Environment.TickCount64;
            if (!_hasNetBaseline)
            {
                _prevNetRx = rx;
                _prevNetTx = tx;
                _prevNetTicks = nowTicks;
                _hasNetBaseline = true;
                return (0.0, 0.0);
            }

            var elapsedSec = Math.Max(0.1, (nowTicks - _prevNetTicks) / 1000.0);
            var rxDelta = Math.Max(0L, rx - _prevNetRx);
            var txDelta = Math.Max(0L, tx - _prevNetTx);
            _prevNetRx = rx;
            _prevNetTx = tx;
            _prevNetTicks = nowTicks;

            return (rxDelta / 1024.0 / elapsedSec, txDelta / 1024.0 / elapsedSec);
        }
        catch
        {
            return (null, null);
        }
    }

    private async Task PollMediaAsync()
    {
        if (IsDisposed || Interlocked.CompareExchange(ref _mediaInFlight, 1, 0) != 0) return;
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager?.GetCurrentSession();
            if (session is null)
            {
                UpdateNowPlaying(NowPlayingSnapshot.Empty);
                return;
            }

            var playback = session.GetPlaybackInfo();
            var isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var props = await session.TryGetMediaPropertiesAsync();
            var title = props?.Title?.Trim() ?? string.Empty;
            var artist = props?.Artist?.Trim() ?? string.Empty;

            var next = string.IsNullOrEmpty(title) && string.IsNullOrEmpty(artist)
                ? NowPlayingSnapshot.Empty
                : new NowPlayingSnapshot(title, artist, isPlaying, HasSession: true);
            UpdateNowPlaying(next);
        }
        catch
        {
            UpdateNowPlaying(NowPlayingSnapshot.Empty);
        }
        finally
        {
            Interlocked.Exchange(ref _mediaInFlight, 0);
        }
    }

    private void UpdateNowPlaying(NowPlayingSnapshot next)
    {
        bool changed;
        lock (_gate)
        {
            changed = !Equals(_nowPlaying, next);
            _nowPlaying = next;
        }
        if (changed) NotifyUpdated();
    }

    private async Task RefreshWeatherIfNeededAsync()
    {
        if (IsDisposed) return;

        var w = _core.Settings.Widgets;
        var key = BuildWeatherKey(w);
        lock (_gate)
        {
            if (string.Equals(key, _weatherKey, StringComparison.OrdinalIgnoreCase)
                && DateTimeOffset.UtcNow - _weatherFetchedUtc < WeatherCacheDuration)
            {
                return;
            }
        }

        if (Interlocked.CompareExchange(ref _weatherInFlight, 1, 0) != 0) return;
        try
        {
            var lat = Math.Round(Math.Clamp(w.WeatherLatitude, -90.0, 90.0), 4).ToString("0.####", CultureInfo.InvariantCulture);
            var lon = Math.Round(Math.Clamp(w.WeatherLongitude, -180.0, 180.0), 4).ToString("0.####", CultureInfo.InvariantCulture);
            var url = $"https://api.met.no/weatherapi/locationforecast/2.0/compact?lat={lat}&lon={lon}";

            using var resp = await _http.GetAsync(url, _cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                lock (_gate) _weatherFetchedUtc = DateTimeOffset.UtcNow - WeatherCacheDuration + TimeSpan.FromMinutes(3);
                return;
            }

            var json = await resp.Content.ReadAsStringAsync(_cts.Token);
            if (MetNorwayParser.TryParse(json, w.WeatherCity, out var forecast) && forecast is not null)
            {
                lock (_gate)
                {
                    _weather = forecast;
                    _weatherKey = key;
                    _weatherFetchedUtc = DateTimeOffset.UtcNow;
                }
                NotifyUpdated();
            }
        }
        catch
        {
            // Silent offline fallback; retry modestly later without spamming network.
            lock (_gate) _weatherFetchedUtc = DateTimeOffset.UtcNow - WeatherCacheDuration + TimeSpan.FromMinutes(5);
        }
        finally
        {
            Interlocked.Exchange(ref _weatherInFlight, 0);
        }
    }

    private static string BuildWeatherKey(WidgetsSettings w) =>
        $"{w.WeatherCity}|{Math.Round(w.WeatherLatitude, 3).ToString(CultureInfo.InvariantCulture)}|{Math.Round(w.WeatherLongitude, 3).ToString(CultureInfo.InvariantCulture)}";

    private void NotifyUpdated()
    {
        if (IsDisposed) return;
        try { Updated?.Invoke(); } catch { }
    }

    private static ulong ToUInt64(FILETIME ft) =>
        ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
