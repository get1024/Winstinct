using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using SkiaSharp;
using Winstinct.Core.Camera;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Path = System.IO.Path;

namespace Winstinct.Features.Camera;

/// <summary>
/// Dedicated floating Avalonia 12 Liquid Glass Mirror &amp; Camera Preview window (480×370, Topmost,
/// Dark/Light aware) backed by WinRT <see cref="MediaCapture"/> and <see cref="MediaFrameReader"/>
/// with instantaneous webcam hardware release on close.
/// </summary>
public sealed class CameraWindow : Window
{
    private const uint CF_DIB = 8;
    private const uint GMEM_MOVEABLE = 0x0002;
    private const uint BI_RGB = 0;
    private const int HResultAccessDenied = unchecked((int)0x80070005);
    private const int HResultDeviceInUse = unchecked((int)0xC00D3EA2);
    private const int HResultNoCaptureDevices = unchecked((int)0xC00D3704);

    private static readonly uint CfPng = RegisterClipboardFormatW("PNG");
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly AppCore _core;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly Lock _frameLock = new();
    private readonly Lock _hardwareLock = new();
    private readonly DispatcherTimer _toastTimer;

    // Chrome & themeable layout containers
    private readonly Grid _windowRoot;
    private readonly Border _topHairline;
    private readonly Grid _titleBar;
    private readonly TextBlock _windowTitleText;
    private readonly Ellipse _liveDot;
    private readonly TextBlock _deviceNameText;
    private readonly Border _resolutionBadge;
    private readonly TextBlock _resolutionText;

    // Center video viewport + overlays
    private readonly Border _viewportFrame;
    private readonly Image _previewImage;
    private readonly ScaleTransform _mirrorTransform;
    private readonly Border _loadingOverlay;
    private readonly TextBlock _loadingText;
    private readonly Border _emptyStateCard;
    private readonly TextBlock _emptyGlyph;
    private readonly TextBlock _emptyTitle;
    private readonly TextBlock _emptySubtitle;
    private readonly Button _privacyButton;
    private readonly Button _retryButton;
    private readonly Border _toastPill;
    private readonly TextBlock _toastGlyph;
    private readonly TextBlock _toastText;

    // Bottom frosted control dock
    private readonly Rectangle _footerDivider;
    private readonly Border _footerHost;
    private readonly Button _mirrorButton;
    private readonly TextBlock _mirrorGlyph;
    private readonly TextBlock _mirrorLabel;
    private readonly Button _switchButton;
    private readonly TextBlock _switchGlyph;
    private readonly TextBlock _switchLabel;
    private readonly Button _pinButton;
    private readonly TextBlock _pinGlyph;
    private readonly Button _saveButton;
    private readonly TextBlock _saveGlyph;
    private readonly Button _copyButton;

    // Camera capture & frame state
    private MediaCapture? _mediaCapture;
    private MediaFrameReader? _frameReader;
    private IReadOnlyList<CameraDeviceInfo> _devices = [];
    private CameraState _state = CameraState.Idle;
    private WriteableBitmap? _writeableBitmap;
    private byte[]? _stagingBytes;
    private byte[]? _latestPixels;
    private int _latestWidth;
    private int _latestHeight;
    private int _uiUpdateQueued;
    private volatile bool _closing;
    private volatile bool _stoppingCapture;
    private bool _syncingTheme;
    private PaletteTheme _theme = PaletteTheme.Dark;

    public bool IsOpen { get; private set; } = true;

    public CameraWindow(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _lifetimeToken = _lifetimeCts.Token;

        Title = L.T("Winstinct Camera", "Winstinct 悬浮相机");
        Width = 480;
        Height = 370;
        MinWidth = 380;
        MinHeight = 310;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.Configure(this, titleBarHeight: 36);
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;
        Topmost = true;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) Icon = new WindowIcon(icoPath);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.3) };

        // ==================== Root Grid ====================
        _windowRoot = new Grid();
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Draggable Title Bar
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 1: Video Viewport
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: Footer Divider
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3: Bottom Controls Dock

        // 0. Top drag bar (clears native Windows caption controls on top-right)
        _titleBar = new Grid
        {
            Height = 36,
            Margin = new Thickness(12, 0, SubWindowChrome.CaptionButtonsRightMargin, 0),
            Background = Brushes.Transparent,
            ColumnSpacing = 8,
        };
        SubWindowChrome.MarkDragTitleBar(_titleBar);
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brandStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        brandStack.Children.Add(BuildMiniCameraBadge());
        _windowTitleText = new TextBlock
        {
            Text = L.T("Camera", "悬浮相机"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        brandStack.Children.Add(_windowTitleText);
        _titleBar.Children.Add(brandStack);

        var statusStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _liveDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        _deviceNameText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 175,
        };
        statusStrip.Children.Add(_liveDot);
        statusStrip.Children.Add(_deviceNameText);
        Grid.SetColumn(statusStrip, 1);
        _titleBar.Children.Add(statusStrip);

        _resolutionText = new TextBlock
        {
            FontSize = 10.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _resolutionBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Child = _resolutionText,
        };
        Grid.SetColumn(_resolutionBadge, 2);
        _titleBar.Children.Add(_resolutionBadge);

        _topHairline = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        _windowRoot.Children.Add(_topHairline);
        _windowRoot.Children.Add(_titleBar);

        // 1. Center Video Viewport
        var viewportStage = new Grid();

        _mirrorTransform = new ScaleTransform(_state.IsMirrored ? -1 : 1, 1);
        _previewImage = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = _mirrorTransform,
            IsVisible = false,
        };
        RenderOptions.SetBitmapInterpolationMode(_previewImage, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        viewportStage.Children.Add(_previewImage);

        // Loading overlay
        _loadingText = new TextBlock
        {
            Text = L.T("Starting camera…", "正在启动摄像头…"),
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _loadingOverlay = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 12),
            Child = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE722",
                        FontFamily = GlyphFont,
                        FontSize = 22,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    _loadingText,
                },
            },
        };
        viewportStage.Children.Add(_loadingOverlay);

        // Frosted Empty / Privacy Denied State Card
        _emptyGlyph = new TextBlock
        {
            Text = "\uE722",
            FontFamily = GlyphFont,
            FontSize = 28,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _emptyTitle = new TextBlock
        {
            Text = L.T("Camera Unavailable", "摄像头不可用"),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        _emptySubtitle = new TextBlock
        {
            Text = L.T(
                "Connect a webcam or allow desktop apps to access your camera in Windows Privacy settings.",
                "请连接摄像头，或在 Windows 隐私设置中允许桌面应用访问相机。"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 320,
        };

        _privacyButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "\uE72E", FontFamily = GlyphFont, FontSize = 12, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = L.T("Open Windows Camera Privacy", "打开 Windows 相机隐私设置"), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                },
            },
            Padding = new Thickness(13, 7),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
        };
        _privacyButton.Click += (_, _) => OpenWindowsCameraPrivacy();

        _retryButton = new Button
        {
            Content = L.T("Retry", "重试"),
            Padding = new Thickness(12, 7),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            FontSize = 12,
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
        };
        _retryButton.Click += (_, _) => _ = DiscoverAndStartAsync(preferredDeviceId: _state.SelectedDeviceId);

        var emptyActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { _privacyButton, _retryButton },
        };

        _emptyStateCard = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20),
            Padding = new Thickness(20, 18),
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            IsVisible = false,
            Child = new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { _emptyGlyph, _emptyTitle, _emptySubtitle, emptyActions },
            },
        };
        viewportStage.Children.Add(_emptyStateCard);

        // Floating Liquid Glass Toast Pill inside viewport
        _toastGlyph = new TextBlock
        {
            Text = "\uE73E",
            FontFamily = GlyphFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _toastText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _toastPill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 12, 12),
            Padding = new Thickness(12, 6),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            IsVisible = false,
            IsHitTestVisible = false,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { _toastGlyph, _toastText },
            },
        };
        viewportStage.Children.Add(_toastPill);

        _viewportFrame = new Border
        {
            Margin = new Thickness(12, 4, 12, 10),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = viewportStage,
        };
        Grid.SetRow(_viewportFrame, 1);
        _windowRoot.Children.Add(_viewportFrame);

        // 2 & 3. Bottom Frosted Control Dock
        _footerDivider = new Rectangle { Height = 1 };
        Grid.SetRow(_footerDivider, 2);
        _windowRoot.Children.Add(_footerDivider);

        var dockGrid = new Grid { ColumnSpacing = 6 };
        dockGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dockGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dockGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        (_mirrorButton, _mirrorGlyph, _mirrorLabel) = CreateDockPillButton("\uE8AB", L.T("Mirror", "镜像"), L.T("Flip horizontally (M)", "水平镜像翻转 (M)"));
        (_switchButton, _switchGlyph, _switchLabel) = CreateDockPillButton("\uE89E", L.T("Switch", "切换"), L.T("Switch Camera (S)", "切换摄像头 (S)"));
        (_pinButton, _pinGlyph) = CreateDockIconButton("\uE840", L.T("Always on Top", "窗口置顶"));

        var leftControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _mirrorButton, _switchButton, _pinButton },
        };
        dockGrid.Children.Add(leftControls);

        (_saveButton, _saveGlyph) = CreateDockIconButton("\uE74E", L.T("Save Snapshot PNG (Ctrl+S)", "保存 PNG 快照到图片文件夹 (Ctrl+S)"));

        _copyButton = new Button
        {
            Height = 30,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "\uE722", FontFamily = GlyphFont, FontSize = 12, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = L.T("Copy Photo (PNG)", "复制照片 (PNG)"), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        ToolTip.SetTip(_copyButton, L.T("Copy PNG to clipboard (Ctrl+C / Space)", "复制 PNG 照片到剪贴板 (Ctrl+C / 空格)"));

        var rightControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _saveButton, _copyButton },
        };
        Grid.SetColumn(rightControls, 2);
        dockGrid.Children.Add(rightControls);

        _footerHost = new Border
        {
            Height = 46,
            Padding = new Thickness(12, 0),
            Child = dockGrid,
        };
        Grid.SetRow(_footerHost, 3);
        _windowRoot.Children.Add(_footerHost);

        Content = _windowRoot;

        WireEvents();
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        ApplyTheme();
    }

    private void WireEvents()
    {
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _toastPill.IsVisible = false;
        };

        Opened += (_, _) =>
        {
            if (!_closing)
            {
                _ = DiscoverAndStartAsync(preferredDeviceId: null);
            }
        };

        // CRITICAL: Immediately release MediaFrameReader & MediaCapture on Closing AND Closed
        // so the hardware webcam LED shuts off instantaneously with zero leak.
        Closing += (_, _) => ReleaseAllResourcesImmediate();
        Closed += (_, _) => ReleaseAllResourcesImmediate();

        ActualThemeVariantChanged += (_, _) =>
        {
            if (_syncingTheme || _closing) return;
            _theme = ResolveTheme();
            ApplyTheme();
        };

        _core.SettingsChanged += OnCoreSettingsChanged;

        _titleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(_titleBar).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
            }
        };

        _mirrorButton.Click += (_, _) => ToggleMirror();
        _switchButton.Click += (_, _) => _ = SwitchCameraAsync();
        _pinButton.Click += (_, _) => ToggleTopmost();
        _saveButton.Click += (_, _) => CapturePhoto(copyToClipboard: false, saveSnapshot: true);
        _copyButton.Click += (_, _) => CapturePhoto(copyToClipboard: true, saveSnapshot: false);

        AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (e.Key == Key.Escape && !ctrl && !alt)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (ctrl && !alt && !shift && e.Key == Key.C)
        {
            e.Handled = true;
            CapturePhoto(copyToClipboard: true, saveSnapshot: false);
            return;
        }

        if (ctrl && !alt && !shift && e.Key == Key.S)
        {
            e.Handled = true;
            CapturePhoto(copyToClipboard: false, saveSnapshot: true);
            return;
        }

        if (!ctrl && !alt && !shift)
        {
            switch (e.Key)
            {
                case Key.M:
                    e.Handled = true;
                    ToggleMirror();
                    return;
                case Key.S:
                case Key.Tab:
                    e.Handled = true;
                    _ = SwitchCameraAsync();
                    return;
                case Key.Space:
                    e.Handled = true;
                    CapturePhoto(copyToClipboard: true, saveSnapshot: false);
                    return;
            }
        }
    }

    private void OnCoreSettingsChanged(SettingsDiff diff)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen || _closing) return;
            if (diff.Affects(SettingsSection.Appearance))
            {
                SyncRequestedThemeFromSettings();
                _theme = ResolveTheme();
                ApplyTheme();
            }
        });
    }

    private async Task DiscoverAndStartAsync(string? preferredDeviceId)
    {
        if (_closing) return;

        await _captureGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closing) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (_closing) return;
                _emptyStateCard.IsVisible = false;
                _loadingOverlay.IsVisible = true;
                _loadingText.Text = L.T("Starting camera…", "正在启动摄像头…");
            });

            await StopCaptureCoreAsync().ConfigureAwait(false);
            if (_closing) return;

            var discovered = await EnumerateVideoDevicesAsync().ConfigureAwait(false);
            if (_closing) return;

            _devices = discovered;
            var preferred = CameraSelectionPolicy.SelectPreferred(_devices, preferredDeviceId ?? _state.SelectedDeviceId);
            _state = CameraSelectionPolicy.ReconcileState(_state, _devices);

            if (preferred is null)
            {
                ShowEmptyStateOnUi(
                    isAccessDenied: false,
                    title: L.T("No Camera Detected", "未检测到摄像头"),
                    subtitle: L.T(
                        "Connect a webcam or verify desktop app access in Windows Camera Privacy settings.",
                        "请连接摄像头，或在 Windows 相机隐私设置中确认已允许桌面应用访问相机。"));
                return;
            }

            _state = _state with { SelectedDeviceId = preferred.Id };
            await StartCaptureForDeviceAsync(preferred).ConfigureAwait(false);
        }
        finally
        {
            try { _captureGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task SwitchCameraAsync()
    {
        if (_closing) return;

        await _captureGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closing) return;

            var refreshed = await EnumerateVideoDevicesAsync().ConfigureAwait(false);
            if (_closing) return;

            _devices = refreshed;
            if (_devices.Count == 0)
            {
                await StopCaptureCoreAsync().ConfigureAwait(false);
                _state = CameraSelectionPolicy.ReconcileState(_state, _devices);
                ShowEmptyStateOnUi(
                    isAccessDenied: false,
                    title: L.T("No Camera Detected", "未检测到摄像头"),
                    subtitle: L.T(
                        "No video capture devices are currently available.",
                        "当前没有可用的视频捕获设备。"));
                return;
            }

            var next = CameraSelectionPolicy.SelectNext(_devices, _state.SelectedDeviceId);
            if (next is null) return;

            if (_devices.Count == 1 && string.Equals(next.Id, _state.SelectedDeviceId, StringComparison.OrdinalIgnoreCase) && _state.IsActive)
            {
                ShowToastOnUi(L.T($"Only 1 camera connected ({next.Name})", $"仅检测到 1 个摄像头 ({next.Name})"));
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (_closing) return;
                _loadingOverlay.IsVisible = true;
                _loadingText.Text = L.T($"Switching to {next.Name}…", $"正在切换至 {next.Name}…");
            });

            await StopCaptureCoreAsync().ConfigureAwait(false);
            if (_closing) return;

            _state = _state with { SelectedDeviceId = next.Id };
            await StartCaptureForDeviceAsync(next).ConfigureAwait(false);
            if (!_closing && _state.IsActive)
            {
                ShowToastOnUi(L.T($"Switched to {next.Name}", $"已切换至 {next.Name}"));
            }
        }
        finally
        {
            try { _captureGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task<IReadOnlyList<CameraDeviceInfo>> EnumerateVideoDevicesAsync()
    {
        try
        {
            var rawDevices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture).AsTask(_lifetimeToken).ConfigureAwait(false);
            var enabled = rawDevices.Where(d => d.IsEnabled).ToList();
            var list = enabled.Count > 0 ? enabled : rawDevices.ToList();
            return list
                .Select(d => new CameraDeviceInfo(
                    d.Id,
                    string.IsNullOrWhiteSpace(d.Name) ? L.T("Camera", "摄像头") : d.Name.Trim(),
                    d.IsDefault))
                .ToArray();
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception ex)
        {
            Log.Write($"camera: enumeration failed ({ex.Message})");
            return [];
        }
    }

    private async Task StartCaptureForDeviceAsync(CameraDeviceInfo device)
    {
        if (_closing) return;

        MediaCapture? capture = null;
        MediaFrameReader? reader = null;
        try
        {
            capture = await InitializeMediaCaptureAsync(device.Id).ConfigureAwait(false);
            if (_closing)
            {
                capture.Dispose();
                return;
            }

            var source = SelectColorFrameSource(capture);
            if (source is null)
            {
                capture.Dispose();
                ShowEmptyStateOnUi(
                    isAccessDenied: false,
                    title: L.T("Camera Stream Unavailable", "无法读取摄像头视频流"),
                    subtitle: L.T(
                        $"“{device.Name}” did not expose a color preview stream.",
                        $"“{device.Name}”未提供彩色预览视频流。"));
                return;
            }

            await TrySelectBalancedFormatAsync(source).ConfigureAwait(false);
            if (_closing)
            {
                capture.Dispose();
                return;
            }

            try
            {
                reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8)
                    .AsTask(_lifetimeToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ArgumentException or COMException)
            {
                reader = await capture.CreateFrameReaderAsync(source)
                    .AsTask(_lifetimeToken)
                    .ConfigureAwait(false);
            }

            if (_closing)
            {
                reader.Dispose();
                capture.Dispose();
                return;
            }

            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            reader.FrameArrived += OnFrameArrived;
            capture.Failed += OnMediaCaptureFailed;

            var status = await reader.StartAsync().AsTask(_lifetimeToken).ConfigureAwait(false);
            if (_closing || status != MediaFrameReaderStartStatus.Success)
            {
                reader.FrameArrived -= OnFrameArrived;
                capture.Failed -= OnMediaCaptureFailed;
                try { await reader.StopAsync().AsTask().ConfigureAwait(false); } catch { }
                reader.Dispose();
                capture.Dispose();

                if (!_closing)
                {
                    var denied = status == MediaFrameReaderStartStatus.ExclusiveControlNotAvailable;
                    ShowEmptyStateOnUi(
                        isAccessDenied: denied,
                        title: denied
                            ? L.T("Camera In Use or Blocked", "摄像头被占用或无权限")
                            : L.T("Could Not Start Camera", "无法启动摄像头"),
                        subtitle: L.T(
                            $"MediaFrameReader returned {status}. Close other apps using the camera or check Windows Camera Privacy.",
                            $"视频流启动返回 {status}。请关闭占用相机的其他程序，或检查 Windows 相机隐私设置。"));
                }
                return;
            }

            lock (_hardwareLock)
            {
                if (_closing)
                {
                    reader.FrameArrived -= OnFrameArrived;
                    capture.Failed -= OnMediaCaptureFailed;
                    try { reader.StopAsync().AsTask().Wait(TimeSpan.FromMilliseconds(400)); } catch { }
                    reader.Dispose();
                    capture.Dispose();
                    return;
                }

                _mediaCapture = capture;
                _frameReader = reader;
                _stoppingCapture = false;
            }

            _state = _state with { SelectedDeviceId = device.Id, IsActive = true };

            Dispatcher.UIThread.Post(() =>
            {
                if (_closing) return;
                _emptyStateCard.IsVisible = false;
                _loadingOverlay.IsVisible = false;
                _previewImage.IsVisible = true;
                _liveDot.IsVisible = true;
                _deviceNameText.Text = device.Name;
                UpdateControlStates();
            });
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            CleanupTransientCapture(reader, capture);
        }
        catch (UnauthorizedAccessException)
        {
            CleanupTransientCapture(reader, capture);
            ShowEmptyStateOnUi(
                isAccessDenied: true,
                title: L.T("Camera Access Denied", "摄像头访问被拒绝"),
                subtitle: L.T(
                    "Windows Privacy settings are blocking camera access for desktop apps.",
                    "Windows 隐私设置已禁止桌面应用访问摄像头。"));
        }
        catch (COMException comEx) when (comEx.HResult == HResultAccessDenied)
        {
            CleanupTransientCapture(reader, capture);
            ShowEmptyStateOnUi(
                isAccessDenied: true,
                title: L.T("Camera Access Denied", "摄像头访问被拒绝"),
                subtitle: L.T(
                    "Allow desktop apps to access your camera in Windows Camera Privacy settings.",
                    "请在 Windows 相机隐私设置中开启桌面应用访问相机权限。"));
        }
        catch (COMException comEx) when (comEx.HResult == HResultNoCaptureDevices)
        {
            CleanupTransientCapture(reader, capture);
            ShowEmptyStateOnUi(
                isAccessDenied: false,
                title: L.T("No Camera Detected", "未检测到摄像头"),
                subtitle: L.T(
                    "Connect a webcam and click Retry, or inspect Windows Camera Privacy settings.",
                    "请连接摄像头后点击重试，或检查 Windows 相机隐私设置。"));
        }
        catch (COMException comEx) when (comEx.HResult == HResultDeviceInUse)
        {
            CleanupTransientCapture(reader, capture);
            ShowEmptyStateOnUi(
                isAccessDenied: false,
                title: L.T("Camera Busy", "摄像头正在被其他应用占用"),
                subtitle: L.T(
                    $"“{device.Name}” is currently held exclusively by another application.",
                    $"“{device.Name}”正被其他程序独占使用。"));
        }
        catch (Exception ex)
        {
            CleanupTransientCapture(reader, capture);
            Log.Write($"camera: start failed for '{device.Name}': {ex.Message}");
            ShowEmptyStateOnUi(
                isAccessDenied: false,
                title: L.T("Camera Unavailable", "摄像头不可用"),
                subtitle: ex.Message);
        }
    }

    private async Task<MediaCapture> InitializeMediaCaptureAsync(string deviceId)
    {
        var exclusiveCapture = new MediaCapture();
        try
        {
            await exclusiveCapture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl,
            }).AsTask(_lifetimeToken).ConfigureAwait(false);
            return exclusiveCapture;
        }
        catch (Exception ex) when (ex is not UnauthorizedAccessException and not OperationCanceledException and not ObjectDisposedException
            && ex is not COMException { HResult: HResultAccessDenied or HResultNoCaptureDevices })
        {
            exclusiveCapture.Dispose();

            // Retry in SharedReadOnly mode so preview works alongside an active video call.
            var sharedCapture = new MediaCapture();
            try
            {
                await sharedCapture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = deviceId,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                    SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                }).AsTask(_lifetimeToken).ConfigureAwait(false);
                return sharedCapture;
            }
            catch
            {
                sharedCapture.Dispose();
                throw;
            }
        }
    }

    private static MediaFrameSource? SelectColorFrameSource(MediaCapture capture)
    {
        MediaFrameSource? fallback = null;
        foreach (var source in capture.FrameSources.Values)
        {
            if (source.Info.SourceKind == MediaFrameSourceKind.Color
                && source.Info.MediaStreamType is MediaStreamType.VideoPreview or MediaStreamType.VideoRecord)
            {
                return source;
            }

            if (source.Info.SourceKind == MediaFrameSourceKind.Color)
            {
                fallback ??= source;
            }
        }

        return fallback ?? capture.FrameSources.Values.FirstOrDefault();
    }

    private async Task TrySelectBalancedFormatAsync(MediaFrameSource source)
    {
        try
        {
            var preferred = source.SupportedFormats
                .Where(f => f.VideoFormat is not null
                    && f.VideoFormat.Width is >= 480 and <= 1280
                    && f.VideoFormat.Height is >= 360 and <= 720
                    && f.FrameRate.Denominator > 0
                    && (double)f.FrameRate.Numerator / f.FrameRate.Denominator >= 15.0)
                .OrderByDescending(f => f.VideoFormat.Width * f.VideoFormat.Height)
                .ThenByDescending(f => (double)f.FrameRate.Numerator / f.FrameRate.Denominator)
                .FirstOrDefault();

            if (preferred is not null)
            {
                await source.SetFormatAsync(preferred).AsTask(_lifetimeToken).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // SharedReadOnly or fixed-format virtual webcams do not allow format changes; use active format.
        }
    }

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (_closing || _stoppingCapture) return;

        using var frameRef = sender.TryAcquireLatestFrame();
        var rawBitmap = frameRef?.VideoMediaFrame?.SoftwareBitmap;
        if (rawBitmap is null) return;

        var width = rawBitmap.PixelWidth;
        var height = rawBitmap.PixelHeight;
        if (width <= 0 || height <= 0) return;

        var byteCount = checked(width * height * 4);
        SoftwareBitmap? converted = null;
        try
        {
            SoftwareBitmap sourceBitmap;
            var needsOpaqueAlphaFix = false;

            if (rawBitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8
                && rawBitmap.BitmapAlphaMode == BitmapAlphaMode.Premultiplied)
            {
                sourceBitmap = rawBitmap;
            }
            else if (rawBitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8
                && rawBitmap.BitmapAlphaMode == BitmapAlphaMode.Ignore)
            {
                sourceBitmap = rawBitmap;
                needsOpaqueAlphaFix = true;
            }
            else
            {
                converted = SoftwareBitmap.Convert(rawBitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                sourceBitmap = converted;
            }

            lock (_frameLock)
            {
                if (_stagingBytes is null || _stagingBytes.Length != byteCount)
                {
                    _stagingBytes = new byte[byteCount];
                }

                sourceBitmap.CopyToBuffer(_stagingBytes.AsBuffer());
                if (needsOpaqueAlphaFix)
                {
                    for (var i = 3; i < byteCount; i += 4)
                    {
                        _stagingBytes[i] = 255;
                    }
                }

                if (_latestPixels is null || _latestPixels.Length != byteCount)
                {
                    _latestPixels = new byte[byteCount];
                }

                Buffer.BlockCopy(_stagingBytes, 0, _latestPixels, 0, byteCount);
                _latestWidth = width;
                _latestHeight = height;
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or COMException or ArgumentException)
        {
            return;
        }
        finally
        {
            converted?.Dispose();
        }

        if (_closing || _stoppingCapture) return;
        if (Interlocked.Exchange(ref _uiUpdateQueued, 1) != 0) return;

        Dispatcher.UIThread.Post(RenderLatestFrameOnUi, DispatcherPriority.Render);
    }

    private void RenderLatestFrameOnUi()
    {
        try
        {
            if (_closing || !IsOpen) return;

            byte[]? pixels;
            int width;
            int height;
            lock (_frameLock)
            {
                pixels = _latestPixels;
                width = _latestWidth;
                height = _latestHeight;
                if (pixels is null || width <= 0 || height <= 0) return;

                if (_writeableBitmap is null
                    || _writeableBitmap.PixelSize.Width != width
                    || _writeableBitmap.PixelSize.Height != height)
                {
                    var old = _writeableBitmap;
                    _writeableBitmap = new WriteableBitmap(
                        new PixelSize(width, height),
                        new Vector(96, 96),
                        PixelFormat.Bgra8888,
                        AlphaFormat.Premul);
                    _previewImage.Source = _writeableBitmap;
                    old?.Dispose();
                }

                using var locked = _writeableBitmap.Lock();
                var rowBytes = width * 4;
                if (locked.RowBytes == rowBytes)
                {
                    Marshal.Copy(pixels, 0, locked.Address, rowBytes * height);
                }
                else
                {
                    for (var y = 0; y < height; y++)
                    {
                        Marshal.Copy(pixels, y * rowBytes, locked.Address + y * locked.RowBytes, rowBytes);
                    }
                }
            }

            if (_state.Width != width || _state.Height != height || !_state.IsActive)
            {
                _state = _state with { IsActive = true, Width = width, Height = height };
                _resolutionText.Text = $"{width}×{height}";
                _resolutionBadge.IsVisible = true;
                UpdateControlStates();
            }

            if (!_previewImage.IsVisible)
            {
                _loadingOverlay.IsVisible = false;
                _emptyStateCard.IsVisible = false;
                _previewImage.IsVisible = true;
            }

            _previewImage.InvalidateVisual();
        }
        finally
        {
            Interlocked.Exchange(ref _uiUpdateQueued, 0);
        }
    }

    private void OnMediaCaptureFailed(MediaCapture sender, MediaCaptureFailedEventArgs args)
    {
        if (_closing) return;
        Log.Write($"camera: MediaCapture failed ({args.Message})");
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing) return;
            _ = HandleCaptureInterruptedAsync(args.Message);
        });
    }

    private async Task HandleCaptureInterruptedAsync(string? reason)
    {
        await _captureGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCaptureCoreAsync().ConfigureAwait(false);
            if (_closing) return;
            ShowEmptyStateOnUi(
                isAccessDenied: false,
                title: L.T("Camera Disconnected", "摄像头连接已断开"),
                subtitle: string.IsNullOrWhiteSpace(reason)
                    ? L.T("The camera stream was interrupted. Click Retry to reconnect.", "摄像头视频流已中断，请点击重试重新连接。")
                    : reason);
        }
        finally
        {
            try { _captureGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task StopCaptureCoreAsync()
    {
        MediaFrameReader? reader;
        MediaCapture? capture;
        lock (_hardwareLock)
        {
            _stoppingCapture = true;
            reader = _frameReader;
            capture = _mediaCapture;
            _frameReader = null;
            _mediaCapture = null;
        }

        if (reader is not null)
        {
            reader.FrameArrived -= OnFrameArrived;
            try { await reader.StopAsync().AsTask().ConfigureAwait(false); } catch { }
            try { reader.Dispose(); } catch { }
        }

        if (capture is not null)
        {
            capture.Failed -= OnMediaCaptureFailed;
            try { capture.Dispose(); } catch { }
        }

        _state = _state with { IsActive = false, Width = 0, Height = 0 };
    }

    /// <summary>
    /// Synchronously stops and disposes <see cref="MediaFrameReader"/> and <see cref="MediaCapture"/>
    /// on window close so the webcam hardware LED turns off immediately with zero leak.
    /// </summary>
    private void ReleaseAllResourcesImmediate()
    {
        var wasAlreadyClosing = _closing;
        _closing = true;
        _stoppingCapture = true;
        IsOpen = false;

        if (!wasAlreadyClosing)
        {
            _toastTimer.Stop();
            _core.SettingsChanged -= OnCoreSettingsChanged;
            try { _lifetimeCts.Cancel(); } catch { }
        }

        MediaFrameReader? reader;
        MediaCapture? capture;
        lock (_hardwareLock)
        {
            reader = _frameReader;
            capture = _mediaCapture;
            _frameReader = null;
            _mediaCapture = null;
        }

        if (reader is not null)
        {
            reader.FrameArrived -= OnFrameArrived;
            try
            {
                // Run StopAsync on threadpool to avoid UI synchronization context deadlock while guaranteeing rapid LED shutdown.
                Task.Run(async () => await reader.StopAsync().AsTask().ConfigureAwait(false))
                    .Wait(TimeSpan.FromMilliseconds(500));
            }
            catch { }
            try { reader.Dispose(); } catch { }
        }

        if (capture is not null)
        {
            capture.Failed -= OnMediaCaptureFailed;
            try { capture.Dispose(); } catch { }
        }

        if (!wasAlreadyClosing)
        {
            _previewImage.Source = null;
            _writeableBitmap?.Dispose();
            _writeableBitmap = null;

            lock (_frameLock)
            {
                _latestPixels = null;
                _stagingBytes = null;
                _latestWidth = 0;
                _latestHeight = 0;
            }

            _state = _state with { IsActive = false, Width = 0, Height = 0 };
            try { _lifetimeCts.Dispose(); } catch { }
        }
    }

    private static void CleanupTransientCapture(MediaFrameReader? reader, MediaCapture? capture)
    {
        if (reader is not null)
        {
            try { reader.Dispose(); } catch { }
        }
        if (capture is not null)
        {
            try { capture.Dispose(); } catch { }
        }
    }

    private void ToggleMirror()
    {
        _state = _state with { IsMirrored = !_state.IsMirrored };
        _mirrorTransform.ScaleX = _state.IsMirrored ? -1 : 1;
        UpdateControlStates();
        ShowToastOnUi(_state.IsMirrored
            ? L.T("Mirror enabled", "已开启水平镜像")
            : L.T("Mirror disabled", "已关闭水平镜像"));
    }

    private void ToggleTopmost()
    {
        Topmost = !Topmost;
        UpdateControlStates();
        ShowToastOnUi(Topmost
            ? L.T("Pinned on top", "已开启窗口置顶")
            : L.T("Unpinned", "已取消窗口置顶"));
    }

    private void CapturePhoto(bool copyToClipboard, bool saveSnapshot)
    {
        byte[]? frameCopy;
        int width;
        int height;
        var mirrored = _state.IsMirrored;

        lock (_frameLock)
        {
            if (_latestPixels is null || _latestWidth <= 0 || _latestHeight <= 0)
            {
                ShowToastOnUi(L.T("No video frame available yet", "暂无可截取的画面"), isError: true);
                return;
            }

            width = _latestWidth;
            height = _latestHeight;
            frameCopy = new byte[_latestPixels.Length];
            Buffer.BlockCopy(_latestPixels, 0, frameCopy, 0, _latestPixels.Length);
        }

        if (mirrored)
        {
            FlipHorizontalInPlace(frameCopy, width, height);
        }

        var pngBytes = EncodePng(frameCopy, width, height);
        if (pngBytes is null || pngBytes.Length == 0)
        {
            ShowToastOnUi(L.T("Failed to encode PNG snapshot", "编码 PNG 快照失败"), isError: true);
            return;
        }

        var copied = false;
        if (copyToClipboard)
        {
            var dibBytes = BuildBottomUpDib(frameCopy, width, height);
            copied = TryCopyImageToClipboard(pngBytes, dibBytes);
        }

        string? savedPath = null;
        if (saveSnapshot)
        {
            savedPath = TrySaveSnapshotFile(pngBytes);
        }

        if (copyToClipboard && copied)
        {
            var msg = L.T("Photo copied to clipboard (PNG)", "照片已复制为 PNG 到剪贴板");
            ShowToastOnUi(msg);
            _core.ShowHud?.Invoke("\uE722", L.T("Photo Copied", "已复制照片"), $"{width}×{height} PNG");
        }
        else if (saveSnapshot && savedPath is not null)
        {
            var fileName = Path.GetFileName(savedPath);
            ShowToastOnUi(L.T($"Saved {fileName}", $"已保存 {fileName}"));
            _core.ShowHud?.Invoke("\uE74E", L.T("Snapshot Saved", "快照已保存"), fileName);
        }
        else
        {
            ShowToastOnUi(L.T("Could not complete photo capture", "拍照操作未能完成"), isError: true);
        }
    }

    private void OpenWindowsCameraPrivacy()
    {
        try
        {
            AppLauncher.Open("ms-settings:privacy-webcam");
        }
        catch (Exception ex)
        {
            ShowToastOnUi(ex.Message, isError: true);
        }
    }

    private void ShowEmptyStateOnUi(bool isAccessDenied, string title, string subtitle)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !IsOpen) return;
            _loadingOverlay.IsVisible = false;
            _previewImage.IsVisible = false;
            _liveDot.IsVisible = false;
            _resolutionBadge.IsVisible = false;
            _deviceNameText.Text = string.Empty;
            _emptyGlyph.Text = isAccessDenied ? "\uE72E" : "\uE722";
            _emptyTitle.Text = title;
            _emptySubtitle.Text = subtitle;
            _emptyStateCard.IsVisible = true;
            UpdateControlStates();
        });
    }

    private void ShowToastOnUi(string message, bool isError = false)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowToastOnUi(message, isError));
            return;
        }
        if (_closing || !IsOpen) return;

        _toastGlyph.Text = isError ? "\uE783" : "\uE73E";
        _toastGlyph.Foreground = isError ? _theme.Destructive : Brushes.White;
        _toastText.Text = message;
        _toastPill.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ==================== Theme & Visual Helpers ====================

    private void SyncRequestedThemeFromSettings()
    {
        _syncingTheme = true;
        try
        {
            RequestedThemeVariant = _core.Settings.ThemeMode switch
            {
                ThemeMode.Dark => ThemeVariant.Dark,
                ThemeMode.Light => ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    private PaletteTheme ResolveTheme()
    {
        if (RequestedThemeVariant == ThemeVariant.Dark) return PaletteTheme.Dark;
        if (RequestedThemeVariant == ThemeVariant.Light) return PaletteTheme.Light;
        return PaletteTheme.For(ActualThemeVariant);
    }

    private void ApplyTheme()
    {
        var theme = _theme;

        _windowRoot.Background = theme.IsDark
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(242, 18, 22, 34), 0),
                    new GradientStop(Color.FromArgb(245, 12, 16, 26), 0.55),
                    new GradientStop(Color.FromArgb(242, 16, 20, 32), 1),
                },
            }
            : new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(244, 246, 249, 255), 0),
                    new GradientStop(Color.FromArgb(246, 238, 243, 251), 0.55),
                    new GradientStop(Color.FromArgb(244, 243, 247, 254), 1),
                },
            };

        _topHairline.Background = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(52, 255, 255, 255)
            : Color.FromArgb(215, 255, 255, 255));

        _windowTitleText.Foreground = theme.TextPrimary;
        _deviceNameText.Foreground = theme.TextSecondary;
        _liveDot.Fill = new SolidColorBrush(theme.IsDark
            ? Color.FromRgb(74, 222, 128)
            : Color.FromRgb(22, 163, 74));

        _resolutionBadge.Background = theme.ControlSurface;
        _resolutionBadge.BorderBrush = theme.CardStroke;
        _resolutionText.Foreground = theme.TextSecondary;

        _viewportFrame.Background = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(215, 8, 11, 18)
            : Color.FromArgb(190, 224, 232, 244));
        _viewportFrame.BorderBrush = theme.CardStroke;

        _loadingOverlay.Background = theme.CardFill;
        _loadingOverlay.BorderBrush = theme.CardStroke;
        _loadingText.Foreground = theme.TextSecondary;
        if (_loadingOverlay.Child is StackPanel loadStack && loadStack.Children[0] is TextBlock loadGlyph)
        {
            loadGlyph.Foreground = theme.TextSecondary;
        }

        _emptyStateCard.Background = theme.IsDark
            ? new SolidColorBrush(Color.FromArgb(212, 24, 30, 44))
            : new SolidColorBrush(Color.FromArgb(228, 250, 252, 255));
        _emptyStateCard.BorderBrush = theme.CardStroke;
        _emptyGlyph.Foreground = theme.TextSecondary;
        _emptyTitle.Foreground = theme.TextPrimary;
        _emptySubtitle.Foreground = theme.TextSecondary;

        var (accentTop, accentBottom) = PaletteTheme.TileFill(IconTint.Blue);
        var accentGradient = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(accentTop, 0), new GradientStop(accentBottom, 1) },
        };
        _privacyButton.Background = accentGradient;
        _copyButton.Background = accentGradient;

        _retryButton.Background = theme.ControlSurface;
        _retryButton.BorderBrush = theme.CardStroke;
        _retryButton.Foreground = theme.TextPrimary;

        _toastPill.Background = new SolidColorBrush(Color.FromArgb(224, 16, 20, 30));
        _toastPill.BorderBrush = new SolidColorBrush(Color.FromArgb(92, 255, 255, 255));
        _toastText.Foreground = Brushes.White;

        _footerDivider.Fill = theme.Separator;
        _footerHost.Background = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(28, 255, 255, 255)
            : Color.FromArgb(128, 255, 255, 255));

        UpdateControlStates();
    }

    private void UpdateControlStates()
    {
        var theme = _theme;
        var (accentTop, accentBottom) = PaletteTheme.TileFill(IconTint.Blue);
        var activeBg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)56 : (byte)36, accentTop.R, accentTop.G, accentTop.B));
        var activeBorder = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)130 : (byte)110, accentTop.R, accentTop.G, accentTop.B));
        var activeFg = new SolidColorBrush(theme.IsDark ? accentTop : accentBottom);

        _mirrorButton.Background = _state.IsMirrored ? activeBg : theme.ControlSurface;
        _mirrorButton.BorderBrush = _state.IsMirrored ? activeBorder : theme.CardStroke;
        _mirrorGlyph.Foreground = _state.IsMirrored ? activeFg : theme.TextSecondary;
        _mirrorLabel.Foreground = _state.IsMirrored ? theme.TextPrimary : theme.TextSecondary;

        _switchButton.Background = theme.ControlSurface;
        _switchButton.BorderBrush = theme.CardStroke;
        _switchGlyph.Foreground = theme.TextSecondary;
        _switchLabel.Foreground = theme.TextPrimary;
        _switchLabel.Text = _devices.Count > 1
            ? L.T($"Switch ({_devices.Count})", $"切换 ({_devices.Count})")
            : L.T("Switch", "切换");

        _pinButton.Background = Topmost ? activeBg : theme.ControlSurface;
        _pinButton.BorderBrush = Topmost ? activeBorder : theme.CardStroke;
        _pinGlyph.Text = Topmost ? "\uE840" : "\uE718";
        _pinGlyph.Foreground = Topmost ? activeFg : theme.TextSecondary;

        _saveButton.Background = theme.ControlSurface;
        _saveButton.BorderBrush = theme.CardStroke;
        _saveGlyph.Foreground = theme.TextPrimary;

        var hasFrame = _state.IsActive && _latestWidth > 0 && _latestHeight > 0;
        _copyButton.IsEnabled = hasFrame;
        _saveButton.IsEnabled = hasFrame;
        _copyButton.Opacity = hasFrame ? 1.0 : 0.45;
        _saveButton.Opacity = hasFrame ? 1.0 : 0.45;
    }

    private static Border BuildMiniCameraBadge()
    {
        var (top, bottom) = PaletteTheme.TileFill(IconTint.Teal);
        return new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            },
            Child = new TextBlock
            {
                Text = "\uE722",
                FontFamily = GlyphFont,
                FontSize = 10,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private static (Button Button, TextBlock Glyph, TextBlock Label) CreateDockPillButton(string glyphText, string text, string tooltip)
    {
        var glyph = new TextBlock
        {
            Text = glyphText,
            FontFamily = GlyphFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var button = new Button
        {
            Height = 30,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children = { glyph, label },
            },
        };
        ToolTip.SetTip(button, tooltip);
        return (button, glyph, label);
    }

    private static (Button Button, TextBlock Glyph) CreateDockIconButton(string glyphText, string tooltip)
    {
        var glyph = new TextBlock
        {
            Text = glyphText,
            FontFamily = GlyphFont,
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var button = new Button
        {
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
            Content = glyph,
        };
        ToolTip.SetTip(button, tooltip);
        return (button, glyph);
    }

    // ==================== PNG Encoding, Snapshot & Win32 Clipboard ====================

    private static void FlipHorizontalInPlace(byte[] bgra, int width, int height)
    {
        var rowBytes = width * 4;
        var halfW = width / 2;
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * rowBytes;
            for (var x = 0; x < halfW; x++)
            {
                var left = rowOffset + x * 4;
                var right = rowOffset + (width - 1 - x) * 4;
                for (var c = 0; c < 4; c++)
                {
                    (bgra[left + c], bgra[right + c]) = (bgra[right + c], bgra[left + c]);
                }
            }
        }
    }

    private static byte[]? EncodePng(byte[] bgra, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            using var image = SKImage.FromPixels(info, pin.AddrOfPinnedObject(), width * 4);
            using var data = image?.Encode(SKEncodedImageFormat.Png, 100);
            return data?.ToArray();
        }
        finally
        {
            pin.Free();
        }
    }

    private static byte[] BuildBottomUpDib(byte[] bgra, int width, int height)
    {
        const int headerSize = 40;
        var stride = width * 4;
        var imageSize = stride * height;
        var dib = new byte[headerSize + imageSize];

        BitConverter.TryWriteBytes(dib.AsSpan(0, 4), headerSize);
        BitConverter.TryWriteBytes(dib.AsSpan(4, 4), width);
        BitConverter.TryWriteBytes(dib.AsSpan(8, 4), height); // positive height = bottom-up DIB
        BitConverter.TryWriteBytes(dib.AsSpan(12, 2), (ushort)1); // planes
        BitConverter.TryWriteBytes(dib.AsSpan(14, 2), (ushort)32); // bpp
        BitConverter.TryWriteBytes(dib.AsSpan(16, 4), BI_RGB);
        BitConverter.TryWriteBytes(dib.AsSpan(20, 4), imageSize);

        for (var y = 0; y < height; y++)
        {
            var srcRow = (height - 1 - y) * stride;
            var dstRow = headerSize + y * stride;
            Buffer.BlockCopy(bgra, srcRow, dib, dstRow, stride);
        }

        return dib;
    }

    private static string? TrySaveSnapshotFile(byte[] pngBytes)
    {
        try
        {
            var picturesDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            var folder = string.IsNullOrWhiteSpace(picturesDir)
                ? Path.Combine(AppPaths.Root, "camera-snapshots")
                : Path.Combine(picturesDir, "Winstinct");
            Directory.CreateDirectory(folder);

            var filePath = Path.Combine(folder, $"Winstinct-Camera-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            File.WriteAllBytes(filePath, pngBytes);
            return filePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"camera: save snapshot failed ({ex.Message})");
            return null;
        }
    }

    private static bool TryCopyImageToClipboard(byte[] pngBytes, byte[] dibBytes)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (!EmptyClipboard()) return false;
                    var wrote = SetGlobalBytes(CF_DIB, dibBytes);
                    if (CfPng != 0)
                    {
                        wrote |= SetGlobalBytes(CfPng, pngBytes);
                    }
                    return wrote;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(15);
        }

        return false;
    }

    private static bool SetGlobalBytes(uint format, byte[] bytes)
    {
        var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (nuint)bytes.Length);
        if (hGlobal == IntPtr.Zero) return false;

        var ptr = GlobalLock(hGlobal);
        if (ptr == IntPtr.Zero)
        {
            GlobalFree(hGlobal);
            return false;
        }

        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormatW(string lpszFormat);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);
}
