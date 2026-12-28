using Avalonia.Threading;
using Microsoft.Win32;
using Winstinct.Core.DeepLinks;
using Winstinct.Core.Settings;
using Winstinct.Core.Snippets;
using Winstinct.Core.SystemActions;
using Winstinct.Core.WindowManagement;
using Winstinct.Features.CustomCommands;
using Winstinct.Features.Quicklinks;
using Winstinct.Features.Snippets;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;

namespace Winstinct.Features.DeepLinks;

/// <summary>
/// Registers the per-user <c>winstinct://</c> protocol handler in HKCU (zero elevation required)
/// and dispatches incoming deep links with strict <see cref="DeepLinkConsentPolicy"/> enforcement.
/// </summary>
public static class DeepLinkService
{
    private const string ProtocolKeyPath = @"Software\Classes\winstinct";
    private const string LegacyProtocolKeyPath = @"Software\Classes\spotright";

    /// <summary>
    /// Ensures <c>HKCU\Software\Classes\winstinct</c> points to the current Winstinct executable
    /// with <c>URL Protocol</c> and <c>shell\open\command</c>, silently requiring zero admin rights.
    /// </summary>
    public static void EnsureProtocolRegistered()
    {
        try
        {
            var processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath)) return;

            using var rootKey = Registry.CurrentUser.CreateSubKey(ProtocolKeyPath, writable: true);
            if (rootKey is null) return;

            rootKey.SetValue(null, "URL:Winstinct Protocol", RegistryValueKind.String);
            rootKey.SetValue("URL Protocol", string.Empty, RegistryValueKind.String);

            using (var iconKey = rootKey.CreateSubKey("DefaultIcon", writable: true))
            {
                iconKey?.SetValue(null, $"\"{processPath}\",0", RegistryValueKind.String);
            }

            using (var commandKey = rootKey.CreateSubKey(@"shell\open\command", writable: true))
            {
                commandKey?.SetValue(null, $"\"{processPath}\" \"%1\"", RegistryValueKind.String);
            }

            // If a legacy spotright:// handler already exists from an earlier installation,
            // point it to Winstinct so existing scripts and shortcuts continue working.
            using var legacyRoot = Registry.CurrentUser.OpenSubKey(LegacyProtocolKeyPath, writable: true);
            if (legacyRoot is not null)
            {
                legacyRoot.SetValue(null, "URL:Winstinct Protocol (Legacy)", RegistryValueKind.String);
                legacyRoot.SetValue("URL Protocol", string.Empty, RegistryValueKind.String);
                using (var iconKey = legacyRoot.CreateSubKey("DefaultIcon", writable: true))
                {
                    iconKey?.SetValue(null, $"\"{processPath}\",0", RegistryValueKind.String);
                }
                using (var commandKey = legacyRoot.CreateSubKey(@"shell\open\command", writable: true))
                {
                    commandKey?.SetValue(null, $"\"{processPath}\" \"%1\"", RegistryValueKind.String);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"DeepLink protocol registration skipped: {ex.Message}");
        }
    }

    /// <summary>
    /// Parses, policy-checks, optionally prompts for user consent, and dispatches a <c>winstinct://</c> URI.
    /// </summary>
    public static Task HandleAsync(AppCore core, string rawUri, IPaletteHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (Dispatcher.UIThread.CheckAccess())
        {
            HandleOnUiThread(core, rawUri, host);
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(() => HandleOnUiThread(core, rawUri, host)).GetTask();
    }

    private static void HandleOnUiThread(AppCore core, string rawUri, IPaletteHost? host)
    {
        if (!DeepLinkParser.TryParse(rawUri, out var request, out var error) || request is null)
        {
            var msg = error ?? L.T("Invalid winstinct:// deep link.", "无效的 winstinct:// 深层链接。");
            NotifyError(core, host, msg);
            return;
        }

        var risk = DeepLinkConsentPolicy.Classify(request);
        var allowed = risk == DeepLinkRiskLevel.SafeNavigation || core.DeepLinkConsents.IsAllowed(request);

        if (!allowed)
        {
            var targetHost = EnsurePaletteHost(core, host);
            targetHost.PushScreen(new DeepLinkConsentScreen(core, targetHost, request, alwaysAllow =>
            {
                if (alwaysAllow)
                {
                    core.DeepLinkConsents.AllowAlways(request);
                }
                DispatchApproved(core, request, targetHost);
            }));
            return;
        }

        DispatchApproved(core, request, host);
    }

    private static void DispatchApproved(AppCore core, DeepLinkRequest request, IPaletteHost? host)
    {
        switch (request.Kind)
        {
            case DeepLinkTargetKind.Settings:
                host?.Dismiss();
                core.OpenSettings(string.IsNullOrWhiteSpace(request.TargetId) ? null : request.TargetId);
                break;

            case DeepLinkTargetKind.FileSearch:
            {
                var targetHost = EnsurePaletteHost(core, host);
                var query = request.FallbackText ?? request.TargetId ?? string.Empty;
                targetHost.OpenFileSearch(query);
                break;
            }

            case DeepLinkTargetKind.Note:
                host?.Dismiss();
                if (core.OpenNoteWindow is { } openNote)
                {
                    openNote(string.IsNullOrWhiteSpace(request.TargetId) ? null : request.TargetId);
                }
                else
                {
                    var targetHost = EnsurePaletteHost(core, host);
                    core.CommandHandler?.Invoke(CommandId.ShowNotes, targetHost, request.TargetId);
                }
                break;

            case DeepLinkTargetKind.WindowCommand:
            {
                var info = WindowCommandCatalog.FindBySlug(request.TargetId);
                if (info is null && Enum.TryParse<WindowCommandId>(request.TargetId, ignoreCase: true, out var parsedId))
                {
                    info = WindowCommandCatalog.Get(parsedId);
                }
                if (info is null)
                {
                    NotifyError(core, host, L.T($"Unknown window command '{request.TargetId}'.", $"未知窗口命令“{request.TargetId}”。"));
                    return;
                }
                core.WindowCommandHandler?.Invoke(info.Id, host);
                break;
            }

            case DeepLinkTargetKind.SystemAction:
            {
                var info = SystemActionCatalog.FindBySlug(request.TargetId);
                if (info is null)
                {
                    NotifyError(core, host, L.T($"Unknown system action '{request.TargetId}'.", $"未知系统操作“{request.TargetId}”。"));
                    return;
                }
                core.SystemActionHandler?.Invoke(info.Id, host);
                break;
            }

            case DeepLinkTargetKind.CustomCommand:
            {
                var argList = request.Arguments.Count > 0
                    ? request.Arguments.Select(a => (string?)a).ToList()
                    : null;
                CustomCommandsFeature.RunById(core, request.TargetId, host, argList);
                break;
            }

            case DeepLinkTargetKind.Quicklink:
            {
                var ql = core.Quicklinks.Find(request.TargetId)
                    ?? core.Quicklinks.FindByKeyword(request.TargetId)
                    ?? core.Quicklinks.All.FirstOrDefault(q => string.Equals(q.Name, request.TargetId, StringComparison.OrdinalIgnoreCase));
                if (ql is null)
                {
                    NotifyError(core, host, L.T($"Quicklink '{request.TargetId}' was not found.", $"未找到快捷链接“{request.TargetId}”。"));
                    return;
                }
                var targetHost = EnsurePaletteHost(core, host);
                var inlineArg = request.FallbackText ?? request.Arguments.FirstOrDefault();
                QuicklinksFeature.ExecuteQuicklink(core, targetHost, ql, inlineArg);
                break;
            }

            case DeepLinkTargetKind.Snippet:
            {
                var allSnippets = core.Snippets.LoadAll();
                var snippet = allSnippets.FirstOrDefault(s =>
                    string.Equals(s.Id, request.TargetId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s.Keyword, request.TargetId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s.Name, request.TargetId, StringComparison.OrdinalIgnoreCase));
                if (snippet is null)
                {
                    NotifyError(core, host, L.T($"Snippet '{request.TargetId}' was not found.", $"未找到文本片段“{request.TargetId}”。"));
                    return;
                }

                var targetHost = EnsurePaletteHost(core, host);
                var ctx = SnippetTemplateHelper.BuildContext(core, allSnippets);
                var expanded = TemplateEngine.Expand(snippet.Content, ctx);
                if (expanded.UnresolvedArguments.Count > 0)
                {
                    targetHost.PushScreen(SnippetsFeature.CreateSearchScreen(core, targetHost), snippet.Name);
                    return;
                }

                SnippetTemplateHelper.ExecuteExpanded(
                    core,
                    targetHost,
                    expanded,
                    paste: core.Settings.Snippets.DefaultAction == SnippetDefaultAction.Paste);
                break;
            }

            case DeepLinkTargetKind.Command:
                DispatchCommandSlug(core, request, host);
                break;
        }
    }

    private static void DispatchCommandSlug(AppCore core, DeepLinkRequest request, IPaletteHost? host)
    {
        var slug = request.TargetId.Trim();
        var arg = request.FallbackText ?? request.Arguments.FirstOrDefault() ?? string.Empty;

        if (slug.Equals("settings", StringComparison.OrdinalIgnoreCase))
        {
            host?.Dismiss();
            core.OpenSettings(string.IsNullOrWhiteSpace(arg) ? null : arg);
            return;
        }
        if (slug.Equals("about", StringComparison.OrdinalIgnoreCase))
        {
            host?.Dismiss();
            core.OpenSettings("about");
            return;
        }

        if (!TryResolveCommandId(slug, out var commandId))
        {
            NotifyError(core, host, L.T($"Unknown command '{slug}'.", $"未知命令“{slug}”。"));
            return;
        }

        switch (commandId)
        {
            case CommandId.Settings:
                host?.Dismiss();
                core.OpenSettings(string.IsNullOrWhiteSpace(arg) ? null : arg);
                return;
            case CommandId.ReloadApplications:
                _ = core.Index.RefreshAsync();
                core.ShowHud?.Invoke("\uE72C", L.ReloadApplications, null);
                return;
            case CommandId.SearchFiles:
            {
                var targetHost = EnsurePaletteHost(core, host);
                targetHost.OpenFileSearch(arg);
                return;
            }
            case CommandId.WelcomeGuide:
                host?.Dismiss();
                core.OpenWelcomeWizard?.Invoke();
                return;
            case CommandId.CheckForUpdates:
                _ = EnsurePaletteHost(core, host);
                if (core.CheckForUpdatesHandler is { } check) _ = check(true);
                return;
            case CommandId.Quit:
                core.Quit();
                return;
            default:
            {
                var targetHost = EnsurePaletteHost(core, host);
                if (core.CommandHandler is null || !core.CommandHandler(commandId, targetHost, arg))
                {
                    NotifyError(core, targetHost, L.T($"Command '{commandId}' is not available.", $"命令“{commandId}”暂不可用。"));
                }
                break;
            }
        }
    }

    private static bool TryResolveCommandId(string slug, out CommandId commandId)
    {
        if (Enum.TryParse(slug, ignoreCase: true, out commandId))
        {
            return true;
        }

        var normalized = slug.Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);
        if (Enum.TryParse(normalized, ignoreCase: true, out commandId))
        {
            return true;
        }

        switch (slug.ToLowerInvariant())
        {
            case "emoji":
            case "search-emoji":
                commandId = CommandId.SearchEmoji;
                return true;
            case "file-search":
            case "search-files":
                commandId = CommandId.SearchFiles;
                return true;
            case "dictionary":
            case "define-word":
                commandId = CommandId.DefineWord;
                return true;
            case "window-switcher":
            case "switch-windows":
                commandId = CommandId.SwitchWindows;
                return true;
            case "notes":
            case "show-notes":
                commandId = CommandId.ShowNotes;
                return true;
            case "custom-commands":
            case "search-custom-commands":
                commandId = CommandId.SearchCustomCommands;
                return true;
            case "uninstall":
            case "uninstall-applications":
                commandId = CommandId.UninstallApplications;
                return true;
            case "automations":
            case "windows-automations":
                commandId = CommandId.WindowsAutomations;
                return true;
            default:
                commandId = default;
                return false;
        }
    }

    private static IPaletteHost EnsurePaletteHost(AppCore core, IPaletteHost? host)
    {
        if (host is not null) return host;
        core.Palette.Toggle(forceShow: true);
        return core.Palette;
    }

    private static void NotifyError(AppCore core, IPaletteHost? host, string message)
    {
        if (host is not null)
        {
            host.ShowNotice(message, isError: true);
        }
        else
        {
            core.ShowHud?.Invoke("\uE7BA", "Winstinct", message);
        }
    }
}
