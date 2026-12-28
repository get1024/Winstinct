using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Launcher;
using Winstinct.UI;

namespace Winstinct.Features.Notes;

/// <summary>
/// Renders plain Markdown notes into crisp Avalonia 12 Liquid Glass blocks (H1–H3, interactive
/// task checkboxes wired to <see cref="Winstinct.Core.Notes.NoteMarkdown.ToggleCheckboxAtLine"/>,
/// unordered/ordered lists, blockquotes, horizontal rules, fenced code blocks, and inline styles).
/// </summary>
internal static partial class NoteMarkdownRenderer
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// <summary>Builds a vertical stack of styled Markdown blocks for <paramref name="markdown"/>.</summary>
    public static Control Build(
        string? markdown,
        PaletteTheme theme,
        Action<int>? onToggleCheckbox = null,
        bool compact = false)
    {
        var text = markdown ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return BuildEmptyPlaceholder(theme);
        }

        var lines = SplitRawLines(text);
        var stack = new StackPanel { Spacing = compact ? 6 : 8 };
        var i = 0;

        while (i < lines.Count)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.Trim();

            if (trimmed.Length == 0)
            {
                i++;
                continue;
            }

            // 1. Fenced code block (``` or ~~~)
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                var fence = trimmed[..3];
                var language = trimmed[3..].Trim();
                var codeLines = new List<string>();
                i++;
                while (i < lines.Count && !lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Count) i++; // consume closing fence
                stack.Children.Add(BuildCodeBlock(string.Join("\n", codeLines), language, theme, compact));
                continue;
            }

            // 2. Horizontal rule (---, ***, ___)
            if (HorizontalRuleRegex().IsMatch(trimmed))
            {
                stack.Children.Add(new Rectangle
                {
                    Height = 1,
                    Fill = theme.Separator,
                    Margin = new Thickness(0, compact ? 2 : 4),
                });
                i++;
                continue;
            }

            // 3. Heading (# .. ######)
            var headingMatch = HeadingRegex().Match(rawLine);
            if (headingMatch.Success)
            {
                var level = headingMatch.Groups["hashes"].Value.Length;
                var headingText = headingMatch.Groups["text"].Value.Trim();
                stack.Children.Add(BuildHeading(headingText, level, theme, compact));
                i++;
                continue;
            }

            // 4. Blockquote (> ...)
            if (trimmed.StartsWith('>'))
            {
                var quoteLines = new List<string>();
                while (i < lines.Count && lines[i].TrimStart().StartsWith('>'))
                {
                    var q = lines[i].TrimStart()[1..];
                    if (q.StartsWith(' ')) q = q[1..];
                    quoteLines.Add(q);
                    i++;
                }
                stack.Children.Add(BuildBlockquote(string.Join("\n", quoteLines), theme, compact));
                continue;
            }

            // 5. Task Checkbox row (- [ ] / - [x] / * [ ] / 1. [ ])
            var checkboxMatch = CheckboxRegex().Match(rawLine);
            if (checkboxMatch.Success)
            {
                var lineIndex = i;
                var indent = ComputeIndentDepth(checkboxMatch.Groups["indent"].Value);
                var isChecked = checkboxMatch.Groups["mark"].Value != " ";
                var body = checkboxMatch.Groups["body"].Value;
                stack.Children.Add(BuildCheckboxRow(body, isChecked, indent, lineIndex, theme, onToggleCheckbox, compact));
                i++;
                continue;
            }

            // 6. Unordered bullet list (- / * / +)
            var bulletMatch = BulletRegex().Match(rawLine);
            if (bulletMatch.Success)
            {
                var indent = ComputeIndentDepth(bulletMatch.Groups["indent"].Value);
                var body = bulletMatch.Groups["body"].Value;
                stack.Children.Add(BuildBulletRow(body, indent, theme, compact));
                i++;
                continue;
            }

            // 7. Ordered list (1. / 1))
            var orderedMatch = OrderedRegex().Match(rawLine);
            if (orderedMatch.Success)
            {
                var indent = ComputeIndentDepth(orderedMatch.Groups["indent"].Value);
                var marker = orderedMatch.Groups["num"].Value + orderedMatch.Groups["delim"].Value;
                var body = orderedMatch.Groups["body"].Value;
                stack.Children.Add(BuildOrderedRow(marker, body, indent, theme, compact));
                i++;
                continue;
            }

            // 8. Paragraph (collect contiguous plain lines)
            var paraLines = new List<string> { trimmed };
            i++;
            while (i < lines.Count && IsPlainParagraphContinuation(lines[i]))
            {
                paraLines.Add(lines[i].Trim());
                i++;
            }
            stack.Children.Add(BuildParagraph(string.Join(" ", paraLines), theme, compact));
        }

        return stack;
    }

    private static Control BuildEmptyPlaceholder(PaletteTheme theme) => new StackPanel
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = 6,
        Margin = new Thickness(16, 28),
        Children =
        {
            new TextBlock
            {
                Text = "\uE70B",
                FontFamily = GlyphFont,
                FontSize = 24,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new TextBlock
            {
                Text = L.T("Empty note — switch to Edit mode to start writing", "空白便签 — 切换到编辑模式即可开始记录"),
                FontSize = 12.5,
                Foreground = theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
        },
    };

    private static Control BuildHeading(string text, int level, PaletteTheme theme, bool compact)
    {
        var fontSize = level switch
        {
            1 => compact ? 17.0 : 19.5,
            2 => compact ? 15.0 : 16.5,
            3 => compact ? 13.8 : 14.5,
            _ => 13.5,
        };

        var tb = CreateInlineTextBlock(
            text,
            theme,
            fontSize: fontSize,
            baseWeight: level <= 2 ? FontWeight.Bold : FontWeight.SemiBold,
            baseForeground: theme.TextPrimary,
            lineHeight: fontSize * 1.35);

        if (level == 1)
        {
            return new StackPanel
            {
                Spacing = 5,
                Margin = new Thickness(0, compact ? 1 : 2, 0, compact ? 2 : 4),
                Children =
                {
                    tb,
                    new Rectangle { Height = 1, Fill = theme.Separator },
                },
            };
        }

        tb.Margin = new Thickness(0, level == 2 ? (compact ? 4 : 6) : 2, 0, 1);
        return tb;
    }

    private static Control BuildCheckboxRow(
        string body,
        bool isChecked,
        int indent,
        int lineIndex,
        PaletteTheme theme,
        Action<int>? onToggle,
        bool compact)
    {
        var row = new Grid
        {
            ColumnSpacing = 8,
            Margin = new Thickness(indent * 16, 1, 0, 1),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var check = new CheckBox
        {
            IsChecked = isChecked,
            IsEnabled = onToggle is not null,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
            Cursor = onToggle is not null ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
        };

        if (onToggle is not null)
        {
            check.Click += (_, _) => onToggle(lineIndex);
        }

        var label = CreateInlineTextBlock(
            body,
            theme,
            fontSize: compact ? 12.8 : 13.5,
            baseWeight: FontWeight.Normal,
            baseForeground: isChecked ? theme.TextTertiary : theme.TextPrimary,
            lineHeight: compact ? 18.5 : 20,
            strikeThrough: isChecked);
        label.VerticalAlignment = VerticalAlignment.Center;

        if (onToggle is not null)
        {
            label.Cursor = new Cursor(StandardCursorType.Hand);
            label.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(label).Properties.IsLeftButtonPressed)
                {
                    e.Handled = true;
                    onToggle(lineIndex);
                }
            };
        }

        Grid.SetColumn(label, 1);
        row.Children.Add(check);
        row.Children.Add(label);
        return row;
    }

    private static Control BuildBulletRow(string body, int indent, PaletteTheme theme, bool compact)
    {
        var row = new Grid
        {
            ColumnSpacing = 8,
            Margin = new Thickness(indent * 16 + 2, 0, 0, 0),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var (accentTop, _) = PaletteTheme.TileFill(IconTint.Blue);
        var bullet = new Ellipse
        {
            Width = 5,
            Height = 5,
            Fill = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)200 : (byte)185, accentTop.R, accentTop.G, accentTop.B)),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(2, compact ? 7 : 8, 0, 0),
        };

        var label = CreateInlineTextBlock(
            body,
            theme,
            fontSize: compact ? 12.8 : 13.5,
            baseWeight: FontWeight.Normal,
            baseForeground: theme.TextPrimary,
            lineHeight: compact ? 18.5 : 20);
        Grid.SetColumn(label, 1);

        row.Children.Add(bullet);
        row.Children.Add(label);
        return row;
    }

    private static Control BuildOrderedRow(string marker, string body, int indent, PaletteTheme theme, bool compact)
    {
        var row = new Grid
        {
            ColumnSpacing = 7,
            Margin = new Thickness(indent * 16, 0, 0, 0),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var numBlock = new TextBlock
        {
            Text = marker,
            MinWidth = 18,
            FontSize = compact ? 12.5 : 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
        };

        var label = CreateInlineTextBlock(
            body,
            theme,
            fontSize: compact ? 12.8 : 13.5,
            baseWeight: FontWeight.Normal,
            baseForeground: theme.TextPrimary,
            lineHeight: compact ? 18.5 : 20);
        Grid.SetColumn(label, 1);

        row.Children.Add(numBlock);
        row.Children.Add(label);
        return row;
    }

    private static Control BuildBlockquote(string body, PaletteTheme theme, bool compact)
    {
        var (accentTop, _) = PaletteTheme.TileFill(IconTint.Blue);
        var accentColor = Color.FromArgb(theme.IsDark ? (byte)210 : (byte)190, accentTop.R, accentTop.G, accentTop.B);

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(accentColor),
        });

        var textBlock = CreateInlineTextBlock(
            body,
            theme,
            fontSize: compact ? 12.4 : 13,
            baseWeight: FontWeight.Normal,
            baseForeground: theme.TextSecondary,
            lineHeight: compact ? 18 : 19.5,
            italic: true);
        Grid.SetColumn(textBlock, 1);
        grid.Children.Add(textBlock);

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(theme.IsDark
                ? Color.FromArgb(24, accentTop.R, accentTop.G, accentTop.B)
                : Color.FromArgb(20, accentTop.R, accentTop.G, accentTop.B)),
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
            Child = grid,
        };
    }

    private static Control BuildCodeBlock(string code, string language, PaletteTheme theme, bool compact)
    {
        var body = new StackPanel { Spacing = 4 };
        if (!string.IsNullOrWhiteSpace(language))
        {
            body.Children.Add(new TextBlock
            {
                Text = language.ToLowerInvariant(),
                FontFamily = MonoFont,
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextTertiary,
            });
        }

        body.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = new SelectableTextBlock
            {
                Text = code,
                FontFamily = MonoFont,
                FontSize = compact ? 11.5 : 12,
                LineHeight = compact ? 16.5 : 17.5,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.NoWrap,
            },
        });

        return new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = theme.IsDark
                ? new SolidColorBrush(Color.FromArgb(135, 10, 14, 22))
                : new SolidColorBrush(Color.FromArgb(175, 240, 245, 253)),
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8),
            Child = body,
        };
    }

    private static Control BuildParagraph(string text, PaletteTheme theme, bool compact) =>
        CreateInlineTextBlock(
            text,
            theme,
            fontSize: compact ? 12.8 : 13.5,
            baseWeight: FontWeight.Normal,
            baseForeground: theme.TextPrimary,
            lineHeight: compact ? 18.5 : 20.5);

    private static TextBlock CreateInlineTextBlock(
        string text,
        PaletteTheme theme,
        double fontSize,
        FontWeight baseWeight,
        IBrush baseForeground,
        double lineHeight,
        bool italic = false,
        bool strikeThrough = false)
    {
        var tb = new TextBlock
        {
            FontSize = fontSize,
            FontWeight = baseWeight,
            FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
            Foreground = baseForeground,
            LineHeight = lineHeight,
            TextWrapping = TextWrapping.Wrap,
        };

        if (strikeThrough)
        {
            tb.TextDecorations = TextDecorations.Strikethrough;
        }

        var inlines = tb.Inlines;
        if (inlines is null)
        {
            tb.Text = text;
            return tb;
        }

        var (accentTop, accentBottom) = PaletteTheme.TileFill(IconTint.Blue);
        var linkBrush = new SolidColorBrush(theme.IsDark ? accentTop : accentBottom);
        var codeBrush = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(255, 165, 214, 255)
            : Color.FromArgb(255, 18, 92, 206));

        var pos = 0;
        foreach (Match m in InlineTokenRegex().Matches(text))
        {
            if (m.Index > pos)
            {
                inlines.Add(new Run(text[pos..m.Index]));
            }

            if (m.Groups["code"].Success)
            {
                inlines.Add(new Run(" " + m.Groups["code"].Value + " ")
                {
                    FontFamily = MonoFont,
                    FontSize = Math.Max(11, fontSize - 1),
                    Foreground = codeBrush,
                });
            }
            else if (m.Groups["bold"].Success)
            {
                inlines.Add(new Run(m.Groups["bold"].Value)
                {
                    FontWeight = FontWeight.Bold,
                });
            }
            else if (m.Groups["italic"].Success)
            {
                inlines.Add(new Run(m.Groups["italic"].Value)
                {
                    FontStyle = FontStyle.Italic,
                });
            }
            else if (m.Groups["strike"].Success)
            {
                inlines.Add(new Run(m.Groups["strike"].Value)
                {
                    TextDecorations = TextDecorations.Strikethrough,
                    Foreground = theme.TextTertiary,
                });
            }
            else if (m.Groups["linkText"].Success)
            {
                inlines.Add(new Run(m.Groups["linkText"].Value)
                {
                    Foreground = linkBrush,
                    TextDecorations = TextDecorations.Underline,
                });
            }

            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
        {
            inlines.Add(new Run(text[pos..]));
        }

        return tb;
    }

    private static bool IsPlainParagraphContinuation(string rawLine)
    {
        var trimmed = rawLine.Trim();
        if (trimmed.Length == 0) return false;
        if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)) return false;
        if (trimmed.StartsWith('>')) return false;
        if (HorizontalRuleRegex().IsMatch(trimmed)) return false;
        if (HeadingRegex().IsMatch(rawLine)) return false;
        if (CheckboxRegex().IsMatch(rawLine)) return false;
        if (BulletRegex().IsMatch(rawLine)) return false;
        if (OrderedRegex().IsMatch(rawLine)) return false;
        return true;
    }

    private static int ComputeIndentDepth(string indent)
    {
        var spaces = 0;
        foreach (var ch in indent)
        {
            spaces += ch == '\t' ? 2 : 1;
        }
        return Math.Clamp(spaces / 2, 0, 4);
    }

    /// <summary>Splits raw Markdown preserving exact 0-based line indices matching <see cref="Winstinct.Core.Notes.NoteMarkdown.ToggleCheckboxAtLine"/>.</summary>
    private static List<string> SplitRawLines(string content)
    {
        var lines = new List<string>();
        var start = 0;
        while (start < content.Length)
        {
            var end = content.IndexOfAny(['\r', '\n'], start);
            if (end < 0)
            {
                lines.Add(content[start..]);
                break;
            }
            lines.Add(content[start..end]);
            start = end + 1;
            if (content[end] == '\r' && start < content.Length && content[start] == '\n') start++;
        }
        return lines;
    }

    [GeneratedRegex(@"^(?<hashes>#{1,6})\s+(?<text>.+?)\s*#*$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(?<indent>\s*)(?:[-*+]|\d+[.)])\s+\[(?<mark>[ xX])\](?:\s+(?<body>.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex CheckboxRegex();

    [GeneratedRegex(@"^(?<indent>\s*)[-*+]\s+(?<body>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^(?<indent>\s*)(?<num>\d+)(?<delim>[.)])\s+(?<body>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex OrderedRegex();

    [GeneratedRegex(@"^(?:[-*_]\s*){3,}$", RegexOptions.CultureInvariant)]
    private static partial Regex HorizontalRuleRegex();

    [GeneratedRegex(
        @"`(?<code>[^`]+)`|\*\*(?<bold>[^*]+)\*\*|__(?<bold>[^_]+)__|\*(?<italic>[^*]+)\*|~~(?<strike>[^~]+)~~|\[(?<linkText>[^\]]+)\]\((?<linkUrl>[^)]+)\)",
        RegexOptions.CultureInvariant)]
    private static partial Regex InlineTokenRegex();
}
