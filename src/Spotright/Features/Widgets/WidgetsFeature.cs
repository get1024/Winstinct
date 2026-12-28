using Spotright.Palette;

namespace Spotright.Features.Widgets;

/// <summary>
/// Wires Spotright's 12-track Liquid Glass Dashboard Widget Row and live system telemetry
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
        core.RegisterDisposable(new TelemetryCleanup(service));
        return service;
    }

    public static IPaletteScreen CreateManageScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        var service = _telemetry ?? Attach(core);
        return new ManageWidgetsScreen(core, service, host);
    }

    private sealed class TelemetryCleanup(SystemTelemetryService service) : IDisposable
    {
        public void Dispose()
        {
            if (ReferenceEquals(_telemetry, service))
            {
                _telemetry = null;
            }
            service.Dispose();
        }
    }
}
