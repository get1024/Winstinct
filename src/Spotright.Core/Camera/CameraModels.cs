namespace Spotright.Core.Camera;

/// <summary>Descriptor for a camera capture device discovered by the host platform.</summary>
public sealed record CameraDeviceInfo(
    string Id,
    string Name,
    bool IsDefault);

/// <summary>Immutable state snapshot of the Spotright camera preview session.</summary>
public sealed record CameraState(
    string? SelectedDeviceId,
    bool IsMirrored,
    bool IsActive,
    int Width,
    int Height)
{
    /// <summary>Default idle camera state before any capture device is started.</summary>
    public static CameraState Idle => new(
        SelectedDeviceId: null,
        IsMirrored: true,
        IsActive: false,
        Width: 0,
        Height: 0);
}

/// <summary>Pure camera device selection and hot-plug reconciliation policy.</summary>
public static class CameraSelectionPolicy
{
    /// <summary>
    /// Selects the preferred camera from <paramref name="devices"/>:
    /// 1) exact match on <paramref name="preferredId"/> (case-insensitive),
    /// 2) first device marked <see cref="CameraDeviceInfo.IsDefault"/>,
    /// 3) first available device, or <see langword="null"/> when empty.
    /// </summary>
    public static CameraDeviceInfo? SelectPreferred(
        IReadOnlyList<CameraDeviceInfo>? devices,
        string? preferredId)
    {
        if (devices is null || devices.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredId))
        {
            var trimmed = preferredId.Trim();
            for (var i = 0; i < devices.Count; i++)
            {
                if (string.Equals(devices[i].Id, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return devices[i];
                }
            }
        }

        for (var i = 0; i < devices.Count; i++)
        {
            if (devices[i].IsDefault)
            {
                return devices[i];
            }
        }

        return devices[0];
    }

    /// <summary>
    /// Cycles to the next camera after <paramref name="currentId"/> (wrapping around to the first device).
    /// Returns <see langword="null"/> when no devices are available.
    /// </summary>
    public static CameraDeviceInfo? SelectNext(
        IReadOnlyList<CameraDeviceInfo>? devices,
        string? currentId)
    {
        if (devices is null || devices.Count == 0)
        {
            return null;
        }

        if (devices.Count == 1 || string.IsNullOrWhiteSpace(currentId))
        {
            return SelectPreferred(devices, currentId);
        }

        var trimmed = currentId.Trim();
        for (var i = 0; i < devices.Count; i++)
        {
            if (string.Equals(devices[i].Id, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return devices[(i + 1) % devices.Count];
            }
        }

        return SelectPreferred(devices, preferredId: null);
    }

    /// <summary>
    /// Reconciles <paramref name="current"/> against the currently connected <paramref name="availableDevices"/>,
    /// falling back to the preferred/default device on unplug or deactivating when no cameras remain.
    /// </summary>
    public static CameraState ReconcileState(
        CameraState current,
        IReadOnlyList<CameraDeviceInfo>? availableDevices)
    {
        ArgumentNullException.ThrowIfNull(current);

        var selected = SelectPreferred(availableDevices, current.SelectedDeviceId);
        if (selected is null)
        {
            return current with
            {
                SelectedDeviceId = null,
                IsActive = false,
                Width = 0,
                Height = 0,
            };
        }

        return current with { SelectedDeviceId = selected.Id };
    }
}
