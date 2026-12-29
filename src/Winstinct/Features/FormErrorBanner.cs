using Avalonia.Controls;
using Winstinct.UI;

namespace Winstinct.Features;

/// <summary>One inline validation message per form, preserved across theme changes.</summary>
internal sealed class FormErrorBanner(PaletteTheme theme)
{
    private string? _message;

    public ContentControl View { get; } = new() { IsVisible = false };

    public void Show(string message)
    {
        _message = message;
        View.Content = PreviewUi.CreateNoticeBanner("\uEA39", message, NoticeBannerTone.Danger, theme);
        View.IsVisible = true;
    }

    public void Clear()
    {
        if (_message is null) return;
        View.IsVisible = false;
        View.Content = null;
        _message = null;
    }

    public void ApplyTheme(PaletteTheme newTheme)
    {
        theme = newTheme;
        if (_message is not null) Show(_message);
    }
}
