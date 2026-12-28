using System.Runtime.InteropServices;
using Winstinct.Core.Dictation;
using Winstinct.Services;

namespace Winstinct.Features.Dictation;

/// <summary>
/// Native Win32 <c>winmm.dll</c> 16 kHz 16-bit mono PCM microphone capture for Winstinct dictation.
/// Uses <c>CALLBACK_EVENT</c> with a dedicated background pump thread so driver callbacks never
/// deadlock on buffer re-queuing or shutdown, and fails gracefully when no microphone is present.
/// </summary>
public sealed partial class WaveInAudioCapture : IDisposable
{
    public const int SampleRateHz = AudioSpectrumAnalyzer.SampleRateHz; // 16_000 Hz
    public const int Channels = 1;
    public const int BitsPerSample = 16;

    private const int BufferDurationMs = 40; // 640 samples / 1280 bytes (~25 Hz updates)
    private const int BufferCount = 4;
    private const int BufferSamples = SampleRateHz * BufferDurationMs / 1000;
    private const int BufferBytes = BufferSamples * (BitsPerSample / 8) * Channels;

    private const uint WaveMapper = unchecked((uint)-1);
    private const ushort WaveFormatPcm = 1;
    private const uint CallbackEvent = 0x00050000;
    private const uint MmSysErrNoError = 0;
    private const uint WhdrDone = 0x00000001;

    private readonly Lock _gate = new();
    private IntPtr _hWaveIn;
    private BufferSlot[]? _buffers;
    private AutoResetEvent? _bufferEvent;
    private ManualResetEvent? _stopEvent;
    private Thread? _workerThread;
    private volatile bool _stopping;
    private bool _isCapturing;
    private bool _disposed;

    /// <summary>Raised on the capture worker thread with normalized <c>[-1, 1]</c> 16 kHz mono PCM samples.</summary>
    public event Action<float[]>? SamplesAvailable;

    /// <summary>True while actively capturing audio from the default input device.</summary>
    public bool IsCapturing
    {
        get
        {
            lock (_gate)
            {
                return _isCapturing;
            }
        }
    }

    /// <summary>Human-readable error description from the most recent failed <see cref="TryStart"/> call.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Opens the default Windows audio capture device at 16 kHz 16-bit mono PCM and starts streaming buffers.
    /// Returns <c>false</c> cleanly (never throwing) if no microphone is connected or the device cannot be opened.
    /// </summary>
    public bool TryStart()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                LastError = "Audio capture has already been disposed.";
                return false;
            }

            if (_isCapturing)
            {
                LastError = null;
                return true;
            }

            LastError = null;
            _stopping = false;

            try
            {
                if (WaveInGetNumDevs() == 0)
                {
                    LastError = "No microphone input device was detected.";
                    Log.Write("dictation waveIn: no capture devices available");
                    return false;
                }

                _bufferEvent = new AutoResetEvent(false);
                _stopEvent = new ManualResetEvent(false);

                var format = new WaveFormatEx
                {
                    FormatTag = WaveFormatPcm,
                    Channels = Channels,
                    SamplesPerSec = SampleRateHz,
                    BitsPerSample = BitsPerSample,
                    BlockAlign = Channels * (BitsPerSample / 8),
                    AvgBytesPerSec = SampleRateHz * Channels * (BitsPerSample / 8),
                    ExtraSize = 0,
                };

                var callbackHandle = _bufferEvent.SafeWaitHandle.DangerousGetHandle();
                var openResult = WaveInOpen(
                    out _hWaveIn,
                    WaveMapper,
                    ref format,
                    callbackHandle,
                    IntPtr.Zero,
                    CallbackEvent);

                if (openResult != MmSysErrNoError || _hWaveIn == IntPtr.Zero)
                {
                    LastError = DescribeMmError("waveInOpen", openResult);
                    Log.Write($"dictation waveIn open failed: {LastError}");
                    CleanupLocked();
                    return false;
                }

                var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
                _buffers = new BufferSlot[BufferCount];

                for (var i = 0; i < BufferCount; i++)
                {
                    var dataPtr = Marshal.AllocHGlobal(BufferBytes);
                    var headerPtr = Marshal.AllocHGlobal((int)headerSize);

                    unsafe
                    {
                        var hdr = (WaveHdr*)headerPtr;
                        *hdr = new WaveHdr
                        {
                            Data = dataPtr,
                            BufferLength = BufferBytes,
                            BytesRecorded = 0,
                            User = (nuint)i,
                            Flags = 0,
                            Loops = 0,
                            Next = IntPtr.Zero,
                            Reserved = 0,
                        };
                    }

                    _buffers[i] = new BufferSlot
                    {
                        DataPtr = dataPtr,
                        HeaderPtr = headerPtr,
                        Prepared = false,
                    };

                    var prepResult = WaveInPrepareHeader(_hWaveIn, headerPtr, headerSize);
                    if (prepResult != MmSysErrNoError)
                    {
                        LastError = DescribeMmError("waveInPrepareHeader", prepResult);
                        Log.Write($"dictation waveIn prepare failed: {LastError}");
                        CleanupLocked();
                        return false;
                    }

                    _buffers[i].Prepared = true;

                    var addResult = WaveInAddBuffer(_hWaveIn, headerPtr, headerSize);
                    if (addResult != MmSysErrNoError)
                    {
                        LastError = DescribeMmError("waveInAddBuffer", addResult);
                        Log.Write($"dictation waveIn addBuffer failed: {LastError}");
                        CleanupLocked();
                        return false;
                    }
                }

                var startResult = WaveInStart(_hWaveIn);
                if (startResult != MmSysErrNoError)
                {
                    LastError = DescribeMmError("waveInStart", startResult);
                    Log.Write($"dictation waveIn start failed: {LastError}");
                    CleanupLocked();
                    return false;
                }

                _isCapturing = true;
                var hWaveIn = _hWaveIn;
                var buffers = _buffers;
                var bufferEvent = _bufferEvent;
                var stopEvent = _stopEvent;

                _workerThread = new Thread(() => CaptureLoop(hWaveIn, buffers, bufferEvent, stopEvent))
                {
                    IsBackground = true,
                    Name = "Winstinct.WaveInCapture",
                };
                _workerThread.Start();

                return true;
            }
            catch (Exception ex)
            {
                LastError = $"Unable to start microphone capture: {ex.Message}";
                Log.Write($"dictation waveIn unexpected start error: {ex.Message}");
                CleanupLocked();
                return false;
            }
        }
    }

    /// <summary>Stops microphone capture cleanly and releases all Win32 <c>waveIn</c> resources.</summary>
    public void Stop()
    {
        Thread? worker;
        lock (_gate)
        {
            if (!_isCapturing && _hWaveIn == IntPtr.Zero && _buffers is null)
            {
                return;
            }

            _stopping = true;
            _isCapturing = false;
            worker = _workerThread;
            _workerThread = null;

            try { _stopEvent?.Set(); }
            catch (ObjectDisposedException) { }
            try { _bufferEvent?.Set(); }
            catch (ObjectDisposedException) { }
        }

        // Wait outside the lock so the worker exits cleanly before we reset/unprepare/close.
        if (worker is not null && worker != Thread.CurrentThread)
        {
            try { worker.Join(TimeSpan.FromMilliseconds(1200)); }
            catch { /* best-effort join */ }
        }

        lock (_gate)
        {
            CleanupLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Stop();
    }

    private void CaptureLoop(
        IntPtr hWaveIn,
        BufferSlot[] buffers,
        AutoResetEvent bufferEvent,
        ManualResetEvent stopEvent)
    {
        var waitHandles = new WaitHandle[] { stopEvent, bufferEvent };
        var headerSize = (uint)Marshal.SizeOf<WaveHdr>();

        while (!_stopping)
        {
            int signaled;
            try
            {
                signaled = WaitHandle.WaitAny(waitHandles, 120);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Write($"dictation waveIn wait error: {ex.Message}");
                break;
            }

            if (signaled == 0 || _stopping)
            {
                break;
            }

            for (var i = 0; i < buffers.Length && !_stopping; i++)
            {
                var slot = buffers[i];
                if (slot.HeaderPtr == IntPtr.Zero || slot.DataPtr == IntPtr.Zero) continue;

                float[]? normalized = null;
                var shouldRequeue = false;

                unsafe
                {
                    var hdr = (WaveHdr*)slot.HeaderPtr;
                    if ((hdr->Flags & WhdrDone) == 0) continue;

                    var bytesRecorded = (int)Math.Min(hdr->BytesRecorded, (uint)BufferBytes);
                    var sampleCount = bytesRecorded / 2;
                    if (sampleCount > 0)
                    {
                        normalized = new float[sampleCount];
                        var pcm = (short*)slot.DataPtr;
                        for (var s = 0; s < sampleCount; s++)
                        {
                            var value = pcm[s] / 32768f;
                            normalized[s] = value < -1f ? -1f : (value > 1f ? 1f : value);
                        }
                    }

                    hdr->BytesRecorded = 0;
                    hdr->Flags &= ~WhdrDone;
                    shouldRequeue = !_stopping;
                }

                if (shouldRequeue)
                {
                    var addResult = WaveInAddBuffer(hWaveIn, slot.HeaderPtr, headerSize);
                    if (addResult != MmSysErrNoError && !_stopping)
                    {
                        Log.Write($"dictation waveIn requeue failed: {DescribeMmError("waveInAddBuffer", addResult)}");
                    }
                }

                if (normalized is not null && !_stopping)
                {
                    try
                    {
                        SamplesAvailable?.Invoke(normalized);
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"dictation waveIn consumer error: {ex.Message}");
                    }
                }
            }
        }
    }

    private void CleanupLocked()
    {
        var headerSize = (uint)Marshal.SizeOf<WaveHdr>();

        if (_hWaveIn != IntPtr.Zero)
        {
            try { _ = WaveInStop(_hWaveIn); }
            catch { }

            try { _ = WaveInReset(_hWaveIn); }
            catch { }
        }

        if (_buffers is not null)
        {
            for (var i = 0; i < _buffers.Length; i++)
            {
                ref var slot = ref _buffers[i];
                if (slot.Prepared && _hWaveIn != IntPtr.Zero && slot.HeaderPtr != IntPtr.Zero)
                {
                    try { _ = WaveInUnprepareHeader(_hWaveIn, slot.HeaderPtr, headerSize); }
                    catch { }
                    slot.Prepared = false;
                }
            }
        }

        if (_hWaveIn != IntPtr.Zero)
        {
            try { _ = WaveInClose(_hWaveIn); }
            catch { }
            _hWaveIn = IntPtr.Zero;
        }

        if (_buffers is not null)
        {
            for (var i = 0; i < _buffers.Length; i++)
            {
                ref var slot = ref _buffers[i];
                if (slot.HeaderPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(slot.HeaderPtr);
                    slot.HeaderPtr = IntPtr.Zero;
                }
                if (slot.DataPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(slot.DataPtr);
                    slot.DataPtr = IntPtr.Zero;
                }
            }
            _buffers = null;
        }

        if (_bufferEvent is not null)
        {
            try { _bufferEvent.Dispose(); }
            catch { }
            _bufferEvent = null;
        }

        if (_stopEvent is not null)
        {
            try { _stopEvent.Dispose(); }
            catch { }
            _stopEvent = null;
        }

        _isCapturing = false;
    }

    private static string DescribeMmError(string apiName, uint code) => code switch
    {
        2 => $"{apiName}: microphone device ID is unavailable (code 2).",
        4 => $"{apiName}: microphone is currently in use by another app (code 4).",
        7 => $"{apiName}: insufficient memory for audio capture (code 7).",
        32 => $"{apiName}: 16 kHz mono PCM format is unsupported by the input device (code 32).",
        _ => $"{apiName} failed with multimedia error code {code}.",
    };

    private struct BufferSlot
    {
        public IntPtr DataPtr;
        public IntPtr HeaderPtr;
        public bool Prepared;
    }

    // MARK: - Win32 Multimedia (winmm.dll) Interop

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nuint User;
        public uint Flags;
        public uint Loops;
        public IntPtr Next;
        public nuint Reserved;
    }

    [LibraryImport("winmm.dll", EntryPoint = "waveInGetNumDevs")]
    private static partial uint WaveInGetNumDevs();

    [LibraryImport("winmm.dll", EntryPoint = "waveInOpen")]
    private static partial uint WaveInOpen(
        out IntPtr hWaveIn,
        uint deviceId,
        ref WaveFormatEx format,
        IntPtr callback,
        IntPtr instance,
        uint flags);

    [LibraryImport("winmm.dll", EntryPoint = "waveInPrepareHeader")]
    private static partial uint WaveInPrepareHeader(IntPtr hWaveIn, IntPtr header, uint headerSize);

    [LibraryImport("winmm.dll", EntryPoint = "waveInUnprepareHeader")]
    private static partial uint WaveInUnprepareHeader(IntPtr hWaveIn, IntPtr header, uint headerSize);

    [LibraryImport("winmm.dll", EntryPoint = "waveInAddBuffer")]
    private static partial uint WaveInAddBuffer(IntPtr hWaveIn, IntPtr header, uint headerSize);

    [LibraryImport("winmm.dll", EntryPoint = "waveInStart")]
    private static partial uint WaveInStart(IntPtr hWaveIn);

    [LibraryImport("winmm.dll", EntryPoint = "waveInStop")]
    private static partial uint WaveInStop(IntPtr hWaveIn);

    [LibraryImport("winmm.dll", EntryPoint = "waveInReset")]
    private static partial uint WaveInReset(IntPtr hWaveIn);

    [LibraryImport("winmm.dll", EntryPoint = "waveInClose")]
    private static partial uint WaveInClose(IntPtr hWaveIn);
}
