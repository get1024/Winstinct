using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;
using Winstinct.Core.Clipboard;
using Winstinct.Core.Settings;
using Winstinct.Services;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using CoreClipboardRetention = Winstinct.Core.Clipboard.ClipboardRetention;
using SettingsClipboardRetention = Winstinct.Core.Settings.ClipboardRetention;

namespace Winstinct.Features.Clipboard;

/// <summary>
/// Listens to OS clipboard updates via Win32 <c>AddClipboardFormatListener</c>, captures text, links, colors,
/// images (decoded via SkiaSharp), and files into <see cref="ClipboardStore"/>, optionally runs Windows OCR
/// in the background, prunes expired entries, and provides Win32 clipboard write/paste helpers.
/// </summary>
public sealed class ClipboardMonitorService : IDisposable
{
    private const uint WM_CLIPBOARDUPDATE = 0x031D;

    private const uint CF_DIB = 8;
    private const uint CF_UNICODETEXT = 13;
    private const uint CF_HDROP = 15;
    private const uint CF_DIBV5 = 17;

    private const uint GMEM_MOVEABLE = 0x0002;
    private const uint BI_RGB = 0;
    private const uint BI_BITFIELDS = 3;
    private const uint DROPEFFECT_COPY = 1;

    private const int ClipboardOpenRetries = 10;
    private const int ClipboardRetryDelayMs = 15;
    private const int DefaultSuppressWindowMs = 450;
    private const int MaxFileDropCount = 500;
    private const int MaxImageDimension = 16_384;
    private const int MaxCapturedTextLength = 4_000_000;

    private static readonly uint CfPng = RegisterClipboardFormatW("PNG");
    private static readonly uint CfPngMime = RegisterClipboardFormatW("image/png");
    private static readonly uint CfPreferredDropEffect = RegisterClipboardFormatW("Preferred DropEffect");
    private static readonly uint CfExcludeMonitor = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint CfCanIncludeHistory = RegisterClipboardFormatW("CanIncludeInClipboardHistory");

    private readonly AppCore _core;
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Timer _pruneTimer;

    private IntPtr _hwnd;
    private bool _started;
    private bool _listenerRegistered;
    private int _disposed;
    private long _suppressUntilTick;
    private uint _lastProcessedSequence;

    /// <summary>Raised whenever clipboard history changes (new capture, OCR completion, or explicit update).</summary>
    public event Action? HistoryChanged;

    public ClipboardMonitorService(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _core = core;
        _pruneTimer = new Timer(_ => RunPruneSafe(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Starts listening for clipboard changes and schedules retention pruning.</summary>
    public void Start()
    {
        if (_started || Volatile.Read(ref _disposed) != 0) return;
        _started = true;

        Directory.CreateDirectory(AppPaths.ClipboardImagesDir);

        _core.SettingsChanged += OnSettingsChanged;

        if (_core.Palette is { WindowHandle: var hwnd } && hwnd != IntPtr.Zero)
        {
            _hwnd = hwnd;
            _core.Palette.NativeMessageReceived += OnNativeMessage;
            _listenerRegistered = AddClipboardFormatListener(hwnd);
            if (!_listenerRegistered)
            {
                Log.Write($"clipboard: AddClipboardFormatListener failed (err={Marshal.GetLastWin32Error()})");
            }
        }

        // Initial prune shortly after startup, then hourly.
        _pruneTimer.Change(TimeSpan.FromSeconds(5), TimeSpan.FromHours(1));
    }

    /// <summary>Suppresses capturing the next self-triggered clipboard write for ~450 ms.</summary>
    public void SuppressNext() =>
        Volatile.Write(ref _suppressUntilTick, Environment.TickCount64 + DefaultSuppressWindowMs);

    /// <summary>Notifies listeners that clipboard history was modified (e.g. edited, pinned, deleted).</summary>
    public void NotifyHistoryChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        HistoryChanged?.Invoke();
    }

    /// <summary>Converts settings retention enum to core store retention enum explicitly.</summary>
    public static CoreClipboardRetention ToStoreRetention(SettingsClipboardRetention retention) => retention switch
    {
        SettingsClipboardRetention.OneDay => CoreClipboardRetention.OneDay,
        SettingsClipboardRetention.SevenDays => CoreClipboardRetention.SevenDays,
        SettingsClipboardRetention.ThirtyDays => CoreClipboardRetention.ThirtyDays,
        SettingsClipboardRetention.NinetyDays => CoreClipboardRetention.NinetyDays,
        SettingsClipboardRetention.SixMonths => CoreClipboardRetention.SixMonths,
        SettingsClipboardRetention.OneYear => CoreClipboardRetention.OneYear,
        _ => CoreClipboardRetention.Forever,
    };

    /// <summary>Resolves a stored image relative path against <see cref="AppPaths.ClipboardImagesDir"/>.</summary>
    public static string? ResolveImagePath(string? relativeOrFullPath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrFullPath)) return null;
        return Path.IsPathRooted(relativeOrFullPath)
            ? relativeOrFullPath
            : Path.Combine(AppPaths.ClipboardImagesDir, relativeOrFullPath);
    }

    /// <summary>Deletes an orphaned image file if it lives inside <see cref="AppPaths.ClipboardImagesDir"/>.</summary>
    public static void DeleteOrphanedImage(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return;
        try
        {
            var fullPath = ResolveImagePath(relativePath);
            if (string.IsNullOrWhiteSpace(fullPath)) return;
            var root = Path.GetFullPath(AppPaths.ClipboardImagesDir);
            var candidate = Path.GetFullPath(fullPath);
            if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(candidate)) File.Delete(candidate);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write($"clipboard: orphan image delete skipped ({e.Message})");
        }
    }

    /// <summary>Deletes a batch of orphaned image files returned by <see cref="ClipboardStore"/>.</summary>
    public static void DeleteOrphanedImages(IEnumerable<string> relativePaths)
    {
        foreach (var path in relativePaths)
        {
            DeleteOrphanedImage(path);
        }
    }

    /// <summary>Places plain Unicode text onto the Windows clipboard via pure Win32 APIs.</summary>
    public static bool CopyTextToClipboard(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryWriteUnicodeText(text);
    }

    /// <summary>
    /// Places <paramref name="entry"/> onto the Windows clipboard via pure Win32 APIs.
    /// Supports Text/Link/Color, Images (PNG + CF_DIB + CF_HDROP file), and Files (CF_HDROP + text fallback).
    /// </summary>
    public static bool CopyEntryToClipboard(ClipboardEntry entry, bool plainText = false)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (plainText)
        {
            var text = GetPlainTextPayload(entry);
            return text is not null && TryWriteUnicodeText(text);
        }

        return entry.Kind switch
        {
            ClipboardContentKind.Image => TryWriteImageEntry(entry),
            ClipboardContentKind.Files => TryWriteFilesEntry(entry),
            _ => TryWriteUnicodeText(entry.Text ?? entry.Title),
        };
    }

    /// <summary>Returns the plain-text payload for any entry (falling back to OCR text or path for images).</summary>
    public static string? GetPlainTextPayload(ClipboardEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Kind switch
        {
            ClipboardContentKind.Image => !string.IsNullOrWhiteSpace(entry.OcrText)
                ? entry.OcrText
                : ResolveImagePath(entry.ImageRelativePath),
            ClipboardContentKind.Files => entry.PlainText ?? string.Join(Environment.NewLine, entry.FilePaths),
            _ => entry.Text ?? entry.Title,
        };
    }

    /// <summary>
    /// Pastes <paramref name="entry"/> into the previously focused application window.
    /// Uses <see cref="AppCore.PasteText"/> for text payloads when wired, and pure Win32 clipboard + <c>Ctrl+V</c>
    /// for images, files, or fallback text pasting.
    /// </summary>
    public static void PasteEntryToPreviousWindow(AppCore core, ClipboardEntry entry, bool plainText = false)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(entry);

        if (plainText || entry.Kind is ClipboardContentKind.Text or ClipboardContentKind.Link or ClipboardContentKind.Color)
        {
            var payload = plainText ? GetPlainTextPayload(entry) : (entry.Text ?? entry.Title);
            if (payload is null) return;
            if (core.PasteText is { } pasteText)
            {
                core.SuppressNextClipboardCapture?.Invoke();
                pasteText(payload);
                return;
            }
        }

        var targetHwnd = core.Palette?.PreviousForegroundHwnd ?? IntPtr.Zero;
        _ = Task.Run(async () =>
        {
            try
            {
                core.SuppressNextClipboardCapture?.Invoke();
                if (!CopyEntryToClipboard(entry, plainText)) return;

                if (targetHwnd != IntPtr.Zero && IsWindow(targetHwnd))
                {
                    SetForegroundWindow(targetHwnd);
                    await Task.Delay(55).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(35).ConfigureAwait(false);
                }

                SendCtrlV();
            }
            catch (Exception e)
            {
                Log.Write($"clipboard: paste failed ({e.Message})");
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _cts.Cancel();
        _pruneTimer.Dispose();
        _core.SettingsChanged -= OnSettingsChanged;

        if (_core.Palette is not null)
        {
            _core.Palette.NativeMessageReceived -= OnNativeMessage;
        }

        if (_listenerRegistered && _hwnd != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(_hwnd);
            _listenerRegistered = false;
        }

        _cts.Dispose();
        _captureGate.Dispose();
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (diff.Affects(SettingsSection.Clipboard))
        {
            _ = Task.Run(RunPruneSafe);
        }
    }

    private bool OnNativeMessage(uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message != WM_CLIPBOARDUPDATE) return false;
        if (Volatile.Read(ref _disposed) != 0) return true;
        if (!_core.Settings.Clipboard.Enabled) return true;

        var nowTick = Environment.TickCount64;
        if (nowTick < Volatile.Read(ref _suppressUntilTick)) return true;

        var seq = GetClipboardSequenceNumber();
        var sourceApp = TryGetForegroundProcessName();
        if (ClipboardClassifier.ShouldExclude(sourceApp, _core.Settings.Clipboard.ExcludedApps))
        {
            return true;
        }

        var token = _cts.Token;
        _ = Task.Run(() => CaptureClipboardAsync(seq, sourceApp, token), token);
        return true;
    }

    private async Task CaptureClipboardAsync(uint expectedSeq, string? sourceApp, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        try
        {
            await _captureGate.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (token.IsCancellationRequested || !_core.Settings.Clipboard.Enabled) return;
            if (Environment.TickCount64 < Volatile.Read(ref _suppressUntilTick)) return;

            var currentSeq = GetClipboardSequenceNumber();
            if (currentSeq != 0 && currentSeq == _lastProcessedSequence) return;
            // If another update already superseded this one, still read the latest state once and record its seq.
            var captureSeq = currentSeq != 0 ? currentSeq : expectedSeq;

            var snapshot = await TryReadClipboardSnapshotAsync(token).ConfigureAwait(false);
            if (snapshot is null) return;

            _lastProcessedSequence = captureSeq;

            ClipboardEntry? stored = null;
            string? imageFullPath = null;

            switch (snapshot.Kind)
            {
                case SnapshotKind.Files when snapshot.FilePaths is { Count: > 0 }:
                    stored = _core.Clipboard.AddOrBump(ClipboardCapture.FromFiles(snapshot.FilePaths, sourceApp));
                    break;

                case SnapshotKind.Text when !string.IsNullOrEmpty(snapshot.Text):
                    stored = _core.Clipboard.AddOrBump(ClipboardCapture.FromText(snapshot.Text, sourceApp));
                    break;

                case SnapshotKind.Image when snapshot.PngBytes is { Length: > 0 }:
                {
                    var probe = new ClipboardCapture { ImageBytes = snapshot.PngBytes };
                    var hash = ClipboardClassifier.ComputeHash(probe, ClipboardContentKind.Image);
                    var relativeName = hash + ".png";
                    Directory.CreateDirectory(AppPaths.ClipboardImagesDir);
                    imageFullPath = Path.Combine(AppPaths.ClipboardImagesDir, relativeName);
                    if (!File.Exists(imageFullPath))
                    {
                        var tempPath = imageFullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        await File.WriteAllBytesAsync(tempPath, snapshot.PngBytes, token).ConfigureAwait(false);
                        File.Move(tempPath, imageFullPath, overwrite: true);
                    }

                    stored = _core.Clipboard.AddOrBump(ClipboardCapture.FromImage(
                        relativeName,
                        snapshot.ImageWidth,
                        snapshot.ImageHeight,
                        snapshot.PngBytes,
                        hash,
                        sourceApp));
                    break;
                }
            }

            if (stored is null) return;
            NotifyHistoryChanged();

            if (stored.Kind == ClipboardContentKind.Image
                && _core.Settings.Clipboard.OcrEnabled
                && string.IsNullOrWhiteSpace(stored.OcrText)
                && imageFullPath is not null
                && File.Exists(imageFullPath))
            {
                var entryId = stored.Id;
                var ocrImagePath = imageFullPath;
                _ = Task.Run(() => RunOcrAsync(entryId, ocrImagePath, token), token);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception e)
        {
            Log.Write($"clipboard: capture error ({e.Message})");
        }
        finally
        {
            try { _captureGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task RunOcrAsync(string entryId, string imageFullPath, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested || Volatile.Read(ref _disposed) != 0) return;

            var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                ?? (OcrEngine.AvailableRecognizerLanguages.FirstOrDefault() is { } fallbackLang
                    ? OcrEngine.TryCreateFromLanguage(fallbackLang)
                    : null);
            if (engine is null) return;

            await using var stream = new FileStream(imageFullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var randomAccess = stream.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(randomAccess);
            if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0
                || decoder.PixelWidth > OcrEngine.MaxImageDimension
                || decoder.PixelHeight > OcrEngine.MaxImageDimension)
            {
                return;
            }

            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied);

            if (token.IsCancellationRequested || Volatile.Read(ref _disposed) != 0) return;

            var result = await engine.RecognizeAsync(softwareBitmap);
            var text = result.Lines.Count > 0
                ? string.Join(Environment.NewLine, result.Lines.Select(l => l.Text.Trim()).Where(t => t.Length > 0))
                : result.Text?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(text)) return;
            if (token.IsCancellationRequested || Volatile.Read(ref _disposed) != 0) return;

            if (_core.Clipboard.UpdateOcrText(entryId, text) is not null)
            {
                NotifyHistoryChanged();
            }
        }
        catch (Exception e)
        {
            Log.Write($"clipboard: ocr skipped ({e.Message})");
        }
    }

    private void RunPruneSafe()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            var retention = ToStoreRetention(_core.Settings.Clipboard.Retention);
            var orphaned = _core.Clipboard.PruneExpired(retention);
            if (orphaned.Count > 0)
            {
                DeleteOrphanedImages(orphaned);
                NotifyHistoryChanged();
            }
        }
        catch (ObjectDisposedException)
        {
            // Store already closed during shutdown.
        }
        catch (Exception e)
        {
            Log.Write($"clipboard: prune error ({e.Message})");
        }
    }

    // MARK: - Win32 Clipboard Reading

    private enum SnapshotKind { Text, Image, Files }

    private sealed record ClipboardSnapshot(
        SnapshotKind Kind,
        string? Text = null,
        IReadOnlyList<string>? FilePaths = null,
        byte[]? PngBytes = null,
        int? ImageWidth = null,
        int? ImageHeight = null);

    private static async Task<ClipboardSnapshot?> TryReadClipboardSnapshotAsync(CancellationToken token)
    {
        for (var attempt = 0; attempt < ClipboardOpenRetries; attempt++)
        {
            if (token.IsCancellationRequested) return null;
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    return ReadOpenClipboard();
                }
                finally
                {
                    CloseClipboard();
                }
            }
            await Task.Delay(ClipboardRetryDelayMs, token).ConfigureAwait(false);
        }
        return null;
    }

    private static ClipboardSnapshot? ReadOpenClipboard()
    {
        // Respect Windows clipboard privacy hints emitted by password managers.
        if (ShouldExcludeOpenClipboard()) return null;

        // 1. Files (CF_HDROP)
        if (IsClipboardFormatAvailable(CF_HDROP))
        {
            var files = ReadDropFiles();
            if (files is { Count: > 0 })
            {
                return new ClipboardSnapshot(SnapshotKind.Files, FilePaths: files);
            }
        }

        // 2. Text (CF_UNICODETEXT) — checked ahead of DIB so Excel/Word copies stay text.
        string? text = null;
        if (IsClipboardFormatAvailable(CF_UNICODETEXT))
        {
            text = ReadUnicodeText();
            if (!string.IsNullOrWhiteSpace(text))
            {
                return new ClipboardSnapshot(SnapshotKind.Text, Text: text);
            }
        }

        // 3. Images (PNG, image/png, CF_DIBV5, CF_DIB)
        if (TryReadImageAsPng(out var pngBytes, out var width, out var height))
        {
            return new ClipboardSnapshot(SnapshotKind.Image, PngBytes: pngBytes, ImageWidth: width, ImageHeight: height);
        }

        // 4. Whitespace-only text when no image was present.
        if (!string.IsNullOrEmpty(text))
        {
            return new ClipboardSnapshot(SnapshotKind.Text, Text: text);
        }

        return null;
    }

    private static bool ShouldExcludeOpenClipboard()
    {
        if (CfExcludeMonitor != 0 && IsClipboardFormatAvailable(CfExcludeMonitor))
        {
            return true;
        }
        if (CfCanIncludeHistory != 0 && IsClipboardFormatAvailable(CfCanIncludeHistory))
        {
            var bytes = ReadGlobalBytes(CfCanIncludeHistory);
            if (bytes is { Length: >= 4 } && BitConverter.ToUInt32(bytes, 0) == 0)
            {
                return true;
            }
        }
        return false;
    }

    private static IReadOnlyList<string>? ReadDropFiles()
    {
        var hDrop = GetClipboardData(CF_HDROP);
        if (hDrop == IntPtr.Zero) return null;

        var count = DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
        if (count == 0) return null;

        var capped = (int)Math.Min(count, (uint)MaxFileDropCount);
        var list = new List<string>(capped);
        for (uint i = 0; i < (uint)capped; i++)
        {
            var len = DragQueryFileW(hDrop, i, null, 0);
            if (len == 0) continue;
            var buffer = new char[len + 1];
            var written = DragQueryFileW(hDrop, i, buffer, (uint)buffer.Length);
            if (written > 0)
            {
                var path = new string(buffer, 0, (int)written).Trim();
                if (path.Length > 0) list.Add(path);
            }
        }
        return list;
    }

    private static string? ReadUnicodeText()
    {
        var handle = GetClipboardData(CF_UNICODETEXT);
        if (handle == IntPtr.Zero) return null;

        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var sizeBytes = GlobalSize(handle);
            var maxChars = sizeBytes > 0
                ? (int)Math.Min(sizeBytes / 2, (nuint)MaxCapturedTextLength)
                : MaxCapturedTextLength;
            if (maxChars <= 0) return null;
            unsafe
            {
                var span = new ReadOnlySpan<char>((void*)ptr, maxChars);
                var terminator = span.IndexOf('\0');
                if (terminator >= 0) span = span[..terminator];
                return new string(span);
            }
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private static byte[]? ReadGlobalBytes(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;

        var size = GlobalSize(handle);
        if (size == 0 || size > 64 * 1024 * 1024) return null;

        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[(int)size];
            Marshal.Copy(ptr, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private static bool TryReadImageAsPng(out byte[] pngBytes, out int width, out int height)
    {
        pngBytes = [];
        width = 0;
        height = 0;

        // Prefer native PNG clipboard formats when present (preserves full alpha cleanly).
        foreach (var fmt in new[] { CfPng, CfPngMime })
        {
            if (fmt == 0 || !IsClipboardFormatAvailable(fmt)) continue;
            var raw = ReadGlobalBytes(fmt);
            if (raw is not { Length: > 0 }) continue;
            using var decoded = SKBitmap.Decode(raw);
            if (decoded is { Width: > 0, Height: > 0 }
                && decoded.Width <= MaxImageDimension
                && decoded.Height <= MaxImageDimension)
            {
                if (TryEncodeBitmapToPng(decoded, out pngBytes))
                {
                    width = decoded.Width;
                    height = decoded.Height;
                    return true;
                }
            }
        }

        // Next try CF_DIBV5, then CF_DIB.
        foreach (var fmt in new[] { CF_DIBV5, CF_DIB })
        {
            if (!IsClipboardFormatAvailable(fmt)) continue;
            var dib = ReadGlobalBytes(fmt);
            if (dib is not { Length: >= 40 }) continue;
            using var bitmap = DecodeDibToBitmap(dib);
            if (bitmap is { Width: > 0, Height: > 0 }
                && TryEncodeBitmapToPng(bitmap, out pngBytes))
            {
                width = bitmap.Width;
                height = bitmap.Height;
                return true;
            }
        }

        return false;
    }

    private static bool TryEncodeBitmapToPng(SKBitmap bitmap, out byte[] pngBytes)
    {
        pngBytes = [];
        using var image = SKImage.FromBitmap(bitmap);
        if (image is null) return false;
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null) return false;
        pngBytes = encoded.ToArray();
        return pngBytes.Length > 0;
    }

    /// <summary>Decodes a Win32 CF_DIB / CF_DIBV5 memory block into an <see cref="SKBitmap"/> without WinForms/WPF.</summary>
    private static SKBitmap? DecodeDibToBitmap(byte[] dib)
    {
        if (dib.Length < 40) return null;

        var headerSize = BitConverter.ToInt32(dib, 0);
        var width = BitConverter.ToInt32(dib, 4);
        var rawHeight = BitConverter.ToInt32(dib, 8);
        var bitCount = BitConverter.ToUInt16(dib, 14);
        var compression = BitConverter.ToUInt32(dib, 16);
        var clrUsed = BitConverter.ToUInt32(dib, 32);

        if (headerSize < 40 || headerSize > dib.Length) return null;
        if (width <= 0 || rawHeight == 0) return null;

        var topDown = rawHeight < 0;
        var height = Math.Abs(rawHeight);
        if (width > MaxImageDimension || height > MaxImageDimension) return null;

        var extraMasks = headerSize == 40 && compression == BI_BITFIELDS ? 12 : 0;
        var colorTableEntries = clrUsed > 0 ? (int)clrUsed : (bitCount <= 8 ? 1 << bitCount : 0);
        var pixelOffset = headerSize + extraMasks + colorTableEntries * 4;
        if (pixelOffset < headerSize || pixelOffset >= dib.Length) return null;

        if ((bitCount is 32 or 24) && compression is BI_RGB or BI_BITFIELDS)
        {
            var srcStride = ((width * bitCount + 31) / 32) * 4;
            if ((long)pixelOffset + (long)srcStride * height > dib.Length) return null;

            uint rMask = 0x00FF0000, gMask = 0x0000FF00, bMask = 0x000000FF, aMask = 0xFF000000;
            var useCustomMasks = false;
            if (compression == BI_BITFIELDS && dib.Length >= 52)
            {
                rMask = BitConverter.ToUInt32(dib, 40);
                gMask = BitConverter.ToUInt32(dib, 44);
                bMask = BitConverter.ToUInt32(dib, 48);
                aMask = headerSize >= 56 && dib.Length >= 56 ? BitConverter.ToUInt32(dib, 52) : 0;
                useCustomMasks = rMask != 0x00FF0000 || gMask != 0x0000FF00 || bMask != 0x000000FF;
            }

            var bgra = new byte[width * height * 4];
            var hasNonZeroAlpha = false;

            if (bitCount == 24)
            {
                for (var y = 0; y < height; y++)
                {
                    var srcY = topDown ? y : (height - 1 - y);
                    var srcRow = pixelOffset + srcY * srcStride;
                    var dstRow = y * width * 4;
                    for (var x = 0; x < width; x++)
                    {
                        var si = srcRow + x * 3;
                        var di = dstRow + x * 4;
                        bgra[di] = dib[si];
                        bgra[di + 1] = dib[si + 1];
                        bgra[di + 2] = dib[si + 2];
                        bgra[di + 3] = 255;
                    }
                }
            }
            else if (!useCustomMasks)
            {
                for (var y = 0; y < height; y++)
                {
                    var srcY = topDown ? y : (height - 1 - y);
                    var srcRow = pixelOffset + srcY * srcStride;
                    var dstRow = y * width * 4;
                    Buffer.BlockCopy(dib, srcRow, bgra, dstRow, width * 4);
                    if (!hasNonZeroAlpha)
                    {
                        for (var x = 0; x < width; x++)
                        {
                            if (bgra[dstRow + x * 4 + 3] != 0)
                            {
                                hasNonZeroAlpha = true;
                                break;
                            }
                        }
                    }
                }

                // Many Windows apps emit 32-bit BI_RGB DIBs with 0 in the alpha byte to mean opaque.
                if (!hasNonZeroAlpha || (compression == BI_BITFIELDS && aMask == 0))
                {
                    for (var i = 3; i < bgra.Length; i += 4) bgra[i] = 255;
                    hasNonZeroAlpha = false;
                }
            }
            else
            {
                var (rShift, rBits) = AnalyzeMask(rMask);
                var (gShift, gBits) = AnalyzeMask(gMask);
                var (bShift, bBits) = AnalyzeMask(bMask);
                var (aShift, aBits) = AnalyzeMask(aMask);

                for (var y = 0; y < height; y++)
                {
                    var srcY = topDown ? y : (height - 1 - y);
                    var srcRow = pixelOffset + srcY * srcStride;
                    var dstRow = y * width * 4;
                    for (var x = 0; x < width; x++)
                    {
                        var px = BitConverter.ToUInt32(dib, srcRow + x * 4);
                        var di = dstRow + x * 4;
                        bgra[di] = ExtractChannel(px, bMask, bShift, bBits);
                        bgra[di + 1] = ExtractChannel(px, gMask, gShift, gBits);
                        bgra[di + 2] = ExtractChannel(px, rMask, rShift, rBits);
                        var a = aMask != 0 ? ExtractChannel(px, aMask, aShift, aBits) : (byte)255;
                        if (a != 0 && aMask != 0) hasNonZeroAlpha = true;
                        bgra[di + 3] = a;
                    }
                }

                if (aMask != 0 && !hasNonZeroAlpha)
                {
                    for (var i = 3; i < bgra.Length; i += 4) bgra[i] = 255;
                }
            }

            var alphaType = hasNonZeroAlpha ? SKAlphaType.Unpremul : SKAlphaType.Opaque;
            var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, alphaType));
            Marshal.Copy(bgra, 0, bitmap.GetPixels(), bgra.Length);
            return bitmap;
        }

        // Fallback for 1/4/8/16-bit or RLE DIBs: wrap with 14-byte BITMAPFILEHEADER and let Skia decode.
        var bmpFile = new byte[14 + dib.Length];
        bmpFile[0] = (byte)'B';
        bmpFile[1] = (byte)'M';
        BitConverter.TryWriteBytes(bmpFile.AsSpan(2, 4), bmpFile.Length);
        BitConverter.TryWriteBytes(bmpFile.AsSpan(10, 4), 14 + pixelOffset);
        Buffer.BlockCopy(dib, 0, bmpFile, 14, dib.Length);
        return SKBitmap.Decode(bmpFile);
    }

    private static (int Shift, int Bits) AnalyzeMask(uint mask)
    {
        if (mask == 0) return (0, 0);
        var shift = 0;
        while ((mask & 1) == 0)
        {
            mask >>= 1;
            shift++;
        }
        var bits = 0;
        while ((mask & 1) != 0)
        {
            mask >>= 1;
            bits++;
        }
        return (shift, bits);
    }

    private static byte ExtractChannel(uint pixel, uint mask, int shift, int bits)
    {
        if (mask == 0 || bits <= 0) return 0;
        var val = (pixel & mask) >> shift;
        if (bits == 8) return (byte)val;
        var max = (1u << bits) - 1u;
        return (byte)((val * 255u + max / 2u) / max);
    }

    // MARK: - Win32 Clipboard Writing

    private static bool TryWithOpenClipboard(Func<bool> writeAction)
    {
        for (var attempt = 0; attempt < ClipboardOpenRetries; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (!EmptyClipboard()) return false;
                    return writeAction();
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(ClipboardRetryDelayMs);
        }
        return false;
    }

    private static bool TryWriteUnicodeText(string text)
    {
        var utf16 = Encoding.Unicode.GetBytes(text + "\0");
        return TryWithOpenClipboard(() => SetGlobalBytes(CF_UNICODETEXT, utf16));
    }

    private static bool TryWriteFilesEntry(ClipboardEntry entry)
    {
        var paths = entry.FilePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        if (paths.Length == 0)
        {
            return !string.IsNullOrEmpty(entry.Text) && TryWriteUnicodeText(entry.Text);
        }

        var dropBytes = BuildDropFilesBytes(paths);
        var textBytes = Encoding.Unicode.GetBytes(string.Join(Environment.NewLine, paths) + "\0");
        var dropEffectBytes = BitConverter.GetBytes(DROPEFFECT_COPY);

        return TryWithOpenClipboard(() =>
        {
            var ok = SetGlobalBytes(CF_HDROP, dropBytes);
            if (CfPreferredDropEffect != 0) SetGlobalBytes(CfPreferredDropEffect, dropEffectBytes);
            SetGlobalBytes(CF_UNICODETEXT, textBytes);
            return ok;
        });
    }

    private static bool TryWriteImageEntry(ClipboardEntry entry)
    {
        var fullPath = ResolveImagePath(entry.ImageRelativePath);
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            return !string.IsNullOrWhiteSpace(entry.OcrText) && TryWriteUnicodeText(entry.OcrText);
        }

        byte[] pngBytes;
        try
        {
            pngBytes = File.ReadAllBytes(fullPath);
        }
        catch (IOException)
        {
            return false;
        }

        byte[]? dibBytes = BuildDibFromPng(pngBytes);
        var dropBytes = BuildDropFilesBytes([fullPath]);
        var dropEffectBytes = BitConverter.GetBytes(DROPEFFECT_COPY);

        return TryWithOpenClipboard(() =>
        {
            var wroteAny = false;
            if (dibBytes is { Length: > 0 })
            {
                wroteAny |= SetGlobalBytes(CF_DIB, dibBytes);
            }
            if (CfPng != 0 && pngBytes.Length > 0)
            {
                wroteAny |= SetGlobalBytes(CfPng, pngBytes);
            }
            wroteAny |= SetGlobalBytes(CF_HDROP, dropBytes);
            if (CfPreferredDropEffect != 0) SetGlobalBytes(CfPreferredDropEffect, dropEffectBytes);
            return wroteAny;
        });
    }

    private static byte[]? BuildDibFromPng(byte[] pngBytes)
    {
        using var decoded = SKBitmap.Decode(pngBytes);
        if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0) return null;

        var width = decoded.Width;
        var height = decoded.Height;
        var stride = width * 4;
        var imageSize = stride * height;
        var pixels = new byte[imageSize];
        var dstInfo = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var srcPixmap = decoded.PeekPixels();
            using var pixmap = new SKPixmap(dstInfo, pin.AddrOfPinnedObject(), stride);
            if (srcPixmap is null || !srcPixmap.ReadPixels(pixmap, 0, 0)) return null;
        }
        finally
        {
            pin.Free();
        }

        var dib = new byte[40 + imageSize];

        // BITMAPINFOHEADER (40 bytes, bottom-up 32-bit BGRA BI_RGB)
        BitConverter.TryWriteBytes(dib.AsSpan(0, 4), 40);
        BitConverter.TryWriteBytes(dib.AsSpan(4, 4), width);
        BitConverter.TryWriteBytes(dib.AsSpan(8, 4), height);
        BitConverter.TryWriteBytes(dib.AsSpan(12, 2), (ushort)1);
        BitConverter.TryWriteBytes(dib.AsSpan(14, 2), (ushort)32);
        BitConverter.TryWriteBytes(dib.AsSpan(16, 4), BI_RGB);
        BitConverter.TryWriteBytes(dib.AsSpan(20, 4), (uint)imageSize);

        for (var y = 0; y < height; y++)
        {
            Buffer.BlockCopy(pixels, (height - 1 - y) * stride, dib, 40 + y * stride, stride);
        }

        return dib;
    }

    private static byte[] BuildDropFilesBytes(IReadOnlyList<string> paths)
    {
        // DROPFILES header (20 bytes): pFiles=20, pt=(0,0), fNC=0, fWide=1
        var payload = string.Join('\0', paths) + "\0\0";
        var textBytes = Encoding.Unicode.GetBytes(payload);
        var result = new byte[20 + textBytes.Length];
        BitConverter.TryWriteBytes(result.AsSpan(0, 4), 20);
        BitConverter.TryWriteBytes(result.AsSpan(16, 4), 1);
        Buffer.BlockCopy(textBytes, 0, result, 20, textBytes.Length);
        return result;
    }

    private static bool SetGlobalBytes(uint format, ReadOnlySpan<byte> data)
    {
        var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (nuint)data.Length);
        if (hGlobal == IntPtr.Zero) return false;

        var ptr = GlobalLock(hGlobal);
        if (ptr == IntPtr.Zero)
        {
            GlobalFree(hGlobal);
            return false;
        }

        try
        {
            unsafe
            {
                data.CopyTo(new Span<byte>((void*)ptr, data.Length));
            }
        }
        finally
        {
            GlobalUnlock(hGlobal);
        }

        if (SetClipboardData(format, hGlobal) == IntPtr.Zero)
        {
            GlobalFree(hGlobal);
            return false;
        }
        return true;
    }

    // MARK: - Foreground Process & SendInput Ctrl+V

    private static string? TryGetForegroundProcessName()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return null;
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static void SendCtrlV()
    {
        const ushort VK_SHIFT = 0x10;
        const ushort VK_CONTROL = 0x11;
        const ushort VK_MENU = 0x12;
        const ushort VK_V = 0x56;
        const ushort VK_LWIN = 0x5B;
        const ushort VK_RWIN = 0x5C;

        var inputs = new List<INPUT>(8);
        if ((GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0) inputs.Add(KeyInput(VK_SHIFT, keyUp: true));
        if ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0) inputs.Add(KeyInput(VK_MENU, keyUp: true));
        if ((GetAsyncKeyState(VK_LWIN) & 0x8000) != 0) inputs.Add(KeyInput(VK_LWIN, keyUp: true));
        if ((GetAsyncKeyState(VK_RWIN) & 0x8000) != 0) inputs.Add(KeyInput(VK_RWIN, keyUp: true));

        inputs.Add(KeyInput(VK_CONTROL, keyUp: false));
        inputs.Add(KeyInput(VK_V, keyUp: false));
        inputs.Add(KeyInput(VK_V, keyUp: true));
        inputs.Add(KeyInput(VK_CONTROL, keyUp: true));

        var arr = inputs.ToArray();
        _ = SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
    }

    private static INPUT KeyInput(ushort vk, bool keyUp) => new()
    {
        Type = 1, // INPUT_KEYBOARD
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? 0x0002u : 0u, // KEYEVENTF_KEYUP
            },
        },
    };

    // MARK: - Win32 Interop

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormatW(string lpszFormat);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, [Out] char[]? lpszFile, uint cch);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }
}
