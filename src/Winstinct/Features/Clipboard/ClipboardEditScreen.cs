using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Clipboard;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Clipboard;

/// <summary>
/// Clean in-palette text editor for modifying a text, link, or color clipboard entry
/// and saving changes back to <see cref="ClipboardStore.UpdateText"/>.
/// </summary>
public sealed class ClipboardEditScreen : IPaletteScreen
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Segoe UI");

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly ClipboardEntry _entry;
    private readonly Action? _onSaved;

    private readonly Grid _body;
    private readonly TextBlock _titleLabel;
    private readonly TextBlock _metricsLabel;
    private readonly Border _editorFrame;
    private readonly TextBox _editor;
    private readonly Button _cancelButton;
    private readonly Button _saveButton;
    private readonly TextBlock _cancelText;
    private readonly TextBlock _saveText;
    private readonly TextBlock _hintLabel;

    public ClipboardEditScreen(AppCore core, IPaletteHost host, ClipboardEntry entry, Action? onSaved = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(entry);

        _core = core;
        _host = host;
        _entry = entry;
        _onSaved = onSaved;

        _titleLabel = new TextBlock
        {
            Text = L.T("Edit Clipboard Text", "编辑剪贴板文本"),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _metricsLabel = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _cancelText = new TextBlock
        {
            Text = L.Cancel,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _cancelButton = new Button
        {
            Height = 28,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
            Classes = { "palette-bar" },
            Content = _cancelText,
        };
        _cancelButton.Click += (_, _) => _host.PopScreen();

        _saveText = new TextBlock
        {
            Text = L.Save,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _saveButton = new Button
        {
            Height = 28,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
            Classes = { "palette-bar" },
            Content = _saveText,
        };
        _saveButton.Click += (_, _) => SaveAndPop();

        var topBar = new Grid { ColumnSpacing = 12 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headingStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _titleLabel, _metricsLabel },
        };
        topBar.Children.Add(headingStack);

        var buttonStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _cancelButton, _saveButton },
        };
        Grid.SetColumn(buttonStack, 1);
        topBar.Children.Add(buttonStack);

        _editor = new TextBox
        {
            Text = entry.Text ?? string.Empty,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = MonoFont,
            FontSize = 13,
            Background = PaletteTheme.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 10),
            VerticalContentAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _editor.TextChanged += (_, _) => UpdateMetrics();

        _editorFrame = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = _editor,
        };

        _hintLabel = new TextBlock
        {
            Text = L.T(
                "Ctrl+S or Ctrl+Enter to save · Esc to cancel",
                "Ctrl+S 或 Ctrl+Enter 保存 · Esc 取消"),
            FontSize = 12,
        };

        _body = new Grid
        {
            Margin = new Thickness(16, 4, 16, 8),
            RowSpacing = 10,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        _body.Children.Add(topBar);
        Grid.SetRow(_editorFrame, 1);
        _body.Children.Add(_editorFrame);
        Grid.SetRow(_hintLabel, 2);
        _body.Children.Add(_hintLabel);

        UpdateMetrics();
        ApplyTheme(host.CurrentTheme);
    }

    public string Placeholder => string.Empty;
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public Control? CustomBody => _body;
    public string? CustomPrimaryTitle => L.Save;
    public IReadOnlyList<Row> Rows => [];
    public event Action? RowsChanged;

    public void Update(string query)
    {
        ApplyTheme(_host.CurrentTheme);
        Dispatcher.UIThread.Post(() =>
        {
            _editor.Focus();
            _editor.CaretIndex = _editor.Text?.Length ?? 0;
        }, DispatcherPriority.Input);
    }

    public string PrimaryTitle(Row row) => L.Save;
    public void Activate(Row row) => SaveAndPop();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions() ?? [];
    public void ActivateCustomPrimary() => SaveAndPop();

    public IReadOnlyList<MenuItem>? CustomActions() =>
    [
        new(L.Save, "\uE74E", SaveAndPop)
        {
            Shortcut = new Chord(VirtualKey.S, Control: true),
        },
        new(L.T("Revert Changes", "还原修改"), "\uE7A7", () =>
        {
            _editor.Text = _entry.Text ?? string.Empty;
            _editor.CaretIndex = _editor.Text.Length;
            UpdateMetrics();
        }),
        new(L.Cancel, "\uE711", () => _host.PopScreen())
        {
            StartsSection = true,
        },
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (control && !alt && e.Key is Key.S or Key.Enter)
        {
            SaveAndPop();
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);

    public void Deactivate()
    {
        // Keep RowsChanged referenced to avoid unused-event warnings while satisfying IPaletteScreen.
        _ = RowsChanged;
    }

    private void SaveAndPop()
    {
        var updatedText = _editor.Text ?? string.Empty;
        if (updatedText.Length == 0)
        {
            _host.ShowNotice(L.T("Clipboard text cannot be empty", "剪贴板文本不能为空"), isError: true);
            return;
        }

        var updated = _core.Clipboard.UpdateText(_entry.Id, updatedText);
        if (updated is null)
        {
            _host.ShowNotice(L.T("Unable to save clipboard entry", "无法保存剪贴板记录"), isError: true);
            return;
        }

        ClipboardFeature.NotifyHistoryChanged(_core);
        _onSaved?.Invoke();
        _host.ShowNotice(L.T("Clipboard entry saved", "已保存剪贴板内容"));
        _host.PopScreen();
    }

    private void UpdateMetrics()
    {
        var (chars, words, lines) = ClipboardClassifier.ComputeTextMetrics(_editor.Text);
        _metricsLabel.Text = L.T(
            $"{chars:N0} chars · {words:N0} words · {lines:N0} lines",
            $"{chars:N0} 字符 · {words:N0} 词 · {lines:N0} 行");
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _titleLabel.Foreground = theme.TextPrimary;
        _metricsLabel.Foreground = theme.TextSecondary;
        _hintLabel.Foreground = theme.TextTertiary;

        _editorFrame.Background = theme.CardFill;
        _editorFrame.BorderBrush = theme.CardStroke;
        _editor.Foreground = theme.TextPrimary;
        _editor.CaretBrush = theme.TextPrimary;

        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;
        _cancelText.Foreground = theme.TextSecondary;

        _saveButton.Background = theme.Selection;
        _saveButton.BorderBrush = theme.SelectionStroke;
        _saveText.Foreground = theme.TextPrimary;
    }
}
