using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.UI;

namespace Winstinct.Features.Settings;

/// <summary>
/// Interactive hotkey capture pill: click to record a key chord (e.g. <c>Alt+Space</c>,
/// <c>Ctrl+Shift+V</c>), <c>Esc</c> cancels, <c>Backspace</c>/<c>Delete</c> clears when allowed,
/// and optional conflict validation prevents accidental duplicate bindings.
/// </summary>
public sealed class ShortcutRecorder : Border
{
    private readonly StackPanel _content = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 4,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    private readonly TextBlock _placeholder = new()
    {
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly Button _clearButton = new()
    {
        Content = "×",
        FontSize = 12,
        Width = 18,
        Height = 18,
        Padding = new Thickness(0),
        Margin = new Thickness(4, 0, 0, 0),
        CornerRadius = new CornerRadius(9),
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        Focusable = false,
        Cursor = new Cursor(StandardCursorType.Hand),
    };

    private PaletteTheme _theme;
    private string? _shortcut;
    private bool _recording;
    private string? _conflictMessage;

    public bool AllowClear { get; set; } = true;
    public Func<string, string?>? ConflictChecker { get; set; }
    public event Action<string?>? ShortcutChanged;

    public string? Shortcut
    {
        get => _shortcut;
        set
        {
            _shortcut = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            _conflictMessage = null;
            RefreshVisual();
        }
    }

    public ShortcutRecorder(PaletteTheme theme, string? initialShortcut = null, bool allowClear = true)
    {
        _theme = theme;
        _shortcut = string.IsNullOrWhiteSpace(initialShortcut) ? null : initialShortcut.Trim();
        AllowClear = allowClear;

        Focusable = true;
        MinWidth = 122;
        Height = 30;
        Padding = new Thickness(10, 0, 8, 0);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        Cursor = new Cursor(StandardCursorType.Hand);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var centerHost = new Panel { VerticalAlignment = VerticalAlignment.Center };
        centerHost.Children.Add(_content);
        centerHost.Children.Add(_placeholder);
        row.Children.Add(centerHost);

        Grid.SetColumn(_clearButton, 1);
        _clearButton.Click += (_, _) =>
        {
            if (!AllowClear) return;
            _recording = false;
            _conflictMessage = null;
            CommitShortcut(null);
        };
        row.Children.Add(_clearButton);

        Child = row;

        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            BeginRecording();
        };
        LostFocus += (_, _) =>
        {
            if (_recording)
            {
                _recording = false;
                RefreshVisual();
            }
        };
        KeyDown += OnRecorderKeyDown;

        RefreshVisual();
    }

    public void ApplyTheme(PaletteTheme theme)
    {
        _theme = theme;
        RefreshVisual();
    }

    private void BeginRecording()
    {
        _recording = true;
        _conflictMessage = null;
        Focus();
        RefreshVisual();
    }

    private void OnRecorderKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_recording) return;
        e.Handled = true;

        var key = e.Key;
        var mods = e.KeyModifiers;

        if (key == Key.Escape)
        {
            _recording = false;
            _conflictMessage = null;
            RefreshVisual();
            return;
        }

        if ((key == Key.Back || key == Key.Delete) && mods == KeyModifiers.None)
        {
            if (AllowClear)
            {
                _recording = false;
                _conflictMessage = null;
                CommitShortcut(null);
            }
            return;
        }

        if (IsModifierOnly(key)) return;

        var keyToken = FormatKeyToken(key);
        if (keyToken is null) return;

        var isFunctionKey = key >= Key.F1 && key <= Key.F24;
        var hasModifier = mods.HasFlag(KeyModifiers.Control)
            || mods.HasFlag(KeyModifiers.Alt)
            || mods.HasFlag(KeyModifiers.Shift)
            || mods.HasFlag(KeyModifiers.Meta);

        if (!hasModifier && !isFunctionKey)
        {
            _conflictMessage = L.T("Include Ctrl, Alt, Shift, or Win", "请组合 Ctrl、Alt、Shift 或 Win 键");
            RefreshVisual();
            return;
        }

        var parts = new List<string>(5);
        if (mods.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (mods.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (mods.HasFlag(KeyModifiers.Meta)) parts.Add("Win");
        parts.Add(keyToken);

        var chord = string.Join('+', parts);
        if (ConflictChecker?.Invoke(chord) is { Length: > 0 } conflict)
        {
            _conflictMessage = conflict;
            RefreshVisual();
            return;
        }

        _recording = false;
        _conflictMessage = null;
        CommitShortcut(chord);
    }

    private void CommitShortcut(string? next)
    {
        if (string.Equals(_shortcut, next, StringComparison.OrdinalIgnoreCase))
        {
            RefreshVisual();
            return;
        }
        _shortcut = next;
        RefreshVisual();
        ShortcutChanged?.Invoke(_shortcut);
    }

    private void RefreshVisual()
    {
        var accent = new SolidColorBrush(Color.FromArgb(255, 77, 163, 255));
        var accentBg = new SolidColorBrush(_theme.IsDark
            ? Color.FromArgb(46, 77, 163, 255)
            : Color.FromArgb(34, 26, 111, 235));
        var warnBorder = new SolidColorBrush(Color.FromArgb(255, 255, 92, 82));
        var warnBg = new SolidColorBrush(_theme.IsDark
            ? Color.FromArgb(44, 255, 69, 58)
            : Color.FromArgb(28, 255, 69, 58));

        if (_conflictMessage is not null)
        {
            Background = warnBg;
            BorderBrush = warnBorder;
            ToolTip.SetTip(this, _conflictMessage);
        }
        else if (_recording)
        {
            Background = accentBg;
            BorderBrush = accent;
            ToolTip.SetTip(this, L.T("Press a shortcut (Esc to cancel)", "请按下快捷键（Esc 取消）"));
        }
        else
        {
            Background = _theme.ControlSurface;
            BorderBrush = _theme.CardStroke;
            ToolTip.SetTip(this, _shortcut is null
                ? L.T("Click to record shortcut", "点击录制快捷键")
                : L.T($"Click to change ({_shortcut})", $"点击修改（{_shortcut}）"));
        }

        _clearButton.Background = PaletteTheme.Transparent;
        _clearButton.Foreground = _theme.TextSecondary;
        _clearButton.IsVisible = AllowClear && !_recording && _shortcut is not null;

        _content.Children.Clear();
        if (_conflictMessage is not null)
        {
            _content.IsVisible = false;
            _placeholder.IsVisible = true;
            _placeholder.Text = _conflictMessage;
            _placeholder.Foreground = _theme.Destructive;
            return;
        }

        if (_recording)
        {
            _content.IsVisible = false;
            _placeholder.IsVisible = true;
            _placeholder.Text = L.T("Press shortcut…", "请按下快捷键…");
            _placeholder.Foreground = accent;
            return;
        }

        if (string.IsNullOrWhiteSpace(_shortcut))
        {
            _content.IsVisible = false;
            _placeholder.IsVisible = true;
            _placeholder.Text = L.T("Record Shortcut", "录制快捷键");
            _placeholder.Foreground = _theme.TextTertiary;
            return;
        }

        _placeholder.IsVisible = false;
        _content.IsVisible = true;
        foreach (var token in _shortcut.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            _content.Children.Add(new Border
            {
                MinWidth = 20,
                Height = 20,
                Padding = new Thickness(5, 0),
                CornerRadius = new CornerRadius(5),
                Background = _theme.KeyCapFill,
                BorderBrush = _theme.KeyCapStroke,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = token,
                    FontSize = 11,
                    FontWeight = FontWeight.Medium,
                    Foreground = _theme.TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
    }

    private static bool IsModifierOnly(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System;

    private static string? FormatKeyToken(Key key) => key switch
    {
        >= Key.A and <= Key.Z => ((char)('A' + (key - Key.A))).ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.F1 and <= Key.F24 => "F" + (key - Key.F1 + 1),
        Key.Space => "Space",
        Key.Enter => "Enter",
        Key.Tab => "Tab",
        Key.OemTilde => "`",
        Key.OemSemicolon => ";",
        Key.OemQuestion => "/",
        Key.OemPeriod => ".",
        Key.OemComma => ",",
        _ => null,
    };
}
