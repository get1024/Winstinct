using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Winstinct.Core.Search;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.UI;

namespace Winstinct.Features.Settings;

internal sealed class SettingsCommandControls(
    AppCore core,
    Func<PaletteTheme> getTheme,
    Action<Action<WinstinctSettings>, string?> mutateSettings,
    Action<string, bool> showToast)
{
    public IReadOnlyList<Control> BuildLauncherTable(
        IReadOnlyList<AppEntry> entries,
        string filterPlaceholder,
        string emptyLabel,
        bool showAppIcons)
    {
        var theme = getTheme();
        var sorted = entries.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        var filterBox = SubWindowChrome.CreateFormTextBox(watermark: filterPlaceholder, fontSize: 13);
        var filterFieldGrid = new Grid { ColumnSpacing = 8 };
        filterFieldGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterFieldGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterFieldGrid.Children.Add(new TextBlock
        {
            Text = "\uE721",
            FontFamily = SettingsUiKit.GlyphFont,
            FontSize = 12.5,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(filterBox, 1);
        filterFieldGrid.Children.Add(filterBox);
        var filterField = SubWindowChrome.CreateFormField(filterFieldGrid, padding: new Thickness(10, 0), minHeight: 34);

        var summaryText = new TextBlock
        {
            FontSize = 12,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var rowsHost = new StackPanel { Spacing = 0 };

        void RebuildRows()
        {
            rowsHost.Children.Clear();
            var raw = filterBox.Text?.Trim() ?? "";
            var folded = SearchNormalization.Fold(raw);
            var queryText = raw.Length > 0 ? new SearchText(raw, transliterated: true) : SearchText.Empty;
            var filtered = new List<AppEntry>(sorted.Count);
            var customSnap = core.Customization.TakeSnapshot();

            foreach (var entry in sorted)
            {
                if (raw.Length == 0)
                {
                    filtered.Add(entry);
                    continue;
                }
                var alias = customSnap.GetAlias(entry.PreferenceKey);
                if (SearchNormalization.Fold(entry.Name).Contains(folded, StringComparison.Ordinal)
                    || (entry.Subtitle is not null && SearchNormalization.Fold(entry.Subtitle).Contains(folded, StringComparison.Ordinal))
                    || (alias is not null && SearchNormalization.Fold(alias).Contains(folded, StringComparison.Ordinal))
                    || LauncherMatch.Match(queryText, entry.Profile.Title) is not null)
                {
                    filtered.Add(entry);
                }
            }

            var customizedCount = sorted.Count(e =>
                customSnap.IsHidden(e.PreferenceKey)
                || !string.IsNullOrWhiteSpace(customSnap.GetAlias(e.PreferenceKey))
                || !string.IsNullOrWhiteSpace(customSnap.GetHotkey(e.PreferenceKey)));

            summaryText.Text = L.T(
                $"{filtered.Count} of {sorted.Count} shown · {customizedCount} customized",
                $"显示 {filtered.Count} / {sorted.Count} 项 · {customizedCount} 项已自定义");

            if (filtered.Count == 0)
            {
                rowsHost.Children.Add(new TextBlock
                {
                    Text = emptyLabel,
                    FontSize = 13,
                    Foreground = theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 22),
                });
                return;
            }

            // Cap visible rows when unfiltered for instant responsiveness; typing narrows immediately.
            const int maxRendered = 120;
            var limit = Math.Min(filtered.Count, maxRendered);
            for (var i = 0; i < limit; i++)
            {
                if (i > 0)
                {
                    rowsHost.Children.Add(new Rectangle
                    {
                        Height = 1,
                        Fill = theme.Separator,
                        Margin = new Thickness(12, 0),
                    });
                }
                rowsHost.Children.Add(BuildEntryTableRow(filtered[i], showAppIcons, theme));
            }
            if (filtered.Count > maxRendered)
            {
                rowsHost.Children.Add(new TextBlock
                {
                    Text = L.T(
                        $"Showing first {maxRendered} of {filtered.Count} items — type in the filter box above to narrow.",
                        $"已显示前 {maxRendered} / {filtered.Count} 项，请在上方输入关键字快速筛选。"),
                    FontSize = 12,
                    Foreground = theme.TextTertiary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(12, 10),
                });
            }
        }

        filterBox.TextChanged += (_, _) => RebuildRows();

        var toolbar = new Grid { ColumnSpacing = 12 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.Children.Add(filterField);
        Grid.SetColumn(summaryText, 1);
        toolbar.Children.Add(summaryText);

        // Column header strip
        var headerStrip = BuildEntryTableHeaderStrip(L.T("Item", "项目"), theme);

        var tableStack = new StackPanel { Spacing = 0 };
        tableStack.Children.Add(headerStrip);
        tableStack.Children.Add(new Rectangle { Height = 1, Fill = theme.Separator });
        tableStack.Children.Add(rowsHost);

        RebuildRows();

        return
        [
            toolbar,
            SettingsUiKit.CreateGlassCard(tableStack, cornerRadius: 12),
        ];
    }

    private Grid BuildEntryTableRow(AppEntry entry, bool showAppIcons, PaletteTheme theme)
    {
        var key = entry.PreferenceKey;
        var row = new Grid
        {
            Margin = new Thickness(12, 8, 12, 8),
            ColumnSpacing = 10,
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

        // Column 0: Icon + Name + Subtitle
        var info = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (showAppIcons && entry.App is { } app)
        {
            var img = new Image
            {
                Width = 22,
                Height = 22,
                Stretch = Stretch.Uniform,
                UseLayoutRounding = true,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            var cached = core.Icons.Cached(app.ShellPath, 32);
            if (cached is not null)
            {
                img.Source = cached;
            }
            else
            {
                _ = LoadIconAsync(img, app.ShellPath);
            }
            info.Children.Add(img);
        }
        else
        {
            info.Children.Add(SettingsUiKit.CreateIconBadge(entry.Glyph ?? "\uE756", entry.Tint, size: 22));
        }

        var textCol = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 250,
        });
        if (!string.IsNullOrWhiteSpace(entry.Subtitle))
        {
            textCol.Children.Add(new TextBlock
            {
                Text = entry.Subtitle,
                FontSize = 11,
                Foreground = theme.TextTertiary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 250,
            });
        }
        info.Children.Add(textCol);
        row.Children.Add(info);

        // Column 1: Inline Alias TextBox
        var aliasBox = SettingsUiKit.CreateTextInput(
            text: core.Customization.GetAlias(key) ?? "",
            placeholder: L.T("Alias", "别名"),
            fontSize: 12,
            minHeight: 30);
        aliasBox.Height = 30;
        aliasBox.CornerRadius = new CornerRadius(8);
        aliasBox.Padding = new Thickness(8, 4);
        void CommitAlias()
        {
            var next = aliasBox.Text?.Trim();
            if (string.Equals(core.Customization.GetAlias(key) ?? "", next ?? "", StringComparison.Ordinal)) return;
            core.Customization.SetAlias(key, next);
            core.Index.InvalidateCustomization();
            showToast(string.IsNullOrEmpty(next)
                ? L.T($"Alias removed for {entry.Name}", $"已移除 {entry.Name} 的别名")
                : L.T($"Alias “{next}” saved", $"别名“{next}”已保存"), false);
        }
        aliasBox.LostFocus += (_, _) => CommitAlias();
        aliasBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitAlias();
                e.Handled = true;
            }
        };
        Grid.SetColumn(aliasBox, 1);
        row.Children.Add(aliasBox);

        // Column 2: Inline Hotkey ShortcutRecorder
        var recorder = BuildItemShortcutRecorder(key, entry.Name, theme, width: null);
        Grid.SetColumn(recorder, 2);
        row.Children.Add(recorder);

        // Column 3: Visible ToggleSwitch
        var visibleToggle = SettingsUiKit.CreateToggleSwitch(!core.Customization.IsHidden(key), isOn =>
        {
            core.Customization.SetHidden(key, !isOn);
            core.Index.InvalidateCustomization();
        });
        visibleToggle.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(visibleToggle, 3);
        row.Children.Add(visibleToggle);

        return row;
    }

    private async Task LoadIconAsync(Image target, string shellPath)
    {
        var bmp = await core.Icons.GetAsync(shellPath, 32, transient: false);
        if (bmp is not null)
        {
            Dispatcher.UIThread.Post(() => target.Source = bmp);
        }
    }

    private static TextBlock ColumnHeaderLabel(string text, PaletteTheme theme, HorizontalAlignment align = HorizontalAlignment.Left) => new()
    {
        Text = text,
        FontSize = 11.5,
        FontWeight = FontWeight.SemiBold,
        Foreground = theme.TextSecondary,
        HorizontalAlignment = align,
    };

    private static Grid BuildEntryTableHeaderStrip(string firstColumnTitle, PaletteTheme theme)
    {
        var headerStrip = new Grid
        {
            Margin = new Thickness(12, 8, 12, 8),
            ColumnSpacing = 10,
        };
        headerStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        headerStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
        headerStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

        headerStrip.Children.Add(ColumnHeaderLabel(firstColumnTitle, theme));
        headerStrip.Children.Add(WithColumn(ColumnHeaderLabel(L.T("Alias", "别名"), theme), 1));
        headerStrip.Children.Add(WithColumn(ColumnHeaderLabel(L.T("Hotkey", "快捷键"), theme), 2));
        headerStrip.Children.Add(WithColumn(ColumnHeaderLabel(L.T("Show", "显示"), theme, HorizontalAlignment.Right), 3));
        return headerStrip;
    }

    public Control BuildFeatureCommandsSection(
        string title,
        string? subtitle,
        IReadOnlyList<AppEntry> entries,
        PaletteTheme theme)
    {
        var rows = new List<Control>(entries.Count + 1)
        {
            BuildEntryTableHeaderStrip(L.T("Command", "命令"), theme),
        };
        foreach (var entry in entries)
        {
            rows.Add(BuildEntryTableRow(entry, showAppIcons: false, theme));
        }

        return SettingsUiKit.Section(title, subtitle, rows, theme);
    }

    public ShortcutRecorder BuildMainHotkeyRecorder(PaletteTheme theme, Func<string, string> toastForChord)
    {
        var recorder = new ShortcutRecorder(theme, core.Settings.Hotkey, allowClear: false)
        {
            ConflictChecker = chord => CheckGlobalConflict(chord, excludingMain: true),
        };
        recorder.ShortcutChanged += chord =>
        {
            if (string.IsNullOrWhiteSpace(chord)) return;
            mutateSettings(next => next.Hotkey = chord, toastForChord(chord));
        };
        return recorder;
    }

    /// <summary>Builds an inline ShortcutRecorder bound to an arbitrary customization/hotkey key (e.g. customcmd:*, quicklink:*, snippet:*).</summary>
    public ShortcutRecorder BuildItemShortcutRecorder(
        string targetKey,
        string displayName,
        PaletteTheme theme,
        double? width = 136,
        string? initialChord = null,
        string? clearedToast = null,
        Action? afterChange = null)
    {
        var currentChord = initialChord
            ?? core.Customization.GetHotkey(targetKey)
            ?? (core.Settings.CommandHotkeys.TryGetValue(targetKey, out var fromSettings) ? fromSettings : null);
        var recorder = new ShortcutRecorder(theme, currentChord, allowClear: true)
        {
            ConflictChecker = chord => CheckGlobalConflict(chord, excludingEntryId: targetKey),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (width is { } fixedWidth) recorder.Width = fixedWidth;
        recorder.ShortcutChanged += chord =>
        {
            core.Customization.SetHotkey(targetKey, chord);
            mutateSettings(next =>
            {
                if (string.IsNullOrWhiteSpace(chord)) next.CommandHotkeys.Remove(targetKey);
                else next.CommandHotkeys[targetKey] = chord;
            }, chord is null
                ? clearedToast ?? L.T($"Shortcut cleared for {displayName}", $"已清除 {displayName} 的快捷键")
                : L.T($"Bound {displayName} → {chord}", $"已绑定 {displayName} → {chord}"));
            afterChange?.Invoke();
        };
        return recorder;
    }

    private string? CheckGlobalConflict(string chord, bool excludingMain = false, string? excludingEntryId = null)
    {
        if (!excludingMain && string.Equals(LauncherCustomizationStore.NormalizeChord(chord), LauncherCustomizationStore.NormalizeChord(core.Settings.Hotkey), StringComparison.OrdinalIgnoreCase))
        {
            return L.T("Used by Winstinct Hotkey", "与主唤起快捷键冲突");
        }
        var existingId = core.Customization.FindHotkeyConflict(chord, excludingEntryId);
        if (existingId is not null)
        {
            var name = core.Index.Find(existingId)?.Name ?? existingId;
            return L.T($"Used by {name}", $"与 {name} 冲突");
        }
        return null;
    }

    private static T WithColumn<T>(T control, int column) where T : Control
    {
        Grid.SetColumn(control, column);
        return control;
    }
}
