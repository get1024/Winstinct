using System.Globalization;
using Winstinct.Core.Calculator;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Windows.System;

namespace Winstinct.Features.Calculator;

/// <summary>
/// Palette screen browsing and searching <see cref="CalculatorHistoryStore"/> with pinned/recent
/// sections, color swatches, and quick clipboard/reuse actions.
/// </summary>
public sealed class CalculatorHistoryScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    public string Placeholder => L.SearchCalculatorHistoryPlaceholder;
    public bool IsRoot { get; init; }
    public string? EmptyMessage => L.NoResults;
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged { add { } remove { } }

    public void Update(string query)
    {
        Rows = BuildRows(query);
    }

    public string PrimaryTitle(Row row) =>
        row is CustomRow { Tag: CalculatorHistoryEntry } ? L.T("Copy Answer", "复制结果") : string.Empty;

    public void Activate(Row row)
    {
        if (row is not CustomRow { Tag: CalculatorHistoryEntry entry }) return;
        CopyTextWithNotice(entry.EffectiveCopyText, entry.FormattedAnswer);
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        if (row is not CustomRow { Tag: CalculatorHistoryEntry entry }) return [];

        return
        [
            new MenuItem(
                L.T("Copy Answer", "复制结果"),
                "\uE8C8",
                () => CopyTextWithNotice(entry.EffectiveCopyText, entry.FormattedAnswer))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new MenuItem(
                L.T("Copy Expression", "复制表达式"),
                "\uE8AC",
                () => CopyTextWithNotice(entry.Expression, entry.Expression))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true),
            },
            new MenuItem(
                L.T("Reuse in Search", "在搜索框中复用"),
                "\uE721",
                () => ReuseInSearch(entry))
            {
                Shortcut = new Chord(VirtualKey.R, Control: true),
            },
            new MenuItem(
                entry.Pinned ? L.Unpin : L.Pin,
                entry.Pinned ? "\uE77A" : "\uE718",
                () =>
                {
                    core.CalculatorHistory.TogglePin(entry.Id);
                    Refresh();
                })
            {
                Shortcut = new Chord(VirtualKey.P, Control: true, Shift: true),
                StartsSection = true,
            },
            new MenuItem(
                L.Delete,
                "\uE74D",
                () =>
                {
                    core.CalculatorHistory.Delete(entry.Id);
                    Refresh();
                })
            {
                Shortcut = new Chord(VirtualKey.Delete, Control: true),
                IsDestructive = true,
                StartsSection = true,
            },
            new MenuItem(
                L.T("Clear Unpinned History", "清空未固定历史"),
                "\uE75C",
                () =>
                {
                    core.CalculatorHistory.ClearUnpinned();
                    Refresh();
                    host.ShowNotice(L.T("Cleared unpinned history", "已清空未固定历史"));
                })
            {
                IsDestructive = true,
            },
        ];
    }

    public void Deactivate() { }

    private void ReuseInSearch(CalculatorHistoryEntry entry)
    {
        // Pop before assigning Query so PopScreen does not restore the previous screen's query over it.
        host.PopScreen();
        host.Query = entry.Expression;
        host.FocusSearchInput();
    }

    private void Refresh()
    {
        host.Rerender();
    }

    private void CopyTextWithNotice(string textToCopy, string displayLabel)
    {
        try
        {
            FileEffects.CopyText(textToCopy);
            host.ShowNotice(L.Copied + ": " + displayLabel);
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private List<Row> BuildRows(string query)
    {
        var trimmed = query.Trim();
        var entries = trimmed.Length == 0
            ? core.CalculatorHistory.Entries
            : core.CalculatorHistory.Search(trimmed);

        if (entries.Count == 0)
        {
            if (trimmed.Length == 0)
            {
                return
                [
                    new MessageRow(
                        L.T("No calculation history yet. Type a calculation in Winstinct to save results.",
                            "暂无计算历史。在 Winstinct 中输入算式并回车即可保存结果。"),
                        null,
                        null),
                ];
            }

            return [];
        }

        var rows = new List<Row>(entries.Count + 2);
        var pinned = entries.Where(e => e.Pinned).ToList();
        var recent = entries.Where(e => !e.Pinned).ToList();

        if (pinned.Count > 0)
        {
            rows.Add(new HeaderRow(L.Pinned, rows.Count == 0));
            foreach (var entry in pinned) rows.Add(CreateEntryRow(entry));
        }

        if (recent.Count > 0)
        {
            rows.Add(new HeaderRow(L.Recent, rows.Count == 0));
            foreach (var entry in recent) rows.Add(CreateEntryRow(entry));
        }

        return rows;
    }

    private static CustomRow CreateEntryRow(CalculatorHistoryEntry entry)
    {
        var (glyph, tint) = IconForKind(entry.Kind);
        uint? swatchArgb = entry.Kind == CalculatorResultKind.Color ? TryParseColorArgb(entry) : null;
        var kindLabel = CalculatorBannerView.FormatKindLabel(entry.Kind);
        var relative = FormatRelativeTime(entry.Timestamp);

        return new CustomRow(
            Id: "calc:" + entry.Id,
            Title: entry.FormattedAnswer,
            Subtitle: entry.Expression,
            Trailing: $"{kindLabel} · {relative}",
            Glyph: glyph,
            Tint: tint,
            ColorSwatchArgb: swatchArgb,
            Tag: entry);
    }

    private static (string Glyph, IconTint Tint) IconForKind(CalculatorResultKind kind) => kind switch
    {
        CalculatorResultKind.UnitConversion => ("\uECC6", IconTint.Teal),
        CalculatorResultKind.Currency => ("\uE8C7", IconTint.Green),
        CalculatorResultKind.DateTime or CalculatorResultKind.TimeZone => ("\uE823", IconTint.Blue),
        CalculatorResultKind.Color => ("\uE790", IconTint.Pink),
        _ => ("\uE8EF", IconTint.Orange),
    };

    private static uint? TryParseColorArgb(CalculatorHistoryEntry entry)
    {
        var ctx = CalculatorContext.Utc(DateTimeOffset.UtcNow);

        if (CalculatorEngine.Evaluate(entry.Expression, ctx) is { Kind: CalculatorResultKind.Color, Color: { } fromExpr })
        {
            return fromExpr.Argb;
        }

        if (CalculatorEngine.Evaluate(entry.EffectiveCopyText, ctx) is { Kind: CalculatorResultKind.Color, Color: { } fromCopy })
        {
            return fromCopy.Argb;
        }

        // Fallback for multi-format answer strings such as "#3B82F6 · rgb(59, 130, 246) · hsl(...)".
        var firstPart = entry.FormattedAnswer.Split('·', 2, StringSplitOptions.TrimEntries)[0];
        if (CalculatorEngine.Evaluate(firstPart, ctx) is { Kind: CalculatorResultKind.Color, Color: { } fromAnswer })
        {
            return fromAnswer.Argb;
        }

        return null;
    }

    private static string FormatRelativeTime(DateTimeOffset timestamp)
    {
        var elapsed = DateTimeOffset.UtcNow - timestamp.ToUniversalTime();
        if (elapsed.TotalSeconds < 60) return L.T("Just now", "刚刚");
        if (elapsed.TotalMinutes < 60)
        {
            var mins = (int)elapsed.TotalMinutes;
            return L.T($"{mins}m ago", $"{mins} 分钟前");
        }
        if (elapsed.TotalHours < 24)
        {
            var hours = (int)elapsed.TotalHours;
            return L.T($"{hours}h ago", $"{hours} 小时前");
        }
        if (elapsed.TotalDays < 7)
        {
            var days = (int)elapsed.TotalDays;
            return L.T($"{days}d ago", $"{days} 天前");
        }

        return timestamp.ToLocalTime().ToString("MMM d", CultureInfo.CurrentCulture);
    }
}
