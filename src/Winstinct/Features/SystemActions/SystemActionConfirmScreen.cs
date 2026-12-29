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
    private readonly IPaletteHost _host;
    private readonly SystemActionInfo _action;
    private readonly Action _onConfirm;
    private readonly bool _dismissOnCancel;

    private readonly Grid _root;
    private readonly Border _iconTile;
    private readonly TextBlock _iconGlyph;
    private readonly TextBlock _titleText;
    private readonly TextBlock _descriptionText;
    private readonly Button _cancelButton;
    private readonly Button _confirmButton;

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

        // Tinycast DialogSymbol: 52×52 rounded tile (r=16) with translucent tone fill + subject glyph (28pt).
        _iconGlyph = new TextBlock
        {
            Text = action.Glyph,
            FontFamily = PaletteTheme.GlyphFont,
            FontSize = PaletteTheme.Size.DialogSymbol,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _iconTile = new Border
        {
            Width = PaletteTheme.Size.DialogSymbolContainer,
            Height = PaletteTheme.Size.DialogSymbolContainer,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.DialogSymbol),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = _iconGlyph,
        };

        _titleText = new TextBlock
        {
            Text = L.T($"Confirm {displayName}?", $"确认执行“{displayName}”？"),
            FontSize = PaletteTheme.Typography.PanelTitle,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };

        _descriptionText = new TextBlock
        {
            Text = DescribeImpact(action.Id),
            FontSize = PaletteTheme.Typography.RowTitle,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
        };

        var copyStack = new StackPanel
        {
            Spacing = PaletteTheme.Spacing.Sm,
            Children = { _titleText, _descriptionText },
        };

        var contentStack = new StackPanel
        {
            Spacing = PaletteTheme.Spacing.Xxl,
            Margin = new Thickness(PaletteTheme.Spacing.Xs, PaletteTheme.Spacing.Xs, PaletteTheme.Spacing.Xs, 0),
            Children = { _iconTile, copyStack },
        };

        _cancelButton = PreviewUi.CreateModalButton(
            L.Cancel,
            ModalButtonRole.Cancel,
            Cancel,
            fillsWidth: true,
            tooltip: "Esc");

        _confirmButton = PreviewUi.CreateModalButton(
            displayName,
            ModalButtonRole.Destructive,
            Confirm,
            fillsWidth: true,
            tooltip: "↵");

        var actionsRow = new Grid { ColumnSpacing = PaletteTheme.Spacing.Md };
        actionsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionsRow.Children.Add(_cancelButton);
        Grid.SetColumn(_confirmButton, 1);
        actionsRow.Children.Add(_confirmButton);

        var cardStack = new StackPanel
        {
            Spacing = PaletteTheme.Spacing.Xxl,
            Children = { contentStack, actionsRow },
        };

        var card = PreviewUi.CreateGlassCard(
            cardStack,
            padding: new Thickness(PaletteTheme.Spacing.DialogInset),
            cornerRadius: PaletteTheme.Radius.Dialog);
        card.Width = PaletteTheme.Size.DialogWidth;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;

        _root = new Grid
        {
            Margin = new Thickness(24, 12, 24, 12),
            Children = { card },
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
        _iconTile.Background = theme.DangerSurface;
        _iconGlyph.Foreground = theme.Destructive;
        _titleText.Foreground = theme.TextPrimary;
        _descriptionText.Foreground = theme.TextSecondary;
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
