namespace Spotright.Core.Dictionary;

/// <summary>Controls which facets of dictionary entries are returned by lookup and suggestion queries.</summary>
public enum DictionaryScope
{
    All,
    Dictionary,
    Thesaurus,
}

/// <summary>One lexical sense of a headword, including definition, Chinese gloss, example, synonyms, and antonyms.</summary>
public sealed record DictionarySense(
    string PartOfSpeech,
    string Definition,
    string? ChineseGloss,
    string? Example,
    IReadOnlyList<string> Synonyms,
    IReadOnlyList<string> Antonyms);

/// <summary>A headword entry with optional IPA phonetic transcription and one or more senses.</summary>
public sealed record DictionaryEntry(
    string Word,
    string? Phonetic,
    IReadOnlyList<DictionarySense> Senses);

/// <summary>Result of looking up a word in <see cref="DictionaryEngine"/>.</summary>
/// <param name="Entry">Resolved dictionary entry (filtered according to the requested <see cref="DictionaryScope"/>).</param>
/// <param name="Query">Normalized input query as provided by the caller.</param>
/// <param name="StemmedFrom">Non-null when the headword was resolved via morphological stemming from an inflected form.</param>
/// <param name="Source">Origin of the entry (for example <c>"built-in"</c>, an external pack name, or <c>"built-in+pack"</c>).</param>
public sealed record DictionaryLookupResult(
    DictionaryEntry Entry,
    string Query,
    string? StemmedFrom,
    string Source)
{
    /// <summary>True when <see cref="Entry"/> was found by stemming an inflected form rather than an exact headword match.</summary>
    public bool IsStemmed => StemmedFrom is not null;
}
