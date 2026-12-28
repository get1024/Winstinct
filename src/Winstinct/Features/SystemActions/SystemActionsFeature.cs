namespace Winstinct.Features.SystemActions;

/// <summary>Composition entry point for Winstinct's 32 Windows System Actions.</summary>
public static class SystemActionsFeature
{
    /// <summary>Wires <see cref="AppCore.SystemActionHandler"/> to <see cref="SystemActionExecutor"/>.</summary>
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.SystemActionHandler = (id, host) => SystemActionExecutor.Execute(core, id, host);
    }
}
