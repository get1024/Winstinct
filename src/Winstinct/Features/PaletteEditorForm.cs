using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Palette;
using Winstinct.UI;

namespace Winstinct.Features;

/// <summary>Shared presentation and shortcuts for palette editors. The screen owns validation and persistence.</summary>
internal sealed class PaletteEditorForm
{
    private readonly Action _submit;
    private readonly TextBlock _title;
    private readonly TextBlock _hint;
    private readonly StackPanel _content;

    public FormErrorBanner Error { get; }
    public ScrollViewer Body { get; }

    public PaletteEditorForm(
        IPaletteHost host, string title, Action submit, string? submitLabel = null,
        string? cancelLabel = null, string? hint = null, double bottomMargin = 10, double footerMargin = 2)
    {
        _submit = submit;
        Error = new FormErrorBanner(host.CurrentTheme);
        _title = new TextBlock
        {
            Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _hint = new TextBlock
        {
            Text = hint ?? L.T("Ctrl+S to save · Esc to cancel", "Ctrl+S 保存 · Esc 取消"),
            FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_hint, 1);
        var header = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { _title, _hint },
        };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, footerMargin, 0, 0),
            Children =
            {
                PreviewUi.CreateModalButton(cancelLabel ?? L.Cancel, ModalButtonRole.Cancel, host.PopOrDismiss),
                PreviewUi.CreateModalButton(submitLabel ?? L.Save, ModalButtonRole.Primary, submit),
            },
        };
        _content = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(18, 4, 18, bottomMargin),
            Children = { header, Error.View, footer },
        };
        Body = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _content,
        };
        EdgeDissolve.AttachToScrollViewer(Body, topBand: 32, bottomBand: 28);
    }

    public void AddField(Control field) => _content.Children.Insert(_content.Children.Count - 1, field);

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control || e.Key is not (Key.S or Key.Enter)) return false;
        _submit();
        return true;
    }

    public void ApplyTheme(PaletteTheme theme)
    {
        _title.Foreground = theme.TextPrimary;
        _hint.Foreground = theme.TextTertiary;
        Error.ApplyTheme(theme);
    }
}
