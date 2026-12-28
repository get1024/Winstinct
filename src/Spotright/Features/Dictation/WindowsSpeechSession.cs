using System.Runtime.InteropServices;
using Spotright.Services;
using Windows.Globalization;
using Windows.Media.SpeechRecognition;

namespace Spotright.Features.Dictation;

/// <summary>Outcome returned when starting a <see cref="WindowsSpeechSession"/>.</summary>
public sealed record SpeechStartResult(
    bool Success,
    string? ErrorMessage = null,
    bool IsPrivacyDisabled = false,
    string? SettingsUri = null);

/// <summary>
/// Wraps WinRT <see cref="SpeechRecognizer"/> (<see cref="SpeechContinuousRecognitionSession"/>)
/// for live continuous dictation with language selection, partial hypothesis streaming, final segment
/// emission, and friendly Windows speech/microphone privacy diagnostics.
/// </summary>
public sealed class WindowsSpeechSession : IDisposable
{
    public const string SpeechPrivacySettingsUri = "ms-settings:privacy-speech";
    public const string MicrophonePrivacySettingsUri = "ms-settings:privacy-microphone";

    private const int HResultPrivacyPolicyNotAccepted = unchecked((int)0x80045509);
    private const int HResultAccessDenied = unchecked((int)0x80070005);
    private const int HResultNoCaptureDevice = unchecked((int)0x80045508);

    private readonly string _configuredLanguage;
    private readonly Lock _gate = new();
    private SpeechRecognizer? _recognizer;
    private bool _isRunning;
    private bool _disposed;

    /// <summary>Raised as the user speaks with intermediate in-flight recognition hypotheses.</summary>
    public event Action<string>? PartialTranscript;

    /// <summary>Raised whenever a finalized spoken phrase segment is recognized.</summary>
    public event Action<string>? FinalSegment;

    /// <summary>
    /// Raised when the recognition session encounters a runtime error
    /// (<c>message</c>, <c>isPrivacyDisabled</c>, optional <c>ms-settings:</c> URI).
    /// </summary>
    public event Action<string, bool, string?>? SessionError;

    /// <summary>Raised when the underlying continuous recognition session completes.</summary>
    public event Action? SessionCompleted;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _isRunning;
            }
        }
    }

    public WindowsSpeechSession(string? language)
    {
        _configuredLanguage = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim();
    }

    /// <summary>
    /// Compiles the dictation grammar and starts continuous speech recognition asynchronously.
    /// All WinRT exceptions (including privacy-disabled errors) are caught and returned as a friendly result.
    /// </summary>
    public async Task<SpeechStartResult> StartAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return new SpeechStartResult(false, L.T("Speech session is disposed.", "语音会话已释放。"));
            }
            if (_isRunning)
            {
                return new SpeechStartResult(true);
            }
        }

        SpeechRecognizer? recognizer = null;
        try
        {
            recognizer = CreateRecognizer(_configuredLanguage);
            recognizer.Constraints.Add(new SpeechRecognitionTopicConstraint(
                SpeechRecognitionScenario.Dictation,
                "dictation"));

            var compilation = await recognizer.CompileConstraintsAsync().AsTask(ct).ConfigureAwait(false);
            if (compilation.Status != SpeechRecognitionResultStatus.Success)
            {
                var statusError = DescribeResultStatus(compilation.Status);
                Log.Write($"dictation speech compile failed: {compilation.Status}");
                SafeDisposeRecognizer(recognizer);
                return statusError;
            }

            recognizer.ContinuousRecognitionSession.AutoStopSilenceTimeout = TimeSpan.FromSeconds(20);
            recognizer.HypothesisGenerated += OnHypothesisGenerated;
            recognizer.ContinuousRecognitionSession.ResultGenerated += OnResultGenerated;
            recognizer.ContinuousRecognitionSession.Completed += OnCompleted;

            lock (_gate)
            {
                if (_disposed)
                {
                    UnsubscribeAndDispose(recognizer);
                    return new SpeechStartResult(false, L.T("Speech session was cancelled.", "语音会话已取消。"));
                }
                _recognizer = recognizer;
            }

            await recognizer.ContinuousRecognitionSession
                .StartAsync(SpeechContinuousRecognitionMode.Default)
                .AsTask(ct)
                .ConfigureAwait(false);

            lock (_gate)
            {
                _isRunning = true;
            }

            return new SpeechStartResult(true);
        }
        catch (OperationCanceledException)
        {
            UnsubscribeAndDispose(recognizer);
            return new SpeechStartResult(false, L.T("Dictation cancelled.", "听写已取消。"));
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Write($"dictation speech unauthorized: {ex.Message}");
            UnsubscribeAndDispose(recognizer);
            return new SpeechStartResult(
                false,
                L.T(
                    $"Microphone access is disabled. Open {MicrophonePrivacySettingsUri} to allow Spotright.",
                    $"麦克风访问权限已关闭，请打开 {MicrophonePrivacySettingsUri} 允许访问。"),
                IsPrivacyDisabled: true,
                SettingsUri: MicrophonePrivacySettingsUri);
        }
        catch (COMException ex)
        {
            Log.Write($"dictation speech COMException 0x{ex.HResult:X8}: {ex.Message}");
            UnsubscribeAndDispose(recognizer);
            return ClassifyComException(ex);
        }
        catch (Exception ex)
        {
            Log.Write($"dictation speech start error: {ex.Message}");
            UnsubscribeAndDispose(recognizer);
            return new SpeechStartResult(
                false,
                L.T(
                    $"Windows Speech could not start ({ex.Message}). Check {SpeechPrivacySettingsUri}.",
                    $"Windows 语音识别无法启动（{ex.Message}），请检查 {SpeechPrivacySettingsUri}。"));
        }
    }

    /// <summary>Gracefully stops continuous recognition so any final buffered phrase is emitted.</summary>
    public async Task StopAsync()
    {
        SpeechRecognizer? recognizer;
        lock (_gate)
        {
            recognizer = _recognizer;
            if (!_isRunning || recognizer is null) return;
            _isRunning = false;
        }

        try
        {
            var stopTask = recognizer.ContinuousRecognitionSession.StopAsync().AsTask();
            var completed = await Task.WhenAny(stopTask, Task.Delay(2000)).ConfigureAwait(false);
            if (completed == stopTask)
            {
                await stopTask.ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"dictation speech StopAsync warning: {ex.Message}");
        }
    }

    /// <summary>Immediately cancels continuous recognition without waiting for trailing hypotheses.</summary>
    public async Task CancelAsync()
    {
        SpeechRecognizer? recognizer;
        lock (_gate)
        {
            recognizer = _recognizer;
            if (!_isRunning || recognizer is null) return;
            _isRunning = false;
        }

        try
        {
            var cancelTask = recognizer.ContinuousRecognitionSession.CancelAsync().AsTask();
            var completed = await Task.WhenAny(cancelTask, Task.Delay(1200)).ConfigureAwait(false);
            if (completed == cancelTask)
            {
                await cancelTask.ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"dictation speech CancelAsync warning: {ex.Message}");
        }
    }

    public void Dispose()
    {
        SpeechRecognizer? recognizer;
        bool wasRunning;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            wasRunning = _isRunning;
            _isRunning = false;
            recognizer = _recognizer;
            _recognizer = null;
        }

        if (recognizer is null) return;

        if (wasRunning)
        {
            try
            {
                var cancel = recognizer.ContinuousRecognitionSession.CancelAsync().AsTask();
                cancel.Wait(TimeSpan.FromMilliseconds(400));
            }
            catch
            {
                // Best-effort cancellation during teardown.
            }
        }

        UnsubscribeAndDispose(recognizer);
    }

    private void OnHypothesisGenerated(SpeechRecognizer sender, SpeechRecognitionHypothesisGeneratedEventArgs args)
    {
        try
        {
            var text = args.Hypothesis?.Text;
            if (!string.IsNullOrWhiteSpace(text))
            {
                PartialTranscript?.Invoke(text.Trim());
            }
        }
        catch (Exception ex)
        {
            Log.Write($"dictation hypothesis handler error: {ex.Message}");
        }
    }

    private void OnResultGenerated(
        SpeechContinuousRecognitionSession sender,
        SpeechContinuousRecognitionResultGeneratedEventArgs args)
    {
        try
        {
            if (args.Result is null) return;
            if (args.Result.Status == SpeechRecognitionResultStatus.Success && !string.IsNullOrWhiteSpace(args.Result.Text))
            {
                FinalSegment?.Invoke(args.Result.Text.Trim());
            }
        }
        catch (Exception ex)
        {
            Log.Write($"dictation result handler error: {ex.Message}");
        }
    }

    private void OnCompleted(
        SpeechContinuousRecognitionSession sender,
        SpeechContinuousRecognitionCompletedEventArgs args)
    {
        bool wasRunning;
        lock (_gate)
        {
            wasRunning = _isRunning;
            _isRunning = false;
        }

        try
        {
            if (wasRunning
                && args.Status != SpeechRecognitionResultStatus.Success
                && args.Status != SpeechRecognitionResultStatus.UserCanceled
                && args.Status != SpeechRecognitionResultStatus.PauseLimitExceeded
                && args.Status != SpeechRecognitionResultStatus.TimeoutExceeded)
            {
                var diagnosis = DescribeResultStatus(args.Status);
                SessionError?.Invoke(
                    diagnosis.ErrorMessage ?? L.T("Speech recognition stopped unexpectedly.", "语音识别意外停止。"),
                    diagnosis.IsPrivacyDisabled,
                    diagnosis.SettingsUri);
            }

            SessionCompleted?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Write($"dictation completed handler error: {ex.Message}");
        }
    }

    private static SpeechRecognizer CreateRecognizer(string configuredLanguage)
    {
        if (string.IsNullOrWhiteSpace(configuredLanguage)
            || configuredLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase)
            || configuredLanguage.Equals("system", StringComparison.OrdinalIgnoreCase))
        {
            return new SpeechRecognizer();
        }

        var normalizedTag = NormalizeLanguageTag(configuredLanguage);
        try
        {
            var supported = SpeechRecognizer.SupportedTopicLanguages;
            Language? matched = null;

            foreach (var candidate in supported)
            {
                if (candidate.LanguageTag.Equals(normalizedTag, StringComparison.OrdinalIgnoreCase))
                {
                    matched = candidate;
                    break;
                }
            }

            if (matched is null)
            {
                var prefix = normalizedTag.Split('-')[0] + "-";
                foreach (var candidate in supported)
                {
                    if (candidate.LanguageTag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = candidate;
                        break;
                    }
                }
            }

            if (matched is not null)
            {
                return new SpeechRecognizer(matched);
            }

            return new SpeechRecognizer(new Language(normalizedTag));
        }
        catch (Exception ex)
        {
            Log.Write($"dictation language '{configuredLanguage}' unavailable, falling back to system default: {ex.Message}");
            return new SpeechRecognizer();
        }
    }

    private static string NormalizeLanguageTag(string language) => language.Trim().ToLowerInvariant() switch
    {
        "en" => "en-US",
        "zh" or "zh-hans" or "zh_cn" => "zh-CN",
        "zh-hant" or "zh_tw" => "zh-TW",
        "ja" => "ja-JP",
        "ko" => "ko-KR",
        "de" => "de-DE",
        "fr" => "fr-FR",
        "es" => "es-ES",
        "it" => "it-IT",
        "pt" => "pt-BR",
        "ru" => "ru-RU",
        _ => language.Trim(),
    };

    private static SpeechStartResult ClassifyComException(COMException ex)
    {
        if (ex.HResult == HResultPrivacyPolicyNotAccepted)
        {
            return new SpeechStartResult(
                false,
                L.T(
                    $"Enable Online Speech Recognition in Windows Settings ({SpeechPrivacySettingsUri}).",
                    $"请在 Windows 设置中开启在线语音识别（{SpeechPrivacySettingsUri}）。"),
                IsPrivacyDisabled: true,
                SettingsUri: SpeechPrivacySettingsUri);
        }

        if (ex.HResult == HResultAccessDenied)
        {
            return new SpeechStartResult(
                false,
                L.T(
                    $"Allow microphone access in Windows Privacy Settings ({MicrophonePrivacySettingsUri}).",
                    $"请在 Windows 隐私设置中允许麦克风访问（{MicrophonePrivacySettingsUri}）。"),
                IsPrivacyDisabled: true,
                SettingsUri: MicrophonePrivacySettingsUri);
        }

        if (ex.HResult == HResultNoCaptureDevice)
        {
            return new SpeechStartResult(
                false,
                L.T(
                    "No microphone was found for Windows Speech Recognition.",
                    "未找到可供 Windows 语音识别使用的麦克风。"));
        }

        return new SpeechStartResult(
            false,
            L.T(
                $"Windows Speech failed (0x{ex.HResult:X8}). Verify {SpeechPrivacySettingsUri}.",
                $"Windows 语音识别失败（0x{ex.HResult:X8}），请检查 {SpeechPrivacySettingsUri}。"),
            IsPrivacyDisabled: false,
            SettingsUri: SpeechPrivacySettingsUri);
    }

    private static SpeechStartResult DescribeResultStatus(SpeechRecognitionResultStatus status) => status switch
    {
        SpeechRecognitionResultStatus.TopicLanguageNotSupported => new SpeechStartResult(
            false,
            L.T(
                $"Speech language pack is not installed. Enable Online Speech at {SpeechPrivacySettingsUri}.",
                $"未安装对应的语音语言包，请在 {SpeechPrivacySettingsUri} 开启在线语音识别。"),
            IsPrivacyDisabled: true,
            SettingsUri: SpeechPrivacySettingsUri),
        SpeechRecognitionResultStatus.MicrophoneUnavailable => new SpeechStartResult(
            false,
            L.T(
                $"Microphone is unavailable. Check {MicrophonePrivacySettingsUri}.",
                $"麦克风不可用，请检查 {MicrophonePrivacySettingsUri}。"),
            IsPrivacyDisabled: true,
            SettingsUri: MicrophonePrivacySettingsUri),
        SpeechRecognitionResultStatus.NetworkFailure => new SpeechStartResult(
            false,
            L.T(
                "Windows Online Speech requires an active internet connection.",
                "Windows 在线语音识别需要可用的网络连接。")),
        SpeechRecognitionResultStatus.AudioQualityFailure => new SpeechStartResult(
            false,
            L.T(
                "Microphone audio quality was too low to recognize speech.",
                "麦克风音频信号过弱，无法识别语音。")),
        _ => new SpeechStartResult(
            false,
            L.T(
                $"Windows Speech returned status: {status}.",
                $"Windows 语音识别状态异常：{status}。")),
    };

    private void UnsubscribeAndDispose(SpeechRecognizer? recognizer)
    {
        if (recognizer is null) return;

        try { recognizer.HypothesisGenerated -= OnHypothesisGenerated; }
        catch { }
        try { recognizer.ContinuousRecognitionSession.ResultGenerated -= OnResultGenerated; }
        catch { }
        try { recognizer.ContinuousRecognitionSession.Completed -= OnCompleted; }
        catch { }

        SafeDisposeRecognizer(recognizer);
    }

    private static void SafeDisposeRecognizer(SpeechRecognizer recognizer)
    {
        try { recognizer.Dispose(); }
        catch { }
    }
}
