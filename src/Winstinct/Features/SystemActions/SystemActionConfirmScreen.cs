using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.SystemActions;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.SystemActions;

/// <summary>
/// Liquid Glass in-palette confirmation screen shown before destructive Windows system actions
/// (<see cref="SystemActionId.Restart"/>, <see cref="SystemActionId.ShutDown"/>, <see cref="SystemActionId.LogOut"/>,
/// <see cref="SystemActionId.EmptyRecycleBin"/>, and <see cref="SystemActionId.QuitAllApps"/>).
/// Press <c>Enter</c> to execute or <c>Esc</c> to cancel.
/// </summary>
public sealed class SystemActionConfirmScreen : IPaletteScreen
{
    private static readonly IBrush ConfirmCapFill = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255));
    private static readonly IBrush ConfirmCapBorder = new SolidColorBrush(Color.FromArgb(185, 255, 255, 255));

    private readonly IPaletteHost _host;
    private readonly SystemActionInfo _action;
    private readonly Action _onConfirm;
    private readonly bool _dismissOnCancel;

    private readonly Grid _root;
    private readonly Border _card;
    private readonly Border _iconRing;
    private readonly TextBlock _titleText;
    private readonly TextBlock _descriptionText;
    private readonly Border _hintPill;
    private readonly TextBlock _hintText;
    private readonly Button _cancelButton;
    private readonly TextBlock _cancelLabel;
    private readonly KeyCaps _cancelCaps;
    private readonly Button _confirmButton;
    private readonly KeyCaps _confirmCaps;

    private bool _initialized;
    private bool _completed;

    public string Placeholder => "";
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.RunCommand;
    public event Action? RowsChanged { add { } remove { } }

    public SystemActionConfirmScreen(
        IPaletteHost host,
        SystemActionInfo action,
        Action onConfirm,
        bool dismissOnCancel = false)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(onConfirm);

        _host = host;
        _action = action;
        _onConfirm = onConfirm;
        _dismissOnCancel = dismissOnCancel;

        var displayName = L.IsChinese ? action.ChineseName : action.Name;

        // Warning tile framed inside a subtle red ring.
        var iconTile = new Border
        {
            Width = 50,
            Height = 50,
            CornerRadius = new CornerRadius(14),
            Background = PaletteTheme.TileBrush(IconTint.Red),
            Child = new TextBlock
            {
                Text = action.Glyph,
                FontFamily = PaletteTheme.GlyphFont,
                FontSize = 23,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        _iconRing = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = iconTile,
        };

        _titleText = new TextBlock
        {
            Text = L.T($"Confirm {displayName}?", $"确认执行“{displayName}”？"),
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        _descriptionText = new TextBlock
        {
            Text = DescribeImpact(action.Id),
            FontSize = 13,
            LineHeight = 19,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 390,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        _hintText = new TextBlock
        {
            Text = L.T("Press Enter to continue, or Esc to cancel.", "按 Enter 确认执行，按 Esc 取消。"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _hintPill = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _hintText,
        };

        _cancelButton = CreateActionButton(
            L.Cancel,
            minWidth: 112,
            leftPadding: 14,
            labelForeground: null,
            Cancel,
            out _cancelLabel,
            out _cancelCaps);

        _confirmButton = CreateActionButton(
            displayName,
            minWidth: 138,
            leftPadding: 16,
            labelForeground: Brushes.White,
            Confirm,
            out _,
            out _confirmCaps);
        _confirmButton.Background = PaletteTheme.TileBrush(IconTint.Red);

        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        actionsRow.Children.Add(_cancelButton);
        actionsRow.Children.Add(_confirmButton);

        var cardStack = new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        cardStack.Children.Add(_iconRing);
        cardStack.Children.Add(_titleText);
        cardStack.Children.Add(_descriptionText);
        cardStack.Children.Add(_hintPill);
        cardStack.Children.Add(actionsRow);

        _card = new Border
        {
            MaxWidth = 480,
            MinWidth = 380,
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(28, 24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = cardStack,
        };

        _root = new Grid
        {
            Margin = new Thickness(24, 12, 24, 12),
            Children = { _card },
        };

        ApplyTheme(_host.CurrentTheme);
    }

    public void Update(string query)
    {
        if (!_initialized)
        {
            _initialized = true;
            Dispatcher.UIThread.Post(() => _confirmButton.Focus(), DispatcherPriority.Input);
        }
    }

    public string PrimaryTitle(Row row) => L.RunCommand;
    public void Activate(Row row) => Confirm();
    public void ActivateCustomPrimary() => Confirm();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new MenuItem(L.RunCommand, _action.Glyph, Confirm)
        {
            Shortcut = new Chord(VirtualKey.Enter),
            IsDestructive = true,
        },
        new MenuItem(L.Cancel, "\uE711", Cancel)
        {
            Shortcut = new Chord(VirtualKey.Escape),
            StartsSection = true,
        },
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        var ctrl = mods.HasFlag(KeyModifiers.Control);
        var alt = mods.HasFlag(KeyModifiers.Alt);
        var shift = mods.HasFlag(KeyModifiers.Shift);

        if (!ctrl && !alt && !shift && e.Key == Key.Escape)
        {
            Cancel();
            return true;
        }

        if (!ctrl && !alt && !shift && e.Key == Key.Enter)
        {
            if (_cancelButton.IsFocused)
            {
                Cancel();
            }
            else
            {
                Confirm();
            }
            return true;
        }

        if (!ctrl && !alt && e.Key is Key.Tab or Key.Left or Key.Right)
        {
            if (_cancelButton.IsFocused) _confirmButton.Focus();
            else _cancelButton.Focus();
            return true;
        }

        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);

    public void Deactivate() { }

    private void Confirm()
    {
        if (_completed) return;
        _completed = true;

        _host.PopScreen();
        _onConfirm();
    }

    private void Cancel()
    {
        if (_completed) return;
        _completed = true;

        var popped = _host.PopScreen();
        if (_dismissOnCancel || !popped)
        {
            _host.Dismiss();
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _card.Background = theme.CardFill;
        _card.BorderBrush = theme.CardStroke;

        _iconRing.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)26, 255, 69, 58));
        _iconRing.BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)96 : (byte)76, 255, 69, 58));

        _titleText.Foreground = theme.TextPrimary;
        _descriptionText.Foreground = theme.TextSecondary;

        _hintPill.Background = theme.ControlSurface;
        _hintPill.BorderBrush = theme.CardStroke;
        _hintText.Foreground = theme.TextTertiary;

        _cancelLabel.Foreground = theme.TextPrimary;
        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;
        _cancelCaps.Bind(["Esc"], theme);

        _confirmButton.BorderBrush = theme.SelectionStroke;
        _confirmCaps.Bind(["↵"], PaletteTheme.Dark);
        foreach (var child in _confirmCaps.Children)
        {
            if (child is Border capBorder)
            {
                capBorder.Background = ConfirmCapFill;
                capBorder.BorderBrush = ConfirmCapBorder;
                if (capBorder.Child is TextBlock capText)
                {
                    capText.Foreground = Brushes.White;
                }
            }
        }
    }

    private static Button CreateActionButton(
        string text,
        double minWidth,
        double leftPadding,
        IBrush? labelForeground,
        Action onClick,
        out TextBlock label,
        out KeyCaps caps)
    {
        label = new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (labelForeground is not null) label.Foreground = labelForeground;

        caps = new KeyCaps { Filled = false };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { label, caps },
        };

        var button = new Button
        {
            Height = 36,
            MinWidth = minWidth,
            Padding = new Thickness(leftPadding, 0, 10, 0),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = row,
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private static string DescribeImpact(SystemActionId id) => id switch
    {
        SystemActionId.Restart => L.T(
            "Windows will close all open apps and restart your PC immediately. Make sure unsaved work is saved.",
            "Windows 将关闭所有已打开的应用并立即重启电脑，请确保已保存所有未保存的工作。"),
        SystemActionId.ShutDown => L.T(
            "Windows will close all open apps and shut down your PC immediately. Make sure unsaved work is saved.",
            "Windows 将关闭所有已打开的应用并立即关机，请确保已保存所有未保存的工作。"),
        SystemActionId.LogOut => L.T(
            "Your current Windows session will end and all running desktop applications will be closed.",
            "当前 Windows 会话将结束，所有正在运行的桌面应用程序都会被关闭。"),
        SystemActionId.EmptyRecycleBin => L.T(
            "All files and folders in the Windows Recycle Bin will be permanently deleted and cannot be recovered.",
            "Windows 回收站中的所有文件和文件夹将被永久删除，且无法恢复。"),
        SystemActionId.QuitAllApps => L.T(
            "Winstinct will request every open application window to close. Apps with unsaved work may prompt to save.",
            "Winstinct 将向所有已打开的应用窗口发送关闭请求。有未保存内容的应用可能会提示保存。"),
        _ => L.T(
            "This system action may interrupt running applications or permanently change system state.",
            "此系统操作可能会中断正在运行的应用程序或永久更改系统状态。"),
    };
}
