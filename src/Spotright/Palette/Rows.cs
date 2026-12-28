using Spotright.Core.Files;
using Spotright.Launcher;
using Windows.System;

namespace Spotright.Palette;

/// <summary>A row in visible order. Headers never take a selection index.</summary>
public abstract record Row(string Id)
{
    public virtual bool IsSelectable => true;
}

public sealed record HeaderRow(string Title, bool IsFirst) : Row("header-" + Title)
{
    public override bool IsSelectable => false;
}

public enum EntryRole { Result, Favorite, Fallback, Contextual }

/// <param name="Slot">The Ctrl+digit that launches a favorite, or null.</param>
public sealed record EntryRow(AppEntry Entry, EntryRole Role, string? Slot = null)
    : Row((Role == EntryRole.Fallback ? "fallback-" : "") + Entry.Id);

public sealed record FileRow(FileSearchResult File, bool ShowsLocation, string? Slot = null, bool IsFavorite = false)
    : Row((IsFavorite ? "favorite-" : "") + File.Id);

/// <summary>
/// A feature-owned row (Clipboard entry, Snippet, Quicklink, Calculator History, etc.) rendered
/// natively with an IconTile, optional color swatch, or thumbnail image.
/// </summary>
public sealed record CustomRow(
    string Id,
    string Title,
    string? Subtitle = null,
    string? Trailing = null,
    string Glyph = "\uE756",
    IconTint Tint = IconTint.Gray,
    string? Slot = null,
    uint? ColorSwatchArgb = null,
    string? ImagePath = null,
    object? Tag = null) : Row(Id);

/// <summary>A notice in place of results, optionally with the one action that resolves it.</summary>
public sealed record MessageRow(string Text, string? ActionTitle, Action? Perform) : Row("message-" + Text)
{
    public override bool IsSelectable => Perform is not null;
}

/// <summary>A key chord a menu row answers to while its row is selected.</summary>
public readonly record struct Chord(VirtualKey Key, bool Control = false, bool Shift = false, bool Alt = false)
{
    public IReadOnlyList<string> Caps
    {
        get
        {
            var caps = new List<string>();
            if (Control) caps.Add("Ctrl");
            if (Alt) caps.Add("Alt");
            if (Shift) caps.Add("Shift");
            caps.Add(Key switch
            {
                VirtualKey.Enter => "↵",
                VirtualKey.Delete => "Del",
                VirtualKey.Back => "⌫",
                VirtualKey.Up => "↑",
                VirtualKey.Down => "↓",
                VirtualKey.Left => "←",
                VirtualKey.Right => "→",
                VirtualKey.Space => "Space",
                VirtualKey.Tab => "Tab",
                VirtualKey.Escape => "Esc",
                _ => ((char)Key).ToString(),
            });
            return caps;
        }
    }
}

/// <summary>One row of an Actions menu.</summary>
public sealed record MenuItem(string Title, string Glyph, Action Perform)
{
    public Chord? Shortcut { get; init; }
    public bool IsDestructive { get; init; }
    /// <summary>Draws a separator above, between opening, copying, managing and deleting.</summary>
    public bool StartsSection { get; init; }
}
