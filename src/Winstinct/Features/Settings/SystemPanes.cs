using System.Security.Principal;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Winstinct.Core.CloudSync;
using Winstinct.Core.Files;
using Winstinct.Core.Settings;
using Winstinct.Core.Updates;
using Winstinct.Features.CloudSync;
using Winstinct.Features.Updates;
using Winstinct.Launcher;
using Winstinct.Services;

namespace Winstinct.Features.Settings;

internal static class SystemPanes
{
    public static IReadOnlyList<Control> BuildPermissions(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var theme = pane.Theme;
        var isElevated = IsProcessElevated();
        var hotkeyValid = HotKeyChord.Parse(core.Settings.Hotkey) is not null;

        var fileStatus = core.FileIndexStatus;
        var fileEngineName = fileStatus.Engine switch
        {
            FileIndexEngineKind.NtfsService => L.EngineNtfsService,
            FileIndexEngineKind.UserSpace => L.EngineUserSpace,
            FileIndexEngineKind.Everything => L.EngineEverything,
            _ => L.EngineNone,
        };
        var fileSubtitle = fileStatus.IndexedCount > 0
            ? $"{fileEngineName} · {L.FileIndexingCount(fileStatus.IndexedCount)}"
            : $"{fileEngineName} · {L.T("Built-in native file search works out of the box (no external install required).", "内置原生文件搜索开箱即用，无需安装第三方软件。")}";
        var filePill = fileStatus.State switch
        {
            FileIndexState.Ready => SettingsUiKit.StatusPill(L.T("Ready", "就绪"), SettingsUiKit.SuccessBrush(theme), theme),
            FileIndexState.Indexing => SettingsUiKit.StatusPill(L.T("Indexing…", "索引中…"), SettingsUiKit.AccentBrush(theme), theme),
            FileIndexState.Degraded => SettingsUiKit.StatusPill(L.T("Degraded", "降级"), SettingsUiKit.WarningBrush(theme), theme),
            _ => SettingsUiKit.StatusPill(L.T("Unavailable", "不可用"), SettingsUiKit.WarningBrush(theme), theme),
        };

        return
        [
            SettingsUiKit.Section(
                L.T("Integration Health Dashboard", "系统集成健康状态"),
                L.T("Winstinct runs cleanly as a standard user (asInvoker) with zero hidden network telemetry.",
                    "Winstinct 默认以标准用户权限（asInvoker）运行，零后台网络遥测。"),
                [
                    SettingsUiKit.Row(
                        L.T("Global Hotkey Registration", "全局快捷键注册"),
                        L.T($"Current chord: {core.Settings.Hotkey}", $"当前快捷键：{core.Settings.Hotkey}"),
                        SettingsUiKit.StatusPill(
                            hotkeyValid ? L.T("Valid", "正常") : L.T("Invalid", "无效"),
                            hotkeyValid ? SettingsUiKit.SuccessBrush(theme) : theme.Destructive,
                            theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Windows Elevation / UIPI", "进程权限 / UIPI"),
                        isElevated
                            ? L.T("Running as Administrator (can interact with elevated windows).", "当前以管理员运行（可响应提权窗口）。")
                            : L.T("Running as Standard User (recommended; Windows UIPI blocks hooks over elevated admin apps).",
                                  "当前以标准用户运行（推荐；Windows UIPI 会拦截普通权限进程对管理员窗口的热键）。"),
                        SettingsUiKit.StatusPill(
                            isElevated ? L.T("Administrator", "管理员") : L.T("Standard User", "标准用户"),
                            isElevated ? SettingsUiKit.WarningBrush(theme) : SettingsUiKit.SuccessBrush(theme),
                            theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("File Search Indexer", "文件搜索索引引擎"),
                        fileSubtitle,
                        filePill,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Clipboard Format Listener", "剪贴板监听服务"),
                        L.T("Uses native Win32 AddClipboardFormatListener with password-manager exclusion.", "采用原生 Win32 剪贴板监听并内置密码管理器排除列表。"),
                        SettingsUiKit.StatusPill(
                            core.Settings.Clipboard.Enabled ? L.T("Active", "运行中") : L.T("Disabled", "已关闭"),
                            core.Settings.Clipboard.Enabled ? SettingsUiKit.SuccessBrush(theme) : theme.TextSecondary,
                            theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Snippet Keystroke Auto-Expansion Hook", "文本片段自动展开钩子"),
                        L.T("Opt-in WH_KEYBOARD_LL hook — installed ONLY when Snippets + Auto-Expand are both enabled.", "仅在同时启用「文本片段」和「全局自动展开」时才会安装。"),
                        SettingsUiKit.StatusPill(
                            core.Settings.Snippets.Enabled && core.Settings.Snippets.AutoExpandEnabled ? L.T("Active", "运行中") : L.T("Inactive", "未启用"),
                            core.Settings.Snippets.Enabled && core.Settings.Snippets.AutoExpandEnabled ? SettingsUiKit.AccentBrush(theme) : theme.TextSecondary,
                            theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Local Data Directory", "本地数据目录"),
                        AppPaths.Root,
                        SettingsUiKit.PillButton(L.T("Open Folder", "打开目录"), () => AppLauncher.Open(AppPaths.Root), theme),
                        theme),
                ],
                theme),
        ];
    }

    public static IReadOnlyList<Control> BuildBackupSync(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var theme = pane.Theme;

        var backupBtn = SettingsUiKit.PillButton(L.T("Export Snapshot", "导出配置快照"), () =>
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var target = Path.Combine(AppPaths.Root, $"winstinct-backup-{stamp}.json");
            File.WriteAllText(target, SettingsSerializer.Serialize(core.Settings));
            AppLauncher.Reveal(target);
            pane.ShowToast(L.T($"Exported {Path.GetFileName(target)}", $"已导出 {Path.GetFileName(target)}"), false);
        }, theme, accent: true);

        var cs = core.Settings.CloudSync;
        var transportOptions = new (SyncTransportKind Value, string Label)[]
        {
            (SyncTransportKind.Disabled, L.T("Disabled", "已停用")),
            (SyncTransportKind.Folder, L.T("Synced Folder (OneDrive / Dropbox / Syncthing)", "同步文件夹（OneDrive / Dropbox / Syncthing）")),
            (SyncTransportKind.WebDav, L.T("WebDAV Server (HTTPS)", "WebDAV 服务器（HTTPS）")),
        };

        var syncFolderControls = SettingsUiKit.InlineTextAction(
            cs.SyncFolderPath ?? "",
            L.T(@"e.g. C:\Users\You\OneDrive\WinstinctSync", @"如 C:\Users\You\OneDrive\WinstinctSync"),
            240,
            12,
            L.T("Apply", "应用"),
            path => pane.Mutate(next => next.CloudSync.SyncFolderPath = string.IsNullOrWhiteSpace(path) ? null : path,
                L.T("Sync folder updated", "云同步文件夹已更新")),
            theme);

        var webdavUrlControls = SettingsUiKit.InlineTextAction(
            cs.WebDavUrl ?? "",
            "https://dav.example.com/winstinct/",
            240,
            12,
            L.T("Apply", "应用"),
            url => pane.Mutate(next => next.CloudSync.WebDavUrl = string.IsNullOrWhiteSpace(url) ? null : url,
                L.T("WebDAV URL updated", "WebDAV 地址已更新")),
            theme);

        var webdavUserBox = SettingsUiKit.CreateTextInput(
            text: cs.WebDavUsername ?? "",
            placeholder: L.T("Username", "用户名"),
            width: 140,
            fontSize: 12);
        var hasWebDavPw = SecretVault.Has(CloudSyncService.WebDavPasswordVaultKey);
        var webdavPwBox = SettingsUiKit.CreateTextInput(
            placeholder: hasWebDavPw ? "•••••••• (saved)" : L.T("Password (DPAPI)", "密码（DPAPI）"),
            width: 140,
            fontSize: 12,
            passwordChar: '•');
        var webdavAuthControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        webdavAuthControls.Children.Add(webdavUserBox);
        webdavAuthControls.Children.Add(webdavPwBox);
        webdavAuthControls.Children.Add(SettingsUiKit.PillButton(L.T("Save", "保存"), () =>
        {
            var user = webdavUserBox.Text?.Trim();
            pane.Mutate(next => next.CloudSync.WebDavUsername = string.IsNullOrWhiteSpace(user) ? null : user, null);
            var pw = webdavPwBox.Text;
            if (!string.IsNullOrEmpty(pw))
            {
                SecretVault.Set(CloudSyncService.WebDavPasswordVaultKey, pw);
            }
            pane.ShowToast(L.T("WebDAV credentials saved", "WebDAV 凭据已保存"), false);
            pane.Refresh();
        }, theme, accent: true));

        // E2EE Passphrase stored strictly in SecretVault (CloudSyncService.PassphraseVaultKey).
        var hasPassphrase = SecretVault.Has(CloudSyncService.PassphraseVaultKey);
        var passphraseBox = SettingsUiKit.CreateTextInput(
            placeholder: hasPassphrase
                ? L.T("•••••••••••••••• (set in DPAPI vault)", "••••••••••••••••（已存入 DPAPI 密钥库）")
                : L.T("Enter strong E2EE sync passphrase…", "输入端到端加密同步口令…"),
            width: 220,
            fontSize: 12.5,
            passwordChar: '•');
        var passphraseControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        passphraseControls.Children.Add(SettingsUiKit.StatusPill(
            hasPassphrase ? L.T("Vault Ready", "已配置") : L.T("Required", "未设置"),
            hasPassphrase ? SettingsUiKit.SuccessBrush(theme) : SettingsUiKit.WarningBrush(theme),
            theme));
        passphraseControls.Children.Add(passphraseBox);
        passphraseControls.Children.Add(SettingsUiKit.PillButton(L.T("Save", "保存"), () =>
        {
            var pass = passphraseBox.Text;
            if (string.IsNullOrWhiteSpace(pass) || pass.Length < 8)
            {
                pane.ShowToast(L.T("Passphrase should be at least 8 characters", "加密口令建议至少 8 位字符"), true);
                return;
            }
            SecretVault.Set(CloudSyncService.PassphraseVaultKey, pass);
            pane.ShowToast(L.T("E2EE sync passphrase saved in DPAPI vault", "端到端加密口令已通过 DPAPI 安全保存"), false);
            pane.Refresh();
        }, theme, accent: true));
        if (hasPassphrase)
        {
            passphraseControls.Children.Add(SettingsUiKit.PillButton(L.T("Clear", "清除"), () =>
            {
                SecretVault.Remove(CloudSyncService.PassphraseVaultKey);
                pane.ShowToast(L.T("Sync passphrase cleared", "已清除同步加密口令"), false);
                pane.Refresh();
            }, theme, destructive: true));
        }

        // Sync Categories checkboxes
        var categorySpecs = new (SyncCategory Flag, string Label)[]
        {
            (SyncCategory.Settings, L.T("Settings", "偏好设置")),
            (SyncCategory.Customization, L.T("Aliases & Hotkeys", "别名与快捷键")),
            (SyncCategory.Snippets, L.T("Snippets", "文本片段")),
            (SyncCategory.Quicklinks, L.T("Quicklinks", "快捷链接")),
            (SyncCategory.WindowLayouts, L.T("Window Layouts", "窗口布局")),
            (SyncCategory.CustomCommands, L.T("Custom Commands", "自定义命令")),
            (SyncCategory.Notes, L.T("Notes", "悬浮便签")),
            (SyncCategory.Widgets, L.T("Widgets", "小组件")),
            (SyncCategory.ClipboardText, L.T("Clipboard Text (Opt-in)", "剪贴板文本（可选）")),
        };
        var categoriesWrap = new WrapPanel { Margin = new Thickness(14, 10, 14, 8) };
        foreach (var (flag, label) in categorySpecs)
        {
            var capturedFlag = flag;
            var cb = new CheckBox
            {
                Content = label,
                IsChecked = cs.Categories.HasFlag(capturedFlag),
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 16, 6),
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                var checkedNow = cb.IsChecked == true;
                pane.Mutate(next =>
                {
                    if (checkedNow) next.CloudSync.Categories |= capturedFlag;
                    else next.CloudSync.Categories &= ~capturedFlag;
                }, null);
            };
            categoriesWrap.Children.Add(cb);
        }

        // Device ID & Last Sync readout + Sync Now button
        var shortDeviceId = core.SyncState.DeviceId.Length > 12 ? core.SyncState.DeviceId[..12] : core.SyncState.DeviceId;
        var lastSyncLabel = core.SyncState.LastSyncUtc is { } lastSync
            ? lastSync.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : L.T("Never", "从未同步");
        var syncNowBtn = SettingsUiKit.PillButton(L.T("Sync Now", "立即同步"), () =>
        {
            if (core.SyncNowHandler is { } handler)
            {
                pane.ShowToast(L.T("Running E2EE Cloud Sync…", "正在执行端到端加密同步…"), false);
                _ = Task.Run(async () =>
                {
                    try { await handler(true); }
                    finally { Dispatcher.UIThread.Post(pane.Refresh); }
                });
            }
            else
            {
                pane.LaunchPaletteCommand(CommandId.SyncNow);
            }
        }, theme, accent: true);

        var cloudSyncRows = new List<Control>
        {
            SettingsUiKit.ToggleRow(
                L.T("Enable E2EE Cloud Sync", "启用端到端加密云同步"),
                L.T("All payloads are encrypted locally with AES-256-GCM + PBKDF2 before leaving your device.", "所有同步数据离开本机前均使用 AES-256-GCM + PBKDF2 在客户端完成加密。"),
                cs.Enabled,
                val => pane.Mutate(next => next.CloudSync.Enabled = val, null),
                theme),
            SettingsUiKit.ComboRow(
                L.T("Sync Transport", "同步传输方式"),
                L.T("Use a locally synced cloud folder (OneDrive/Dropbox/iCloud) or your own WebDAV server.", "通过本地同步目录（如 OneDrive/Dropbox）或自建 WebDAV 服务器同步。"),
                transportOptions,
                cs.Transport,
                val =>
                {
                    pane.Mutate(next => next.CloudSync.Transport = val, null);
                    pane.Refresh();
                },
                theme,
                width: 265),
        };

        if (cs.Transport == SyncTransportKind.Folder)
        {
            cloudSyncRows.Add(SettingsUiKit.Row(
                L.T("Sync Folder Path", "同步文件夹路径"),
                L.T("Encrypted .spsync vault files are reconciled atomically inside this folder.", "加密的 .spsync 文件将在该目录中自动安全同步与合并。"),
                syncFolderControls,
                theme));
        }
        else if (cs.Transport == SyncTransportKind.WebDav)
        {
            cloudSyncRows.Add(SettingsUiKit.Row(
                L.T("WebDAV Endpoint URL", "WebDAV 服务器地址"),
                L.T("HTTPS folder URL where encrypted .spsync files are stored.", "用于存放加密 .spsync 对象的 HTTPS 目录地址。"),
                webdavUrlControls,
                theme));
            cloudSyncRows.Add(SettingsUiKit.Row(
                L.T("WebDAV Credentials", "WebDAV 账号密码"),
                L.T("Password is stored strictly inside Windows DPAPI vault.", "密码仅保存在 Windows DPAPI 加密密钥库中。"),
                webdavAuthControls,
                theme));
        }

        cloudSyncRows.Add(SettingsUiKit.Row(
            L.T("E2EE Sync Passphrase", "端到端加密口令"),
            L.T("Use the exact same passphrase on all your Windows PCs. Never leaves your device.", "在多台 Windows 设备上填写相同口令即可解密同步，口令永不上传。"),
            passphraseControls,
            theme));
        cloudSyncRows.Add(categoriesWrap);
        cloudSyncRows.Add(SettingsUiKit.Row(
            L.T("Device & Sync Status", "设备与同步状态"),
            L.T($"Device ID: {shortDeviceId} · Last sync: {lastSyncLabel} · {core.SyncState.KnownDevices.Count} device(s) · {core.SyncState.SyncedKeys.Count} item(s)",
                $"设备 ID：{shortDeviceId} · 上次同步：{lastSyncLabel} · {core.SyncState.KnownDevices.Count} 台设备 · {core.SyncState.SyncedKeys.Count} 个同步项"),
            syncNowBtn,
            theme));

        return
        [
            SettingsUiKit.Section(
                L.T("End-to-End Encrypted Cloud Sync", "端到端加密云同步 (E2EE)"),
                L.T("Zero-knowledge client-side encrypted sync across Windows PCs — API keys and local-only hardware preferences are excluded automatically.",
                    "零知识客户端加密多端同步，API 密钥与本机硬件专属配置自动隔离不上传。"),
                cloudSyncRows,
                theme),

            SettingsUiKit.Section(
                L.T("Portable Backups & Migration", "便携备份与配置迁移"),
                L.T("Export or restore full .winstinct archives (settings, quicklinks, snippets, notes, layouts, custom commands) or import Raycast .rayconfig files.",
                    "导出或还原完整 .winstinct 备份归档（设置、快捷链接、文本片段、便签、布局与自定义命令），或导入 Raycast .rayconfig 文件。"),
                [
                    SettingsUiKit.Row(
                        L.T("Export .winstinct Backup", "导出 .winstinct 备份"),
                        L.T("Choose categories to package into a portable .winstinct archive (secrets & clipboard history excluded by default).", "自选导出分类打包为便携 .winstinct 归档（默认自动排除敏感凭据与剪贴板历史）。"),
                        SettingsUiKit.PillButton(L.T("Export .winstinct Backup", "导出 .winstinct 备份"), () =>
                            pane.LaunchPaletteCommand(CommandId.ExportBackup), theme, accent: true),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Import .winstinct Backup", "导入 .winstinct 备份"),
                        L.T("Inspect and selectively restore settings, snippets, quicklinks, layouts, and custom commands from an archive.", "预览归档清单并按需恢复设置、片段、快捷链接、布局与自定义命令。"),
                        SettingsUiKit.PillButton(L.T("Import .winstinct Backup", "导入 .winstinct 备份"), () =>
                            pane.LaunchPaletteCommand(CommandId.ImportBackup), theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Import Raycast .rayconfig", "导入 Raycast .rayconfig"),
                        L.T("Migrate Quicklinks and Snippets from an exported Raycast .rayconfig or JSON file (optional password supported).", "从导出的 Raycast .rayconfig 或 JSON 文件一键迁移快捷链接与文本片段（支持密码解密）。"),
                        SettingsUiKit.PillButton(L.T("Import Raycast .rayconfig", "导入 Raycast .rayconfig"), () =>
                            pane.LaunchPaletteCommand(CommandId.ImportRaycast), theme),
                        theme),
                ],
                theme),

            SettingsUiKit.Section(
                L.T("Local Configuration Snapshot", "本地配置快照"),
                L.T("All Winstinct stores use clean human-readable JSON, Markdown, and SQLite files in your profile.",
                    "Winstinct 所有数据均以可读的 JSON、Markdown 与 SQLite 文件保存在本地用户目录。"),
                [
                    SettingsUiKit.Row(
                        L.T("Export Settings JSON Backup", "导出设置 JSON 备份"),
                        L.T("Writes a timestamped copy of your current configuration and reveals it in Explorer.", "生成带时间戳的当前配置副本并在资源管理器中定位。"),
                        backupBtn,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Open Data Directory", "打开本地数据目录"),
                        L.T($"Settings, Quicklinks ({core.Quicklinks.All.Count}), Snippets, Calculator History, and Ranking.",
                            $"包含设置、快捷链接（{core.Quicklinks.All.Count}）、文本片段、计算历史与排序文件。"),
                        SettingsUiKit.PillButton(L.T("Open Folder", "打开目录"), () => AppLauncher.Open(AppPaths.Root), theme),
                        theme),
                ],
                theme),

            pane.Commands.BuildFeatureCommandsSection(
                L.T("Backup & Sync Shortcuts", "备份与同步命令快捷键"),
                L.T("Assign aliases or hotkeys for Cloud Sync Now, Backup Export/Import, and Raycast migration.", "为「立即云同步」「导出/导入备份」与「导入 Raycast 配置」配置别名或快捷键。"),
                CommandCatalog.EntriesFor(
                    CommandId.SyncNow,
                    CommandId.ExportBackup,
                    CommandId.ImportBackup,
                    CommandId.ImportRaycast),
                theme),
        ];
    }

    public static IReadOnlyList<Control> BuildAdvanced(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var theme = pane.Theme;
        var diag = SettingsStore.LoadWithDiagnostics();

        var diagRows = new List<Control>
        {
            SettingsUiKit.Row(
                L.T("Schema Validation", "配置架构校验"),
                diag.Issues.Count == 0
                    ? L.T("settings.json parsed cleanly with zero warnings or invalid keys.", "settings.json 解析正常，无任何警告或无效字段。")
                    : L.T($"Found {diag.Issues.Count} non-fatal issue(s); valid settings remain intact.", $"检测到 {diag.Issues.Count} 处非致命问题，其余有效配置不受影响。"),
                SettingsUiKit.StatusPill(
                    diag.Issues.Count == 0 ? L.T("Valid · 0 Issues", "正常 · 0 问题") : L.T($"{diag.Issues.Count} Issue(s)", $"{diag.Issues.Count} 处问题"),
                    diag.Issues.Count == 0 ? SettingsUiKit.SuccessBrush(theme) : SettingsUiKit.WarningBrush(theme),
                    theme),
                theme),
        };

        foreach (var issue in diag.Issues)
        {
            diagRows.Add(new TextBlock
            {
                Text = $"• {issue.Path}: {issue.Message}",
                FontFamily = SettingsUiKit.MonoFont,
                FontSize = 11.5,
                Foreground = SettingsUiKit.WarningBrush(theme),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(14, 6),
            });
        }

        var fileButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        fileButtons.Children.Add(SettingsUiKit.PillButton(L.T("Open settings.json", "打开 settings.json"), () =>
        {
            core.OpenSettingsFile();
            pane.ShowToast(L.T("Opened settings.json", "已打开 settings.json"), false);
        }, theme, accent: true));
        fileButtons.Children.Add(SettingsUiKit.PillButton(L.T("Reload from Disk", "从磁盘重载"), () =>
        {
            var diff = core.ReloadSettingsFromDisk();
            pane.ShowToast(diff.HasChanges
                ? L.T($"Reloaded ({diff.Changes.Count} changes applied)", $"已重载并应用 {diff.Changes.Count} 项更改")
                : L.T("Settings already up to date", "配置已是最新状态"), false);
            pane.RebuildChrome();
        }, theme));
        fileButtons.Children.Add(SettingsUiKit.PillButton(L.T("Open Data Folder", "打开数据目录"), () =>
            AppLauncher.Open(AppPaths.Root), theme));

        // Deep Links (winstinct://) persistent consent rules.
        var allowedRules = core.DeepLinkConsents.AllowedRules;
        var deepLinkRows = new List<Control>();
        if (allowedRules.Count == 0)
        {
            deepLinkRows.Add(SettingsUiKit.EmptyNote(
                L.T(
                    "No persistent “Always Allow” rules saved yet. Risky winstinct:// links (system actions, custom commands, scripts) always prompt for consent before running.",
                    "当前尚无持久化的「始终允许」规则。涉及系统操作、自定义命令或脚本的高风险 winstinct:// 深度链接在执行前均会请求确认。"),
                theme));
        }
        else
        {
            foreach (var rule in allowedRules)
            {
                var capturedRule = rule;
                var rightPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                rightPanel.Children.Add(SettingsUiKit.StatusPill(capturedRule.Kind.ToString(), SettingsUiKit.AccentBrush(theme), theme));
                var revokeBtn = SettingsUiKit.PillButton(L.T("Revoke", "撤销"), () =>
                {
                    if (core.DeepLinkConsents.Revoke(capturedRule.Kind, capturedRule.TargetId))
                    {
                        pane.ShowToast(L.T($"Revoked consent for {capturedRule.TargetId}", $"已撤销 {capturedRule.TargetId} 的自动授权"), false);
                        pane.Refresh();
                    }
                }, theme, destructive: true);
                revokeBtn.Padding = new Thickness(9, 4);
                rightPanel.Children.Add(revokeBtn);

                var grantedText = capturedRule.GrantedAtUtc == DateTimeOffset.UnixEpoch
                    ? L.T("Always allowed", "已永久授权")
                    : L.T($"Allowed on {capturedRule.GrantedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}", $"授权于 {capturedRule.GrantedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}");

                deepLinkRows.Add(SettingsUiKit.Row(
                    $"winstinct://{capturedRule.Kind.ToString().ToLowerInvariant()}/{capturedRule.TargetId}",
                    grantedText,
                    rightPanel,
                    theme));
            }

            if (allowedRules.Count >= 2)
            {
                deepLinkRows.Add(SettingsUiKit.Row(
                    L.T("Revoke All Saved Consents", "撤销全部自动授权"),
                    L.T("Reset all saved “Always Allow” rules so future deep links prompt again.", "清空全部已保存的「始终允许」规则，后续调用将重新询问确认。"),
                    SettingsUiKit.PillButton(L.T("Revoke All", "全部撤销"), () =>
                    {
                        core.DeepLinkConsents.Clear();
                        pane.ShowToast(L.T("All deep link consents revoked", "已撤销全部深度链接授权"), false);
                        pane.Refresh();
                    }, theme, destructive: true),
                    theme));
            }
        }

        return
        [
            SettingsUiKit.Section(
                L.T("Settings File (settings.json)", "配置文件（settings.json）"),
                L.T("Hand-edited keys and comments are preserved safely via atomic writes.", "通过原子写入保存，完整保留手动编辑与未知扩展字段。"),
                [
                    SettingsUiKit.Row(
                        L.T("File Location", "文件路径"),
                        AppPaths.Settings,
                        fileButtons,
                        theme),
                ],
                theme),

            SettingsUiKit.Section(L.T("Live Diagnostics", "实时校验诊断"), null, diagRows, theme),

            SettingsUiKit.Section(
                L.T($"Deep Links (winstinct://) · {allowedRules.Count} Allowed", $"深度链接 (winstinct://) · {allowedRules.Count} 条已授权"),
                L.T("Manage targets you previously trusted with “Always Allow” when triggered from external apps or scripts.",
                    "管理您曾对外部应用或脚本触发的 winstinct:// 链接授予的「始终允许」权限。"),
                deepLinkRows,
                theme),

            SettingsUiKit.Section(
                L.T("Danger Zone", "重置操作"),
                null,
                [
                    SettingsUiKit.Row(
                        L.T("Reset All Settings to Defaults", "恢复全部默认设置"),
                        L.T("Restores default preferences without deleting your clipboard, snippets, or quicklinks.", "仅恢复默认偏好设置，不会删除剪贴板、片段或快捷链接数据。"),
                        SettingsUiKit.PillButton(L.T("Reset Defaults", "恢复默认"), () =>
                        {
                            core.ApplySettings(new WinstinctSettings(), save: true);
                            pane.ShowToast(L.T("All settings reset to defaults", "所有设置已恢复为默认值"), false);
                            pane.RebuildChrome();
                        }, theme, destructive: true),
                        theme),
                ],
                theme),
        ];
    }

    public static IReadOnlyList<Control> BuildAbout(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var theme = pane.Theme;

        var hero = new Grid { Margin = new Thickness(18, 18), ColumnSpacing = 16 };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (SettingsUiKit.AppLogoBitmap is { } logoBitmap)
        {
            var logo = new Image
            {
                Width = 56,
                Height = 56,
                Stretch = Stretch.Uniform,
                Source = logoBitmap,
            };
            RenderOptions.SetBitmapInterpolationMode(logo, BitmapInterpolationMode.HighQuality);
            hero.Children.Add(logo);
        }
        else
        {
            hero.Children.Add(SettingsUiKit.CreateIconBadge("\uE721", IconTint.Blue, size: 56));
        }

        var currentVersion = UpdateService.GetCurrentVersion();
        var installMode = AuthenticodeVerifier.DetectCurrentInstallMode();
        var updates = core.Updates;
        var stagedUpdate = updates.StagedPackage;
        var pendingUpdate = updates.AvailableRelease;
        var isCheckingUpdates = updates.IsChecking;
        var lastCheckedUtc = updates.LastCheckedUtc;

        var titleStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "Winstinct",
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = L.T(
                $"Version {currentVersion} · .NET 10 · Avalonia 12.2.2 · SkiaSharp Liquid Glass",
                $"版本 {currentVersion} · .NET 10 · Avalonia 12.2.2 · SkiaSharp 液态玻璃"),
            FontSize = 12.5,
            Foreground = theme.TextSecondary,
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = L.T("Native Windows 10/11 quick launcher — fast, local-first, open source (AGPL-3.0).", "原生 Windows 10/11 快速启动器 —— 极速、本地优先、开源免费（AGPL-3.0）。"),
            FontSize = 12,
            Foreground = theme.TextTertiary,
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(titleStack, 1);
        hero.Children.Add(titleStack);

        var heroActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        heroActions.Children.Add(SettingsUiKit.PillButton(L.T("Support Winstinct", "支持 Winstinct"), () =>
        {
            if (core.OpenSupportWindow is { } openSupport) openSupport();
            else pane.LaunchPaletteCommand(CommandId.SupportWinstinct);
        }, theme));
        heroActions.Children.Add(SettingsUiKit.PillButton("GitHub", () =>
            AppLauncher.Open("https://github.com/get1024/Winstinct"), theme, accent: true, trailingGlyph: "\uE8A7"));
        Grid.SetColumn(heroActions, 2);
        hero.Children.Add(heroActions);

        var modeSubtitle = installMode switch
        {
            UpdateInstallMode.PerUserInstaller => L.T("Per-user installer · Supports 1-click silent in-app updates (no UAC).", "当前用户安装版 · 支持应用内一键静默更新（免 UAC）。"),
            UpdateInstallMode.PerMachineInstaller => L.T("System-wide installer · Supports 1-click silent in-app updates (with UAC).", "系统级安装版 · 支持应用内一键静默更新（需 UAC 确认）。"),
            _ => L.T("Portable build · Download signed installer or portable .zip from GitHub Releases.", "便携版运行 · 可一键下载安装版升级或从 GitHub Releases 获取最新便携包。"),
        };

        var checkStatusText = isCheckingUpdates
            ? L.T("Checking for updates…", "正在检查更新…")
            : lastCheckedUtc is { } lastChecked
                ? FormatLastChecked(lastChecked)
                : L.T("Not checked yet", "尚未检查更新");
        var updateRowSubtitle = $"{modeSubtitle}\n{checkStatusText}";

        var updateActionButton = stagedUpdate is not null
            ? SettingsUiKit.PillButton(
                L.T($"Restart to v{stagedUpdate.Manifest.Version}", $"重启更新至 v{stagedUpdate.Manifest.Version}"),
                () => updates.RestartToApplyUpdate(),
                theme,
                accent: true)
            : pendingUpdate is not null
                ? SettingsUiKit.PillButton(
                    L.T($"Update to v{pendingUpdate.Version}", $"立即更新至 v{pendingUpdate.Version}"),
                    () => UpdateWindow.ShowOrFocus(core, pendingUpdate, currentVersion, preverifiedPackage: stagedUpdate),
                    theme,
                    accent: true)
                : SettingsUiKit.PillButton(
                    L.T("Check for Updates", "检查更新"),
                    () =>
                    {
                        pane.ShowToast(L.T("Checking for updates…", "正在检查更新…"), false);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                var outcome = await updates.CheckForUpdatesAsync(manual: true, showPaletteOnUpdate: false);
                                Dispatcher.UIThread.Post(() =>
                                {
                                    pane.Refresh();
                                    if (!outcome.Succeeded)
                                    {
                                        pane.ShowToast(
                                            L.T($"Update check failed ({outcome.Error ?? "offline"})", $"检查更新失败（{outcome.Error ?? "网络不可用"}）"),
                                            true);
                                    }
                                    else if (outcome.UpdateAvailable && outcome.LatestRelease is { } rel)
                                    {
                                        pane.ShowToast(
                                            L.T($"Winstinct v{rel.Version} is available", $"发现新版本 Winstinct v{rel.Version}"),
                                            false);
                                    }
                                    else
                                    {
                                        pane.ShowToast(
                                            L.T($"Winstinct is up to date (v{outcome.CurrentVersion})", $"Winstinct 已是最新版本（v{outcome.CurrentVersion}）"),
                                            false);
                                    }
                                });
                            }
                            catch (Exception ex)
                            {
                                Dispatcher.UIThread.Post(() => pane.ShowToast(ex.Message, true));
                            }
                        });
                    },
                    theme,
                    accent: true);

        var updateRowTitle = stagedUpdate is not null
            ? L.T($"Update Ready: v{stagedUpdate.Manifest.Version}", $"更新就绪：v{stagedUpdate.Manifest.Version}")
            : pendingUpdate is not null
                ? L.T($"Update Available: v{pendingUpdate.Version}", $"发现新版本：v{pendingUpdate.Version}")
                : L.T($"Current Version: v{currentVersion}", $"当前版本：v{currentVersion}");

        return
        [
            SettingsUiKit.Section(null, null, [hero], theme),
            SettingsUiKit.Section(
                L.T("Software Updates", "软件更新"),
                L.T(
                    "In-app updates verify SHA-256 checksums and Windows Authenticode signatures before silent restart.",
                    "应用内静默更新会自动校验 SHA-256 与 Windows Authenticode 签名，覆盖安装后约 2 秒内自动重启。"),
                [
                    SettingsUiKit.Row(
                        updateRowTitle,
                        updateRowSubtitle,
                        updateActionButton,
                        theme),
                ],
                theme),
            SettingsUiKit.Section(
                L.T("License & Third-Party Notices", "开源协议与第三方声明"),
                null,
                [
                    SettingsUiKit.Row(
                        L.T("License", "开源许可证"),
                        "GNU Affero General Public License v3.0 (AGPL-3.0)",
                        SettingsUiKit.StatusPill("AGPL-3.0", SettingsUiKit.AccentBrush(theme), theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Repository", "开源仓库"),
                        "https://github.com/get1024/Winstinct",
                        SettingsUiKit.PillButton(L.T("Open Repository", "访问仓库"), () =>
                            AppLauncher.Open("https://github.com/get1024/Winstinct"), theme),
                        theme),
                    SettingsUiKit.Row(
                        L.T("voidtools Everything SDK", "voidtools Everything SDK"),
                        L.T("Bundled IPC client DLLs (MIT License), natively EV-signed by voidtools PTY LTD.", "内置 MIT 协议 IPC 客户端 DLL，保留 voidtools PTY LTD 原生签名。"),
                        SettingsUiKit.StatusPill("MIT", theme.TextSecondary, theme),
                        theme),
                ],
                theme),
            SettingsUiKit.Section(
                L.T("Code Signing & Privacy Policy", "代码签名与隐私政策"),
                null,
                [
                    new TextBlock
                    {
                        Text = L.T(
                            "Free code signing provided by SignPath.io, certificate by SignPath Foundation.\n\n" +
                            "Privacy commitment: Winstinct does not transfer any personal data to external servers by default. All launcher indexes, clipboard history, snippets, quicklinks, and settings remain strictly on your device unless you explicitly enable optional network features such as live currency rates.",
                            "由 SignPath.io 提供免费开源代码签名服务，证书由 SignPath Foundation 签发。\n\n" +
                            "隐私承诺：Winstinct 默认不向任何外部服务器传输个人数据。所有应用索引、剪贴板历史、文本片段、快捷链接与配置均仅保存在您的本机设备上，除非您主动启用诸如实时汇率查询等可选网络功能。"),
                        FontSize = 12.5,
                        Foreground = theme.TextSecondary,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(14, 12),
                        LineHeight = 19,
                    },
                ],
                theme),
        ];
    }

    private static string FormatLastChecked(DateTimeOffset lastCheckedUtc)
    {
        var age = DateTimeOffset.UtcNow - lastCheckedUtc;
        if (age < TimeSpan.FromMinutes(1))
        {
            return L.T("Last checked: just now", "上次检查：刚刚");
        }
        if (age < TimeSpan.FromHours(1))
        {
            var mins = Math.Max(1, (int)age.TotalMinutes);
            return L.T($"Last checked: {mins}m ago", $"上次检查：{mins} 分钟前");
        }
        if (age < TimeSpan.FromDays(1))
        {
            var hrs = Math.Max(1, (int)age.TotalHours);
            return L.T($"Last checked: {hrs}h ago", $"上次检查：{hrs} 小时前");
        }
        var local = lastCheckedUtc.ToLocalTime();
        return L.T($"Last checked: {local:yyyy-MM-dd HH:mm}", $"上次检查：{local:yyyy-MM-dd HH:mm}");
    }

    private static bool IsProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
