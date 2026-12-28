using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Winstinct.Core.Settings;
using Winstinct.Core.Updates;
using Winstinct.Features.Settings;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;
using Path = System.IO.Path;

namespace Winstinct.Features.Updates;

/// <summary>
/// Native Avalonia 12 in-app software update window displaying release notes, SHA-256 + Authenticode
/// download progress, and one-click silent Inno Setup upgrade &amp; automatic restart.
/// </summary>
public sealed class UpdateWindow : Window
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static UpdateWindow? _active;

    private readonly AppCore _core;
    private readonly UpdateReleaseManifest _manifest;
    private readonly AppVersion _currentVersion;
    private readonly UpdateInstallMode _installMode;
    private readonly PaletteTheme _theme;

    private readonly ProgressBar _progressBar;
    private readonly TextBlock _statusText;
    private readonly Border _errorCard;
    private readonly TextBlock _errorText;
    private readonly Button _primaryButton;
    private readonly TextBlock _primaryLabel;
    private readonly Button _browserButton;
    private readonly Button _skipButton;
    private readonly Button _laterButton;

    private CancellationTokenSource? _downloadCts;
    private VerifiedUpdatePackage? _verifiedPackage;
    private bool _isBusy;

    public UpdateWindow(
        AppCore core,
        UpdateReleaseManifest manifest,
        AppVersion currentVersion,
        PaletteTheme? forcedTheme = null,
        UpdateInstallMode? forcedInstallMode = null)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _currentVersion = currentVersion ?? throw new ArgumentNullException(nameof(currentVersion));
        _installMode = forcedInstallMode ?? AuthenticodeVerifier.DetectCurrentInstallMode();
        _theme = forcedTheme ?? ResolveTheme(core);

        Title = L.T("Winstinct Software Update", "Winstinct 软件更新");
        Width = 540;
        Height = 460;
        MinWidth = 480;
        MinHeight = 400;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.Configure(this, titleBarHeight: 36);
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;
        RequestedThemeVariant = _theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) Icon = new WindowIcon(icoPath);

        var root = new Grid
        {
            Background = SettingsUiKit.WindowCanvas(_theme),
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"),
        };

        // 0. Draggable title strip (height 36 & right margin 140 clear Windows caption buttons cleanly)
        var titleBar = new Grid
        {
            Height = 36,
            Background = Brushes.Transparent,
            Margin = new Thickness(14, 0, 140, 0),
        };
        SubWindowChrome.MarkDragTitleBar(titleBar);
        var titleBrand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleBrand.Children.Add(SubWindowChrome.CreateMiniBadge("\uE896", IconTint.Blue, size: 18));
        titleBrand.Children.Add(new TextBlock
        {
            Text = L.T("Software Update", "软件更新"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = _theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        titleBar.Children.Add(titleBrand);
        titleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        Grid.SetRow(titleBar, 0);
        root.Children.Add(titleBar);

        // 1. Header: App Logo + Version Diff + Mode Pill
        var header = new Grid
        {
            Margin = new Thickness(20, 8, 20, 14),
            ColumnSpacing = 14,
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
        };

        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.png");
        if (File.Exists(pngPath))
        {
            var img = new Image
            {
                Width = 48,
                Height = 48,
                Stretch = Stretch.Uniform,
                Source = new Bitmap(pngPath),
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            header.Children.Add(img);
        }
        else
        {
            header.Children.Add(SettingsUiKit.CreateIconBadge("\uE896", IconTint.Blue, size: 48));
        }

        var headlineStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        headlineStack.Children.Add(new TextBlock
        {
            Text = L.T($"Winstinct v{_manifest.Version} is available", $"发现新版本 Winstinct v{_manifest.Version}"),
            FontSize = 17,
            FontWeight = FontWeight.Bold,
            Foreground = _theme.TextPrimary,
        });

        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        metaRow.Children.Add(new TextBlock
        {
            Text = $"v{_currentVersion}  →  v{_manifest.Version}",
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            Foreground = SettingsUiKit.AccentBrush(_theme),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (_manifest.InstallerAsset is { SizeBytes: > 0 } instAsset)
        {
            metaRow.Children.Add(new TextBlock
            {
                Text = $"·  {instAsset.SizeBytes / (1024.0 * 1024.0):0.1} MB",
                FontSize = 12,
                Foreground = _theme.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        headlineStack.Children.Add(metaRow);
        Grid.SetColumn(headlineStack, 1);
        header.Children.Add(headlineStack);

        var modeLabel = _installMode switch
        {
            UpdateInstallMode.PerUserInstaller => L.T("In-App Silent Update", "应用内静默更新"),
            UpdateInstallMode.PerMachineInstaller => L.T("System Install (UAC)", "系统安装（需 UAC）"),
            _ => L.T("Portable Build", "便携版"),
        };
        var modePill = SettingsUiKit.StatusPill(modeLabel, SettingsUiKit.AccentBrush(_theme), _theme);
        modePill.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(modePill, 2);
        header.Children.Add(modePill);

        Grid.SetRow(header, 1);
        root.Children.Add(header);

        // 2. Release Notes Card
        var notesText = string.IsNullOrWhiteSpace(_manifest.ReleaseNotes)
            ? L.T(
                "This release includes bug fixes, Liquid Glass refinements, and performance improvements. All settings, favorites, clipboard history, AI chats, and snippets remain untouched.",
                "本次更新包含问题修复、液态玻璃视觉打磨与性能优化。更新过程中您的所有设置、收藏、剪贴板历史、AI 对话与文本片段都将完整保留。")
            : _manifest.ReleaseNotes.Trim();

        var notesScroller = new ScrollViewer
        {
            Padding = new Thickness(14, 12),
            Content = new SelectableTextBlock
            {
                Text = notesText,
                FontSize = 12.5,
                LineHeight = 19,
                Foreground = _theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            },
        };

        var notesCard = new Border
        {
            Margin = new Thickness(20, 0, 20, 12),
            CornerRadius = new CornerRadius(12),
            Background = _theme.CardFill,
            BorderBrush = _theme.CardStroke,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = notesScroller,
        };
        Grid.SetRow(notesCard, 2);
        root.Children.Add(notesCard);

        // 3. Progress + Security Verification Status + Error Banner
        var progressPanel = new StackPanel
        {
            Margin = new Thickness(20, 0, 20, 12),
            Spacing = 6,
        };

        _progressBar = new ProgressBar
        {
            Height = 6,
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            CornerRadius = new CornerRadius(3),
            Foreground = SettingsUiKit.AccentBrush(_theme),
            Background = _theme.ControlSurface,
            IsVisible = false,
        };
        progressPanel.Children.Add(_progressBar);

        var defaultHint = _installMode == UpdateInstallMode.Portable
            ? L.T(
                "You are running a portable build. You can install the signed Windows installer or open GitHub Releases to download the portable .zip.",
                "当前为便携版运行。您可以直接下载安装版一键升级，或在浏览器打开 GitHub Releases 下载最新便携压缩包。")
            : L.T(
                "Verified via SHA-256 checksums and Windows Authenticode before silent in-place restart.",
                "安装前将自动校验 SHA-256 与 Windows Authenticode 数字签名，验证通过后约 2 秒内静默覆盖并自动重启。");

        _statusText = new TextBlock
        {
            Text = defaultHint,
            FontSize = 11.5,
            Foreground = _theme.TextTertiary,
            TextWrapping = TextWrapping.Wrap,
        };
        progressPanel.Children.Add(_statusText);

        _errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = _theme.Destructive,
            TextWrapping = TextWrapping.Wrap,
        };
        _errorCard = new Border
        {
            IsVisible = false,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(11, 8),
            Background = new SolidColorBrush(_theme.IsDark ? Color.FromArgb(44, 255, 69, 58) : Color.FromArgb(26, 255, 69, 58)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(130, 255, 69, 58)),
            BorderThickness = new Thickness(1),
            Child = _errorText,
        };
        progressPanel.Children.Add(_errorCard);

        Grid.SetRow(progressPanel, 3);
        root.Children.Add(progressPanel);

        // 4. Footer Bar
        var footerWrapper = new StackPanel { Spacing = 0 };
        footerWrapper.Children.Add(new Rectangle { Height = 1, Fill = _theme.Separator });

        var footer = new Grid
        {
            Margin = new Thickness(20, 12, 20, 16),
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
        };

        var leftActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _skipButton = BuildActionButton(L.T("Skip Version", "跳过此版本"), isPrimary: false, out _);
        _browserButton = BuildActionButton(L.T("GitHub ↗", "浏览器打开 ↗"), isPrimary: false, out _);
        leftActions.Children.Add(_skipButton);
        leftActions.Children.Add(_browserButton);
        footer.Children.Add(leftActions);

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        _laterButton = BuildActionButton(L.T("Later", "稍后"), isPrimary: false, out _);

        var canSilentInstall = _manifest.InstallerAsset is not null && _manifest.ChecksumsAsset is not null;
        var primaryText = !canSilentInstall
            ? L.T("Open Release Page", "打开发布页面")
            : _installMode == UpdateInstallMode.Portable
                ? L.T("Install & Upgrade", "下载安装版升级")
                : L.T("Update & Restart", "立即下载并重启更新");
        _primaryButton = BuildActionButton(primaryText, isPrimary: true, out _primaryLabel, glyph: "\uE896");

        rightActions.Children.Add(_laterButton);
        rightActions.Children.Add(_primaryButton);
        Grid.SetColumn(rightActions, 2);
        footer.Children.Add(rightActions);

        footerWrapper.Children.Add(footer);
        Grid.SetRow(footerWrapper, 4);
        root.Children.Add(footerWrapper);

        Content = root;

        _skipButton.Click += (_, _) =>
        {
            _core.Onboarding.DismissUpdateVersion(_manifest.Version.ToString());
            Close();
        };
        _browserButton.Click += (_, _) => OpenReleasePage();
        _laterButton.Click += (_, _) => CancelOrClose();
        _primaryButton.Click += (_, _) =>
        {
            if (!canSilentInstall)
            {
                OpenReleasePage();
                Close();
                return;
            }
            _ = StartDownloadAndInstallAsync();
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CancelOrClose();
                e.Handled = true;
            }
        };

        Closed += (_, _) =>
        {
            CancelDownload();
            if (ReferenceEquals(_active, this)) _active = null;
        };
    }

    public static void ShowOrFocus(AppCore core, UpdateReleaseManifest manifest, AppVersion currentVersion)
    {
        if (_active is { } existing)
        {
            if (existing._manifest.Version == manifest.Version)
            {
                existing.Activate();
                return;
            }
            existing.Close();
        }

        var win = new UpdateWindow(core, manifest, currentVersion);
        _active = win;
        win.Show();
        win.Activate();
    }

    private async Task StartDownloadAndInstallAsync()
    {
        if (_isBusy) return;

        if (_verifiedPackage is { } ready)
        {
            LaunchInstall(ready);
            return;
        }

        _isBusy = true;
        _errorCard.IsVisible = false;
        _progressBar.IsVisible = true;
        _progressBar.IsIndeterminate = true;
        _primaryButton.IsEnabled = false;
        _primaryButton.Opacity = 0.65;
        _skipButton.IsEnabled = false;
        _laterButton.Content = L.T("Cancel", "取消");

        var cts = new CancellationTokenSource();
        _downloadCts = cts;

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            _statusText.Text = p.StatusText;
            if (p.Stage == UpdateDownloadStage.DownloadingInstaller && p.TotalBytes > 0)
            {
                _progressBar.IsIndeterminate = false;
                _progressBar.Value = Math.Clamp(p.BytesReceived * 100.0 / p.TotalBytes, 0, 100);
            }
            else if (p.Stage == UpdateDownloadStage.Ready)
            {
                _progressBar.IsIndeterminate = false;
                _progressBar.Value = 100;
            }
            else
            {
                _progressBar.IsIndeterminate = true;
            }
        });

        try
        {
            var verified = await UpdateService.DownloadAndVerifyInstallerAsync(_manifest, progress, cts.Token);
            _verifiedPackage = verified;
            _statusText.Text = L.T(
                "Verified! Launching silent update and restarting Winstinct…",
                "校验通过！正在启动静默更新并重启 Winstinct…");
            await Task.Delay(250, cts.Token);
            LaunchInstall(verified);
        }
        catch (OperationCanceledException)
        {
            _progressBar.IsVisible = false;
            _statusText.Text = L.T("Download cancelled.", "已取消下载。");
        }
        catch (Exception ex)
        {
            Log.Write($"In-app update failed: {ex.Message}");
            _progressBar.IsVisible = false;
            _errorText.Text = ex.Message;
            _errorCard.IsVisible = true;
            _statusText.Text = L.T(
                "You can retry or download the release manually from GitHub.",
                "您可以点击重试，或通过「浏览器打开」前往 GitHub 手动下载。");
            _primaryLabel.Text = L.T("Retry Update", "重试更新");
        }
        finally
        {
            _isBusy = false;
            _downloadCts = null;
            cts.Dispose();
            _primaryButton.IsEnabled = true;
            _primaryButton.Opacity = 1.0;
            _skipButton.IsEnabled = true;
            _laterButton.Content = L.T("Later", "稍后");
        }
    }

    private void LaunchInstall(VerifiedUpdatePackage package)
    {
        try
        {
            UpdateService.LaunchSilentInstallAndRestart(_core, package);
        }
        catch (Exception ex)
        {
            Log.Write($"Failed to launch silent update installer: {ex.Message}");
            _errorText.Text = ex.Message;
            _errorCard.IsVisible = true;
            _primaryLabel.Text = L.T("Restart & Install", "立即重启并安装");
        }
    }

    private void OpenReleasePage()
    {
        var url = _manifest.HtmlUrl ?? UpdateService.ReleasesPageUrl;
        try { AppLauncher.Open(url); }
        catch (Exception ex) { Log.Write($"Failed to open release page: {ex.Message}"); }
    }

    private void CancelOrClose()
    {
        if (_isBusy) CancelDownload();
        else Close();
    }

    private void CancelDownload()
    {
        try { _downloadCts?.Cancel(); }
        catch { /* ignored */ }
    }

    private Button BuildActionButton(string label, bool isPrimary, out TextBlock textBlock, string? glyph = null)
    {
        var accent = SettingsUiKit.AccentBrush(_theme);
        textBlock = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = isPrimary ? FontWeight.SemiBold : FontWeight.Medium,
            Foreground = isPrimary ? Brushes.White : _theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        };

        Control content;
        if (!string.IsNullOrEmpty(glyph))
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = GlyphFont,
                FontSize = 13,
                Foreground = isPrimary ? Brushes.White : _theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            });
            stack.Children.Add(textBlock);
            content = stack;
        }
        else
        {
            content = textBlock;
        }

        return new Button
        {
            Content = content,
            Padding = new Thickness(isPrimary ? 14 : 11, 6),
            MinHeight = 31,
            CornerRadius = new CornerRadius(9),
            Background = isPrimary ? accent : _theme.ControlSurface,
            BorderBrush = isPrimary ? accent : _theme.CardStroke,
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
    }

    private static PaletteTheme ResolveTheme(AppCore core) => core.Settings.ThemeMode switch
    {
        ThemeMode.Dark => PaletteTheme.Dark,
        ThemeMode.Light => PaletteTheme.Light,
        _ => PaletteTheme.For(Application.Current?.ActualThemeVariant),
    };

#if DEBUG
    /// <summary>Renders an offscreen visual verification snapshot of the UpdateWindow with sample download progress.</summary>
    public static async Task RenderPreviewPngAsync(AppCore core, string outputPath, bool isDark)
    {
        var sampleManifest = new UpdateReleaseManifest(
            Version: new AppVersion(1, 2, 0),
            TagName: "v1.2.0",
            Name: "Winstinct v1.2.0",
            ReleaseNotes:
                "• In-App Silent Auto-Update: one-click download, SHA-256 + SignPath Authenticode verification, and seamless 2-second restart.\n" +
                "• 12-Column Liquid Glass Dashboard Widgets with live CPU, Memory, Network, World Clocks & Weather cards.\n" +
                "• BYOK Streaming AI Chat, MCP Tools, Selection Quick Actions Diff, Local Dictation HUD & E2EE Cloud Sync.\n" +
                "• 24/24 Native Fluent + Liquid Glass Settings tabs fully live with Windows DPAPI secret vault.",
            HtmlUrl: "https://github.com/get1024/Winstinct/releases/tag/v1.2.0",
            PublishedAtUtc: DateTimeOffset.UtcNow,
            IsPreRelease: false,
            IsDraft: false,
            ArchitectureRid: UpdateService.GetCurrentRid(),
            InstallerAsset: new UpdateAsset("Winstinct-v1.2.0-win-x64-Setup.exe", "https://github.com/get1024/Winstinct/releases/download/v1.2.0/Winstinct-v1.2.0-win-x64-Setup.exe", 50_541_312),
            PortableAsset: new UpdateAsset("Winstinct-v1.2.0-win-x64.zip", "https://github.com/get1024/Winstinct/releases/download/v1.2.0/Winstinct-v1.2.0-win-x64.zip", 54_106_521),
            ChecksumsAsset: new UpdateAsset("SHA256SUMS.txt", "https://github.com/get1024/Winstinct/releases/download/v1.2.0/SHA256SUMS.txt", 512));

        var win = new UpdateWindow(
            core,
            sampleManifest,
            UpdateService.GetCurrentVersion(),
            isDark ? PaletteTheme.Dark : PaletteTheme.Light,
            forcedInstallMode: UpdateInstallMode.PerUserInstaller)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Position = new PixelPoint(-2400, -2400),
        };
        win._progressBar.IsVisible = true;
        win._progressBar.IsIndeterminate = false;
        win._progressBar.Value = 64;
        win._statusText.Text = L.T("Downloading installer… 30.8 / 48.2 MB (64%) · SHA-256 & SignPath verified before install", "正在下载安装包… 30.8 / 48.2 MB（64%）· 安装前自动校验 SHA-256 与 SignPath 签名");

        win.Show();
        await Task.Delay(220);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

        var scale = win.RenderScaling > 0 ? win.RenderScaling : 1.0;
        var pxW = Math.Max(1, (int)Math.Round(win.Width * scale));
        var pxH = Math.Max(1, (int)Math.Round(win.Height * scale));
        using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
        rtb.Render(win);
        rtb.Save(outputPath, new PngBitmapEncoderOptions());

        win.Close();
    }
#endif
}
