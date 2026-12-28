using System.Runtime.CompilerServices;
using Spotright.Core.Calendar;
using Spotright.Palette;

namespace Spotright.Features.Calendar;

/// <summary>
/// Wires Spotright's My Schedule, Create Event, Join Next Meeting, and background
/// <see cref="CalendarSyncService"/> into <see cref="AppCore"/>.
/// </summary>
public static class CalendarFeature
{
    private static readonly ConditionalWeakTable<AppCore, CalendarSyncService> SyncServices = [];

    /// <summary>Starts <see cref="CalendarSyncService"/> and registers its shutdown disposable on <paramref name="core"/>.</summary>
    public static CalendarSyncService Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (SyncServices.TryGetValue(core, out var existing))
        {
            return existing;
        }

        var service = new CalendarSyncService(core);
        SyncServices.AddOrUpdate(core, service);
        core.RegisterDisposable(service);
        service.Start();
        return service;
    }

    /// <summary>Returns the <see cref="CalendarSyncService"/> attached to <paramref name="core"/>, if any.</summary>
    public static CalendarSyncService? GetSyncService(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        return SyncServices.TryGetValue(core, out var service) ? service : null;
    }

    /// <summary>Creates the split-pane My Schedule palette screen.</summary>
    public static IPaletteScreen CreateScheduleScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new ScheduleScreen(core, host, GetSyncService(core));
    }

    /// <summary>Creates the Liquid Glass in-palette Create Event form screen.</summary>
    public static IPaletteScreen CreateEventScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new CreateEventScreen(core, host);
    }

    /// <summary>
    /// Finds the active or starting-soon joinable meeting via
    /// <see cref="CalendarScheduleEngine.GetJoinableMeeting"/> and joins it, or displays a helpful
    /// notice when no qualifying meeting falls within the configured join window.
    /// </summary>
    public static void JoinNextMeeting(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        var nowUtc = DateTimeOffset.UtcNow;
        var windowMinutes = Math.Clamp(core.Settings.Calendar.JoinWindowMinutes, 1, 30);

        var events = GetSyncService(core) is { } sync
            ? sync.GetCombinedEvents(nowUtc.AddHours(-12), nowUtc.AddHours(24), TimeZoneInfo.Local)
            : core.Calendar.GetCombinedLocalEvents(nowUtc.AddHours(-12), nowUtc.AddHours(24), TimeZoneInfo.Local);

        var nextMeeting = CalendarScheduleEngine.GetJoinableMeeting(events, nowUtc, windowMinutes);
        if (nextMeeting is null)
        {
            var message = L.T(
                $"No joinable meeting starting within {windowMinutes} min",
                $"未来 {windowMinutes} 分钟内没有可加入的会议");
            host.ShowNotice(message);
            core.ShowHud?.Invoke("\uE787", L.JoinNextMeeting, message);
            return;
        }

        if (CalendarSyncService.JoinMeeting(core, nextMeeting))
        {
            host.Dismiss();
        }
        else
        {
            host.ShowNotice(L.T("Could not launch meeting link", "无法打开会议链接"), isError: true);
        }
    }
}
