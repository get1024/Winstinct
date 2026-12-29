namespace Winstinct.Launcher;

/// <summary>Canonical names are shared. Channel-specific aliases stay local to that channel.</summary>
internal static class CommandNames
{
    // Enum.TryParse also accepts numbers and comma-separated combinations of unrelated commands.
    private static readonly Dictionary<string, CommandId> Names =
        Enum.GetValues<CommandId>().ToDictionary(id => id.ToString(), StringComparer.OrdinalIgnoreCase);

    public static bool TryHotKey(string target, out CommandId command)
    {
        const string prefix = "command:";
        var raw = target.Trim();
        if (raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) raw = raw[prefix.Length..];
        var name = Normalize(raw).Replace(" ", "");
        if (Names.TryGetValue(name, out command)) return true;
        return Resolve(name.ToLowerInvariant() switch
        {
            "clipboard" => CommandId.ClipboardHistory,
            "snippets" => CommandId.SearchSnippets,
            "quicklinks" => CommandId.SearchQuicklinks,
            "emoji" or "symbols" => CommandId.SearchEmoji,
            "calculator" or "calc" => CommandId.CalculatorHistory,
            "files" or "filesearch" => CommandId.SearchFiles,
            "supportspotright" => CommandId.SupportWinstinct,
            _ => null,
        }, out command);
    }

    public static bool TryDeepLink(string slug, out CommandId command)
    {
        if (Names.TryGetValue(Normalize(slug), out command)) return true;
        return Resolve(slug.ToLowerInvariant() switch
        {
            "emoji" => CommandId.SearchEmoji,
            "file-search" => CommandId.SearchFiles,
            "dictionary" => CommandId.DefineWord,
            "window-switcher" => CommandId.SwitchWindows,
            "notes" => CommandId.ShowNotes,
            "custom-commands" => CommandId.SearchCustomCommands,
            "uninstall" => CommandId.UninstallApplications,
            "automations" => CommandId.WindowsAutomations,
            _ => null,
        }, out command);
    }

    private static string Normalize(string name) => name.Replace("-", "").Replace("_", "");

    private static bool Resolve(CommandId? alias, out CommandId command)
    {
        command = alias.GetValueOrDefault();
        return alias.HasValue;
    }
}
