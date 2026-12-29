using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.AI;
using Winstinct.Core.MCP;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using PaletteMenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.MCP;

/// <summary>
/// Split-pane Liquid Glass palette screen listing all configured MCP tool servers
/// (<see cref="Winstinct.Core.Settings.AISettings.McpServers"/>) with live Connect, List Tools,
/// JSON Input Schema inspection, 3-way Trust management / revocation, and quick Add Server flow.
/// </summary>
public sealed class MCPServersScreen : IPaletteScreen
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new() { WriteIndented = true };

    private sealed record ServerRowTag(MCPServerConfig Server);
    private sealed record AddServerRowTag;

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly MCPClientService _client;
    private readonly HashSet<string> _connectingIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedSchemaKeys = new(StringComparer.OrdinalIgnoreCase);

    private string _query = string.Empty;
    private bool _deactivated;

    public string Placeholder => L.T("Search MCP servers & @handles…", "搜索 MCP 工具服务与 @handle…");
    public bool UsesSplitPane => true;
    public string? EmptyMessage => L.T("No MCP servers match your search", "未找到匹配的 MCP 工具服务");
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public event Action? RowsChanged;

    public MCPServersScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
        _client = MCPFeature.GetClient(core);
    }

    public void Update(string query)
    {
        _query = query ?? string.Empty;
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: ServerRowTag tag } => _client.IsConnected(tag.Server.Id)
            ? L.T("Refresh Tools", "刷新工具列表")
            : L.T("Connect", "连接服务"),
        CustomRow { Tag: AddServerRowTag } => L.T("Add Server", "添加服务"),
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: ServerRowTag tag }:
                ConnectAndRefresh(tag.Server);
                break;
            case CustomRow { Tag: AddServerRowTag }:
                OpenAddServerScreen();
                break;
        }
    }

    public IReadOnlyList<PaletteMenuItem> Actions(Row row)
    {
        if (row is not CustomRow { Tag: ServerRowTag tag })
        {
            return
            [
                new PaletteMenuItem(L.T("Add MCP Server", "添加 MCP 服务"), "\uE710", OpenAddServerScreen)
                {
                    Shortcut = new Chord(VirtualKey.N, Control: true),
                },
                new PaletteMenuItem(L.T("Open AI & MCP Settings", "打开 AI 与 MCP 设置"), "\uE713", () => _host.OpenSettings("ai-mcp")),
            ];
        }

        var server = tag.Server;
        var connected = _client.IsConnected(server.Id);
        var items = new List<PaletteMenuItem>
        {
            new(connected ? L.T("Refresh Tools", "刷新工具列表") : L.T("Connect & List Tools", "连接并列出工具"), "\uE72C", () => ConnectAndRefresh(server))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new(L.T("Inspect All Tool Schemas", "展开/折叠工具 Schema"), "\uE943", () => ToggleAllSchemas(server))
            {
                Shortcut = new Chord(VirtualKey.I, Control: true),
            },
            new(L.T("Copy @handle", "复制 @handle"), "\uE8C8", () =>
            {
                FileEffects.CopyText("@" + MCPSlug.NormalizeHandle(server.Handle));
                _host.ShowNotice(L.T($"Copied @{server.Handle}", $"已复制 @{server.Handle}"));
            })
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            },
        };

        if (connected)
        {
            items.Add(new PaletteMenuItem(L.T("Disconnect", "断开连接"), "\uE711", () => DisconnectServer(server))
            {
                Shortcut = new Chord(VirtualKey.D, Control: true),
            });
        }

        items.Add(new PaletteMenuItem(L.T("Revoke All Trust Grants", "撤销此服务的所有工具信任"), "\uE72E", () => RevokeTrustForServer(server))
        {
            Shortcut = new Chord(VirtualKey.R, Control: true),
            StartsSection = true,
        });

        items.Add(new PaletteMenuItem(
            server.Enabled ? L.T("Disable Server", "禁用服务") : L.T("Enable Server", "启用服务"),
            server.Enabled ? "\uE71A" : "\uE768",
            () => ToggleServerEnabled(server)));

        items.Add(new PaletteMenuItem(L.T("Add MCP Server", "添加 MCP 服务"), "\uE710", OpenAddServerScreen)
        {
            Shortcut = new Chord(VirtualKey.N, Control: true),
            StartsSection = true,
        });

        items.Add(new PaletteMenuItem(L.T("Remove Server", "删除此服务"), "\uE74D", () => RemoveServer(server))
        {
            Shortcut = new Chord(VirtualKey.Delete, Control: true),
            IsDestructive = true,
            StartsSection = true,
        });

        return items;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is CustomRow { Tag: AddServerRowTag })
        {
            return BuildAddServerInfoPreview(theme);
        }

        if (selectedRow is not CustomRow { Tag: ServerRowTag tag })
        {
            return PreviewUi.BuildEmptyPreview(
                L.T("Select an MCP server to connect and inspect tools", "选择 MCP 工具服务以连接并查看工具 Schema"),
                theme);
        }

        var server = tag.Server;
        var handle = MCPSlug.NormalizeHandle(server.Handle);
        var isConnecting = _connectingIds.Contains(server.Id);
        var isConnected = _client.IsConnected(server.Id);
        var tools = _client.GetCachedTools(server.Id);
        var lastError = _client.GetLastError(server.Id);
        var trustedCount = _core.MCPTrust.ListAllowed()
            .Count(r => string.Equals(r.ServerHandle, handle, StringComparison.OrdinalIgnoreCase));

        var stack = new StackPanel { Spacing = 11 };

        // 1. Server header with @handle, transport badge & live connection pill
        var titleWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        titleWrap.Children.Add(new TextBlock
        {
            Text = server.Name,
            FontSize = 18.5,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 3),
        });
        titleWrap.Children.Add(MakePill("@" + handle, IconTint.Indigo, theme));
        titleWrap.Children.Add(MakePill(server.Transport == MCPTransportKind.Stdio ? "STDIO" : "HTTP/SSE", IconTint.Cyan, theme));

        var statusTint = isConnecting ? IconTint.Blue
            : isConnected ? IconTint.Green
            : !string.IsNullOrWhiteSpace(lastError) ? IconTint.Red
            : IconTint.Gray;
        var statusLabel = isConnecting ? L.T("Connecting…", "正在连接…")
            : isConnected ? L.T($"Connected · {tools.Count} tools", $"已连接 · {tools.Count} 个工具")
            : !string.IsNullOrWhiteSpace(lastError) ? L.T("Error", "连接失败")
            : L.T("Disconnected", "未连接");
        titleWrap.Children.Add(MakePill(statusLabel, statusTint, theme));
        stack.Children.Add(titleWrap);

        // 2. Quick action buttons row
        var btnWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        btnWrap.Children.Add(MakePreviewButton(
            isConnecting ? L.T("Connecting…", "连接中…") : isConnected ? L.T("Refresh Tools", "刷新工具") : L.T("Connect", "连接"),
            ModalButtonRole.Primary,
            enabled: !isConnecting,
            onClick: () => ConnectAndRefresh(server)));

        if (isConnected)
        {
            btnWrap.Children.Add(MakePreviewButton(L.T("Disconnect", "断开"), ModalButtonRole.Secondary, onClick: () => DisconnectServer(server)));
        }

        if (trustedCount > 0)
        {
            btnWrap.Children.Add(MakePreviewButton(
                L.T($"Revoke Trust ({trustedCount})", $"撤销信任 ({trustedCount})"),
                ModalButtonRole.Destructive,
                onClick: () => RevokeTrustForServer(server)));
        }

        if (server.Transport == MCPTransportKind.HttpSse && !string.IsNullOrWhiteSpace(server.EndpointUrl))
        {
            btnWrap.Children.Add(MakePreviewButton(
                L.T("Check OAuth PKCE", "检查 OAuth PKCE"),
                ModalButtonRole.Secondary,
                onClick: () => ProbeOAuthMetadata(server)));
        }

        stack.Children.Add(btnWrap);

        // 3. Error diagnostic banner (if any)
        if (!string.IsNullOrWhiteSpace(lastError))
        {
            stack.Children.Add(PreviewUi.CreateNoticeBanner("\uEA39", lastError, NoticeBannerTone.Danger, theme));
        }

        // 4. Endpoint / Command config card
        var configStack = new StackPanel { Spacing = 0 };
        if (server.Transport == MCPTransportKind.HttpSse)
        {
            configStack.Children.Add(PreviewUi.MakeInfoRow(L.T("Endpoint", "服务端点"), server.EndpointUrl ?? "—", theme, monospaceValue: true));
            var hasToken = SecretVault.Has(MCPClientService.AccessTokenVaultKey(server.Id));
            configStack.Children.Add(PreviewUi.MakeInfoRow(L.T("Auth Token", "认证令牌"),
                hasToken ? L.T("Stored in Windows DPAPI Vault", "已通过 Windows DPAPI 加密保存") : L.T("None", "未设置"),
                theme));
        }
        else
        {
            var cmdLine = string.IsNullOrWhiteSpace(server.Command)
                ? "—"
                : server.Arguments is { Count: > 0 }
                    ? $"{server.Command} {string.Join(' ', server.Arguments)}"
                    : server.Command;
            configStack.Children.Add(PreviewUi.MakeInfoRow(L.T("Command", "启动命令"), cmdLine, theme, monospaceValue: true));
            if (server.EnvVars is { Count: > 0 })
            {
                configStack.Children.Add(PreviewUi.MakeInfoRow(L.T("Environment", "环境变量"), L.T($"{server.EnvVars.Count} variable(s)", $"{server.EnvVars.Count} 个变量"), theme));
            }
        }
        configStack.Children.Add(PreviewUi.MakeInfoRow(L.T("Trust Policy", "信任策略"),
            trustedCount > 0
                ? L.T($"{trustedCount} tool(s) set to Always Allow", $"{trustedCount} 个工具已设为始终允许")
                : L.T("Default Deny (explicit trust required)", "默认拒绝（需手动授权）"),
            theme,
            showBottomBorder: false));

        stack.Children.Add(PreviewUi.CreateGlassCard(configStack, padding: new Thickness(12, 4)));

        // 5. Discovered Tools + Inspect Schema cards
        var toolsHeader = new TextBlock
        {
            Text = tools.Count > 0
                ? L.T($"Discovered Tools ({tools.Count})", $"已发现工具 ({tools.Count})")
                : L.T("Discovered Tools", "已发现工具"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        };
        stack.Children.Add(toolsHeader);

        if (tools.Count == 0)
        {
            stack.Children.Add(PreviewUi.CreateGlassCard(
                new TextBlock
                {
                    Text = isConnected
                        ? L.T("Connected, but this server advertised 0 tools.", "已连接，但该服务未公开任何工具。")
                        : L.T("Press Enter or click Connect to initialize this MCP server and inspect its tool schemas.", "按 Enter 或点击「连接」初始化此 MCP 服务并查看其工具 Schema。"),
                    FontSize = 12,
                    Foreground = theme.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                },
                padding: new Thickness(12, 10)));
        }
        else
        {
            foreach (var tool in tools)
            {
                stack.Children.Add(BuildToolCard(server, handle, tool, theme));
            }
        }

        var scroller = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(14, 10, 14, 14),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = stack,
        };
        EdgeDissolve.AttachToScrollViewer(scroller, topBand: 32, bottomBand: 28);
        return scroller;
    }

    public void Deactivate()
    {
        _deactivated = true;
    }

    private Border BuildToolCard(MCPServerConfig server, string handle, MCPToolDefinition tool, PaletteTheme theme)
    {
        var schemaKey = $"{server.Id}:{tool.Name}";
        var showSchema = _expandedSchemaKeys.Contains(schemaKey);
        var decision = _core.MCPTrust.GetDecision(handle, tool.Name);

        var header = new Grid { ColumnSpacing = 6 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(new SelectableTextBlock
        {
            Text = tool.Name,
            FontFamily = PaletteTheme.MonoFont,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var trustForeground = decision == MCPTrustDecision.AlwaysAllow ? theme.Success
            : decision == MCPTrustDecision.AllowOnce ? theme.Warning
            : theme.TextSecondary;
        var trustText = decision == MCPTrustDecision.AlwaysAllow ? L.T("Always Allow", "始终允许")
            : decision == MCPTrustDecision.AllowOnce ? L.T("Allow Once", "单次允许")
            : L.T("Deny", "拒绝");

        var trustBtn = PreviewUi.CreateBarButton(
            new TextBlock
            {
                Text = trustText,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = trustForeground,
                VerticalAlignment = VerticalAlignment.Center,
            },
            onClick: () =>
            {
                var next = decision switch
                {
                    MCPTrustDecision.Deny => MCPTrustDecision.AlwaysAllow,
                    MCPTrustDecision.AlwaysAllow => MCPTrustDecision.AllowOnce,
                    _ => MCPTrustDecision.Deny,
                };
                _core.MCPTrust.SetDecision(handle, tool.Name, next);
                _host.ShowNotice(L.T($"{tool.Name}: {next}", $"{tool.Name}：{next}"));
                _host.Rerender();
            },
            rounded: true,
            compact: true,
            selected: decision != MCPTrustDecision.Deny,
            tooltip: L.T("Click to cycle Always Allow / Allow Once / Deny", "点击切换 始终允许 / 单次允许 / 拒绝"));
        Grid.SetColumn(trustBtn, 1);
        header.Children.Add(trustBtn);

        var schemaBtn = PreviewUi.CreateBarButton(
            new TextBlock
            {
                Text = showSchema ? L.T("Hide Schema", "收起 Schema") : L.T("Schema", "查看 Schema"),
                FontSize = 11,
                Foreground = theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            },
            onClick: () =>
            {
                if (!_expandedSchemaKeys.Add(schemaKey)) _expandedSchemaKeys.Remove(schemaKey);
                _host.Rerender();
            },
            rounded: true,
            compact: true,
            selected: showSchema);
        Grid.SetColumn(schemaBtn, 2);
        header.Children.Add(schemaBtn);

        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(tool.Description))
        {
            body.Children.Add(new TextBlock
            {
                Text = tool.Description,
                FontSize = 12,
                Foreground = theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (showSchema)
        {
            body.Children.Add(PreviewUi.CreateGlassCard(
                new SelectableTextBlock
                {
                    Text = PrettyPrintJson(tool.InputSchemaJson),
                    FontFamily = PaletteTheme.MonoFont,
                    FontSize = 11,
                    LineHeight = 16,
                    Foreground = theme.InlineCodeInk,
                    TextWrapping = TextWrapping.Wrap,
                },
                padding: new Thickness(10, 8),
                cornerRadius: PaletteTheme.Radius.CodeBlock));
        }

        return PreviewUi.CreateGlassCard(body, padding: new Thickness(11, 9));
    }

    private List<Row> BuildRows(string query)
    {
        var servers = _core.Settings.AI.McpServers ?? [];
        var trimmed = query.Trim();
        var filtered = servers.Where(s =>
            trimmed.Length == 0
            || s.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || s.Handle.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || (s.EndpointUrl?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false)
            || (s.Command?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

        var rows = new List<Row>();
        if (filtered.Count > 0)
        {
            rows.Add(new HeaderRow(L.T("MCP Tool Servers", "MCP 工具服务"), IsFirst: true));
            foreach (var server in filtered)
            {
                var connected = _client.IsConnected(server.Id);
                var connecting = _connectingIds.Contains(server.Id);
                var tools = _client.GetCachedTools(server.Id);
                var trailing = connecting ? L.T("Connecting…", "连接中…")
                    : connected ? L.T($"{tools.Count} tools", $"{tools.Count} 工具")
                    : server.Enabled ? server.Transport.ToString() : L.T("Disabled", "已禁用");

                rows.Add(new CustomRow(
                    Id: "mcp-server:" + server.Id,
                    Title: server.Name,
                    Subtitle: "@" + MCPSlug.NormalizeHandle(server.Handle),
                    Trailing: trailing,
                    Glyph: server.Transport == MCPTransportKind.Stdio ? "\uE756" : "\uE968",
                    Tint: connected ? IconTint.Green : server.Enabled ? IconTint.Indigo : IconTint.Gray,
                    Tag: new ServerRowTag(server)));
            }
        }

        if (trimmed.Length == 0 || "add new server mcp".Contains(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            rows.Add(new HeaderRow(L.T("Actions", "操作"), IsFirst: rows.Count == 0));
            rows.Add(new CustomRow(
                Id: "mcp-add-server",
                Title: L.T("Add MCP Server…", "添加 MCP 工具服务…"),
                Subtitle: L.T("Configure a Stdio or HTTP/SSE server", "配置本地 Stdio 或远程 HTTP/SSE 服务"),
                Trailing: "Ctrl+N",
                Glyph: "\uE710",
                Tint: IconTint.Purple,
                Tag: new AddServerRowTag()));
        }

        return rows;
    }

    private void ConnectAndRefresh(MCPServerConfig server)
    {
        if (!_connectingIds.Add(server.Id)) return;
        Rows = BuildRows(_query);
        RowsChanged?.Invoke();

        _ = Task.Run(async () =>
        {
            var result = await _client.ConnectAsync(server).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                _connectingIds.Remove(server.Id);
                if (_deactivated) return;
                Rows = BuildRows(_query);
                RowsChanged?.Invoke();
                _host.Rerender();
                if (result.Connected)
                {
                    _host.ShowNotice(L.T(
                        $"Connected to {server.Name} ({result.Tools.Count} tools)",
                        $"已连接 {server.Name}（发现 {result.Tools.Count} 个工具）"));
                }
                else
                {
                    _host.ShowNotice(result.Error ?? L.T("MCP connection failed.", "MCP 连接失败。"), isError: true);
                }
            });
        });
    }

    private void DisconnectServer(MCPServerConfig server)
    {
        _client.Disconnect(server.Id);
        Rows = BuildRows(_query);
        _host.Rerender();
        _host.ShowNotice(L.T($"Disconnected {server.Name}", $"已断开 {server.Name}"));
    }

    private void RevokeTrustForServer(MCPServerConfig server)
    {
        var count = _core.MCPTrust.RevokeServer(server.Handle);
        _host.Rerender();
        _host.ShowNotice(L.T(
            $"Revoked {count} trust grant(s) for @{server.Handle}",
            $"已撤销 @{server.Handle} 的 {count} 条工具授权"));
    }

    private void ProbeOAuthMetadata(MCPServerConfig server)
    {
        if (string.IsNullOrWhiteSpace(server.EndpointUrl)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var meta = await _client.DiscoverOAuthMetadataAsync(server.EndpointUrl).ConfigureAwait(false);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_deactivated) return;
                    var pkceNote = meta.SupportsS256 ? "PKCE S256 supported" : "PKCE S256 not listed";
                    _host.ShowNotice(L.T(
                        $"OAuth discovered ({meta.Issuer}) · {pkceNote}",
                        $"已发现 OAuth 元数据 ({meta.Issuer}) · {pkceNote}"));
                });
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_deactivated) return;
                    _host.ShowNotice(L.T($"OAuth metadata unavailable: {ex.Message}", $"未发现 OAuth 元数据：{ex.Message}"), isError: true);
                });
            }
        });
    }

    private void ToggleAllSchemas(MCPServerConfig server)
    {
        var tools = _client.GetCachedTools(server.Id);
        if (tools.Count == 0)
        {
            _host.ShowNotice(L.T("Connect first to inspect tool schemas.", "请先连接服务以查看工具 Schema。"), isError: true);
            return;
        }

        var anyCollapsed = tools.Any(t => !_expandedSchemaKeys.Contains($"{server.Id}:{t.Name}"));
        foreach (var t in tools)
        {
            var key = $"{server.Id}:{t.Name}";
            if (anyCollapsed) _expandedSchemaKeys.Add(key);
            else _expandedSchemaKeys.Remove(key);
        }
        _host.Rerender();
    }

    private void ToggleServerEnabled(MCPServerConfig server)
    {
        var updatedSettings = _core.Settings.Clone();
        var idx = updatedSettings.AI.McpServers.FindIndex(s => string.Equals(s.Id, server.Id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var toggled = server with { Enabled = !server.Enabled };
        updatedSettings.AI.McpServers[idx] = toggled;
        if (!toggled.Enabled) _client.Disconnect(server.Id);
        _core.ApplySettings(updatedSettings, save: true);
        Rows = BuildRows(_query);
        _host.Rerender();
    }

    private void RemoveServer(MCPServerConfig server)
    {
        _client.Disconnect(server.Id);
        _core.MCPTrust.RevokeServer(server.Handle);
        SecretVault.Remove(MCPClientService.AccessTokenVaultKey(server.Id));

        var updatedSettings = _core.Settings.Clone();
        updatedSettings.AI.McpServers.RemoveAll(s => string.Equals(s.Id, server.Id, StringComparison.OrdinalIgnoreCase));
        _core.ApplySettings(updatedSettings, save: true);

        Rows = BuildRows(_query);
        _host.Rerender();
        _host.ShowNotice(L.T($"Removed MCP server {server.Name}", $"已移除 MCP 服务 {server.Name}"));
    }

    private void OpenAddServerScreen()
    {
        _host.PushScreen(new AddMCPServerScreen(_core, _host, onSaved: () =>
        {
            Rows = BuildRows(_query);
            RowsChanged?.Invoke();
        }));
    }

    private static Control BuildAddServerInfoPreview(PaletteTheme theme) => new StackPanel
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = 8,
        Margin = new Thickness(24),
        Children =
        {
            new TextBlock
            {
                Text = "\uE968",
                FontFamily = PaletteTheme.GlyphFont,
                FontSize = 30,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new TextBlock
            {
                Text = L.T("Add a Model Context Protocol (MCP) Server", "添加 Model Context Protocol (MCP) 服务"),
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            },
            new TextBlock
            {
                Text = L.T(
                    "Connect local Stdio tools (npx, uvx, Python, Go) or remote HTTPS/SSE servers, then mention @handle in Winstinct AI Chat.",
                    "连接本地 Stdio 工具或远程 HTTPS/SSE 服务，即可在 Winstinct AI 对话中通过 @handle 调用工具。"),
                FontSize = 12,
                Foreground = theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
        },
    };

    private static Border MakePill(string text, IconTint tint, PaletteTheme theme)
    {
        var (top, bottom) = PaletteTheme.TileFill(tint);
        var pill = PreviewUi.MakePill(
            text,
            theme,
            fontSize: 11,
            cornerRadius: PaletteTheme.Radius.KeyCap,
            foreground: new SolidColorBrush(theme.IsDark ? top : bottom),
            background: theme.TintedSurface(tint),
            borderBrush: theme.TintedBorder(tint));
        pill.Margin = new Thickness(0, 0, 5, 3);
        return pill;
    }

    private static Button MakePreviewButton(
        string label,
        ModalButtonRole role,
        Action onClick,
        bool enabled = true)
    {
        var btn = PreviewUi.CreateModalButton(label, role, onClick);
        btn.IsEnabled = enabled;
        btn.Margin = new Thickness(0, 0, 6, 4);
        return btn;
    }

    private static string PrettyPrintJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "{}";
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, PrettyJsonOptions);
        }
        catch
        {
            return json;
        }
    }
}

/// <summary>
/// Clean Liquid Glass in-palette form for adding a new Stdio or HTTP/SSE MCP server to Winstinct.
/// </summary>
public sealed class AddMCPServerScreen : IPaletteScreen
{
    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly Action? _onSaved;

    private readonly ScrollViewer _body;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerHint;
    private readonly TextBlock _nameLabel;
    private readonly TextBox _nameBox;
    private readonly TextBlock _handleLabel;
    private readonly TextBox _handleBox;
    private readonly TextBlock _transportLabel;
    private readonly ComboBox _transportCombo;
    private readonly StackPanel _stdioFields;
    private readonly TextBlock _cmdLabel;
    private readonly TextBox _cmdBox;
    private readonly TextBlock _argsLabel;
    private readonly TextBox _argsBox;
    private readonly StackPanel _httpFields;
    private readonly TextBlock _urlLabel;
    private readonly TextBox _urlBox;
    private readonly TextBlock _tokenLabel;
    private readonly TextBox _tokenBox;
    private readonly ContentControl _errorHost;
    private readonly Button _cancelButton;
    private readonly Button _saveButton;

    private string? _errorMessage;
    private PaletteTheme _theme;
    private bool _handleEditedManually;

    public string Placeholder => string.Empty;
    public bool ShowSearchBox => false;
    public bool UsesSplitPane => false;
    public IReadOnlyList<Row> Rows => [];
    public Control? CustomBody => _body;
    public string? CustomPrimaryTitle => L.Save;

    public event Action? RowsChanged { add { } remove { } }

    public AddMCPServerScreen(AppCore core, IPaletteHost host, Action? onSaved = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
        _onSaved = onSaved;
        _theme = host.CurrentTheme;

        var root = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(18, 4, 18, 12),
        };

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _headerTitle = new TextBlock
        {
            Text = L.T("Add MCP Server", "添加 MCP 工具服务"),
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
        };
        _headerHint = new TextBlock
        {
            Text = L.T("Ctrl+S to save · Esc to cancel", "Ctrl+S 保存 · Esc 取消"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_headerHint, 1);
        header.Children.Add(_headerTitle);
        header.Children.Add(_headerHint);
        root.Children.Add(header);

        _errorHost = new ContentControl { IsVisible = false };
        root.Children.Add(_errorHost);

        // Name + @handle row
        var topRow = new Grid { ColumnSpacing = 12 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

        _nameLabel = MakeLabel(L.T("Server Name", "服务名称"));
        _nameBox = PreviewUi.CreateFormTextBox(watermark: L.T("e.g. GitHub Tools", "例如：GitHub 工具"));
        topRow.Children.Add(new StackPanel { Spacing = 4, Children = { _nameLabel, PreviewUi.CreateFormField(_nameBox) } });

        _handleLabel = MakeLabel(L.T("@handle (slug)", "@handle 标识"));
        _handleBox = PreviewUi.CreateFormTextBox(watermark: "github", monospace: true, fontSize: 12.5);
        _nameBox.TextChanged += (_, _) =>
        {
            ClearError();
            if (!_handleEditedManually)
            {
                _handleBox.Text = MCPSlug.NormalizeHandle(_nameBox.Text);
            }
        };
        _handleBox.TextChanged += (_, _) =>
        {
            ClearError();
            if (_handleBox.IsFocused) _handleEditedManually = true;
        };
        var handleCol = new StackPanel { Spacing = 4, Children = { _handleLabel, PreviewUi.CreateFormField(_handleBox) } };
        Grid.SetColumn(handleCol, 1);
        topRow.Children.Add(handleCol);
        root.Children.Add(topRow);

        // Transport selector
        _transportLabel = MakeLabel(L.T("Transport", "通信协议"));
        _transportCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 32,
            FontSize = 13,
            ItemsSource = new List<string>
            {
                L.T("Stdio (Local Process)", "Stdio（本地子进程）"),
                L.T("HTTP / SSE (Remote Endpoint)", "HTTP / SSE（远程端点）"),
            },
            SelectedIndex = 0,
        };
        _transportCombo.SelectionChanged += (_, _) => UpdateTransportVisibility();
        root.Children.Add(new StackPanel { Spacing = 4, Children = { _transportLabel, _transportCombo } });

        // Stdio fields
        _cmdLabel = MakeLabel(L.T("Command", "可执行命令"));
        _cmdBox = PreviewUi.CreateFormTextBox(watermark: "npx", monospace: true, fontSize: 12.5);
        _cmdBox.TextChanged += (_, _) => ClearError();

        _argsLabel = MakeLabel(L.T("Arguments (space-separated)", "启动参数（空格分隔）"));
        _argsBox = PreviewUi.CreateFormTextBox(watermark: "-y @modelcontextprotocol/server-filesystem C:\\Projects", monospace: true, fontSize: 12.5);
        _argsBox.TextChanged += (_, _) => ClearError();

        _stdioFields = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new StackPanel { Spacing = 4, Children = { _cmdLabel, PreviewUi.CreateFormField(_cmdBox) } },
                new StackPanel { Spacing = 4, Children = { _argsLabel, PreviewUi.CreateFormField(_argsBox) } },
            },
        };
        root.Children.Add(_stdioFields);

        // HTTP/SSE fields
        _urlLabel = MakeLabel(L.T("Endpoint URL (https:// or loopback http://)", "端点 URL（远程需 https://）"));
        _urlBox = PreviewUi.CreateFormTextBox(watermark: "https://mcp.example.com/sse", monospace: true, fontSize: 12.5);
        _urlBox.TextChanged += (_, _) => ClearError();

        _tokenLabel = MakeLabel(L.T("Bearer / OAuth Access Token (optional, stored via DPAPI)", "Bearer / OAuth 令牌（可选，DPAPI 加密保存）"));
        _tokenBox = PreviewUi.CreateFormTextBox(watermark: L.T("Leave empty for public or unauthenticated endpoints", "公开端点可留空"), monospace: true, fontSize: 12.5);
        _tokenBox.PasswordChar = '•';

        _httpFields = new StackPanel
        {
            Spacing = 8,
            IsVisible = false,
            Children =
            {
                new StackPanel { Spacing = 4, Children = { _urlLabel, PreviewUi.CreateFormField(_urlBox) } },
                new StackPanel { Spacing = 4, Children = { _tokenLabel, PreviewUi.CreateFormField(_tokenBox) } },
            },
        };
        root.Children.Add(_httpFields);

        // Footer
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
        };

        _cancelButton = PreviewUi.CreateModalButton(L.Cancel, ModalButtonRole.Cancel, Cancel);
        _saveButton = PreviewUi.CreateModalButton(L.Save, ModalButtonRole.Primary, Save);
        footer.Children.Add(_cancelButton);
        footer.Children.Add(_saveButton);
        root.Children.Add(footer);

        _body = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = root,
        };
        EdgeDissolve.AttachToScrollViewer(_body, topBand: 32, bottomBand: 28);

        ApplyTheme(_theme);
    }

    public void Update(string query)
    {
        Dispatcher.UIThread.Post(() => _nameBox.Focus(), DispatcherPriority.Input);
    }

    public string PrimaryTitle(Row row) => string.Empty;
    public void Activate(Row row) { }
    public IReadOnlyList<PaletteMenuItem> Actions(Row row) => [];
    public void Deactivate() { }
    public void ActivateCustomPrimary() => Save();

    public IReadOnlyList<PaletteMenuItem>? CustomActions() =>
    [
        new(L.Save, "\uE74E", Save) { Shortcut = new Chord(VirtualKey.S, Control: true) },
        new(L.Cancel, "\uE711", Cancel),
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.S or Key.Enter)
        {
            Save();
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);

    private void UpdateTransportVisibility()
    {
        var isHttp = _transportCombo.SelectedIndex == 1;
        _stdioFields.IsVisible = !isHttp;
        _httpFields.IsVisible = isHttp;
    }

    private void Save()
    {
        var name = (_nameBox.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            ShowError(L.T("Server name is required.", "请输入服务名称。"));
            _nameBox.Focus();
            return;
        }

        var handle = MCPSlug.NormalizeHandle(_handleBox.Text);
        if (!MCPSlug.IsValidHandle(handle))
        {
            ShowError(L.T("Provide a valid @handle (lowercase letters, digits, '-' or '_').", "请输入有效的 @handle（小写字母、数字、- 或 _）。"));
            _handleBox.Focus();
            return;
        }

        var isHttp = _transportCombo.SelectedIndex == 1;
        string? endpointUrl = null;
        string? command = null;
        IReadOnlyList<string> args = [];

        if (isHttp)
        {
            var rawUrl = (_urlBox.Text ?? string.Empty).Trim();
            if (!AIEndpointPolicy.ValidateEndpoint(rawUrl, out var urlError))
            {
                ShowError(urlError ?? L.T("Invalid endpoint URL.", "端点 URL 无效。"));
                _urlBox.Focus();
                return;
            }
            endpointUrl = rawUrl;
        }
        else
        {
            command = (_cmdBox.Text ?? string.Empty).Trim();
            if (command.Length == 0)
            {
                ShowError(L.T("Command executable is required for Stdio transport.", "Stdio 协议必须填写启动命令。"));
                _cmdBox.Focus();
                return;
            }
            var rawArgs = (_argsBox.Text ?? string.Empty).Trim();
            if (rawArgs.Length > 0)
            {
                args = SplitArgs(rawArgs);
            }
        }

        var id = "mcp-" + Guid.NewGuid().ToString("N")[..10];
        var config = new MCPServerConfig(
            Id: id,
            Handle: handle,
            Name: name,
            Transport: isHttp ? MCPTransportKind.HttpSse : MCPTransportKind.Stdio,
            EndpointUrl: endpointUrl,
            Command: command,
            Arguments: args,
            EnvVars: new Dictionary<string, string>(),
            Enabled: true);

        var updated = _core.Settings.Clone();
        updated.AI.McpServers.Add(config);
        _core.ApplySettings(updated, save: true);

        if (isHttp && !string.IsNullOrWhiteSpace(_tokenBox.Text))
        {
            SecretVault.Set(MCPClientService.AccessTokenVaultKey(id), _tokenBox.Text.Trim());
        }

        _onSaved?.Invoke();
        _host.ShowNotice(L.T($"Added MCP server @{handle}", $"已添加 MCP 服务 @{handle}"));
        Cancel();
    }

    private void Cancel()
    {
        if (!_host.PopScreen()) _host.Dismiss();
    }

    private void ShowError(string msg)
    {
        _errorMessage = msg;
        _errorHost.Content = PreviewUi.CreateNoticeBanner("\uEA39", msg, NoticeBannerTone.Danger, _theme);
        _errorHost.IsVisible = true;
    }

    private void ClearError()
    {
        if (_errorHost.IsVisible)
        {
            _errorHost.IsVisible = false;
            _errorHost.Content = null;
            _errorMessage = null;
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _theme = theme;
        _headerTitle.Foreground = theme.TextPrimary;
        _headerHint.Foreground = theme.TextTertiary;
        _nameLabel.Foreground = theme.TextSecondary;
        _handleLabel.Foreground = theme.TextSecondary;
        _transportLabel.Foreground = theme.TextSecondary;
        _cmdLabel.Foreground = theme.TextSecondary;
        _argsLabel.Foreground = theme.TextSecondary;
        _urlLabel.Foreground = theme.TextSecondary;
        _tokenLabel.Foreground = theme.TextSecondary;

        if (_errorHost.IsVisible && !string.IsNullOrEmpty(_errorMessage))
        {
            _errorHost.Content = PreviewUi.CreateNoticeBanner("\uEA39", _errorMessage, NoticeBannerTone.Danger, theme);
        }
    }

    private static TextBlock MakeLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
    };

    private static List<string> SplitArgs(string input)
    {
        var list = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var ch in input)
        {
            if (ch == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0) { list.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) list.Add(current.ToString());
        return list;
    }
}
