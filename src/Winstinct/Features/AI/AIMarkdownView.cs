using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.AI;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;

namespace Winstinct.Features.AI;

/// <summary>
/// Markdown renderer tailored for Winstinct AI responses: headings, styled paragraphs,
/// fenced code blocks with one-click Copy buttons, bullet/ordered lists, blockquotes, inline styles,
/// and source citation pills.
/// </summary>
internal static partial class AIMarkdownView
{
    public static Control Build(
        string? markdown,
        PaletteTheme theme,
        IReadOnlyList<AICitation>? citations = null,
        bool compact = false,
        Action<string>? onNotice = null)
    {
        var text = markdown ?? string.Empty;
        var citationIndices = BuildCitationIndices(citations);
        var stack = new StackPanel { Spacing = compact ? 6 : 8 };

        if (!string.IsNullOrWhiteSpace(text))
        {
            var lines = SplitLines(text);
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

                // 1. Fenced code block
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
                    if (i < lines.Count) i++;
                    stack.Children.Add(BuildCodeBlock(string.Join("\n", codeLines), language, theme, compact, onNotice));
                    continue;
                }

                // 2. Horizontal rule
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

                // 3. Heading
                var headingMatch = HeadingRegex().Match(rawLine);
                if (headingMatch.Success)
                {
                    var level = headingMatch.Groups["hashes"].Value.Length;
                    var headingText = headingMatch.Groups["text"].Value.Trim();
                    stack.Children.Add(BuildHeading(headingText, level, theme, citationIndices, compact));
                    i++;
                    continue;
                }

                // 4. Blockquote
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
                    stack.Children.Add(BuildBlockquote(string.Join("\n", quoteLines), theme, citationIndices, compact));
                    continue;
                }

                // 5. Unordered list item
                var bulletMatch = BulletRegex().Match(rawLine);
                if (bulletMatch.Success)
                {
                    var indent = ComputeIndentDepth(bulletMatch.Groups["indent"].Value);
                    stack.Children.Add(BuildBulletRow(bulletMatch.Groups["body"].Value, indent, theme, citationIndices, compact));
                    i++;
                    continue;
                }

                // 6. Ordered list item
                var orderedMatch = OrderedRegex().Match(rawLine);
                if (orderedMatch.Success)
                {
                    var indent = ComputeIndentDepth(orderedMatch.Groups["indent"].Value);
                    var marker = orderedMatch.Groups["num"].Value + orderedMatch.Groups["delim"].Value;
                    stack.Children.Add(BuildOrderedRow(marker, orderedMatch.Groups["body"].Value, indent, theme, citationIndices, compact));
                    i++;
                    continue;
                }

                // 7. Paragraph
                var paraLines = new List<string> { trimmed };
                i++;
                while (i < lines.Count && IsPlainParagraphContinuation(lines[i]))
                {
                    paraLines.Add(lines[i].Trim());
                    i++;
                }

                stack.Children.Add(CreateInlineSelectableText(
                    string.Join(" ", paraLines),
                    theme,
                    citationIndices,
                    fontSize: compact ? 13.0 : 13.5,
                    baseWeight: FontWeight.Normal,
                    baseForeground: theme.TextPrimary,
                    lineHeight: compact ? 19.5 : 21.0));
            }
        }

        if (citations is { Count: > 0 })
        {
            stack.Children.Add(BuildCitationsStrip(citations, theme, onNotice));
        }

        return stack;
    }

    /// <summary>Builds a collapsible "Thinking…" reasoning section.</summary>
    public static Border BuildThinkingSection(
        string thinkingText,
        PaletteTheme theme,
        bool initiallyExpanded,
        bool isStreaming,
        Action<bool>? onToggled = null)
    {
        var expanded = initiallyExpanded;
        var (purpleTop, purpleBottom) = PaletteTheme.TileFill(IconTint.Purple);
        var accentBrush = new SolidColorBrush(theme.IsDark ? purpleTop : purpleBottom);

        var chevron = new TextBlock
        {
            Text = expanded ? "\uE70D" : "\uE76C",
            FontFamily = PaletteTheme.GlyphFont,
            FontSize = 10,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var headerLabel = new TextBlock
        {
            Text = isStreaming
                ? L.T("Thinking…", "正在思考…")
                : L.T($"Thought process · {thinkingText.Length} chars", $"思考过程 · {thinkingText.Length} 字符"),
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = accentBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var headerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = "\uE99A",
                    FontFamily = PaletteTheme.GlyphFont,
                    FontSize = 11,
                    Foreground = accentBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                headerLabel,
                chevron,
            },
        };

        var headerButton = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(9, 6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = headerRow,
        };

        var bodyDivider = new Rectangle
        {
            Height = 1,
            Fill = theme.Separator,
            IsVisible = expanded,
        };

        var bodyText = new SelectableTextBlock
        {
            Text = thinkingText.Trim(),
            FontSize = 12,
            LineHeight = 17.5,
            Foreground = theme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(10, 7, 10, 9),
            IsVisible = expanded,
        };

        headerButton.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(headerButton).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            expanded = !expanded;
            chevron.Text = expanded ? "\uE70D" : "\uE76C";
            bodyDivider.IsVisible = expanded;
            bodyText.IsVisible = expanded;
            onToggled?.Invoke(expanded);
        };

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)32 : (byte)22, purpleTop.R, purpleTop.G, purpleTop.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)85 : (byte)64, purpleTop.R, purpleTop.G, purpleTop.B)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children = { headerButton, bodyDivider, bodyText },
            },
        };
    }

    /// <summary>Builds the shared AI error banner with a shortcut button to AI &amp; MCP settings.</summary>
    public static Border BuildErrorBanner(
        string error,
        PaletteTheme theme,
        Action onOpenSettings,
        bool buttonFocusable = true,
        double verticalPadding = 9,
        double? lineHeight = null)
    {
        var openSettingsBtn = new Button
        {
            Content = L.T("Open Settings -> AI & MCP", "打开设置 -> AI 与 MCP"),
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Focusable = buttonFocusable,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        openSettingsBtn.Click += (_, _) => onOpenSettings();

        var messageBlock = new SelectableTextBlock
        {
            Text = error,
            FontSize = 12.5,
            Foreground = theme.Destructive,
            TextWrapping = TextWrapping.Wrap,
        };
        if (lineHeight.HasValue)
        {
            messageBlock.LineHeight = lineHeight.Value;
        }

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(theme.IsDark ? Color.FromArgb(44, 255, 69, 58) : Color.FromArgb(26, 255, 69, 58)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(135, 255, 69, 58)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, verticalPadding),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { messageBlock, openSettingsBtn },
            },
        };
    }

    private static Control BuildCitationsStrip(
        IReadOnlyList<AICitation> citations,
        PaletteTheme theme,
        Action<string>? onNotice)
    {
        var (blueTop, blueBottom) = PaletteTheme.TileFill(IconTint.Blue);
        var pillBg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)38 : (byte)24, blueTop.R, blueTop.G, blueTop.B));
        var pillHover = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)70 : (byte)46, blueTop.R, blueTop.G, blueTop.B));
        var pillStroke = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)102 : (byte)80, blueTop.R, blueTop.G, blueTop.B));
        var pillFg = new SolidColorBrush(theme.IsDark ? blueTop : blueBottom);

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var cit in citations)
        {
            var captured = cit;
            var labelText = captured.Title.Length > 34 ? captured.Title[..33].TrimEnd() + "…" : captured.Title;

            var chip = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = pillBg,
                BorderBrush = pillStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 3),
                Margin = new Thickness(0, 0, 6, 4),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"[{captured.Index}]",
                            FontSize = 10.5,
                            FontWeight = FontWeight.Bold,
                            Foreground = pillFg,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new TextBlock
                        {
                            Text = labelText,
                            FontSize = 11,
                            Foreground = theme.TextPrimary,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    },
                },
            };

            ToolTip.SetTip(chip, string.IsNullOrWhiteSpace(captured.Snippet)
                ? captured.Url
                : $"{captured.Title}\n{captured.Url}\n{captured.Snippet}");

            chip.PointerEntered += (_, _) => chip.Background = pillHover;
            chip.PointerExited += (_, _) => chip.Background = pillBg;
            chip.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(chip).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                OpenCitationUrl(captured.Url, onNotice);
            };

            wrap.Children.Add(chip);
        }

        return new StackPanel
        {
            Spacing = 5,
            Margin = new Thickness(0, 4, 0, 0),
            Children =
            {
                new TextBlock
                {
                    Text = L.T("Sources", "引用来源"),
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = theme.TextTertiary,
                },
                wrap,
            },
        };
    }

    private static void OpenCitationUrl(string url, Action<string>? onNotice)
    {
        if (!AIEndpointPolicy.ValidateEndpoint(url, out var err))
        {
            onNotice?.Invoke(err ?? L.T("Invalid citation URL.", "引用链接无效。"));
            return;
        }
        try
        {
            AppLauncher.Open(url);
        }
        catch (Exception ex)
        {
            onNotice?.Invoke(ex.Message);
        }
    }

    private static Control BuildHeading(
        string text,
        int level,
        PaletteTheme theme,
        HashSet<int> citationIndices,
        bool compact)
    {
        var fontSize = level switch
        {
            1 => compact ? 16.5 : 18.0,
            2 => compact ? 14.8 : 15.8,
            3 => compact ? 13.8 : 14.3,
            _ => 13.5,
        };

        var tb = CreateInlineSelectableText(
            text,
            theme,
            citationIndices,
            fontSize: fontSize,
            baseWeight: level <= 2 ? FontWeight.Bold : FontWeight.SemiBold,
            baseForeground: theme.TextPrimary,
            lineHeight: fontSize * 1.35);

        tb.Margin = new Thickness(0, level == 1 ? 2 : 4, 0, 1);
        return tb;
    }

    private static Control BuildBulletRow(
        string body,
        int indent,
        PaletteTheme theme,
        HashSet<int> citationIndices,
        bool compact)
    {
        var (accentTop, _) = PaletteTheme.TileFill(IconTint.Purple);
        var bullet = new Ellipse
        {
            Width = 5,
            Height = 5,
            Fill = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)200 : (byte)180, accentTop.R, accentTop.G, accentTop.B)),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(2, compact ? 7 : 8, 0, 0),
        };
        return BuildListItemRow(bullet, body, indent, columnSpacing: 8, leftOffset: 2, theme, citationIndices, compact);
    }

    private static Control BuildOrderedRow(
        string marker,
        string body,
        int indent,
        PaletteTheme theme,
        HashSet<int> citationIndices,
        bool compact)
    {
        var num = new TextBlock
        {
            Text = marker,
            MinWidth = 18,
            FontSize = compact ? 12.5 : 13.0,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
        };
        return BuildListItemRow(num, body, indent, columnSpacing: 7, leftOffset: 0, theme, citationIndices, compact);
    }

    private static Control BuildListItemRow(
        Control marker,
        string body,
        int indent,
        double columnSpacing,
        double leftOffset,
        PaletteTheme theme,
        HashSet<int> citationIndices,
        bool compact)
    {
        var row = new Grid
        {
            ColumnSpacing = columnSpacing,
            Margin = new Thickness(indent * 16 + leftOffset, 0, 0, 0),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var label = CreateInlineSelectableText(
            body,
            theme,
            citationIndices,
            fontSize: compact ? 13.0 : 13.5,
            baseWeight: FontWeight.Normal,
            baseForeground: theme.TextPrimary,
            lineHeight: compact ? 19.0 : 20.5);
        Grid.SetColumn(label, 1);

        row.Children.Add(marker);
        row.Children.Add(label);
        return row;
    }

    private static Control BuildBlockquote(
        string body,
        PaletteTheme theme,
        HashSet<int> citationIndices,
        bool compact)
    {
        var (accentTop, _) = PaletteTheme.TileFill(IconTint.Purple);
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)205 : (byte)185, accentTop.R, accentTop.G, accentTop.B)),
        });

        var text = CreateInlineSelectableText(
            body,
            theme,
            citationIndices,
            fontSize: compact ? 12.4 : 13.0,
            baseWeight: FontWeight.Normal,
            baseForeground: theme.TextSecondary,
            lineHeight: compact ? 18.0 : 19.5,
            italic: true);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)22 : (byte)16, accentTop.R, accentTop.G, accentTop.B)),
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7),
            Child = grid,
        };
    }

    private static Control BuildCodeBlock(
        string code,
        string language,
        PaletteTheme theme,
        bool compact,
        Action<string>? onNotice)
    {
        var header = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 5) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(language) ? "code" : language.ToLowerInvariant(),
            FontFamily = PaletteTheme.MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextTertiary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var copyLabel = new TextBlock
        {
            Text = L.Copy,
            FontSize = 10.5,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copyBtn = new Button
        {
            Padding = new Thickness(7, 2),
            CornerRadius = new CornerRadius(6),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Focusable = false,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE8C8",
                        FontFamily = PaletteTheme.GlyphFont,
                        FontSize = 10,
                        Foreground = theme.TextSecondary,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    copyLabel,
                },
            },
        };
        AttachCopyFeedback(copyBtn, copyLabel, () =>
        {
            try
            {
                FileEffects.CopyText(code);
                onNotice?.Invoke(L.T("Copied code block", "已复制代码块"));
                return true;
            }
            catch (Exception ex)
            {
                onNotice?.Invoke(ex.Message);
                return false;
            }
        });
        Grid.SetColumn(copyBtn, 1);
        header.Children.Add(copyBtn);

        var codeScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = new SelectableTextBlock
            {
                Text = code,
                FontFamily = PaletteTheme.MonoFont,
                FontSize = compact ? 11.5 : 12.0,
                LineHeight = compact ? 16.5 : 17.8,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.NoWrap,
            },
        };

        return new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = theme.IsDark
                ? new SolidColorBrush(Color.FromArgb(148, 10, 14, 22))
                : new SolidColorBrush(Color.FromArgb(185, 240, 245, 253)),
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8),
            Child = new StackPanel
            {
                Children = { header, codeScroller },
            },
        };
    }

    private static SelectableTextBlock CreateInlineSelectableText(
        string text,
        PaletteTheme theme,
        HashSet<int> citationIndices,
        double fontSize,
        FontWeight baseWeight,
        IBrush baseForeground,
        double lineHeight,
        bool italic = false)
    {
        var tb = new SelectableTextBlock
        {
            FontSize = fontSize,
            FontWeight = baseWeight,
            FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
            Foreground = baseForeground,
            LineHeight = lineHeight,
            TextWrapping = TextWrapping.Wrap,
        };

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
        var citBg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)55 : (byte)36, accentTop.R, accentTop.G, accentTop.B));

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
                    FontFamily = PaletteTheme.MonoFont,
                    FontSize = Math.Max(11, fontSize - 1),
                    Foreground = codeBrush,
                });
            }
            else if (m.Groups["bold"].Success)
            {
                inlines.Add(new Run(m.Groups["bold"].Value) { FontWeight = FontWeight.Bold });
            }
            else if (m.Groups["italic"].Success)
            {
                inlines.Add(new Run(m.Groups["italic"].Value) { FontStyle = FontStyle.Italic });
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
            else if (m.Groups["cit"].Success && int.TryParse(m.Groups["cit"].Value, out var citNum))
            {
                var hasMatch = citationIndices.Contains(citNum);
                inlines.Add(new Run($" [{citNum}] ")
                {
                    FontSize = Math.Max(10.5, fontSize - 2),
                    FontWeight = FontWeight.SemiBold,
                    Foreground = linkBrush,
                    Background = hasMatch ? citBg : Brushes.Transparent,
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

    /// <summary>
    /// Wires a copy button so clicking displays temporary "Copied" feedback and resets back to
    /// <see cref="L.Copy"/> after ~1.8s via a one-shot timer stopped on re-click or visual-tree detach.
    /// </summary>
    internal static void AttachCopyFeedback(Button button, TextBlock label, Func<bool> tryCopy)
    {
        DispatcherTimer? resetTimer = null;

        void StopTimer()
        {
            if (resetTimer is null) return;
            resetTimer.Stop();
            resetTimer = null;
        }

        button.DetachedFromVisualTree += (_, _) => StopTimer();
        button.Click += (_, _) =>
        {
            if (!tryCopy()) return;
            label.Text = L.T("Copied", "已复制");
            StopTimer();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (ReferenceEquals(resetTimer, timer))
                {
                    resetTimer = null;
                    label.Text = L.Copy;
                }
            };
            resetTimer = timer;
            timer.Start();
        };
    }

    private static HashSet<int> BuildCitationIndices(IReadOnlyList<AICitation>? citations)
    {
        var set = new HashSet<int>();
        if (citations is null) return set;
        foreach (var c in citations)
        {
            set.Add(c.Index);
        }
        return set;
    }

    private static bool IsPlainParagraphContinuation(string rawLine)
    {
        var trimmed = rawLine.Trim();
        if (trimmed.Length == 0) return false;
        if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)) return false;
        if (trimmed.StartsWith('>')) return false;
        if (HorizontalRuleRegex().IsMatch(trimmed)) return false;
        if (HeadingRegex().IsMatch(rawLine)) return false;
        if (BulletRegex().IsMatch(rawLine)) return false;
        if (OrderedRegex().IsMatch(rawLine)) return false;
        return true;
    }

    private static int ComputeIndentDepth(string indent)
    {
        var spaces = 0;
        foreach (var ch in indent) spaces += ch == '\t' ? 2 : 1;
        return Math.Clamp(spaces / 2, 0, 4);
    }

    private static List<string> SplitLines(string content)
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

    [GeneratedRegex(@"^(?<indent>\s*)[-*+]\s+(?<body>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^(?<indent>\s*)(?<num>\d+)(?<delim>[.)])\s+(?<body>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex OrderedRegex();

    [GeneratedRegex(@"^(?:[-*_]\s*){3,}$", RegexOptions.CultureInvariant)]
    private static partial Regex HorizontalRuleRegex();

    [GeneratedRegex(
        @"`(?<code>[^`]+)`|\*\*(?<bold>[^*]+)\*\*|__(?<bold>[^_]+)__|\*(?<italic>[^*]+)\*|~~(?<strike>[^~]+)~~|\[(?<linkText>[^\]]+)\]\((?<linkUrl>[^)]+)\)|\[(?<cit>\d{1,2})\](?!\()",
        RegexOptions.CultureInvariant)]
    private static partial Regex InlineTokenRegex();
}
