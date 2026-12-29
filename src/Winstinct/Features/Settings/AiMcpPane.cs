using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.AI;
using Winstinct.Core.CustomCommands;
using Winstinct.Core.MCP;
using Winstinct.Launcher;
using Winstinct.Services;

namespace Winstinct.Features.Settings;

internal static class AiMcpPane
{
    public static IReadOnlyList<Control> BuildAiMcp(SettingsPaneContext pane)
    {
        var core = pane.Core;
        var ai = core.Settings.AI;
        var theme = pane.Theme;

        var providers = ai.Providers.Count > 0 ? ai.Providers : AIProviderConfig.BuiltInDefaults().ToList();
        var activeProvider = providers.FirstOrDefault(p => string.Equals(p.Id, ai.DefaultProviderId, StringComparison.OrdinalIgnoreCase))
            ?? providers[0];

        var providerOptions = providers
            .Select(p => (p.Id, $"{p.Name} ({p.Kind})"))
            .ToList();

        // DPAPI SecretVault API key for the active provider (never persisted in settings.json).
        var keySlot = $"ai:{activeProvider.Id}:apiKey";
        var hasSavedKey = SecretVault.Has(keySlot);
        var keyIsOptional = activeProvider.Kind is AIProviderKind.Ollama or AIProviderKind.InstalledCli;

        var apiKeyBox = SettingsUiKit.CreateTextInput(
            placeholder: hasSavedKey
                ? L.T("•••••••••••••••• (saved in vault)", "••••••••••••••••（已加密保存）")
                : keyIsOptional
                    ? L.T("Optional for local provider", "本地提供方可选")
                    : L.T("Enter API key (DPAPI encrypted)…", "输入 API Key（DPAPI 加密保存）…"),
            width: 220,
            fontSize: 12.5,
            passwordChar: '•');
        var keyControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        keyControls.Children.Add(SettingsUiKit.StatusPill(
            hasSavedKey ? L.T("Saved", "已保存") : keyIsOptional ? L.T("Optional", "可选") : L.T("Not Set", "未配置"),
            hasSavedKey ? SettingsUiKit.SuccessBrush(theme) : keyIsOptional ? theme.TextSecondary : SettingsUiKit.WarningBrush(theme),
            theme));
        keyControls.Children.Add(apiKeyBox);
        keyControls.Children.Add(SettingsUiKit.PillButton(L.T("Save Key", "保存密钥"), () =>
        {
            var raw = apiKeyBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                pane.ShowToast(L.T("Enter an API key first", "请先输入 API Key"), true);
                return;
            }
            SecretVault.Set(keySlot, raw);
            pane.ShowToast(L.T($"API key for {activeProvider.Name} encrypted in Windows DPAPI vault", $"{activeProvider.Name} 的密钥已通过 Windows DPAPI 加密保存"), false);
            pane.Refresh();
        }, theme, accent: true));
        if (hasSavedKey)
        {
            keyControls.Children.Add(SettingsUiKit.PillButton(L.T("Clear", "清除"), () =>
            {
                SecretVault.Remove(keySlot);
                pane.ShowToast(L.T($"Cleared API key for {activeProvider.Name}", $"已清除 {activeProvider.Name} 的密钥"), false);
                pane.Refresh();
            }, theme, destructive: true));
        }

        // Default model input
        var modelControls = SettingsUiKit.InlineTextAction(
            ai.DefaultModel,
            activeProvider.DefaultModel,
            210,
            12.5,
            L.T("Apply", "应用"),
            nextModel =>
            {
                if (string.IsNullOrWhiteSpace(nextModel)) return;
                pane.Mutate(next => next.AI.DefaultModel = nextModel, L.T($"Default model set to {nextModel}", $"默认模型已设为 {nextModel}"));
            },
            theme);

        // System prompt editor
        var promptBox = SettingsUiKit.CreateTextEditor(
            text: ai.SystemPrompt,
            placeholder: L.T("Optional global system instructions appended to Quick AI and new chats…", "可选的全局系统提示词，应用于快捷 AI 与新对话…"),
            height: 74,
            fontSize: 12.5);
        var promptStack = new StackPanel { Spacing = 8, Margin = new Thickness(14, 10, 14, 12) };
        promptStack.Children.Add(new TextBlock
        {
            Text = L.T("Default System Prompt", "默认系统提示词"),
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextPrimary,
        });
        promptStack.Children.Add(promptBox);
        var savePromptBtn = SettingsUiKit.PillButton(L.T("Save System Prompt", "保存系统提示词"), () =>
        {
            var nextPrompt = promptBox.Text?.Trim() ?? "";
            pane.Mutate(next => next.AI.SystemPrompt = nextPrompt, L.T("System prompt saved", "系统提示词已保存"));
        }, theme, accent: true);
        savePromptBtn.HorizontalAlignment = HorizontalAlignment.Right;
        promptStack.Children.Add(savePromptBtn);

        // Quick launch buttons
        var aiLaunchButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        aiLaunchButtons.Children.Add(SettingsUiKit.PillButton(L.T("Quick AI", "快捷 AI"), () =>
            pane.LaunchPaletteCommand(CommandId.QuickAI), theme));
        aiLaunchButtons.Children.Add(SettingsUiKit.PillButton(L.T("Open AI Chat", "打开 AI 对话"), () =>
        {
            if (core.OpenAIChatWindow is { } openChat) openChat(null);
            else pane.LaunchPaletteCommand(CommandId.AIChat);
        }, theme, accent: true));

        // Translate target language input
        var translateControls = SettingsUiKit.InlineTextAction(
            ai.TranslateTargetLanguage,
            "English / 简体中文 / 日本語",
            175,
            12.5,
            L.T("Apply", "应用"),
            lang =>
            {
                if (string.IsNullOrWhiteSpace(lang)) return;
                pane.Mutate(next => next.AI.TranslateTargetLanguage = lang, L.T($"Translate language set to {lang}", $"默认翻译语言已设为 {lang}"));
            },
            theme);

        // Monthly Token Usage summary
        var monthStartUtc = new DateTimeOffset(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var usage = core.AIChats.GetUsageSummary(monthStartUtc);
        var usageRows = new List<Control>
        {
            SettingsUiKit.Row(
                L.T("Current Month Usage", "本月累计用量"),
                L.T(
                    $"{usage.TotalTokens:N0} total tokens ({usage.TotalTokensIn:N0} in · {usage.TotalTokensOut:N0} out) across {usage.TotalRequests} request(s)",
                    $"共 {usage.TotalTokens:N0} tokens（输入 {usage.TotalTokensIn:N0} · 输出 {usage.TotalTokensOut:N0}），累计 {usage.TotalRequests} 次请求"),
                SettingsUiKit.StatusPill($"${usage.TotalEstimatedCostUsd:0.00}", SettingsUiKit.AccentBrush(theme), theme),
                theme),
        };
        foreach (var modelUsage in usage.ByModel.Take(8))
        {
            usageRows.Add(SettingsUiKit.Row(
                $"{modelUsage.ProviderId} / {modelUsage.Model}",
                L.T($"{modelUsage.RequestCount} request(s) · {modelUsage.TokensIn:N0} in · {modelUsage.TokensOut:N0} out",
                    $"{modelUsage.RequestCount} 次请求 · 输入 {modelUsage.TokensIn:N0} · 输出 {modelUsage.TokensOut:N0}"),
                SettingsUiKit.StatusPill($"{modelUsage.TotalTokens:N0} tok", theme.TextSecondary, theme),
                theme));
        }

        // MCP Servers list + inline Add form
        var mcpRows = new List<Control>();
        if (ai.McpServers.Count == 0)
        {
            mcpRows.Add(SettingsUiKit.EmptyNote(
                L.T(
                    "No MCP servers configured yet. Add a remote HTTP/SSE endpoint or local Stdio command below, then mention @handle in AI Chat.",
                    "尚未配置 MCP 服务器。在下方添加远程 HTTP/SSE 或本地 Stdio 服务器后，即可在 AI 对话中通过 @handle 调用工具。"),
                theme,
                verticalMargin: 10));
        }
        else
        {
            foreach (var srv in ai.McpServers)
            {
                var capturedSrv = srv;
                var detail = capturedSrv.Transport == MCPTransportKind.HttpSse
                    ? $"@{capturedSrv.Handle} · HTTP/SSE · {capturedSrv.EndpointUrl}"
                    : $"@{capturedSrv.Handle} · Stdio · {capturedSrv.Command} {string.Join(' ', capturedSrv.Arguments)}".Trim();

                var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                var toggle = SettingsUiKit.CreateToggleSwitch(capturedSrv.Enabled, enabled =>
                {
                    pane.Mutate(next =>
                    {
                        var idx = next.AI.McpServers.FindIndex(x => string.Equals(x.Id, capturedSrv.Id, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0) next.AI.McpServers[idx] = next.AI.McpServers[idx] with { Enabled = enabled };
                    }, null);
                });

                var removeBtn = SettingsUiKit.PillButton(L.T("Remove", "移除"), () =>
                {
                    pane.Mutate(next => next.AI.McpServers.RemoveAll(x => string.Equals(x.Id, capturedSrv.Id, StringComparison.OrdinalIgnoreCase)),
                        L.T($"Removed MCP server @{capturedSrv.Handle}", $"已移除 MCP 服务器 @{capturedSrv.Handle}"));
                    pane.Refresh();
                }, theme, destructive: true);
                removeBtn.Padding = new Thickness(9, 4);

                trailing.Children.Add(toggle);
                trailing.Children.Add(removeBtn);
                mcpRows.Add(SettingsUiKit.Row(capturedSrv.Name, detail, trailing, theme));
            }
        }

        // Inline Add MCP Server row
        var mcpHandleBox = SettingsUiKit.CreateTextInput(placeholder: L.T("handle (e.g. github)", "句柄（如 github）"), width: 125, fontSize: 12);
        var mcpNameBox = SettingsUiKit.CreateTextInput(placeholder: L.T("Display Name", "显示名称"), width: 125, fontSize: 12);
        var mcpTransportCombo = new ComboBox
        {
            Width = 105,
            MinHeight = 30,
            FontSize = 12,
            ItemsSource = new[] { "HTTP / SSE", "Stdio" },
            SelectedIndex = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var mcpTargetBox = SettingsUiKit.CreateTextInput(placeholder: L.T("https://… or command + args", "https://… 或命令与参数"), width: 215, fontSize: 12);

        var addMcpWrap = new WrapPanel { Margin = new Thickness(14, 10, 14, 10) };
        foreach (var ctrl in new Control[] { mcpHandleBox, mcpNameBox, mcpTransportCombo, mcpTargetBox })
        {
            ctrl.Margin = new Thickness(0, 0, 6, 6);
            addMcpWrap.Children.Add(ctrl);
        }
        var addMcpBtn = SettingsUiKit.PillButton(L.T("Add Server", "添加服务器"), () =>
        {
            var handle = MCPSlug.NormalizeHandle(mcpHandleBox.Text);
            var target = mcpTargetBox.Text?.Trim() ?? "";
            if (!MCPSlug.IsValidHandle(handle))
            {
                pane.ShowToast(L.T("Enter a valid lowercase handle (e.g. github or local-fs)", "请输入有效的英文小写句柄（如 github）"), true);
                return;
            }
            if (string.IsNullOrWhiteSpace(target))
            {
                pane.ShowToast(L.T("Enter an endpoint URL or Stdio command", "请输入服务器 URL 或 Stdio 命令"), true);
                return;
            }

            var isStdio = mcpTransportCombo.SelectedIndex == 1;
            var name = string.IsNullOrWhiteSpace(mcpNameBox.Text) ? handle : mcpNameBox.Text.Trim();
            MCPServerConfig cfg;
            if (isStdio)
            {
                var tokens = CommandInvocationBuilder.TokenizeCommandLine(target);
                if (tokens.Count == 0) return;
                cfg = new MCPServerConfig(
                    Id: Guid.NewGuid().ToString("N")[..10],
                    Handle: handle,
                    Name: name,
                    Transport: MCPTransportKind.Stdio,
                    EndpointUrl: null,
                    Command: tokens[0],
                    Arguments: tokens.Skip(1).ToList(),
                    EnvVars: new Dictionary<string, string>(),
                    Enabled: true);
            }
            else
            {
                cfg = new MCPServerConfig(
                    Id: Guid.NewGuid().ToString("N")[..10],
                    Handle: handle,
                    Name: name,
                    Transport: MCPTransportKind.HttpSse,
                    EndpointUrl: target,
                    Command: null,
                    Arguments: [],
                    EnvVars: new Dictionary<string, string>(),
                    Enabled: true);
            }

            pane.Mutate(next =>
            {
                next.AI.McpServers.RemoveAll(s => string.Equals(s.Handle, handle, StringComparison.OrdinalIgnoreCase));
                next.AI.McpServers.Add(cfg);
            }, L.T($"Added MCP server @{handle}", $"已添加 MCP 服务器 @{handle}"));
            pane.Refresh();
        }, theme, accent: true);
        addMcpBtn.Margin = new Thickness(0, 0, 6, 6);
        addMcpWrap.Children.Add(addMcpBtn);
        var browseMcpBtn = SettingsUiKit.PillButton(L.T("Inspect Servers", "查看服务器"), () =>
            pane.LaunchPaletteCommand(CommandId.McpServers), theme);
        browseMcpBtn.Margin = new Thickness(0, 0, 0, 6);
        addMcpWrap.Children.Add(browseMcpBtn);
        mcpRows.Add(addMcpWrap);

        // MCP Trust rules (core.MCPTrust.ListAllowed())
        var trustRules = core.MCPTrust.ListAllowed();
        var trustRows = new List<Control>();
        if (trustRules.Count == 0)
        {
            trustRows.Add(SettingsUiKit.EmptyNote(
                L.T(
                    "No persistent MCP tool approvals saved yet. Tools prompt for Allow Once, Always Allow, or Deny before executing.",
                    "当前无持久化的 MCP 工具授权。首次调用工具时将询问「仅允许一次」「始终允许」或「拒绝」。"),
                theme));
        }
        else
        {
            foreach (var rule in trustRules)
            {
                var capturedRule = rule;
                var granted = capturedRule.GrantedAtUtc == DateTimeOffset.UnixEpoch
                    ? L.T("Always allowed", "已始终允许")
                    : L.T($"Allowed on {capturedRule.GrantedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}", $"授权于 {capturedRule.GrantedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}");
                var revokeBtn = SettingsUiKit.PillButton(L.T("Revoke", "撤销"), () =>
                {
                    if (core.MCPTrust.Revoke(capturedRule.ServerHandle, capturedRule.ToolName))
                    {
                        pane.ShowToast(L.T($"Revoked @{capturedRule.ServerHandle} · {capturedRule.ToolName}", $"已撤销 @{capturedRule.ServerHandle} · {capturedRule.ToolName}"), false);
                        pane.Refresh();
                    }
                }, theme, destructive: true);
                revokeBtn.Padding = new Thickness(9, 4);
                trustRows.Add(SettingsUiKit.Row($"@{capturedRule.ServerHandle} · {capturedRule.ToolName}", granted, revokeBtn, theme));
            }

            if (trustRules.Count >= 2)
            {
                trustRows.Add(SettingsUiKit.Row(
                    L.T("Revoke All MCP Tool Approvals", "撤销全部 MCP 工具授权"),
                    L.T("Clear all Always Allow grants across every MCP server.", "清除所有 MCP 服务器的持久化工具授权。"),
                    SettingsUiKit.PillButton(L.T("Revoke All", "全部撤销"), () =>
                    {
                        core.MCPTrust.Clear();
                        pane.ShowToast(L.T("All MCP trust rules revoked", "已撤销全部 MCP 授权规则"), false);
                        pane.Refresh();
                    }, theme, destructive: true),
                    theme));
            }
        }

        var aiSessionCount = core.AIChats.ListSessions(50).Count;
        var aiPresetCount = core.AIChats.ListPresets().Count;

        return
        [
            SettingsUiKit.Section(
                L.T("AI Providers & Chat", "AI 服务提供方与对话"),
                L.T("Bring-your-own-key streaming AI for OpenAI, Anthropic, Gemini, OpenRouter, Ollama, and local CLIs. API keys stay encrypted in Windows DPAPI.",
                    "自带密钥的流式 AI 引擎，支持 OpenAI、Anthropic、Gemini、OpenRouter、本地 Ollama 与 CLI；密钥均经 Windows DPAPI 加密存储。"),
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Winstinct AI", "启用 Winstinct AI"),
                        L.T("Enable Quick AI, multi-session AI Chat, and Quick Actions.", "启用快捷 AI、多会话 AI 对话窗与划词快捷操作。"),
                        ai.Enabled,
                        val => pane.Mutate(next => next.AI.Enabled = val, null),
                        theme),
                    SettingsUiKit.ComboRow(
                        L.T("Default Provider", "默认服务提供方"),
                        L.T($"Endpoint: {(string.IsNullOrWhiteSpace(activeProvider.BaseUrl) ? activeProvider.CliExecutable : activeProvider.BaseUrl)}",
                            $"端点：{(string.IsNullOrWhiteSpace(activeProvider.BaseUrl) ? activeProvider.CliExecutable : activeProvider.BaseUrl)}"),
                        providerOptions,
                        activeProvider.Id,
                        val =>
                        {
                            var chosen = providers.FirstOrDefault(p => string.Equals(p.Id, val, StringComparison.OrdinalIgnoreCase));
                            pane.Mutate(next =>
                            {
                                next.AI.DefaultProviderId = val;
                                if (chosen is not null && !string.IsNullOrWhiteSpace(chosen.DefaultModel))
                                {
                                    next.AI.DefaultModel = chosen.DefaultModel;
                                }
                            }, null);
                            pane.Refresh();
                        },
                        theme,
                        width: 245),
                    SettingsUiKit.Row(
                        L.T($"{activeProvider.Name} API Key", $"{activeProvider.Name} API 密钥"),
                        L.T("Stored strictly in Windows DPAPI vault (secrets.dpapi) — never written to settings.json.", "仅加密保存于 Windows DPAPI 密钥库（secrets.dpapi），绝不写入 settings.json。"),
                        keyControls,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Default Model", "默认模型"),
                        L.T("Model ID used for Quick AI, new chat sessions, and Quick Actions.", "用于快捷 AI、新对话及划词操作的默认模型名称。"),
                        modelControls,
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Expand Thinking Blocks", "展开推理过程块"),
                        L.T("Automatically expand reasoning / <think> sections inside AI replies.", "在 AI 回复中默认展开推理思考过程块。"),
                        ai.ExpandThinking,
                        val => pane.Mutate(next => next.AI.ExpandThinking = val, null),
                        theme),
                    SettingsUiKit.ToggleRow(
                        L.T("Enable Web Search Tool", "启用联网检索"),
                        L.T("Allow supported models and presets to include live web citations.", "允许支持的模型与预设附带实时网络来源引用。"),
                        ai.WebSearchEnabled,
                        val => pane.Mutate(next => next.AI.WebSearchEnabled = val, null),
                        theme),
                    promptStack,
                    SettingsUiKit.Row(
                        L.T("Launch AI Workspace", "快速打开 AI 工作区"),
                        L.T($"{aiSessionCount} saved session(s) · {aiPresetCount} preset(s)",
                            $"已保存 {aiSessionCount} 个会话 · {aiPresetCount} 个预设"),
                        aiLaunchButtons,
                        theme),
                ],
                theme),

            pane.Commands.BuildFeatureCommandsSection(
                L.T("AI & MCP Commands & Shortcuts", "AI 与 MCP 命令快捷键"),
                L.T("Bind global shortcuts to summon Quick AI, AI Chat window, or MCP Servers.", "为「快捷 AI」「AI 对话」与「MCP 服务器」配置别名与全局快捷键。"),
                CommandCatalog.EntriesFor(CommandId.QuickAI, CommandId.AIChat, CommandId.McpServers),
                theme),

            SettingsUiKit.Section(
                L.T("Quick Actions (Selection Rewrite & Diff)", "划词快捷操作与 Diff 替换"),
                null,
                [
                    SettingsUiKit.ToggleRow(
                        L.T("Enable AI Quick Actions", "启用 AI 快捷操作"),
                        L.T("Enable Fix Grammar, Rewrite, Translate, Summarize, and custom text actions with live Diff preview.", "启用语法纠错、润色改写、翻译、摘要及自定义划词操作与实时对比面板。"),
                        ai.QuickActionsEnabled,
                        val => pane.Mutate(next => next.AI.QuickActionsEnabled = val, null),
                        theme),
                    SettingsUiKit.Row(
                        L.T("Translate Target Language", "默认翻译目标语言"),
                        L.T("Default language used by the built-in Translate Quick Action.", "内置「AI 翻译」快捷操作的默认目标语言。"),
                        translateControls,
                        theme),
                    SettingsUiKit.Row(
                        L.T("Quick Actions Library", "快捷操作库"),
                        L.T($"{core.QuickActions.All.Count} configured action(s)", $"已配置 {core.QuickActions.All.Count} 项快捷操作"),
                        SettingsUiKit.PillButton(L.T("Open Quick Actions", "打开快捷操作"), () =>
                            pane.LaunchPaletteCommand(CommandId.QuickActions), theme),
                        theme),
                ],
                theme),

            pane.Commands.BuildFeatureCommandsSection(
                L.T("Quick Action Shortcuts", "划词快捷操作快捷键"),
                L.T("Trigger directly on selected text in any app without opening the main launcher.", "在任意应用中选中文本后直接按键触发，无需弹出主面板即可进行改写与 Diff 对比。"),
                CommandCatalog.EntriesFor(
                    CommandId.QuickActions,
                    CommandId.FixGrammar,
                    CommandId.RewriteText,
                    CommandId.TranslateText,
                    CommandId.SummarizeText),
                theme),

            SettingsUiKit.Section(L.T("Monthly Token Usage", "本月 Token 用量统计"), null, usageRows, theme),

            SettingsUiKit.Section(
                L.T($"MCP Tool Servers ({ai.McpServers.Count})", $"MCP 工具服务器 ({ai.McpServers.Count})"),
                L.T("Connect Model Context Protocol (HTTP/SSE or Stdio) tool servers and invoke them with @handle.", "连接 HTTP/SSE 或 Stdio 类型的 MCP 工具服务器，并在对话中使用 @handle 触发。"),
                mcpRows,
                theme),

            SettingsUiKit.Section(
                L.T($"Trusted MCP Tools ({trustRules.Count})", $"已授权的 MCP 工具 ({trustRules.Count})"),
                null,
                trustRows,
                theme),
        ];
    }
}
