using Winstinct.Core.Files;

namespace Winstinct.Palette;

/// <summary>UI-thread ownership of one text/thumbnail request. A → B → A creates
/// a new request even if the first file is still being read.</summary>
internal sealed class FilePreviewSelection : IDisposable
{
    private (FileSearchResult File, int Pixels)? _selection;
    private CancellationTokenSource? _request;

    public bool TryStart(FileSearchResult file, int pixels, out CancellationToken token)
    {
        if (_selection == (file, pixels))
        {
            token = default;
            return false;
        }
        Clear();
        _selection = (file, pixels);
        _request = new CancellationTokenSource();
        token = _request.Token;
        return true;
    }

    public void Clear()
    {
        _selection = null;
        _request?.Cancel();
        _request?.Dispose();
        _request = null;
    }

    public void Dispose() => Clear();
}
