using Winstinct.Core.Widgets;
using Winstinct.Launcher;
using Winstinct.Palette;

namespace Winstinct.Features.Widgets;

/// <summary>
/// Wires Winstinct's 12-track Liquid Glass Dashboard Widget Row and live system telemetry
/// into <see cref="AppCore.RootWidgetRowProvider"/>.
/// </summary>
public static class WidgetsFeature
{
    private static SystemTelemetryService? _telemetry;

    public static SystemTelemetryService Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        _telemetry?.Dispose();
        var service = new SystemTelemetryService(core);
        _telemetry = service;

        core.RootWidgetRowProvider = (theme, host) => new WidgetRowView(core, service, host, theme);
        core.RegisterDisposable(() =>
        {
            if (ReferenceEquals(_telemetry, service))
            {
                _telemetry = null;
            }
            service.Dispose();
        });
        return service;
    }

    public static IPaletteScreen CreateManageScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        var service = _telemetry ?? Attach(core);
        return new ManageWidgetsScreen(core, service, host);
    }

    internal static string KindGlyph(WidgetKind kind) => kind switch
    {
        WidgetKind.Cpu => "\uE950",
        WidgetKind.Memory => "\uE964",
        WidgetKind.Network => "\uE704",
        WidgetKind.WorldClocks => "\uE823",
        WidgetKind.Weather => "\uE706",
        WidgetKind.Agenda => "\uE787",
        WidgetKind.NowPlaying => "\uE8D6",
        WidgetKind.Notes => "\uE70B",
        WidgetKind.AIUsage => "\uE99A",
        WidgetKind.AIChatSessions => "\uE8BD",
        WidgetKind.FlightTracker => "\uE709",
        WidgetKind.Extension => "\uEA86",
        _ => "\uE80A",
    };

    internal static IconTint KindTint(WidgetKind kind) => kind switch
    {
        WidgetKind.Cpu => IconTint.Cyan,
        WidgetKind.Memory => IconTint.Purple,
        WidgetKind.Network => IconTint.Mint,
        WidgetKind.WorldClocks => IconTint.Blue,
        WidgetKind.Weather => IconTint.Orange,
        WidgetKind.Agenda => IconTint.Mint,
        WidgetKind.NowPlaying => IconTint.Pink,
        WidgetKind.Notes => IconTint.Yellow,
        WidgetKind.AIUsage => IconTint.Purple,
        WidgetKind.AIChatSessions => IconTint.Indigo,
        WidgetKind.FlightTracker => IconTint.Cyan,
        WidgetKind.Extension => IconTint.Orange,
        _ => IconTint.Gray,
    };
}
