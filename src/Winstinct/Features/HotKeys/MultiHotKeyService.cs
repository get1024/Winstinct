using Avalonia.Threading;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.Native;
using Winstinct.Services;

namespace Winstinct.Features.HotKeys;

/// <summary>
/// Manages Win32 global hotkeys (<c>RegisterHotKey</c>) for every command binding in
/// <see cref="WinstinctSettings.CommandHotkeys"/> and per-entry binding in
/// <see cref="LauncherCustomizationStore.EntryHotkeys"/>.
/// </summary>
public sealed class MultiHotKeyService : IDisposable
{
    private const int BaseHotKeyId = 0x5400;

    private sealed record Binding(int Id, string TargetId, HotKeyChord Chord);

    private readonly AppCore _core;
    private readonly IntPtr _hwnd;
    private readonly object _gate = new();
    private readonly Dictionary<int, Binding> _registered = new();
    private bool _disposed;

    public MultiHotKeyService(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _hwnd = core.Palette.WindowHandle;

        _core.Palette.NativeMessageReceived += OnNativeMessage;
        _core.SettingsChanged += OnSettingsChanged;

        Reload();
    }

    /// <summary>
    /// Unregisters all previously registered feature/entry hotkeys and re-registers every valid
    /// chord from <see cref="WinstinctSettings.CommandHotkeys"/> and
    /// <see cref="LauncherCustomizationStore.EntryHotkeys"/>, skipping collisions with the main palette hotkey.
    /// </summary>
    public void Reload()
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Reload);
            return;
        }

        ReloadOnUiThread();
    }

    private void ReloadOnUiThread()
    {
        if (_hwnd == IntPtr.Zero) return;

        lock (_gate)
        {
            if (_disposed) return;

            UnregisterAllLocked();

            var usedChords = new HashSet<(uint Modifiers, uint VirtualKey)>();
            if (ParseChord(_core.Settings.Hotkey, _core.Settings.HyperKeyIncludeShift) is { } mainChord)
            {
                usedChords.Add((mainChord.Modifiers, mainChord.VirtualKey));
            }

            // Merge CommandHotkeys and EntryHotkeys (per-entry customization overrides matching keys).
            var combined = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in new IReadOnlyDictionary<string, string>[] { _core.Settings.CommandHotkeys, _core.Customization.EntryHotkeys })
            {
                foreach (var (id, chordText) in source)
                {
                    if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(chordText))
                    {
                        combined[id.Trim()] = chordText.Trim();
                    }
                }
            }

            var nextId = BaseHotKeyId;
            foreach (var (targetId, chordText) in combined)
            {
                var parsed = ParseChord(chordText, _core.Settings.HyperKeyIncludeShift);
                if (parsed is not { } chord)
                {
                    Log.Write($"multi-hotkey parse failed: {targetId} -> {chordText}");
                    continue;
                }

                // Skip chords colliding with the main Winstinct hotkey or an earlier binding.
                if (!usedChords.Add((chord.Modifiers, chord.VirtualKey)))
                {
                    continue;
                }

                var id = nextId++;
                if (Win32.RegisterHotKey(_hwnd, id, chord.Modifiers | Win32.MOD_NOREPEAT, chord.VirtualKey))
                {
                    _registered[id] = new Binding(id, targetId, chord);
                }
                else
                {
                    Log.Write($"multi-hotkey register failed: {targetId} ({chordText})");
                }
            }
        }
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (_disposed) return;
        if (diff.Affects(SettingsSection.HotKeys))
        {
            Dispatcher.UIThread.Post(ReloadOnUiThread);
        }
    }

    private bool OnNativeMessage(uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message != Win32.WM_HOTKEY) return false;

        var id = unchecked((int)wParam.ToInt64());
        Binding? binding;
        lock (_gate)
        {
            if (_disposed || !_registered.TryGetValue(id, out binding)) return false;
        }

        Dispatcher.UIThread.Post(() => ExecuteBinding(binding));
        return true;
    }

    private void ExecuteBinding(Binding binding)
    {
        if (_disposed) return;

        try
        {
            var targetId = binding.TargetId;

            if (_core.Index.Find(targetId) is { } entry)
            {
                ActivateEntry(entry);
                return;
            }

            if (TryStripPrefix(targetId, "winsetting:", out var settingKey)
                && WindowsSettingsCatalog.Find(settingKey) is { } ws)
            {
                AppLauncher.Open(ws.Target, ws.Arguments);
                _core.Ranking.Visit(ws.EntryId, null);
                return;
            }

            if (TryStripPrefix(targetId, "customcmd:", out var cmdId))
            {
                _core.RunCustomCommandById?.Invoke(cmdId, null);
                return;
            }

            if (TryStripPrefix(targetId, "quickaction:", out var actionId))
            {
                _core.RunQuickActionHandler?.Invoke(actionId, null);
                return;
            }

            if (TryStripPrefix(targetId, "quicklink:", out var linkId)
                && _core.Quicklinks.Find(linkId) is { } link)
            {
                var declaredArgs = Core.Quicklinks.QuicklinkTemplate.ExtractArguments(link.Link);
                if (declaredArgs.Count > 0)
                {
                    _core.Palette.Toggle(forceShow: true);
                }
                Features.Quicklinks.QuicklinksFeature.ExecuteQuicklink(_core, _core.Palette, link);
                _core.Ranking.Visit(targetId, null);
                return;
            }

            if (TryStripPrefix(targetId, "snippet:", out var snippetId))
            {
                var allSnippets = _core.Snippets.LoadAll();
                var snippet = allSnippets.FirstOrDefault(s =>
                    string.Equals(s.Id, snippetId, StringComparison.OrdinalIgnoreCase));
                if (snippet is not null)
                {
                    var context = Features.Snippets.SnippetTemplateHelper.BuildContext(_core, allSnippets);
                    var expanded = Core.Snippets.TemplateEngine.Expand(snippet.Content, context);
                    if (_core.PasteText is { } paste) paste(expanded.Text);
                    else FileEffects.CopyText(expanded.Text);
                    _core.ShowHud?.Invoke("\uE8C1", snippet.Name, L.T("Snippet inserted", "已插入文本片段"));
                    return;
                }
            }

            if (TryResolveCommandId(targetId, out var commandId))
            {
                ExecuteCommand(commandId, string.Empty);
                return;
            }

            Log.Write($"multi-hotkey target not found: {targetId}");
        }
        catch (Exception ex)
        {
            Log.Write($"multi-hotkey execution error ({binding.TargetId}): {ex.Message}");
            _core.Palette.ShowNotice(ex.Message, isError: true);
        }
    }

    private void ActivateEntry(AppEntry entry)
    {
        if (entry.App is { } app)
        {
            AppLauncher.Launch(app);
            _core.Ranking.Visit(entry.PreferenceKey, null);
            return;
        }

        if (entry.WindowsSetting is { } winSetting)
        {
            AppLauncher.Open(winSetting.Target, winSetting.Arguments);
            _core.Ranking.Visit(entry.PreferenceKey, null);
            return;
        }

        if (entry.WindowCommand is { } winCmd)
        {
            _core.Ranking.Visit(entry.PreferenceKey, null);
            _core.WindowCommandHandler?.Invoke(winCmd.Id, null);
            return;
        }

        if (entry.SystemAction is { } sysAct)
        {
            _core.Ranking.Visit(entry.PreferenceKey, null);
            _core.SystemActionHandler?.Invoke(sysAct.Id, null);
            return;
        }

        if (entry.Command is { } command)
        {
            _core.Ranking.Visit(entry.PreferenceKey, null);
            ExecuteCommand(command, entry.Argument ?? string.Empty);
        }
    }

    private void ExecuteCommand(CommandId command, string argument)
    {
        switch (command)
        {
            case CommandId.Settings:
                _core.OpenSettings();
                break;

            case CommandId.Quit:
                _core.Quit();
                break;

            case CommandId.ReloadApplications:
                _ = _core.Index.RefreshAsync();
                _core.Palette.ShowNotice(L.ReloadApplications);
                break;

            case CommandId.OpenInBrowser:
                if (!string.IsNullOrWhiteSpace(argument)) AppLauncher.Open(argument);
                break;

            case CommandId.OpenInEverything:
                _core.OpenEverything(argument);
                break;

            case CommandId.SearchFiles:
                _core.Palette.Toggle(forceShow: true);
                _core.Palette.OpenFileSearch(argument);
                break;

            default:
                if (!IsQuietGlobalCommand(command))
                {
                    _core.Palette.Toggle(forceShow: true);
                }
                if (_core.CommandHandler is not { } handler || !handler(command, _core.Palette, argument))
                {
                    Log.Write($"multi-hotkey command unhandled: {command}");
                }
                break;
        }
    }

    /// <summary>
    /// Commands that act directly on the active foreground app or open their own floating window
    /// must NOT summon the main launcher palette first (which would steal focus or hide selected text).
    /// </summary>
    private static bool IsQuietGlobalCommand(CommandId command) => command is
        CommandId.PasteSequentially
        or CommandId.FixGrammar
        or CommandId.RewriteText
        or CommandId.TranslateText
        or CommandId.SummarizeText
        or CommandId.StartDictation
        or CommandId.OpenCamera
        or CommandId.AIChat
        or CommandId.ShowNotes
        or CommandId.CreateNote
        or CommandId.JoinNextMeeting
        or CommandId.SyncNow
        or CommandId.CheckForUpdates
        or CommandId.SupportWinstinct;

    private static bool TryStripPrefix(string value, string prefix, out string rest)
    {
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            rest = value[prefix.Length..];
            return true;
        }
        rest = string.Empty;
        return false;
    }

    private static bool TryResolveCommandId(string targetId, out CommandId command)
    {
        var raw = targetId.Trim();
        if (TryStripPrefix(raw, "command:", out var stripped))
        {
            raw = stripped;
        }

        var compact = raw.Replace("-", string.Empty, StringComparison.Ordinal)
                         .Replace("_", string.Empty, StringComparison.Ordinal)
                         .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (Enum.TryParse(compact, ignoreCase: true, out command))
        {
            return true;
        }

        switch (compact.ToLowerInvariant())
        {
            case "clipboard":
                command = CommandId.ClipboardHistory;
                return true;
            case "snippets":
                command = CommandId.SearchSnippets;
                return true;
            case "quicklinks":
                command = CommandId.SearchQuicklinks;
                return true;
            case "emoji" or "symbols":
                command = CommandId.SearchEmoji;
                return true;
            case "calculator" or "calc":
                command = CommandId.CalculatorHistory;
                return true;
            case "files" or "filesearch":
                command = CommandId.SearchFiles;
                return true;
            case "supportspotright":
                command = CommandId.SupportWinstinct;
                return true;
            default:
                command = default;
                return false;
        }
    }

    private static HotKeyChord? ParseChord(string? text, bool hyperIncludesShift) =>
        string.IsNullOrWhiteSpace(text) ? null : HotKeyChord.Parse(text, hyperIncludesShift);

    private void UnregisterAllLocked()
    {
        if (_hwnd != IntPtr.Zero)
        {
            foreach (var id in _registered.Keys)
            {
                Win32.UnregisterHotKey(_hwnd, id);
            }
        }

        _registered.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            UnregisterAllLocked();
        }

        _core.SettingsChanged -= OnSettingsChanged;
        _core.Palette.NativeMessageReceived -= OnNativeMessage;
    }
}
