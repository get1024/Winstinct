using System.Runtime.InteropServices;
using Winstinct.Core.SystemActions;
using Winstinct.Services;

namespace Winstinct.Features.SystemActions;

/// <summary>
/// Safe COM interop for Windows Core Audio (<c>MMDeviceEnumerator</c>, <c>IMMDevice</c>, <c>IAudioEndpointVolume</c>).
/// Reads and mutates master playback volume/mute and default capture microphone mute without external packages,
/// gracefully handling machines with no active audio endpoint.
/// </summary>
public static class CoreAudioInterop
{
    private const uint ClsCtxAll = 23; // CLSCTX_INPROC_SERVER | CLSCTX_INPROC_HANDLER | CLSCTX_LOCAL_SERVER | CLSCTX_REMOTE_SERVER
    private static readonly Guid AudioEndpointVolumeIid = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    /// <summary>Reads the default playback device's normalized volume (<c>[0.0, 1.0]</c>) and mute state.</summary>
    public static bool TryGetMasterVolume(out double level, out bool muted)
    {
        level = 0.0;
        muted = false;

        try
        {
            var outLevel = 0.0;
            var outMuted = false;
            var ok = WithEndpointVolume(EDataFlow.Render, ERole.Multimedia, ERole.Console, volume =>
            {
                if (volume.GetMasterVolumeLevelScalar(out var scalar) < 0) return false;
                if (volume.GetMute(out var isMuted) < 0) return false;

                outLevel = VolumeLevel.Clamp(scalar);
                outMuted = isMuted;
                return true;
            });

            if (ok)
            {
                level = outLevel;
                muted = outMuted;
            }
            return ok;
        }
        catch (COMException ex)
        {
            Log.Write($"core-audio TryGetMasterVolume COMException: 0x{ex.HResult:X8}");
            return false;
        }
        catch (Exception ex)
        {
            Log.Write($"core-audio TryGetMasterVolume failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Sets the default playback device's normalized master volume (<c>[0.0, 1.0]</c>).
    /// Automatically unmutes playback when setting a positive volume level.
    /// </summary>
    public static bool TrySetMasterVolume(double level)
    {
        var clamped = VolumeLevel.Clamp(level);

        try
        {
            return WithEndpointVolume(EDataFlow.Render, ERole.Multimedia, ERole.Console, volume =>
            {
                var hr = volume.SetMasterVolumeLevelScalar((float)clamped, IntPtr.Zero);
                if (hr < 0) return false;

                if (clamped > 0.0)
                {
                    _ = volume.SetMute(false, IntPtr.Zero);
                }

                return true;
            });
        }
        catch (COMException ex)
        {
            Log.Write($"core-audio TrySetMasterVolume COMException: 0x{ex.HResult:X8}");
            return false;
        }
        catch (Exception ex)
        {
            Log.Write($"core-audio TrySetMasterVolume failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Toggles the default playback device's mute state and returns its resulting level and mute flag.</summary>
    public static bool TryToggleMasterMute(out double level, out bool muted)
    {
        level = 0.0;
        muted = false;

        try
        {
            var outLevel = 0.0;
            var outMuted = false;
            var ok = WithEndpointVolume(EDataFlow.Render, ERole.Multimedia, ERole.Console, volume =>
            {
                if (volume.GetMute(out var currentMuted) < 0) return false;
                var nextMuted = !currentMuted;
                if (volume.SetMute(nextMuted, IntPtr.Zero) < 0) return false;

                var scalarHr = volume.GetMasterVolumeLevelScalar(out var scalar);
                outLevel = scalarHr >= 0 ? VolumeLevel.Clamp(scalar) : 0.0;
                outMuted = nextMuted;
                return true;
            });

            if (ok)
            {
                level = outLevel;
                muted = outMuted;
            }
            return ok;
        }
        catch (COMException ex)
        {
            Log.Write($"core-audio TryToggleMasterMute COMException: 0x{ex.HResult:X8}");
            return false;
        }
        catch (Exception ex)
        {
            Log.Write($"core-audio TryToggleMasterMute failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Toggles the default capture (microphone) endpoint's mute state.</summary>
    public static bool TryToggleMicMute(out bool muted)
    {
        return TryToggleMicMute(out _, out muted);
    }

    /// <summary>Toggles the default capture (microphone) endpoint's mute state and returns its normalized gain level.</summary>
    internal static bool TryToggleMicMute(out double level, out bool muted)
    {
        level = 1.0;
        muted = false;

        try
        {
            var outLevel = 1.0;
            var outMuted = false;
            var ok = WithEndpointVolume(EDataFlow.Capture, ERole.Console, ERole.Communications, volume =>
            {
                if (volume.GetMute(out var currentMuted) < 0) return false;
                var nextMuted = !currentMuted;
                if (volume.SetMute(nextMuted, IntPtr.Zero) < 0) return false;

                var scalarHr = volume.GetMasterVolumeLevelScalar(out var scalar);
                outLevel = scalarHr >= 0 ? VolumeLevel.Clamp(scalar) : 1.0;
                outMuted = nextMuted;
                return true;
            });

            if (ok)
            {
                level = outLevel;
                muted = outMuted;
            }
            return ok;
        }
        catch (COMException ex)
        {
            Log.Write($"core-audio TryToggleMicMute COMException: 0x{ex.HResult:X8}");
            return false;
        }
        catch (Exception ex)
        {
            Log.Write($"core-audio TryToggleMicMute failed: {ex.Message}");
            return false;
        }
    }

    private static bool WithEndpointVolume(
        EDataFlow flow,
        ERole primaryRole,
        ERole fallbackRole,
        Func<IAudioEndpointVolume, bool> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            var hr = enumerator.GetDefaultAudioEndpoint(flow, primaryRole, out device);
            if (hr < 0 || device is null)
            {
                ReleaseCom(device);
                device = null;
                hr = enumerator.GetDefaultAudioEndpoint(flow, fallbackRole, out device);
                if (hr < 0 || device is null) return false;
            }

            var iid = AudioEndpointVolumeIid;
            hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var activated);
            if (hr < 0 || activated is not IAudioEndpointVolume endpointVolume)
            {
                ReleaseCom(activated);
                return false;
            }

            volume = endpointVolume;
            return action(volume);
        }
        finally
        {
            ReleaseCom(volume);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    private static void ReleaseCom(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance))
        {
            Marshal.ReleaseComObject(instance);
        }
    }

    // MARK: - Windows Core Audio COM Declarations

    private enum EDataFlow
    {
        Render = 0,
        Capture = 1,
        All = 2,
    }

    private enum ERole
    {
        Console = 0,
        Multimedia = 1,
        Communications = 2,
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-83D3-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IntPtr ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? ppEndpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr pClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            ref Guid iid,
            uint dwClsCtx,
            IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);

        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? ppstrId);

        [PreserveSig]
        int GetState(out uint pdwState);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IntPtr pNotify);

        [PreserveSig]
        int UnregisterControlChangeNotify(IntPtr pNotify);

        [PreserveSig]
        int GetChannelCount(out uint pnChannelCount);

        [PreserveSig]
        int SetMasterVolumeLevel(float fLevelDB, IntPtr pguidEventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);

        [PreserveSig]
        int GetMasterVolumeLevel(out float pfLevelDB);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float pfLevel);

        [PreserveSig]
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, IntPtr pguidEventContext);

        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, IntPtr pguidEventContext);

        [PreserveSig]
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);

        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);

        [PreserveSig]
        int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);

        [PreserveSig]
        int VolumeStepUp(IntPtr pguidEventContext);

        [PreserveSig]
        int VolumeStepDown(IntPtr pguidEventContext);

        [PreserveSig]
        int QueryHardwareSupport(out uint pdwHardwareSupportMask);

        [PreserveSig]
        int GetVolumeRange(out float pflVolumeMindB, out float pflVolumeMaxdB, out float pflVolumeIncrementdB);
    }
}
