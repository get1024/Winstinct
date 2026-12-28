using System.Text.Encodings.Web;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Spotright.Core.Launcher;
using Spotright.Core.Support;
using Spotright.Services;

namespace Spotright.Features.Support;

/// <summary>
/// Wires Spotright's restrained Support Spotright window into <see cref="AppCore.OpenSupportWindow"/>,
/// tracks non-intrusive <see cref="SupportReminderSchedule"/> usage state, and registers shutdown cleanup.
/// </summary>
public static class SupportFeature
{
    private static readonly Lock StateGate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static SupportWindow? _window;

    private static string StatePath => Path.Combine(AppPaths.Root, "support-state.json");

    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        RecordLaunchSafe();
        core.OpenSupportWindow = () => Dispatcher.UIThread.Post(() => ShowOrFocus(core));
        core.RegisterDisposable(new SupportWindowCleanup());
    }

    public static SupportWindow ShowOrFocus(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (_window is null || !_window.IsOpen)
        {
            _window = new SupportWindow(core);
            _window.Closed += (_, _) => _window = null;
            _window.Show();
            _window.Activate();
            return _window;
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }
        _window.Show();
        _window.Activate();
        return _window;
    }

    public static Task RenderPreviewPngAsync(AppCore core, string path, bool isDark) =>
        SupportWindow.RenderPreviewPngAsync(core, path, isDark);

    internal static SupportReminderState LoadState()
    {
        lock (StateGate)
        {
            return LoadStateLocked();
        }
    }

    internal static void MarkSupported()
    {
        lock (StateGate)
        {
            var next = SupportReminderSchedule.MarkSupported(LoadStateLocked());
            SaveStateLocked(next);
        }
    }

    internal static void MarkDismissed()
    {
        lock (StateGate)
        {
            var next = SupportReminderSchedule.MarkDismissed(LoadStateLocked());
            SaveStateLocked(next);
        }
    }

    private static void RecordLaunchSafe()
    {
        try
        {
            lock (StateGate)
            {
                var existed = File.Exists(StatePath);
                var current = LoadStateLocked();
                var next = existed ? SupportReminderSchedule.RecordLaunch(current) : current;
                SaveStateLocked(next);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"support state update failed: {ex.Message}");
        }
    }

    private static SupportReminderState LoadStateLocked()
    {
        try
        {
            if (File.Exists(StatePath))
            {
                var parsed = JsonSerializer.Deserialize<SupportReminderState>(File.ReadAllText(StatePath), JsonOptions);
                if (parsed is not null) return parsed;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Fall through to clean initial state.
        }

        return SupportReminderState.CreateInitial(DateTimeOffset.UtcNow);
    }

    private static void SaveStateLocked(SupportReminderState state)
    {
        try
        {
            AtomicFile.WriteAllText(StatePath, JsonSerializer.Serialize(state, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"support state save failed: {ex.Message}");
        }
    }

    private sealed class SupportWindowCleanup : IDisposable
    {
        public void Dispose()
        {
            if (_window is { IsOpen: true } win)
            {
                Dispatcher.UIThread.Post(() => win.Close());
            }
            _window = null;
        }
    }
}
