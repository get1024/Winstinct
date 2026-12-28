using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.Dictation;

/// <summary>How the user activates and finishes a dictation recording session.</summary>
public enum DictationTriggerMode
{
    HoldToTalk,
    Toggle,
}

/// <summary>Where the finalized dictated transcript is delivered.</summary>
public enum DictationDestination
{
    Paste,
    Copy,
    PasteAndCopy,
}

/// <summary>Speech-to-text backend engine used by Spotright dictation.</summary>
public enum DictationEngineKind
{
    WindowsSpeech,
    WhisperOnnx,
    ParakeetOnnx,
}

/// <summary>Metadata describing a built-in or downloadable Spotright dictation model.</summary>
public sealed record DictationModelInfo(
    string Id,
    string Name,
    DictationEngineKind Engine,
    int SizeMb,
    IReadOnlyList<string> Languages,
    string? DownloadUrl,
    string? Sha256)
{
    /// <summary>True when the model must be downloaded before offline inference can run.</summary>
    public bool RequiresDownload => !string.IsNullOrWhiteSpace(DownloadUrl);
}

/// <summary>Curated catalog of Spotright dictation speech-recognition models.</summary>
public static class DictationCatalog
{
    private static readonly IReadOnlyList<string> MultilingualWhisperLanguages =
    [
        "en", "zh", "ja", "ko", "de", "fr", "es", "it", "pt", "ru",
    ];

    private static readonly IReadOnlyList<string> WindowsSpeechLanguages =
    [
        "en-US", "zh-CN", "ja-JP", "ko-KR", "de-DE", "fr-FR", "es-ES",
    ];

    private static readonly IReadOnlyList<string> ParakeetLanguages =
    [
        "en",
    ];

    /// <summary>All built-in and local ONNX dictation models supported by Spotright.</summary>
    public static IReadOnlyList<DictationModelInfo> All { get; } =
    [
        new DictationModelInfo(
            Id: "windows-speech",
            Name: "Windows Built-in Speech",
            Engine: DictationEngineKind.WindowsSpeech,
            SizeMb: 0,
            Languages: WindowsSpeechLanguages,
            DownloadUrl: null,
            Sha256: null),
        new DictationModelInfo(
            Id: "whisper-tiny-onnx",
            Name: "Whisper Tiny ONNX",
            Engine: DictationEngineKind.WhisperOnnx,
            SizeMb: 75,
            Languages: MultilingualWhisperLanguages,
            DownloadUrl: "https://huggingface.co/onnx-community/whisper-tiny/resolve/main/onnx/encoder_model.onnx",
            Sha256: null),
        new DictationModelInfo(
            Id: "whisper-base-onnx",
            Name: "Whisper Base ONNX",
            Engine: DictationEngineKind.WhisperOnnx,
            SizeMb: 145,
            Languages: MultilingualWhisperLanguages,
            DownloadUrl: "https://huggingface.co/onnx-community/whisper-base/resolve/main/onnx/encoder_model.onnx",
            Sha256: null),
        new DictationModelInfo(
            Id: "whisper-small-onnx",
            Name: "Whisper Small ONNX",
            Engine: DictationEngineKind.WhisperOnnx,
            SizeMb: 465,
            Languages: MultilingualWhisperLanguages,
            DownloadUrl: "https://huggingface.co/onnx-community/whisper-small/resolve/main/onnx/encoder_model.onnx",
            Sha256: null),
        new DictationModelInfo(
            Id: "parakeet-tdt-onnx",
            Name: "Parakeet TDT ONNX",
            Engine: DictationEngineKind.ParakeetOnnx,
            SizeMb: 620,
            Languages: ParakeetLanguages,
            DownloadUrl: "https://huggingface.co/istupakov/parakeet-tdt-0.6b-v2-onnx/resolve/main/encoder-model.onnx",
            Sha256: null),
    ];

    private static readonly Dictionary<string, SearchProfile> Profiles = BuildProfiles();

    /// <summary>Finds a dictation model by its case-insensitive catalog <paramref name="id"/>.</summary>
    public static DictationModelInfo? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var needle = id.Trim();
        for (var i = 0; i < All.Count; i++)
        {
            if (string.Equals(All[i].Id, needle, StringComparison.OrdinalIgnoreCase))
            {
                return All[i];
            }
        }
        return null;
    }

    /// <summary>Returns all catalog models backed by the given <paramref name="engine"/>.</summary>
    public static IReadOnlyList<DictationModelInfo> ByEngine(DictationEngineKind engine) =>
        All.Where(m => m.Engine == engine).ToList();

    /// <summary>Searches catalog models using Spotright's fuzzy search ranking.</summary>
    public static IReadOnlyList<DictationModelInfo> Search(
        string query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium)
    {
        var parsed = new LauncherOrder.Query(query ?? string.Empty);
        if (parsed.IsEmpty) return All;

        return LauncherOrder.Ranked(
            All,
            parsed,
            sensitivity,
            All.Count,
            m => Profiles[m.Id],
            m => new LauncherOrder.Signals(null, LauncherUsage.Unused, m.Engine == DictationEngineKind.WindowsSpeech ? 2 : 1, m.Name));
    }

    private static Dictionary<string, SearchProfile> BuildProfiles()
    {
        var map = new Dictionary<string, SearchProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in All)
        {
            var keywords = new List<string>(model.Languages.Count + 2)
            {
                model.Id,
                model.Engine.ToString(),
            };
            keywords.AddRange(model.Languages);

            map[model.Id] = EntryNaming.Profile(new EntryNaming.Sources(model.Name)
            {
                Keywords = keywords,
            });
        }
        return map;
    }
}
