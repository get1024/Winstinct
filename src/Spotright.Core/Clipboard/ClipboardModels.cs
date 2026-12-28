namespace Spotright.Core.Clipboard;

/// <summary>Semantic kind of a captured clipboard entry.</summary>
public enum ClipboardContentKind
{
    Text = 0,
    Link = 1,
    Color = 2,
    Image = 3,
    Files = 4,
}

/// <summary>Type filter for browsing and searching clipboard history.</summary>
public enum ClipboardFilter
{
    All = 0,
    Text = 1,
    Images = 2,
    Links = 3,
    Files = 4,
    Colors = 5,
}

/// <summary>How long unpinned clipboard entries are kept before pruning.</summary>
public enum ClipboardRetention
{
    OneDay = 1,
    SevenDays = 7,
    ThirtyDays = 30,
    NinetyDays = 90,
    SixMonths = 180,
    OneYear = 365,
    Forever = -1,
}

public static class ClipboardFilterExtensions
{
    public static bool Matches(this ClipboardFilter filter, ClipboardContentKind kind) => filter switch
    {
        ClipboardFilter.All => true,
        ClipboardFilter.Text => kind == ClipboardContentKind.Text,
        ClipboardFilter.Images => kind == ClipboardContentKind.Image,
        ClipboardFilter.Links => kind == ClipboardContentKind.Link,
        ClipboardFilter.Files => kind == ClipboardContentKind.Files,
        ClipboardFilter.Colors => kind == ClipboardContentKind.Color,
        _ => false,
    };

    public static bool Matches(this ClipboardFilter filter, ClipboardEntry entry) =>
        filter.Matches(entry.Kind);

    public static ClipboardContentKind? ToContentKind(this ClipboardFilter filter) => filter switch
    {
        ClipboardFilter.Text => ClipboardContentKind.Text,
        ClipboardFilter.Images => ClipboardContentKind.Image,
        ClipboardFilter.Links => ClipboardContentKind.Link,
        ClipboardFilter.Files => ClipboardContentKind.Files,
        ClipboardFilter.Colors => ClipboardContentKind.Color,
        _ => null,
    };
}

public static class ClipboardRetentionExtensions
{
    /// <summary>Maximum age for unpinned entries, or <see langword="null"/> for <see cref="ClipboardRetention.Forever"/>.</summary>
    public static TimeSpan? MaxAge(this ClipboardRetention retention) => retention switch
    {
        ClipboardRetention.OneDay => TimeSpan.FromDays(1),
        ClipboardRetention.SevenDays => TimeSpan.FromDays(7),
        ClipboardRetention.ThirtyDays => TimeSpan.FromDays(30),
        ClipboardRetention.NinetyDays => TimeSpan.FromDays(90),
        ClipboardRetention.SixMonths => TimeSpan.FromDays(180),
        ClipboardRetention.OneYear => TimeSpan.FromDays(365),
        ClipboardRetention.Forever => null,
        _ => null,
    };
}

/// <summary>A persisted entry in clipboard history.</summary>
public sealed record ClipboardEntry
{
    public required string Id { get; init; }
    public required ClipboardContentKind Kind { get; init; }
    public string? Text { get; init; }
    public required string Title { get; init; }
    public required string ContentHash { get; init; }
    public string? SourceApp { get; init; }
    public string? ImageRelativePath { get; init; }
    public int? ImageWidth { get; init; }
    public int? ImageHeight { get; init; }
    public IReadOnlyList<string> FilePaths { get; init; } = [];
    public uint? ColorArgb { get; init; }
    public string? OcrText { get; init; }
    public int CharCount { get; init; }
    public int WordCount { get; init; }
    public int LineCount { get; init; }
    public bool IsPinned { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset LastCopiedAt { get; init; }
    public int CopyCount { get; init; } = 1;

    /// <summary>Plain-text representation for plain-text paste, or <see langword="null"/> for images.</summary>
    public string? PlainText => Kind switch
    {
        ClipboardContentKind.Image => null,
        ClipboardContentKind.Files => FilePaths.Count > 0 ? string.Join(Environment.NewLine, FilePaths) : Text,
        _ => Text,
    };
}

/// <summary>Raw payload captured from the OS clipboard prior to classification and persistence.</summary>
public sealed record ClipboardCapture
{
    public string? Text { get; init; }
    public string? Title { get; init; }
    public string? SourceApp { get; init; }
    public string? ImageRelativePath { get; init; }
    public byte[]? ImageBytes { get; init; }
    public int? ImageWidth { get; init; }
    public int? ImageHeight { get; init; }
    public IReadOnlyList<string>? FilePaths { get; init; }
    public string? ContentHash { get; init; }
    public string? OcrText { get; init; }

    public static ClipboardCapture FromText(string text, string? sourceApp = null, string? title = null) => new()
    {
        Text = text,
        SourceApp = sourceApp,
        Title = title,
    };

    public static ClipboardCapture FromImage(
        string imageRelativePath,
        int? width = null,
        int? height = null,
        byte[]? imageBytes = null,
        string? contentHash = null,
        string? sourceApp = null,
        string? title = null,
        string? ocrText = null) => new()
    {
        ImageRelativePath = imageRelativePath,
        ImageWidth = width,
        ImageHeight = height,
        ImageBytes = imageBytes,
        ContentHash = contentHash,
        SourceApp = sourceApp,
        Title = title,
        OcrText = ocrText,
    };

    public static ClipboardCapture FromFiles(
        IReadOnlyList<string> filePaths,
        string? sourceApp = null,
        string? title = null) => new()
    {
        FilePaths = filePaths,
        SourceApp = sourceApp,
        Title = title,
    };
}

/// <summary>Classification output for a clipboard payload.</summary>
public readonly record struct ClipboardClassification(ClipboardContentKind Kind, uint? ColorArgb);
