namespace Winstinct.Features.HotKeys;

/// <summary>
/// Wires Winstinct's multi-hotkey registry (<see cref="MultiHotKeyService"/>) and optional
/// Hyper Key hook (<see cref="HyperKeyService"/>) onto <see cref="AppCore"/>.
/// </summary>
public static class HotKeysFeature
{
    public static MultiHotKeyService? ActiveMulti { get; private set; }

    public static (MultiHotKeyService Multi, HyperKeyService Hyper) Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        var multi = new MultiHotKeyService(core);
        var hyper = new HyperKeyService(core);

        ActiveMulti = multi;
        core.RegisterDisposable(multi);
        core.RegisterDisposable(hyper);

        return (multi, hyper);
    }
}
