namespace Spotright.Features.DeepLinks;

/// <summary>
/// Entry point wiring HKCU <c>spotright://</c> protocol registration and deep-link dispatch into <see cref="AppCore"/>.
/// </summary>
public static class DeepLinksFeature
{
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        DeepLinkService.EnsureProtocolRegistered();
        core.DeepLinkHandler = (rawUri, host) => DeepLinkService.HandleAsync(core, rawUri, host);
    }
}
