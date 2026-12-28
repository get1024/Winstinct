using System.Runtime.InteropServices;
using Avalonia.Threading;
using Winstinct.Core.Dictation;
using Winstinct.Core.Settings;
using Winstinct.Core.SystemActions;
using Winstinct.Features.TextInjection;
using Winstinct.Native;
using Winstinct.Services;
using Winstinct.UI;

namespace Winstinct.Features.Dictation;

/// <summary>
/// Coordinates Winstinct live dictation: crash-safe Core Audio output ducking + startup recovery,
/// native 16 kHz <see cref="WaveInAudioCapture"/> feeding the 21-band Liquid Glass HUD and
/// <see cref="SilenceSplitState"/>, <see cref="WindowsSpeechSession"/> recognition, overlap-free
/// transcript merging via <see cref="TranscriptMerger"/>, contextual capitalization via
/// <see cref="ContextualCapitalization"/>, and clipboard/paste delivery.
/// </summary>
public sealed partial class DictationService : IDisposable
{
    private const double DuckTargetLevel = 0.20;
    private const int DuckRampSteps = 5;
    private const int DuckRampStepDelayMs = 18;
    private const uint MbOk = 0x00000000;

    private enum SessionState
    {
        Idle,
        Starting,
        Recording,
        Finalizing,
    }

    private readonly AppCore _core;
    private readonly Lock _stateGate = new();
    private readonly Lock _transcriptGate = new();
    private readonly Lock _chunkerGate = new();
    private readonly SilenceSplitState _silenceSplit = new();

    private SessionState _state = SessionState.Idle;
    private WaveInAudioCapture? _capture;
    private WindowsSpeechSession? _speech;
    private DictationHudWindow? _hud;
    private IntPtr _hudHwnd;
    private CancellationTokenSource? _sessionCts;
    private IntPtr _targetHwnd;
    private string _mergedTranscript = string.Empty;
    private string? _latestPartial;
    private int _completedSpeechChunks;
    private bool _audioDuckedInSession;
    private double _savedVolumeLevel;
    private bool _savedWasMuted;
    private bool _disposed;

    public bool IsActive
    {
        get
        {
            lock (_stateGate)
            {
                return _state is SessionState.Starting or SessionState.Recording or SessionState.Finalizing;
            }
        }
    }

    public DictationService(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
    }

    /// <summary>
    /// Checks <see cref="AppCore.DictationVolume"/> on startup and restores system playback volume/mute
    /// immediately if a prior Winstinct dictation session exited unexpectedly while audio was ducked.
    /// </summary>
    public bool RecoverPendingVolumeRestore()
    {
        if (!_core.DictationVolume.TryGetPendingRestore(out var level, out var wasMuted))
        {
            return false;
        }

        var restored = MasterAudioController.TrySetMasterVolumeAndMute(level, wasMuted);
        _core.DictationVolume.Clear();
        Log.Write($"dictation startup audio recovery: level={level:P0} muted={wasMuted} ok={restored}");
        return restored;
    }

    /// <summary>Starts dictation when idle, or stops and commits the transcript when currently recording.</summary>
    public void Toggle()
    {
        SessionState current;
        lock (_stateGate)
        {
            if (_disposed) return;
            current = _state;
        }

        if (current == SessionState.Idle)
        {
            _ = RunSafelyAsync(() => StartAsync());
        }
        else if (current == SessionState.Recording)
        {
            _ = RunSafelyAsync(() => StopAndCommitAsync());
        }
    }

    /// <summary>Starts a new live dictation session.</summary>
    public async Task StartAsync()
    {
        CancellationTokenSource cts;
        lock (_stateGate)
        {
            if (_disposed || _state != SessionState.Idle) return;
            _state = SessionState.Starting;
            _sessionCts?.Cancel();
            _sessionCts?.Dispose();
            cts = new CancellationTokenSource();
            _sessionCts = cts;
        }

        var settings = _core.Settings.Dictation.Clone();
        var ct = cts.Token;

        lock (_transcriptGate)
        {
            _mergedTranscript = string.Empty;
            _latestPartial = null;
        }

        lock (_chunkerGate)
        {
            _silenceSplit.Reset();
            _completedSpeechChunks = 0;
        }

        // Capture foreground window before showing HUD so Paste can target the active editor reliably.
        _targetHwnd = CaptureTargetWindowHandle();

        try
        {
            if (settings.DuckAudio)
            {
                await TryDuckMasterAudioAsync(ct).ConfigureAwait(false);
            }

            var capture = new WaveInAudioCapture();
            if (!capture.TryStart())
            {
                var micError = capture.LastError ?? L.T("Connect a microphone and try again.", "请连接麦克风后重试。");
                capture.Dispose();
                RestoreDuckedAudioIfNeeded(smooth: false);
                ResetToIdle();
                _core.ShowHud?.Invoke("\uE720", L.T("Microphone Unavailable", "麦克风不可用"), micError);
                return;
            }

            var model = DictationCatalog.FindById(settings.ModelId);
            if (model is not null && model.Engine != DictationEngineKind.WindowsSpeech)
            {
                Log.Write($"dictation model '{model.Id}' ({model.Engine}) uses WindowsSpeechSession fallback until local ONNX runtime is downloaded");
            }

            var speech = new WindowsSpeechSession(settings.Language);
            speech.PartialTranscript += OnPartialTranscript;
            speech.FinalSegment += OnFinalSegment;
            speech.SessionError += OnSpeechError;

            var startResult = await speech.StartAsync(ct).ConfigureAwait(false);
            if (!startResult.Success)
            {
                speech.PartialTranscript -= OnPartialTranscript;
                speech.FinalSegment -= OnFinalSegment;
                speech.SessionError -= OnSpeechError;
                speech.Dispose();
                capture.Dispose();
                RestoreDuckedAudioIfNeeded(smooth: false);
                ResetToIdle();

                var title = startResult.IsPrivacyDisabled
                    ? L.T("Speech Privacy Required", "需要开启语音识别权限")
                    : L.T("Dictation Unavailable", "听写不可用");
                _core.ShowHud?.Invoke("\uE720", title, startResult.ErrorMessage);
                return;
            }

            lock (_stateGate)
            {
                if (_disposed || ct.IsCancellationRequested)
                {
                    speech.Dispose();
                    capture.Dispose();
                    RestoreDuckedAudioIfNeeded(smooth: false);
                    ResetToIdleLocked();
                    return;
                }

                _capture = capture;
                _speech = speech;
                _state = SessionState.Recording;
            }

            capture.SamplesAvailable += OnAudioSamples;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var hud = GetOrCreateHudOnUiThread();
                hud.BeginSession(ResolveTheme(), L.T("Listening…", "正在聆听…"));
                _hudHwnd = hud.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            });

            if (settings.PlaySounds)
            {
                PlayChime();
            }
        }
        catch (OperationCanceledException)
        {
            await CleanupSessionResourcesAsync(cancelSpeech: true).ConfigureAwait(false);
            RestoreDuckedAudioIfNeeded(smooth: false);
            ResetToIdle();
        }
        catch (Exception ex)
        {
            Log.Write($"dictation StartAsync error: {ex.Message}");
            await CleanupSessionResourcesAsync(cancelSpeech: true).ConfigureAwait(false);
            RestoreDuckedAudioIfNeeded(smooth: false);
            ResetToIdle();
            _core.ShowHud?.Invoke("\uE720", L.T("Dictation Failed", "听写启动失败"), ex.Message);
        }
    }

    /// <summary>Stops the active dictation session, formats the merged transcript, and delivers it per settings.</summary>
    public async Task StopAndCommitAsync()
    {
        lock (_stateGate)
        {
            if (_state != SessionState.Recording) return;
            _state = SessionState.Finalizing;
        }

        var settings = _core.Settings.Dictation.Clone();

        try
        {
            Dispatcher.UIThread.Post(() => _hud?.SetProcessingState(L.T("Finalizing…", "正在整理…")));

            // Stop microphone capture and flush any trailing speech segment in the silence splitter.
            StopCapture();
            lock (_chunkerGate)
            {
                var flushed = _silenceSplit.Flush();
                if (flushed is { Length: > 0 })
                {
                    _completedSpeechChunks++;
                }
            }

            // Gracefully stop Windows Speech so the final phrase fires FinalSegment before teardown.
            var speech = DetachSpeechSession();
            if (speech is not null)
            {
                await speech.StopAsync().ConfigureAwait(false);
                UnsubscribeAndDisposeSpeech(speech);
            }

            string rawMerged;
            lock (_transcriptGate)
            {
                rawMerged = _mergedTranscript;
                if (!string.IsNullOrWhiteSpace(_latestPartial))
                {
                    rawMerged = TranscriptMerger.Merge(rawMerged, _latestPartial);
                }
                _mergedTranscript = string.Empty;
                _latestPartial = null;
            }

            var finalText = ContextualCapitalization.Format(
                rawMerged,
                precedingChar: null,
                adaptCapitalization: settings.AdaptCapitalization);

            HideHud();
            await RestoreDuckedAudioAsync(smooth: true).ConfigureAwait(false);
            ResetToIdle();

            if (settings.PlaySounds)
            {
                PlayChime();
            }

            if (string.IsNullOrWhiteSpace(finalText))
            {
                _core.ShowHud?.Invoke("\uE720", L.T("No Speech Detected", "未检测到语音"), null);
                return;
            }

            await DeliverTranscriptAsync(finalText, settings.Destination).ConfigureAwait(false);
            Log.Write($"dictation delivered chars={finalText.Length} chunks={_completedSpeechChunks} dest={settings.Destination}");
        }
        catch (Exception ex)
        {
            Log.Write($"dictation StopAndCommitAsync error: {ex.Message}");
            await CleanupSessionResourcesAsync(cancelSpeech: true).ConfigureAwait(false);
            HideHud();
            RestoreDuckedAudioIfNeeded(smooth: false);
            ResetToIdle();
        }
    }

    /// <summary>Cancels the active dictation session immediately, discarding any captured speech.</summary>
    public async Task CancelAsync()
    {
        lock (_stateGate)
        {
            if (_state == SessionState.Idle) return;
            _state = SessionState.Finalizing;
            try { _sessionCts?.Cancel(); }
            catch { }
        }

        try
        {
            lock (_transcriptGate)
            {
                _mergedTranscript = string.Empty;
                _latestPartial = null;
            }

            lock (_chunkerGate)
            {
                _silenceSplit.Reset();
                _completedSpeechChunks = 0;
            }

            await CleanupSessionResourcesAsync(cancelSpeech: true).ConfigureAwait(false);
            HideHud();
        }
        finally
        {
            RestoreDuckedAudioIfNeeded(smooth: false);
            ResetToIdle();
        }
    }

    public void Dispose()
    {
        DictationHudWindow? hud;
        WaveInAudioCapture? capture;
        WindowsSpeechSession? speech;
        CancellationTokenSource? cts;

        lock (_stateGate)
        {
            if (_disposed) return;
            _disposed = true;
            _state = SessionState.Idle;

            cts = _sessionCts;
            _sessionCts = null;

            capture = _capture;
            _capture = null;

            speech = _speech;
            _speech = null;

            hud = _hud;
            _hud = null;
        }

        try { cts?.Cancel(); }
        catch { }
        try { cts?.Dispose(); }
        catch { }

        if (capture is not null)
        {
            capture.SamplesAvailable -= OnAudioSamples;
            capture.Dispose();
        }

        if (speech is not null)
        {
            UnsubscribeAndDisposeSpeech(speech);
        }

        // Always restore master volume synchronously on Dispose so audio is never left ducked.
        RestoreDuckedAudioIfNeeded(smooth: false);

        if (hud is not null)
        {
            Dispatcher.UIThread.Post(() => hud.Shutdown());
        }
    }

    // MARK: - Audio & Speech Callbacks

    private void OnAudioSamples(float[] samples)
    {
        if (samples.Length == 0) return;

        var hud = _hud;
        hud?.PushAudioSamples(samples);

        lock (_chunkerGate)
        {
            var chunks = _silenceSplit.Push(samples);
            if (chunks.Count > 0)
            {
                _completedSpeechChunks += chunks.Count;
            }
        }
    }

    private void OnPartialTranscript(string partial)
    {
        string preview;
        lock (_transcriptGate)
        {
            _latestPartial = partial;
            preview = string.IsNullOrEmpty(_mergedTranscript)
                ? partial
                : TranscriptMerger.Merge(_mergedTranscript, partial);
        }

        _hud?.UpdateCaption(preview);
    }

    private void OnFinalSegment(string segment)
    {
        string merged;
        lock (_transcriptGate)
        {
            _mergedTranscript = TranscriptMerger.Merge(_mergedTranscript, segment);
            _latestPartial = null;
            merged = _mergedTranscript;
        }

        _hud?.UpdateCaption(merged);
    }

    private void OnSpeechError(string message, bool isPrivacyDisabled, string? settingsUri)
    {
        Log.Write($"dictation runtime speech error (privacy={isPrivacyDisabled}): {message}");
        _ = RunSafelyAsync(async () =>
        {
            await CancelAsync().ConfigureAwait(false);
            var title = isPrivacyDisabled
                ? L.T("Speech Privacy Required", "需要开启语音识别权限")
                : L.T("Dictation Stopped", "听写已停止");
            _core.ShowHud?.Invoke("\uE720", title, message);
        });
    }

    // MARK: - Audio Ducking & Crash-Safe Restore

    private async Task TryDuckMasterAudioAsync(CancellationToken ct)
    {
        if (!MasterAudioController.TryGetMasterVolume(out var currentLevel, out var wasMuted))
        {
            return;
        }

        // Only duck if output is unmuted and currently above the 20% ducking floor.
        if (wasMuted || currentLevel <= DuckTargetLevel + 0.01)
        {
            return;
        }

        // Persist the pre-duck snapshot atomically BEFORE lowering volume so a crash always restores it.
        _core.DictationVolume.SavePreDuckVolume(currentLevel, wasMuted);
        lock (_stateGate)
        {
            _audioDuckedInSession = true;
            _savedVolumeLevel = currentLevel;
            _savedWasMuted = wasMuted;
        }

        for (var step = 1; step <= DuckRampSteps; step++)
        {
            if (ct.IsCancellationRequested) break;
            var t = step / (double)DuckRampSteps;
            var target = currentLevel + (DuckTargetLevel - currentLevel) * t;
            MasterAudioController.TrySetMasterVolumeAndMute(target, muted: false);
            if (step < DuckRampSteps)
            {
                await Task.Delay(DuckRampStepDelayMs, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task RestoreDuckedAudioAsync(bool smooth)
    {
        double targetLevel;
        bool wasMuted;
        bool shouldRestore;

        lock (_stateGate)
        {
            shouldRestore = _audioDuckedInSession;
            targetLevel = _savedVolumeLevel;
            wasMuted = _savedWasMuted;
            _audioDuckedInSession = false;
        }

        if (!shouldRestore && _core.DictationVolume.TryGetPendingRestore(out var ledgerLevel, out var ledgerMuted))
        {
            shouldRestore = true;
            targetLevel = ledgerLevel;
            wasMuted = ledgerMuted;
        }

        if (!shouldRestore)
        {
            _core.DictationVolume.Clear();
            return;
        }

        try
        {
            if (smooth && !wasMuted && MasterAudioController.TryGetMasterVolume(out var currentLevel, out _))
            {
                for (var step = 1; step <= DuckRampSteps; step++)
                {
                    var t = step / (double)DuckRampSteps;
                    var level = currentLevel + (targetLevel - currentLevel) * t;
                    MasterAudioController.TrySetMasterVolumeAndMute(level, muted: false);
                    if (step < DuckRampSteps)
                    {
                        await Task.Delay(DuckRampStepDelayMs).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                MasterAudioController.TrySetMasterVolumeAndMute(targetLevel, wasMuted);
            }
        }
        finally
        {
            _core.DictationVolume.Clear();
        }
    }

    private void RestoreDuckedAudioIfNeeded(bool smooth)
    {
        _ = smooth;
        double targetLevel;
        bool wasMuted;
        bool shouldRestore;

        lock (_stateGate)
        {
            shouldRestore = _audioDuckedInSession;
            targetLevel = _savedVolumeLevel;
            wasMuted = _savedWasMuted;
            _audioDuckedInSession = false;
        }

        if (!shouldRestore && _core.DictationVolume.TryGetPendingRestore(out var ledgerLevel, out var ledgerMuted))
        {
            shouldRestore = true;
            targetLevel = ledgerLevel;
            wasMuted = ledgerMuted;
        }

        if (!shouldRestore)
        {
            _core.DictationVolume.Clear();
            return;
        }

        try
        {
            MasterAudioController.TrySetMasterVolumeAndMute(targetLevel, wasMuted);
        }
        finally
        {
            _core.DictationVolume.Clear();
        }
    }

    // MARK: - Transcript Delivery

    private async Task DeliverTranscriptAsync(string text, DictationDestination destination)
    {
        switch (destination)
        {
            case DictationDestination.Copy:
                await CopyTextSafelyAsync(text).ConfigureAwait(false);
                _core.ShowHud?.Invoke(
                    "\uE8C8",
                    L.T("Dictation Copied", "听写已复制"),
                    TruncatePreview(text, 44));
                break;

            case DictationDestination.PasteAndCopy:
                await CopyTextSafelyAsync(text).ConfigureAwait(false);
                PasteTranscript(text);
                break;

            case DictationDestination.Paste:
            default:
                PasteTranscript(text);
                break;
        }
    }

    private void PasteTranscript(string text)
    {
        if (_core.PasteText is { } paste)
        {
            paste(text);
            return;
        }

        WindowsTextInjector.PasteToWindow(
            _targetHwnd,
            text,
            beforeClipboardWrite: () => _core.SuppressNextClipboardCapture?.Invoke(),
            restorePreviousClipboard: false);
    }

    private static async Task CopyTextSafelyAsync(string text)
    {
        try
        {
            // WinRT Clipboard (FileEffects.CopyText) requires the STA UI thread.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try
                {
                    FileEffects.CopyText(text);
                }
                catch
                {
                    WindowsTextInjector.TrySetClipboardText(text);
                }
            });
        }
        catch
        {
            WindowsTextInjector.TrySetClipboardText(text);
        }
    }

    // MARK: - Helpers

    private DictationHudWindow GetOrCreateHudOnUiThread()
    {
        if (_hud is null)
        {
            var hud = new DictationHudWindow();
            hud.StopRequested += () => _ = RunSafelyAsync(() => StopAndCommitAsync());
            hud.CancelRequested += () => _ = RunSafelyAsync(() => CancelAsync());
            hud.Closed += (_, _) =>
            {
                lock (_stateGate)
                {
                    if (ReferenceEquals(_hud, hud))
                    {
                        _hud = null;
                        _hudHwnd = IntPtr.Zero;
                    }
                }
            };
            _hud = hud;
        }

        return _hud;
    }

    private void HideHud()
    {
        var hud = _hud;
        if (hud is not null)
        {
            Dispatcher.UIThread.Post(() => hud.HideHud());
        }
    }

    private void StopCapture()
    {
        WaveInAudioCapture? capture;
        lock (_stateGate)
        {
            capture = _capture;
            _capture = null;
        }

        if (capture is not null)
        {
            capture.SamplesAvailable -= OnAudioSamples;
            capture.Dispose();
        }
    }

    private WindowsSpeechSession? DetachSpeechSession()
    {
        lock (_stateGate)
        {
            var speech = _speech;
            _speech = null;
            return speech;
        }
    }

    private async Task CleanupSessionResourcesAsync(bool cancelSpeech)
    {
        StopCapture();
        var speech = DetachSpeechSession();
        if (speech is not null)
        {
            if (cancelSpeech)
            {
                await speech.CancelAsync().ConfigureAwait(false);
            }
            UnsubscribeAndDisposeSpeech(speech);
        }
    }

    private void UnsubscribeAndDisposeSpeech(WindowsSpeechSession speech)
    {
        speech.PartialTranscript -= OnPartialTranscript;
        speech.FinalSegment -= OnFinalSegment;
        speech.SessionError -= OnSpeechError;
        speech.Dispose();
    }

    private void ResetToIdle()
    {
        lock (_stateGate)
        {
            ResetToIdleLocked();
        }
    }

    private void ResetToIdleLocked()
    {
        _state = SessionState.Idle;
        _sessionCts?.Dispose();
        _sessionCts = null;
    }

    private IntPtr CaptureTargetWindowHandle()
    {
        var fg = Win32.GetForegroundWindow();
        var paletteHwnd = _core.Palette?.WindowHandle ?? IntPtr.Zero;
        if (fg != IntPtr.Zero && fg != paletteHwnd && fg != _hudHwnd)
        {
            return fg;
        }

        return _core.Palette?.PreviousForegroundHwnd ?? IntPtr.Zero;
    }

    private PaletteTheme ResolveTheme()
    {
        if (_core.Palette is { } palette) return palette.CurrentTheme;
        return _core.Settings.ThemeMode == ThemeMode.Light ? PaletteTheme.Light : PaletteTheme.Dark;
    }

    private static string TruncatePreview(string text, int maxChars)
    {
        var single = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= maxChars ? single : single[..(maxChars - 1)].TrimEnd() + "…";
    }

    private static void PlayChime()
    {
        try
        {
            _ = MessageBeep(MbOk);
        }
        catch
        {
            // Non-critical audio cue.
        }
    }

    private static async Task RunSafelyAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Write($"dictation background task error: {ex.Message}");
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint uType);

    // MARK: - Local Core Audio COM Helper (exact level + mute save/restore)

    private static class MasterAudioController
    {
        private const uint ClsCtxAll = 23;
        private static readonly Guid AudioEndpointVolumeIid = new("5CDF2C82-841E-4546-9722-0CF74078229A");

        public static bool TryGetMasterVolume(out double level, out bool muted)
        {
            level = 0.0;
            muted = false;

            try
            {
                var outLevel = 0.0;
                var outMuted = false;
                var ok = WithRenderEndpointVolume(volume =>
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
            catch (Exception ex)
            {
                Log.Write($"dictation audio TryGetMasterVolume failed: {ex.Message}");
                return false;
            }
        }

        public static bool TrySetMasterVolumeAndMute(double level, bool muted)
        {
            var clamped = VolumeLevel.Clamp(level);

            try
            {
                return WithRenderEndpointVolume(volume =>
                {
                    if (volume.SetMasterVolumeLevelScalar((float)clamped, IntPtr.Zero) < 0) return false;
                    _ = volume.SetMute(muted, IntPtr.Zero);
                    return true;
                });
            }
            catch (Exception ex)
            {
                Log.Write($"dictation audio TrySetMasterVolumeAndMute failed: {ex.Message}");
                return false;
            }
        }

        private static bool WithRenderEndpointVolume(Func<IAudioEndpointVolume, bool> action)
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioEndpointVolume? volume = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                var hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device);
                if (hr < 0 || device is null)
                {
                    ReleaseCom(device);
                    device = null;
                    hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out device);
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

        private enum EDataFlow { Render = 0 }
        private enum ERole { Console = 0, Multimedia = 1 }

        [ComImport]
        [Guid("BCDE0395-E52F-467C-83D3-C4579291692E")]
        private class MMDeviceEnumeratorComObject { }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IntPtr ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? ppEndpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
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
            [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? ppstrId);
            [PreserveSig] int GetState(out uint pdwState);
        }

        [ComImport]
        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, IntPtr pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, IntPtr pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, IntPtr pguidEventContext);
            [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
            [PreserveSig] int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);
            [PreserveSig] int VolumeStepUp(IntPtr pguidEventContext);
            [PreserveSig] int VolumeStepDown(IntPtr pguidEventContext);
            [PreserveSig] int QueryHardwareSupport(out uint pdwHardwareSupportMask);
            [PreserveSig] int GetVolumeRange(out float pflVolumeMindB, out float pflVolumeMaxdB, out float pflVolumeIncrementdB);
        }
    }
}
