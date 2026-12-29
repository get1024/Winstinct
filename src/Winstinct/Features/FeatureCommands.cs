using Winstinct.Features.AI;
using Winstinct.Features.Automations;
using Winstinct.Features.Backup;
using Winstinct.Features.Calculator;
using Winstinct.Features.Calendar;
using Winstinct.Features.Clipboard;
using Winstinct.Features.CustomCommands;
using Winstinct.Features.Dictionary;
using Winstinct.Features.Emoji;
using Winstinct.Features.Extensions;
using Winstinct.Features.MCP;
using Winstinct.Features.MenuSearch;
using Winstinct.Features.Notes;
using Winstinct.Features.QuickActions;
using Winstinct.Features.Quicklinks;
using Winstinct.Features.Snippets;
using Winstinct.Features.Uninstall;
using Winstinct.Features.Widgets;
using Winstinct.Features.WindowManagement;
using Winstinct.Launcher;
using Winstinct.Palette;

namespace Winstinct.Features;

/// <summary>Feature routes shared by the launcher, shortcuts and authorized deep links.
/// The caller owns activation, tracking and consent. A new editor starts with an empty query.</summary>
internal sealed class FeatureCommands(AppCore core)
{
    public bool TryExecute(CommandId command, IPaletteHost host, string argument)
    {
        switch (command)
        {
            case CommandId.ShowNotes:
                NotesFeature.ShowOrFocus(core);
                host.Dismiss();
                return true;
            case CommandId.CreateNote:
                NotesFeature.ShowOrFocus(core, createNew: true);
                host.Dismiss();
                return true;
            case CommandId.RunShellCommand when !string.IsNullOrWhiteSpace(argument):
                core.RunShellCommandHandler?.Invoke(argument, host);
                return true;
            case CommandId.WelcomeGuide:
                core.OpenWelcomeWizard?.Invoke();
                host.Dismiss();
                return true;
            case CommandId.CheckForUpdates:
                _ = core.CheckForUpdatesHandler?.Invoke(true);
                return true;
            case CommandId.AIChat:
                AIFeature.ShowChatWindow(core);
                host.Dismiss();
                return true;
            case CommandId.FixGrammar:
                core.RunQuickActionHandler?.Invoke("builtin-fix-grammar", host);
                return true;
            case CommandId.RewriteText:
                core.RunQuickActionHandler?.Invoke("builtin-rewrite", host);
                return true;
            case CommandId.TranslateText:
                core.RunQuickActionHandler?.Invoke("builtin-translate", host);
                return true;
            case CommandId.SummarizeText:
                core.RunQuickActionHandler?.Invoke("builtin-summarize", host);
                return true;
            case CommandId.JoinNextMeeting:
                CalendarFeature.JoinNextMeeting(core, host);
                return true;
            case CommandId.OpenCamera:
                core.OpenCameraWindow?.Invoke();
                host.Dismiss();
                return true;
            case CommandId.StartDictation:
                host.Dismiss();
                core.ToggleDictationHandler?.Invoke();
                return true;
            case CommandId.SyncNow:
                _ = core.SyncNowHandler?.Invoke(true);
                return true;
            case CommandId.SupportWinstinct:
                core.OpenSupportWindow?.Invoke();
                host.Dismiss();
                return true;
        }

        bool Push(IPaletteScreen screen, string query = "")
        {
            host.PushScreen(screen, query);
            return true;
        }

        return command switch
        {
            CommandId.ClipboardHistory => Push(ClipboardFeature.CreateHistoryScreen(core, host), argument),
            CommandId.PasteSequentially => Push(ClipboardFeature.CreateSequentialPasteScreen(core, host), argument),
            CommandId.SearchSnippets => Push(SnippetsFeature.CreateSearchScreen(core, host), argument),
            CommandId.CreateSnippet => Push(SnippetsFeature.CreateEditorScreen(core, host)),
            CommandId.SearchQuicklinks => Push(QuicklinksFeature.CreateSearchScreen(core, host), argument),
            CommandId.CreateQuicklink => Push(QuicklinksFeature.CreateEditorScreen(core, host)),
            CommandId.SearchEmoji => Push(EmojiFeature.CreateScreen(core, host), argument),
            CommandId.CalculatorHistory => Push(CalculatorFeature.CreateHistoryScreen(core, host), argument),
            CommandId.SwitchWindows => Push(WindowManagementFeature.CreateSwitcherScreen(core, host, backwards: false), argument),
            CommandId.SwitchWindowsBackwards => Push(WindowManagementFeature.CreateSwitcherScreen(core, host, backwards: true), argument),
            CommandId.WindowLayouts => Push(WindowManagementFeature.CreateLayoutsScreen(core, host), argument),
            CommandId.WindowRooms => Push(WindowManagementFeature.CreateRoomsScreen(core, host), argument),
            CommandId.SearchMenuItems => Push(MenuSearchFeature.CreateScreen(core, host), argument),
            CommandId.SearchNotes => Push(NotesFeature.CreateSearchScreen(core, host), argument),
            CommandId.DefineWord => Push(DictionaryFeature.CreateScreen(core, host, argument), argument),
            CommandId.SearchCustomCommands => Push(CustomCommandsFeature.CreateSearchScreen(core, host), argument),
            CommandId.CreateCustomCommand => Push(CustomCommandsFeature.CreateEditorScreen(core, host)),
            CommandId.RunShellCommand => Push(CustomCommandsFeature.CreateSearchScreen(core, host)),
            CommandId.UninstallApplications => Push(UninstallFeature.CreateScreen(core, host), argument),
            CommandId.WindowsAutomations => Push(AutomationsFeature.CreateScreen(core, host), argument),
            CommandId.ExportBackup => Push(BackupFeature.CreateExportScreen(core, host)),
            CommandId.ImportBackup => Push(BackupFeature.CreateImportScreen(core, host)),
            CommandId.ImportRaycast => Push(BackupFeature.CreateRaycastImportScreen(core, host)),
            CommandId.QuickAI => Push(AIFeature.CreateQuickAIScreen(core, host, argument), argument),
            CommandId.QuickActions => Push(QuickActionsFeature.CreateScreen(core, host), argument),
            CommandId.McpServers => Push(MCPFeature.CreateServersScreen(core, host), argument),
            CommandId.MySchedule => Push(CalendarFeature.CreateScheduleScreen(core, host), argument),
            CommandId.CreateEvent => Push(CalendarFeature.CreateEventScreen(core, host)),
            CommandId.ManageWidgets => Push(WidgetsFeature.CreateManageScreen(core, host)),
            CommandId.SearchExtensions => Push(ExtensionsFeature.CreateScreen(core, host), argument),
            _ => false,
        };
    }
}
