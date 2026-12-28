namespace Winstinct.Features.CloudSync;

/// <summary>
/// Wires Winstinct's end-to-end encrypted <see cref="CloudSyncService"/> into <see cref="AppCore.SyncNowHandler"/>
/// and registers its lifecycle with <see cref="AppCore.RegisterDisposable"/>.
/// </summary>
public static class CloudSyncFeature
{
    public static CloudSyncService Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        var service = new CloudSyncService(core);
        core.SyncNowHandler = async manual =>
        {
            await service.SyncAsync(manual).ConfigureAwait(false);
        };
        core.RegisterDisposable(service);
        return service;
    }
}
