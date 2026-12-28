using Winstinct.Core.Camera;

namespace Winstinct.Core.Tests.Camera;

public sealed class CameraTests
{
    [Fact]
    public void SelectPreferredMatchesPreferredIdThenDefaultThenFirstAndHandlesEmpty()
    {
        var devices = new[]
        {
            new CameraDeviceInfo("cam-integrated", "Integrated HD Webcam", IsDefault: false),
            new CameraDeviceInfo("cam-usb-4k", "USB 4K Studio Cam", IsDefault: true),
            new CameraDeviceInfo("cam-virtual", "Virtual Camera", IsDefault: false),
        };

        // Empty / null returns null.
        Assert.Null(CameraSelectionPolicy.SelectPreferred([], "cam-usb-4k"));
        Assert.Null(CameraSelectionPolicy.SelectPreferred(null, "cam-usb-4k"));

        // Exact & case-insensitive match on preferredId wins over IsDefault.
        var preferred = CameraSelectionPolicy.SelectPreferred(devices, "CAM-VIRTUAL");
        Assert.NotNull(preferred);
        Assert.Equal("cam-virtual", preferred.Id);

        // Missing preferredId falls back to IsDefault.
        var fallbackDefault = CameraSelectionPolicy.SelectPreferred(devices, "cam-unplugged");
        Assert.NotNull(fallbackDefault);
        Assert.Equal("cam-usb-4k", fallbackDefault.Id);

        // Null preferredId picks IsDefault.
        var defaultPick = CameraSelectionPolicy.SelectPreferred(devices, null);
        Assert.NotNull(defaultPick);
        Assert.Equal("cam-usb-4k", defaultPick.Id);

        // When no device is marked IsDefault, falls back to the first available device.
        var noDefaultDevices = new[]
        {
            new CameraDeviceInfo("cam-a", "Camera A", IsDefault: false),
            new CameraDeviceInfo("cam-b", "Camera B", IsDefault: false),
        };
        var firstPick = CameraSelectionPolicy.SelectPreferred(noDefaultDevices, "cam-missing");
        Assert.NotNull(firstPick);
        Assert.Equal("cam-a", firstPick.Id);
    }

    [Fact]
    public void SelectNextCyclesWithWrapAroundAndReconcileStateHandlesUnplug()
    {
        var devices = new[]
        {
            new CameraDeviceInfo("cam-1", "Front Cam", IsDefault: true),
            new CameraDeviceInfo("cam-2", "Desk Cam", IsDefault: false),
            new CameraDeviceInfo("cam-3", "Overhead Cam", IsDefault: false),
        };

        Assert.Equal("cam-2", CameraSelectionPolicy.SelectNext(devices, "cam-1")?.Id);
        Assert.Equal("cam-3", CameraSelectionPolicy.SelectNext(devices, "cam-2")?.Id);
        Assert.Equal("cam-1", CameraSelectionPolicy.SelectNext(devices, "cam-3")?.Id);
        Assert.Null(CameraSelectionPolicy.SelectNext([], "cam-1"));

        var activeState = new CameraState("cam-2", IsMirrored: true, IsActive: true, Width: 1920, Height: 1080);

        // Still connected -> unchanged selection.
        var kept = CameraSelectionPolicy.ReconcileState(activeState, devices);
        Assert.Equal("cam-2", kept.SelectedDeviceId);
        Assert.True(kept.IsActive);

        // Selected camera unplugged -> falls back to default device.
        var remaining = new[] { devices[0], devices[2] };
        var fallback = CameraSelectionPolicy.ReconcileState(activeState, remaining);
        Assert.Equal("cam-1", fallback.SelectedDeviceId);
        Assert.True(fallback.IsActive);

        // All cameras unplugged -> deactivates and clears dimensions.
        var disconnected = CameraSelectionPolicy.ReconcileState(activeState, []);
        Assert.Null(disconnected.SelectedDeviceId);
        Assert.False(disconnected.IsActive);
        Assert.Equal(0, disconnected.Width);
        Assert.Equal(0, disconnected.Height);

        Assert.False(CameraState.Idle.IsActive);
        Assert.True(CameraState.Idle.IsMirrored);
    }
}
