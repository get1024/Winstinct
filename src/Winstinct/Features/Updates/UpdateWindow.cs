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
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;

namespace Winstinct.Features.Updates;

/// <summary>
/// Native Avalonia 12 in-app software update window displaying release notes, SHA-256 + Authenticode
/// download progress, and one-click silent Inno Setup upgrade &amp; automatic restart.
/// </summary>
public sealed class UpdateWindow : Window
{
    private static UpdateWindow? _active;

    private readonly AppCore _core;
    private readonly UpdateReleaseManifest _manifest;
    private readonly AppVersion _currentVersion;
    private readonly UpdateInstallMode _installMode;
    private readonly PaletteTheme? _forcedTheme;
    private readonly string _modeLabel;

    private readonly Grid _windowRoot;
    private readonly SubWindowGlassOverlay _glassOverlay;
    private readonly TextBlock _titleText;
    private readonly TextBlock _headlineText;
    private readonly TextBlock _versionDiffText;
    private readonly TextBlock? _sizeText;
    private readonly ContentControl _modePillHost;
    private readonly SelectableTextBlock _notesTextBlock;
    private readonly ProgressBar _progressBar;
    private readonly TextBlock _statusText;
    private readonly Border _errorCard;
    private readonly TextBlock _errorText;
    private readonly Rectangle _footerDivider;
    private readonly Button _primaryButton;
    private readonly TextBlock _primaryLabel;
    private readonly Button _browserButton;
    private readonly Button _skipButton;
    private readonly Button _laterButton;
    private readonly TextBlock _laterLabel;

    private PaletteTheme _theme = PaletteTheme.Dark;
    private bool _syncingTheme;
    private bool _isOpen = true;
    private CancellationTokenSource? _downloadCts;
    private VerifiedUpdatePackage? _verifiedPackage;
    private bool _isBusy;

    public UpdateWindow(
        AppCore core,
        UpdateReleaseManifest manifest,
        AppVersion currentVersion,
        PaletteTheme? forcedTheme = null,
        UpdateInstallMode? forcedInstallMode = null,
        string? initialError = null,
        VerifiedUpdatePackage? preverifiedPackage = null)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _currentVersion = currentVersion ?? throw new ArgumentNullException(nameof(currentVersion));
        _installMode = forcedInstallMode ?? AuthenticodeVerifier.DetectCurrentInstallMode();
        _forcedTheme = forcedTheme;

        Title = L.T("Winstinct Software Update", "Winstinct 软件更新");
        Width = 540;
        Height = 460;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.ConfigureTranslucentWindow(this, titleBarHeight: 36);

        SubWindowChrome.ApplyWindowIcon(this);

        _windowRoot = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"),
        };
        _glassOverlay = new SubWindowGlassOverlay { CornerRadiusValue = 8 };

        // 0. Draggable title strip (height 36 & CaptionButtonsRightMargin clear Windows caption buttons cleanly)
        var titleBar = new Grid
        {
            Height = 36,
            Background = Brushes.Transparent,
            Margin = new Thickness(14, 0, SubWindowChrome.CaptionButtonsRightMargin, 0),
        };
        SubWindowChrome.MarkDragTitleBar(titleBar);
        var titleBrand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleBrand.Children.Add(SubWindowChrome.CreateMiniBadge("\uE896", IconTint.Blue, size: 18));
        _titleText = new TextBlock
        {
            Text = L.T("Software Update", "软件更新"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleBrand.Children.Add(_titleText);
        titleBar.Children.Add(titleBrand);
        titleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        Grid.SetRow(titleBar, 0);
        _windowRoot.Children.Add(titleBar);

        // 1. Header: App Logo + Version Diff + Mode Pill
        var header = new Grid
        {
            Margin = new Thickness(20, 8, 20, 14),
            ColumnSpacing = 14,
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
        };

        if (SubWindowChrome.AppLogoBitmap is { } logoBitmap)
        {
            var img = new Image
            {
                Width = 48,
                Height = 48,
                Stretch = Stretch.Uniform,
                Source = logoBitmap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            header.Children.Add(img);
        }
        else
        {
            header.Children.Add(SubWindowChrome.CreateIconBadge("\uE896", IconTint.Blue, size: 48));
        }

        var headlineStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        _headlineText = new TextBlock
        {
            Text = L.T($"Winstinct v{_manifest.Version} is available", $"发现新版本 Winstinct v{_manifest.Version}"),
            FontSize = 17,
            FontWeight = FontWeight.Bold,
        };
        headlineStack.Children.Add(_headlineText);

        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        _versionDiffText = new TextBlock
        {
            Text = $"v{_currentVersion}  →  v{_manifest.Version}",
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        metaRow.Children.Add(_versionDiffText);
        if (_manifest.InstallerAsset is { SizeBytes: > 0 } instAsset)
        {
            _sizeText = new TextBlock
            {
                Text = $"·  {instAsset.SizeBytes / (1024.0 * 1024.0):0.1} MB",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            metaRow.Children.Add(_sizeText);
        }
        headlineStack.Children.Add(metaRow);
        Grid.SetColumn(headlineStack, 1);
        header.Children.Add(headlineStack);

        _modeLabel = _installMode switch
        {
            UpdateInstallMode.PerUserInstaller => L.T("In-App Silent Update", "应用内静默更新"),
            UpdateInstallMode.PerMachineInstaller => L.T("System Install (UAC)", "系统安装（需 UAC）"),
            _ => L.T("Portable Build", "便携版"),
        };
        _modePillHost = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_modePillHost, 2);
        header.Children.Add(_modePillHost);

        Grid.SetRow(header, 1);
        _windowRoot.Children.Add(header);

        // 2. Release Notes Card
        var notesText = string.IsNullOrWhiteSpace(_manifest.ReleaseNotes)
            ? L.T(
                "This release includes bug fixes, Liquid Glass refinements, and performance improvements. All settings, favorites, clipboard history, AI chats, and snippets remain untouched.",
                "本次更新包含问题修复、液态玻璃视觉打磨与性能优化。更新过程中您的所有设置、收藏、剪贴板历史、AI 对话与文本片段都将完整保留。")
            : _manifest.ReleaseNotes.Trim();

        _notesTextBlock = new SelectableTextBlock
        {
            Text = notesText,
            FontSize = 12.5,
            LineHeight = 19,
            TextWrapping = TextWrapping.Wrap,
        };

        var notesScroller = new ScrollViewer
        {
            Padding = new Thickness(14, 12),
            Content = _notesTextBlock,
        };

        var notesCard = SubWindowChrome.CreateGlassCard(notesScroller, cornerRadius: 12);
        notesCard.Margin = new Thickness(20, 0, 20, 12);
        notesCard.ClipToBounds = true;
        Grid.SetRow(notesCard, 2);
        _windowRoot.Children.Add(notesCard);

        // 3. Progress + Security Verification Status + Error Banner
        var progressPanel = new StackPanel
        {
            Margin = new Thickness(20, 0, 20, 12),
            Spacing = 6,
        };

        _progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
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
            TextWrapping = TextWrapping.Wrap,
        };
        progressPanel.Children.Add(_statusText);

        _errorText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        _errorCard = new Border
        {
            IsVisible = false,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Padding = new Thickness(11, 8),
            BorderThickness = new Thickness(1),
            Child = _errorText,
        };
        progressPanel.Children.Add(_errorCard);

        Grid.SetRow(progressPanel, 3);
        _windowRoot.Children.Add(progressPanel);

        // 4. Footer Bar
        var footerWrapper = new StackPanel { Spacing = 0 };
        _footerDivider = new Rectangle { Height = 1 };
        footerWrapper.Children.Add(_footerDivider);

        var footer = new Grid
        {
            Margin = new Thickness(20, 12, 20, 16),
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
        };

        var leftActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _skipButton = BuildActionButton(L.T("Skip Version", "跳过此版本"), "glass-pill", isPrimary: false, out _);
        _browserButton = BuildActionButton(L.T("GitHub", "浏览器打开"), "glass-pill", isPrimary: false, out _, glyph: "\uE8A7");
        leftActions.Children.Add(_skipButton);
        leftActions.Children.Add(_browserButton);
        footer.Children.Add(leftActions);

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        _laterButton = BuildActionButton(L.T("Later", "稍后"), "modal-cancel", isPrimary: false, out _laterLabel);

        var canSilentInstall = _manifest.InstallerAsset is not null && _manifest.ChecksumsAsset is not null;
        var primaryText = !canSilentInstall
            ? L.T("Open Release Page", "打开发布页面")
            : _installMode == UpdateInstallMode.Portable
                ? L.T("Install & Upgrade", "下载安装版升级")
                : L.T("Update & Restart", "立即下载并重启更新");
        _primaryButton = BuildActionButton(primaryText, "glass-accent", isPrimary: true, out _primaryLabel, glyph: "\uE896");

        rightActions.Children.Add(_laterButton);
        rightActions.Children.Add(_primaryButton);
        Grid.SetColumn(rightActions, 2);
        footer.Children.Add(rightActions);

        footerWrapper.Children.Add(footer);
        Grid.SetRow(footerWrapper, 4);
        _windowRoot.Children.Add(footerWrapper);

        Grid.SetRow(_glassOverlay, 0);
        Grid.SetRowSpan(_glassOverlay, 5);
        _windowRoot.Children.Add(_glassOverlay);

        Content = _windowRoot;

        _skipButton.Click += (_, _) =>
        {
            _core.Onboarding.DismissUpdateVersion(_manifest.Version.ToString());
            _core.Updates.NotifyVersionSkipped(_manifest.Version);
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

        ActualThemeVariantChanged += (_, _) =>
        {
            if (_syncingTheme || _forcedTheme is not null) return;
            _theme = SubWindowChrome.ResolveWindowTheme(this);
            ApplyTheme();
        };

        _core.SettingsChanged += OnCoreSettingsChanged;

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
            _isOpen = false;
            _core.SettingsChanged -= OnCoreSettingsChanged;
            CancelDownload();
            if (ReferenceEquals(_active, this)) _active = null;
        };

        if (preverifiedPackage is not null
            && preverifiedPackage.Manifest.Version.Equals(_manifest.Version)
            && File.Exists(preverifiedPackage.InstallerPath))
        {
            _verifiedPackage = preverifiedPackage;
            _statusText.Text = L.T(
                "Update verified and ready to install.",
                "更新包已校验就绪，点击即可静默安装并重启。");
            _primaryLabel.Text = L.T("Restart & Install", "立即重启并安装");
        }

        if (!string.IsNullOrWhiteSpace(initialError))
        {
            _errorText.Text = initialError.Trim();
            _errorCard.IsVisible = true;
            _statusText.Text = L.T(
                "You can retry or download the release manually from GitHub.",
                "您可以点击重试，或通过「浏览器打开」前往 GitHub 手动下载。");
            if (canSilentInstall) _primaryLabel.Text = L.T("Retry Update", "重试更新");
        }

        SyncRequestedTheme();
        _theme = _forcedTheme ?? SubWindowChrome.ResolveWindowTheme(this);
        ApplyTheme();
    }

    public static void ShowOrFocus(
        AppCore core,
        UpdateReleaseManifest manifest,
        AppVersion currentVersion,
        string? initialError = null,
        VerifiedUpdatePackage? preverifiedPackage = null)
    {
        if (_active is { } existing)
        {
            if (existing._manifest.Version == manifest.Version)
            {
                if (!string.IsNullOrWhiteSpace(initialError))
                {
                    existing._errorText.Text = initialError.Trim();
                    existing._errorCard.IsVisible = true;
                    existing._primaryLabel.Text = L.T("Retry Update", "重试更新");
                }
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }
            existing.Close();
        }

        var win = new UpdateWindow(
            core,
            manifest,
            currentVersion,
            initialError: initialError,
            preverifiedPackage: preverifiedPackage);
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
        _skipButton.IsEnabled = false;
        _laterLabel.Text = L.T("Cancel", "取消");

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
            _skipButton.IsEnabled = true;
            _laterLabel.Text = L.T("Later", "稍后");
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

    private void OnCoreSettingsChanged(SettingsDiff diff)
    {
        if (!diff.Affects(SettingsSection.Appearance)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isOpen) return;
            if (_forcedTheme is null)
            {
                SyncRequestedTheme();
                _theme = SubWindowChrome.ResolveWindowTheme(this);
            }
            ApplyTheme();
        });
    }

    private void SyncRequestedTheme()
    {
        _syncingTheme = true;
        try
        {
            RequestedThemeVariant = _forcedTheme is not null
                ? (_forcedTheme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light)
                : SubWindowChrome.ToThemeVariant(_core.Settings.ThemeMode);
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    private void ApplyTheme()
    {
        var theme = _theme;
        _windowRoot.Background = SubWindowChrome.WindowCanvas(theme, _core.Settings.LiquidGlassIntensity);
        _glassOverlay.IsDark = theme.IsDark;

        _titleText.Foreground = theme.TextPrimary;
        _headlineText.Foreground = theme.TextPrimary;
        _versionDiffText.Foreground = theme.Accent;
        if (_sizeText is not null) _sizeText.Foreground = theme.TextTertiary;

        var modePill = SubWindowChrome.StatusPill(_modeLabel, theme.Accent, theme);
        modePill.VerticalAlignment = VerticalAlignment.Center;
        _modePillHost.Content = modePill;

        _notesTextBlock.Foreground = theme.TextSecondary;
        _statusText.Foreground = theme.TextTertiary;
        _errorText.Foreground = theme.Destructive;
        _errorCard.Background = theme.DangerSurface;
        _errorCard.BorderBrush = theme.DangerBorder;
        _footerDivider.Fill = theme.Separator;
    }

    private static Button BuildActionButton(string label, string styleClass, bool isPrimary, out TextBlock textBlock, string? glyph = null)
    {
        textBlock = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = isPrimary ? FontWeight.SemiBold : FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };

        Control content;
        if (!string.IsNullOrEmpty(glyph))
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = PaletteTheme.GlyphFont,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            });
            stack.Children.Add(textBlock);
            content = stack;
        }
        else
        {
            content = textBlock;
        }

        var button = new Button
        {
            Content = content,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(isPrimary ? 14 : 12, 0),
            CornerRadius = new CornerRadius(16),
        };
        button.Classes.Add(styleClass);
        return button;
    }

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

        await SubWindowChrome.CapturePreviewPngAsync(win, win._windowRoot, outputPath, settleDelayMs: 220);
    }
#endif
}
