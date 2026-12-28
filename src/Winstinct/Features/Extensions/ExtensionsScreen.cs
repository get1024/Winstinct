using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.Extensions;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Extensions;

/// <summary>
/// Split-pane <see cref="IPaletteScreen"/> listing all discovered Winstinct extensions, their exported commands,
/// and isolated manifest diagnostics, with inline permission grant/revoke controls and sample extension scaffolding.
/// </summary>
public sealed class ExtensionsScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private static readonly ExtensionPermission[] AllPermissions =
    [
        ExtensionPermission.Notifications,
        ExtensionPermission.Clipboard,
        ExtensionPermission.Network,
        ExtensionPermission.Filesystem,
        ExtensionPermission.Shell,
        ExtensionPermission.AI,
    ];

    private sealed record ExtensionCommandItem(RegisteredExtension Extension, ExtensionCommandManifest Command);
    private sealed record CreateSampleItem;

    private string _query = string.Empty;

    public string Placeholder => L.SearchExtensionsPlaceholder;
    public bool IsRoot { get; init; }
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No matching extensions found", "未找到匹配的插件扩展");
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged { add { } remove { } }

    public void Update(string query)
    {
        _query = query ?? string.Empty;
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: ExtensionCommandItem item } => item.Extension.IsEnabled
            ? L.RunCommand
            : L.T("Enable Extension", "启用插件"),
        CustomRow { Tag: CreateSampleItem } => L.T("Create Sample Extension", "创建示例插件"),
        CustomRow { Tag: ExtensionDiagnostic } => L.T("Open Folder", "打开文件夹"),
        MessageRow { ActionTitle: { } title } => title,
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: ExtensionCommandItem item }:
                if (!item.Extension.IsEnabled)
                {
                    ToggleEnable(item.Extension);
                    return;
                }
                ExtensionsFeature.RunCommand(core, host, item.Extension, item.Command);
                break;

            case CustomRow { Tag: CreateSampleItem }:
                CreateSampleExtensionAndRefresh();
                break;

            case CustomRow { Tag: ExtensionDiagnostic diag }:
                OpenFolder(diag.DirectoryPath);
                break;

            case MessageRow { Perform: { } perform }:
                perform();
                break;
        }
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (ctrl && !shift && !alt && e.Key == Key.R)
        {
            RescanExtensions();
            return true;
        }

        if (ctrl && shift && !alt && e.Key == Key.N)
        {
            CreateSampleExtensionAndRefresh();
            return true;
        }

        return false;
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        var items = new List<MenuItem>();

        if (row is CustomRow { Tag: ExtensionCommandItem item })
        {
            var ext = item.Extension;
            items.Add(new MenuItem(L.RunCommand, "\uE768", () =>
            {
                if (!ext.IsEnabled)
                {
                    host.ShowNotice(L.T("Enable this extension before running it.", "请先启用此插件再运行。"), isError: true);
                    return;
                }
                ExtensionsFeature.RunCommand(core, host, ext, item.Command);
            })
            {
                Shortcut = new Chord(VirtualKey.Enter),
            });

            items.Add(new MenuItem(
                ext.IsEnabled ? L.T("Disable Extension", "禁用插件") : L.T("Enable Extension", "启用插件"),
                ext.IsEnabled ? "\uE711" : "\uE73E",
                () => ToggleEnable(ext))
            {
                Shortcut = new Chord(VirtualKey.E, Control: true),
                StartsSection = true,
            });

            // Fine-grained Grant / Revoke permission actions for every capability declared in the manifest.
            var declared = ext.Manifest.Permissions & ExtensionPermissionPolicy.AllKnown;
            if (declared != ExtensionPermission.None)
            {
                var firstPerm = true;
                foreach (var perm in AllPermissions)
                {
                    if (!declared.HasFlag(perm)) continue;
                    var isGranted = ext.GrantedPermissions.HasFlag(perm);
                    var capturedPerm = perm;
                    items.Add(new MenuItem(
                        isGranted
                            ? L.T($"Revoke {PermissionLabel(capturedPerm)}", $"撤销{PermissionLabel(capturedPerm)}权限")
                            : L.T($"Grant {PermissionLabel(capturedPerm)}", $"授予{PermissionLabel(capturedPerm)}权限"),
                        isGranted ? "\uE785" : "\uE72E",
                        () => TogglePermission(ext, capturedPerm))
                    {
                        StartsSection = firstPerm,
                        IsDestructive = isGranted,
                    });
                    firstPerm = false;
                }

                if ((ext.GrantedPermissions & declared) != declared)
                {
                    items.Add(new MenuItem(L.T("Grant All Declared Permissions", "授予全部声明权限"), "\uE73E", () => GrantAllPermissions(ext)));
                }
                if ((ext.GrantedPermissions & declared) != ExtensionPermission.None)
                {
                    items.Add(new MenuItem(L.T("Revoke All Permissions", "撤销全部权限"), "\uE711", () => RevokeAllPermissions(ext))
                    {
                        IsDestructive = true,
                    });
                }
            }

            if (!string.IsNullOrWhiteSpace(ext.Manifest.DirectoryPath))
            {
                items.Add(new MenuItem(L.T("Open Extension Folder", "打开该插件文件夹"), "\uED43", () => OpenFolder(ext.Manifest.DirectoryPath!))
                {
                    StartsSection = true,
                });
            }
        }
        else if (row is CustomRow { Tag: ExtensionDiagnostic diag })
        {
            items.Add(new MenuItem(L.T("Open Folder", "打开文件夹"), "\uED43", () => OpenFolder(diag.DirectoryPath))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            });
        }
        else if (row is CustomRow { Tag: CreateSampleItem })
        {
            items.Add(new MenuItem(L.T("Create Sample Extension", "创建示例插件"), "\uE710", CreateSampleExtensionAndRefresh)
            {
                Shortcut = new Chord(VirtualKey.Enter),
            });
        }

        items.Add(new MenuItem(L.T("Rescan Extensions", "重新扫描插件"), "\uE72C", RescanExtensions)
        {
            Shortcut = new Chord(VirtualKey.R, Control: true),
            StartsSection = items.Count > 0,
        });
        items.Add(new MenuItem(L.T("Open Extensions Folder", "打开插件目录"), "\uED43", () => OpenFolder(AppPaths.ExtensionsDir))
        {
            Shortcut = new Chord(VirtualKey.O, Control: true),
        });
        items.Add(new MenuItem(L.T("Create Sample Extension", "创建示例插件"), "\uE710", CreateSampleExtensionAndRefresh)
        {
            Shortcut = new Chord(VirtualKey.N, Control: true, Shift: true),
        });

        return items;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        return selectedRow switch
        {
            CustomRow { Tag: ExtensionCommandItem item } => BuildExtensionPreview(item, theme),
            CustomRow { Tag: ExtensionDiagnostic diag } => BuildDiagnosticPreview(diag, theme),
            CustomRow { Tag: CreateSampleItem } => BuildCreateSamplePreview(theme),
            _ => BuildEmptyPreview(theme),
        };
    }

    public void Deactivate() { }

    // MARK: - Row Building

    private List<Row> BuildRows(string query)
    {
        var trimmed = query.Trim();
        var rows = new List<Row>();
        var extensions = core.Extensions.Search(trimmed, core.Settings.SearchSensitivity, includeDisabled: true, limit: 100);

        if (extensions.Count > 0)
        {
            rows.Add(new HeaderRow(trimmed.Length == 0 ? L.SearchExtensions : L.Results, IsFirst: true));
            foreach (var ext in extensions)
            {
                foreach (var cmd in ext.Manifest.Commands)
                {
                    var trailing = ext.IsEnabled
                        ? (ext.IsDevMode ? $"Dev · {FormatRuntime(ext.Manifest.Runtime)}" : FormatRuntime(ext.Manifest.Runtime))
                        : L.T("Disabled", "已禁用");

                    rows.Add(new CustomRow(
                        Id: $"ext:{ext.Manifest.Id}:{cmd.Name}",
                        Title: cmd.Title,
                        Subtitle: ext.Manifest.Name,
                        Trailing: trailing,
                        Glyph: ResolveCommandGlyph(cmd.Mode),
                        Tint: ext.IsEnabled ? ResolveRuntimeTint(ext.Manifest.Runtime) : IconTint.Gray,
                        Tag: new ExtensionCommandItem(ext, cmd)));
                }
            }
        }

        // Surface isolated manifest load diagnostics cleanly so broken plugins never break valid ones.
        var diagnostics = core.Extensions.Diagnostics
            .Where(d => trimmed.Length == 0
                || d.DirectoryPath.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || d.Errors.Any(err => err.Contains(trimmed, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (diagnostics.Count > 0)
        {
            rows.Add(new HeaderRow(L.T("Diagnostics", "插件诊断"), IsFirst: rows.Count == 0));
            for (var i = 0; i < diagnostics.Count; i++)
            {
                var diag = diagnostics[i];
                var folder = Path.GetFileName(diag.DirectoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                rows.Add(new CustomRow(
                    Id: $"ext-diag:{i}:{diag.DirectoryPath}",
                    Title: string.IsNullOrWhiteSpace(folder) ? diag.DirectoryPath : folder,
                    Subtitle: diag.Errors.FirstOrDefault() ?? L.T("Manifest validation failed", "清单验证失败"),
                    Trailing: L.T("Error", "错误"),
                    Glyph: "\uE7BA",
                    Tint: IconTint.Red,
                    Tag: diag));
            }
        }

        if (trimmed.Length == 0)
        {
            var hasSample = core.Extensions.Find(ExtensionsFeature.SampleExtensionId) is not null;
            if (rows.Count == 0 || !hasSample)
            {
                rows.Add(new HeaderRow(L.T("Quick Start", "快速体验"), IsFirst: rows.Count == 0));
                rows.Add(new CustomRow(
                    Id: "ext-action:create-sample",
                    Title: L.T("Create Sample Extension", "创建示例插件"),
                    Subtitle: "hello-winstinct (PowerShell NDJSON)",
                    Trailing: L.T("Scaffold", "生成"),
                    Glyph: "\uE710",
                    Tint: IconTint.Mint,
                    Tag: new CreateSampleItem()));
            }
        }

        return rows;
    }

    // MARK: - Preview Builders

    private Control BuildExtensionPreview(ExtensionCommandItem item, PaletteTheme theme)
    {
        var ext = item.Extension;
        var manifest = ext.Manifest;
        var cmd = item.Command;

        var stack = new StackPanel { Spacing = 13 };

        // Header
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        tile.Bind(ResolveCommandGlyph(cmd.Mode), ext.IsEnabled ? ResolveRuntimeTint(manifest.Runtime) : IconTint.Gray);
        header.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = cmd.Title,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });

        var badges = new WrapPanel { Orientation = Orientation.Horizontal };
        badges.Children.Add(MakePill($"{manifest.Name} v{manifest.Version}", theme));
        badges.Children.Add(MakePill(FormatRuntime(manifest.Runtime), theme));
        badges.Children.Add(MakePill(FormatMode(cmd.Mode), theme));
        badges.Children.Add(MakeStatusPill(
            ext.IsEnabled ? L.T("Enabled", "已启用") : L.T("Disabled", "已禁用"),
            active: ext.IsEnabled,
            theme));
        if (ext.IsDevMode)
        {
            badges.Children.Add(MakePill("Dev Mode", theme));
        }
        titleStack.Children.Add(badges);
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);
        stack.Children.Add(header);

        // Description
        var desc = !string.IsNullOrWhiteSpace(cmd.Subtitle)
            ? cmd.Subtitle!
            : !string.IsNullOrWhiteSpace(manifest.Description)
                ? manifest.Description
                : L.T("Out-of-process Winstinct JSON-RPC 2.0 extension.", "进程外 Winstinct JSON-RPC 2.0 扩展插件。");

        stack.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Padding = new Thickness(12, 9),
            Child = new TextBlock
            {
                Text = desc,
                FontSize = 12.5,
                LineHeight = 18,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            },
        });

        // Interactive Permissions Panel
        var declared = manifest.Permissions & ExtensionPermissionPolicy.AllKnown;
        var permSection = new StackPanel { Spacing = 6 };
        permSection.Children.Add(new TextBlock
        {
            Text = L.T("Permissions (click to grant / revoke)", "权限控制（点击授予或撤销）"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });

        if (declared == ExtensionPermission.None)
        {
            permSection.Children.Add(new TextBlock
            {
                Text = L.T("No special permissions requested.", "该插件未声明任何特殊权限。"),
                FontSize = 12,
                Foreground = theme.TextTertiary,
            });
        }
        else
        {
            var permWrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var perm in AllPermissions)
            {
                if (!declared.HasFlag(perm)) continue;
                var granted = ext.GrantedPermissions.HasFlag(perm);
                var captured = perm;
                permWrap.Children.Add(MakePermissionToggleButton(captured, granted, theme, () => TogglePermission(ext, captured)));
            }
            permSection.Children.Add(permWrap);
        }
        stack.Children.Add(permSection);

        // Quick action row
        var btnRow = new WrapPanel { Orientation = Orientation.Horizontal };
        btnRow.Children.Add(MakeSmallButton(
            L.RunCommand,
            "\uE768",
            isPrimary: ext.IsEnabled,
            theme,
            () =>
            {
                if (!ext.IsEnabled)
                {
                    host.ShowNotice(L.T("Enable this extension before running it.", "请先启用此插件再运行。"), isError: true);
                    return;
                }
                ExtensionsFeature.RunCommand(core, host, ext, cmd);
            }));
        btnRow.Children.Add(MakeSmallButton(
            ext.IsEnabled ? L.T("Disable", "禁用") : L.T("Enable", "启用"),
            ext.IsEnabled ? "\uE711" : "\uE73E",
            isPrimary: false,
            theme,
            () => ToggleEnable(ext)));
        if (!string.IsNullOrWhiteSpace(manifest.DirectoryPath))
        {
            btnRow.Children.Add(MakeSmallButton(
                L.OpenFolder,
                "\uED43",
                isPrimary: false,
                theme,
                () => OpenFolder(manifest.DirectoryPath!)));
        }
        stack.Children.Add(btnRow);

        // Metadata table
        var info = new StackPanel { Spacing = 0 };
        info.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 0, 0, 4),
        });
        info.Children.Add(MakeInfoRow("ID", manifest.Id, theme));
        info.Children.Add(MakeInfoRow(L.T("Author", "作者"), string.IsNullOrWhiteSpace(manifest.Author) ? "—" : manifest.Author, theme));
        info.Children.Add(MakeInfoRow(L.T("Entry Point", "入口文件"), manifest.EntryPoint, theme));
        if (!string.IsNullOrWhiteSpace(manifest.DirectoryPath))
        {
            info.Children.Add(MakeInfoRow(L.Where, manifest.DirectoryPath!, theme));
        }
        stack.Children.Add(info);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = stack,
        };
    }

    private Control BuildDiagnosticPreview(ExtensionDiagnostic diag, PaletteTheme theme)
    {
        var stack = new StackPanel { Spacing = 12 };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var tile = new IconTile { Width = 36, Height = 36, CornerRadius = new CornerRadius(10) };
        tile.Bind("\uE7BA", IconTint.Red);
        header.Children.Add(tile);
        header.Children.Add(new TextBlock
        {
            Text = L.T("Extension Manifest Error", "插件清单验证失败"),
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.Destructive,
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(header);

        var errList = new StackPanel { Spacing = 6 };
        foreach (var err in diag.Errors)
        {
            errList.Children.Add(new SelectableTextBlock
            {
                Text = "• " + err,
                FontFamily = MonoFont,
                FontSize = 12,
                LineHeight = 17.5,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        stack.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Padding = new Thickness(12, 10),
            Child = errList,
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(MakeSmallButton(L.OpenFolder, "\uED43", isPrimary: true, theme, () => OpenFolder(diag.DirectoryPath)));
        actions.Children.Add(MakeSmallButton(L.T("Rescan", "重新扫描"), "\uE72C", isPrimary: false, theme, RescanExtensions));
        stack.Children.Add(actions);

        var info = new StackPanel { Spacing = 0 };
        info.Children.Add(MakeInfoRow(L.Folder, diag.DirectoryPath, theme));
        if (!string.IsNullOrWhiteSpace(diag.ManifestPath))
        {
            info.Children.Add(MakeInfoRow("Manifest", diag.ManifestPath!, theme));
        }
        stack.Children.Add(info);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = stack,
        };
    }

    private Control BuildCreateSamplePreview(PaletteTheme theme)
    {
        var stack = new StackPanel { Spacing = 14 };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        var tile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        tile.Bind("\uEA86", IconTint.Mint);
        header.Children.Add(tile);

        var titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock
        {
            Text = L.T("Create Sample Extension", "创建示例插件"),
            FontSize = 16.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
        });
        titles.Children.Add(new TextBlock
        {
            Text = "hello-winstinct · PowerShell JSON-RPC 2.0 NDJSON",
            FontSize = 12,
            Foreground = theme.TextSecondary,
        });
        header.Children.Add(titles);
        stack.Children.Add(header);

        stack.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Padding = new Thickness(12, 10),
            Child = new TextBlock
            {
                Text = L.T(
                    "Scaffolds a ready-to-run PowerShell extension inside your Extensions folder demonstrating List + Markdown Detail, Form, Grid, and NoView Toast commands over stdin/stdout NDJSON.",
                    "在插件目录中生成一个即开即用的 PowerShell 示例插件，完整演示基于标准输入/输出 NDJSON 协议的列表+Markdown 预览、表单、网格与无界面通知命令。"),
                FontSize = 12.5,
                LineHeight = 18.5,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            },
        });

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        btnRow.Children.Add(MakeSmallButton(
            L.T("Create & Rescan", "生成并扫描"),
            "\uE710",
            isPrimary: true,
            theme,
            CreateSampleExtensionAndRefresh));
        btnRow.Children.Add(MakeSmallButton(
            L.T("Open Extensions Folder", "打开插件目录"),
            "\uED43",
            isPrimary: false,
            theme,
            () => OpenFolder(AppPaths.ExtensionsDir)));
        stack.Children.Add(btnRow);

        var info = new StackPanel { Spacing = 0 };
        info.Children.Add(MakeInfoRow(L.T("Target Folder", "目标路径"), Path.Combine(AppPaths.ExtensionsDir, ExtensionsFeature.SampleExtensionId), theme));
        info.Children.Add(MakeInfoRow(L.T("Files", "生成文件"), "manifest.json, index.ps1", theme));
        stack.Children.Add(info);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = stack,
        };
    }

    private Control BuildEmptyPreview(PaletteTheme theme) => new StackPanel
    {
        Spacing = 8,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(24),
        Children =
        {
            new TextBlock
            {
                Text = "\uEA86",
                FontFamily = GlyphFont,
                FontSize = 28,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new TextBlock
            {
                Text = L.T("Select an extension command to inspect permissions or run it", "选择一个插件命令查看权限或立即运行"),
                FontSize = 13,
                Foreground = theme.TextSecondary,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
        },
    };

    // MARK: - Actions

    private void ToggleEnable(RegisteredExtension ext)
    {
        try
        {
            var next = !ext.IsEnabled;
            core.Extensions.SetEnabled(ext.Manifest.Id, next);
            host.Rerender();
            host.ShowNotice(next
                ? L.T($"Enabled \"{ext.Manifest.Name}\"", $"已启用“{ext.Manifest.Name}”")
                : L.T($"Disabled \"{ext.Manifest.Name}\"", $"已禁用“{ext.Manifest.Name}”"));
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void TogglePermission(RegisteredExtension ext, ExtensionPermission perm)
    {
        try
        {
            var currentlyGranted = core.Extensions.GetState(ext.Manifest.Id).GrantedPermissions.HasFlag(perm);
            if (currentlyGranted)
            {
                core.Extensions.RevokePermission(ext.Manifest.Id, perm);
                host.ShowNotice(L.T($"Revoked {PermissionLabel(perm)} from {ext.Manifest.Name}", $"已撤销 {ext.Manifest.Name} 的{PermissionLabel(perm)}权限"));
            }
            else
            {
                core.Extensions.GrantPermission(ext.Manifest.Id, perm);
                host.ShowNotice(L.T($"Granted {PermissionLabel(perm)} to {ext.Manifest.Name}", $"已向 {ext.Manifest.Name} 授予{PermissionLabel(perm)}权限"));
            }
            host.Rerender();
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void GrantAllPermissions(RegisteredExtension ext)
    {
        try
        {
            var declared = ext.Manifest.Permissions & ExtensionPermissionPolicy.AllKnown;
            core.Extensions.GrantPermission(ext.Manifest.Id, declared);
            host.Rerender();
            host.ShowNotice(L.T($"Granted all declared permissions to {ext.Manifest.Name}", $"已授予 {ext.Manifest.Name} 全部声明权限"));
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void RevokeAllPermissions(RegisteredExtension ext)
    {
        try
        {
            core.Extensions.SetGrantedPermissions(ext.Manifest.Id, ExtensionPermission.None);
            host.Rerender();
            host.ShowNotice(L.T($"Revoked all permissions from {ext.Manifest.Name}", $"已撤销 {ext.Manifest.Name} 全部权限"));
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void RescanExtensions()
    {
        try
        {
            var found = core.Extensions.Scan();
            var diags = core.Extensions.Diagnostics.Count;
            host.Rerender();
            host.ShowNotice(L.T(
                $"Scanned {found.Count} extension{(found.Count == 1 ? "" : "s")}" + (diags > 0 ? $" ({diags} diagnostic{(diags == 1 ? "" : "s")})" : ""),
                $"已扫描到 {found.Count} 个插件" + (diags > 0 ? $"（{diags} 条诊断）" : "")));
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void CreateSampleExtensionAndRefresh()
    {
        try
        {
            var dir = ExtensionsFeature.CreateSampleExtension(core);
            host.Rerender();
            host.ShowNotice(L.T(
                $"Created sample extension at {Path.GetFileName(dir)} — press Enter to run!",
                $"已创建示例插件 {Path.GetFileName(dir)} — 按回车即可体验！"));
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            AppLauncher.Open(path);
            host.Dismiss();
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    // MARK: - Formatting & Small UI Helpers

    private static string FormatRuntime(ExtensionRuntimeKind runtime) => runtime switch
    {
        ExtensionRuntimeKind.Node => "Node.js",
        ExtensionRuntimeKind.Deno => "Deno",
        ExtensionRuntimeKind.PowerShell => "PowerShell",
        ExtensionRuntimeKind.Executable => L.T("Executable", "可执行程序"),
        _ => runtime.ToString(),
    };

    private static string FormatMode(ExtensionCommandMode mode) => mode switch
    {
        ExtensionCommandMode.View => L.T("View", "视图"),
        ExtensionCommandMode.NoView => L.T("No-View", "无界面"),
        ExtensionCommandMode.Widget => L.T("Widget", "小组件"),
        _ => mode.ToString(),
    };

    private static string ResolveCommandGlyph(ExtensionCommandMode mode) => mode switch
    {
        ExtensionCommandMode.NoView => "\uE768",
        ExtensionCommandMode.Widget => "\uF0E2",
        _ => "\uEA86",
    };

    private static IconTint ResolveRuntimeTint(ExtensionRuntimeKind runtime) => runtime switch
    {
        ExtensionRuntimeKind.Node => IconTint.Green,
        ExtensionRuntimeKind.Deno => IconTint.Cyan,
        ExtensionRuntimeKind.PowerShell => IconTint.Blue,
        ExtensionRuntimeKind.Executable => IconTint.Purple,
        _ => IconTint.Indigo,
    };

    private static string PermissionLabel(ExtensionPermission perm) => perm switch
    {
        ExtensionPermission.Clipboard => L.T("Clipboard", "剪贴板"),
        ExtensionPermission.Network => L.T("Network", "网络"),
        ExtensionPermission.Filesystem => L.T("Filesystem", "文件系统"),
        ExtensionPermission.Shell => L.T("Shell", "Shell 执行"),
        ExtensionPermission.Notifications => L.T("Notifications", "通知"),
        ExtensionPermission.AI => "AI",
        _ => perm.ToString(),
    };

    private static Border MakePill(string text, PaletteTheme theme) => new()
    {
        Background = theme.ControlSurface,
        BorderBrush = theme.CardStroke,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(7),
        Padding = new Thickness(7, 2),
        Margin = new Thickness(0, 0, 6, 4),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextSecondary,
        },
    };

    private static Border MakeStatusPill(string text, bool active, PaletteTheme theme)
    {
        var accent = active
            ? (theme.IsDark ? Color.FromRgb(74, 222, 128) : Color.FromRgb(22, 163, 74))
            : (theme.IsDark ? Color.FromRgb(148, 163, 184) : Color.FromRgb(100, 116, 139));
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)42 : (byte)28, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(115, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(7, 2),
            Margin = new Thickness(0, 0, 6, 4),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(accent),
            },
        };
    }

    private static Button MakePermissionToggleButton(
        ExtensionPermission perm,
        bool granted,
        PaletteTheme theme,
        Action onClick)
    {
        var accent = granted
            ? (theme.IsDark ? Color.FromRgb(74, 222, 128) : Color.FromRgb(22, 163, 74))
            : (theme.IsDark ? Color.FromRgb(148, 163, 184) : Color.FromRgb(100, 116, 139));

        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new TextBlock
        {
            Text = granted ? "\uE73E" : "\uE72E",
            FontFamily = GlyphFont,
            FontSize = 11,
            Foreground = granted ? new SolidColorBrush(accent) : theme.TextTertiary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock
        {
            Text = PermissionLabel(perm),
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            Foreground = granted ? theme.TextPrimary : theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var btn = new Button
        {
            Height = 26,
            Padding = new Thickness(9, 0),
            Margin = new Thickness(0, 0, 6, 5),
            CornerRadius = new CornerRadius(8),
            Background = granted
                ? new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)44 : (byte)28, accent.R, accent.G, accent.B))
                : theme.ControlSurface,
            BorderBrush = granted
                ? new SolidColorBrush(Color.FromArgb(125, accent.R, accent.G, accent.B))
                : theme.CardStroke,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = content,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Button MakeSmallButton(string label, string glyph, bool isPrimary, PaletteTheme theme, Action onClick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = GlyphFont,
            FontSize = 11.5,
            Foreground = isPrimary ? Brushes.White : theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = isPrimary ? FontWeight.SemiBold : FontWeight.Medium,
            Foreground = isPrimary ? Brushes.White : theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        IBrush bg;
        IBrush border;
        if (isPrimary)
        {
            var (top, bottom) = PaletteTheme.TileFill(IconTint.Blue);
            bg = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            };
            border = theme.SelectionStroke;
        }
        else
        {
            bg = theme.ControlSurface;
            border = theme.CardStroke;
        }

        var btn = new Button
        {
            Height = 28,
            Padding = new Thickness(10, 0),
            Margin = new Thickness(0, 0, 6, 4),
            CornerRadius = new CornerRadius(8),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = row,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Border MakeInfoRow(string label, string value, PaletteTheme theme)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var val = new SelectableTextBlock
        {
            Text = value,
            FontSize = 12.5,
            Foreground = theme.TextPrimary,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(val, value);
        Grid.SetColumn(val, 1);
        grid.Children.Add(val);

        return new Border
        {
            Padding = new Thickness(0, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = theme.Separator,
            Child = grid,
        };
    }
}
