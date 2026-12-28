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
    public const int BaseHotKeyId = 0x5400;

    private sealed record Binding(int Id, string TargetId, HotKeyChord Chord);

    private readonly AppCore _core;
    private readonly IntPtr _hwnd;
    private readonly object _gate = new();
    private readonly Dictionary<int, Binding> _registered = new();
    private readonly Dictionary<string, string> _failedBindings = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public MultiHotKeyService(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _hwnd = core.Palette.WindowHandle;

        _core.Palette.NativeMessageReceived += OnNativeMessage;
        _core.SettingsChanged += OnSettingsChanged;

        Reload();
    }

    public int RegisteredCount
    {
        get
        {
            lock (_gate) return _registered.Count;
        }
    }

    /// <summary>Bindings that could not be parsed or registered during the latest <see cref="Reload"/>.</summary>
    public IReadOnlyDictionary<string, string> FailedBindings
    {
        get
        {
            lock (_gate) return new Dictionary<string, string>(_failedBindings, StringComparer.OrdinalIgnoreCase);
        }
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
        if (_disposed || _hwnd == IntPtr.Zero) return;

        lock (_gate)
        {
            UnregisterAllLocked();
            _failedBindings.Clear();

            var usedChords = new HashSet<(uint Modifiers, uint VirtualKey)>();
            if (ParseChord(_core.Settings.Hotkey, _core.Settings.HyperKeyIncludeShift) is { } mainChord)
            {
                usedChords.Add((mainChord.Modifiers, mainChord.VirtualKey));
            }

            // Merge CommandHotkeys and EntryHotkeys (per-entry customization overrides matching keys).
            var combined = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (targetId, chordText) in _core.Settings.CommandHotkeys)
            {
                if (!string.IsNullOrWhiteSpace(targetId) && !string.IsNullOrWhiteSpace(chordText))
                {
                    combined[targetId.Trim()] = chordText.Trim();
                }
            }

            foreach (var (entryId, chordText) in _core.Customization.EntryHotkeys)
            {
                if (!string.IsNullOrWhiteSpace(entryId) && !string.IsNullOrWhiteSpace(chordText))
                {
                    combined[entryId.Trim()] = chordText.Trim();
                }
            }

            var nextId = BaseHotKeyId;
            foreach (var (targetId, chordText) in combined)
            {
                var parsed = ParseChord(chordText, _core.Settings.HyperKeyIncludeShift);
                if (parsed is not { } chord)
                {
                    _failedBindings[targetId] = chordText;
                    Log.Write($"multi-hotkey parse failed: {targetId} -> {chordText}");
                    continue;
                }

                var chordKey = (chord.Modifiers, chord.VirtualKey);
                if (!usedChords.Add(chordKey))
                {
                    // Skip chords colliding with the main Winstinct hotkey or an earlier binding.
                    _failedBindings[targetId] = chordText;
                    continue;
                }

                var id = nextId++;
                if (Win32.RegisterHotKey(_hwnd, id, chord.Modifiers | Win32.MOD_NOREPEAT, chord.VirtualKey))
                {
                    _registered[id] = new Binding(id, targetId, chord);
                }
                else
                {
                    _failedBindings[targetId] = chordText;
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
        if (_disposed || message != Win32.WM_HOTKEY) return false;

        var id = unchecked((int)wParam.ToInt64());
        Binding? binding;
        lock (_gate)
        {
            if (!_registered.TryGetValue(id, out binding)) return false;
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

            if (targetId.StartsWith("winsetting:", StringComparison.OrdinalIgnoreCase))
            {
                var settingKey = targetId["winsetting:".Length..];
                if (WindowsSettingsCatalog.Find(settingKey) is { } ws)
                {
                    AppLauncher.Open(ws.Target, ws.Arguments);
                    _core.Ranking.Visit(ws.EntryId, null);
                    return;
                }
            }

            if (targetId.StartsWith("customcmd:", StringComparison.OrdinalIgnoreCase))
            {
                var cmdId = targetId["customcmd:".Length..];
                _core.RunCustomCommandById?.Invoke(cmdId, null);
                return;
            }

            if (targetId.StartsWith("quickaction:", StringComparison.OrdinalIgnoreCase))
            {
                var actionId = targetId["quickaction:".Length..];
                _core.RunQuickActionHandler?.Invoke(actionId, null);
                return;
            }

            if (targetId.StartsWith("quicklink:", StringComparison.OrdinalIgnoreCase))
            {
                var linkId = targetId["quicklink:".Length..];
                if (_core.Quicklinks.Find(linkId) is { } link)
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
            }

            if (targetId.StartsWith("snippet:", StringComparison.OrdinalIgnoreCase))
            {
                var snippetId = targetId["snippet:".Length..];
                var allSnippets = _core.Snippets.LoadAll();
                var snippet = allSnippets.FirstOrDefault(s =>
                    string.Equals(s.Id, snippetId, StringComparison.OrdinalIgnoreCase));
                if (snippet is not null)
                {
                    var context = Features.Snippets.SnippetTemplateHelper.BuildContext(_core, allSnippets);
                    var expanded = Core.Snippets.TemplateEngine.Expand(snippet.Content, context);
                    if (_core.PasteText is { } paste) paste(expanded.Text);
                    else Services.FileEffects.CopyText(expanded.Text);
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

    private static bool TryResolveCommandId(string targetId, out CommandId command)
    {
        var raw = targetId.Trim();
        if (raw.StartsWith("command:", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw["command:".Length..];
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

    private static HotKeyChord? ParseChord(string text, bool hyperIncludesShift)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;

        var normalized = new List<string>(parts.Length + 3);
        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "hyper":
                    normalized.Add("Ctrl");
                    normalized.Add("Alt");
                    normalized.Add("Win");
                    if (hyperIncludesShift) normalized.Add("Shift");
                    break;
                case "super" or "meta":
                    normalized.Add("Win");
                    break;
                case "option" or "opt":
                    normalized.Add("Alt");
                    break;
                default:
                    normalized.Add(part);
                    break;
            }
        }

        var canonical = string.Join('+', normalized);
        if (HotKeyChord.Parse(canonical) is { } parsed)
        {
            return parsed;
        }

        // Fallback for punctuation and navigation keys beyond HotKeyChord.Parse's core set.
        uint mods = 0;
        uint key = 0;
        foreach (var part in normalized)
        {
            switch (part.ToLowerInvariant())
            {
                case "alt": mods |= Win32.MOD_ALT; break;
                case "ctrl" or "control": mods |= Win32.MOD_CONTROL; break;
                case "shift": mods |= Win32.MOD_SHIFT; break;
                case "win" or "windows": mods |= Win32.MOD_WIN; break;
                default:
                    if (ExtraKeyCode(part) is not { } extra) return null;
                    key = extra;
                    break;
            }
        }

        return key == 0 ? null : new HotKeyChord(mods, key, text);
    }

    private static uint? ExtraKeyCode(string name) => name.ToUpperInvariant() switch
    {
        "-" or "MINUS" or "OEMMINUS" => 0xBD,
        "=" or "PLUS" or "EQUALS" or "OEMPLUS" => 0xBB,
        "[" or "OEM4" or "OEMOPENBRACKETS" => 0xDB,
        "]" or "OEM6" or "OEMCLOSEBRACKETS" => 0xDD,
        "\\" or "OEM5" or "OEMPIPE" => 0xDC,
        "'" or "OEM7" or "OEMQUOTES" => 0xDE,
        "UP" => 0x26,
        "DOWN" => 0x28,
        "LEFT" => 0x25,
        "RIGHT" => 0x27,
        "HOME" => 0x24,
        "END" => 0x23,
        "PAGEUP" or "PRIOR" => 0x21,
        "PAGEDOWN" or "NEXT" => 0x22,
        "INSERT" => 0x2D,
        "DELETE" or "DEL" => 0x2E,
        "BACK" or "BACKSPACE" => 0x08,
        _ => null,
    };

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
        if (_disposed) return;
        _disposed = true;

        _core.SettingsChanged -= OnSettingsChanged;
        _core.Palette.NativeMessageReceived -= OnNativeMessage;

        lock (_gate) UnregisterAllLocked();
    }
}
