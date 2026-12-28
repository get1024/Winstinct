using System.Runtime.CompilerServices;
using Winstinct.Palette;

namespace Winstinct.Features.MCP;

/// <summary>
/// Wires Winstinct's <see cref="MCPClientService"/> lifecycle and split-pane MCP Servers palette screen into <see cref="AppCore"/>.
/// </summary>
public static class MCPFeature
{
    private static readonly ConditionalWeakTable<AppCore, MCPClientService> Clients = new();

    /// <summary>Attaches a shared <see cref="MCPClientService"/> to <paramref name="core"/> and registers shutdown cleanup.</summary>
    public static MCPClientService Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        return GetClient(core);
    }

    /// <summary>Returns the shared <see cref="MCPClientService"/> bound to <paramref name="core"/>.</summary>
    public static MCPClientService GetClient(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (Clients.TryGetValue(core, out var existing))
        {
            return existing;
        }

        var created = new MCPClientService(core);
        Clients.AddOrUpdate(core, created);
        core.RegisterDisposable(created);
        return created;
    }

    /// <summary>Creates the split-pane MCP Servers management &amp; tool inspection palette screen.</summary>
    public static IPaletteScreen CreateServersScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new MCPServersScreen(core, host);
    }

    /// <summary>Creates the in-palette Liquid Glass Add MCP Server form screen.</summary>
    public static IPaletteScreen CreateAddServerScreen(AppCore core, IPaletteHost host, Action? onSaved = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new AddMCPServerScreen(core, host, onSaved);
    }
}
