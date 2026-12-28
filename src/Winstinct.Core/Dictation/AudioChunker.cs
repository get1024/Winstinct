using System.Text;

namespace Winstinct.Core.Dictation;

/// <summary>
/// Pure silence-boundary audio chunker for streaming dictation.
/// Accumulates active speech samples and emits chunks whenever trailing silence reaches
/// <see cref="TrailingSilenceMs"/> or buffered audio reaches <see cref="MaxChunkMs"/> (retaining <see cref="OverlapMs"/>).
/// </summary>
public sealed class SilenceSplitState
{
    private readonly List<float> _buffer = [];
    private readonly int _frameSizeSamples;
    private readonly int _trailingSilenceSamplesThreshold;
    private readonly int _maxChunkSamples;
    private readonly int _overlapSamples;

    private bool _hasSpeech;
    private bool _hasFreshSpeechSinceEmit;
    private int _trailingSilenceSamples;

    public int SampleRateHz { get; }
    public double SpeechThreshold { get; }
    public int TrailingSilenceMs { get; }
    public int MaxChunkMs { get; }
    public int OverlapMs { get; }

    /// <summary>Number of PCM samples currently buffered in the active segment.</summary>
    public int BufferedSampleCount => _buffer.Count;

    /// <summary>True while an active speech segment is open.</summary>
    public bool HasActiveSpeech => _hasSpeech;

    /// <summary>Consecutive trailing silence samples accumulated since the last detected speech frame.</summary>
    public int TrailingSilenceSampleCount => _trailingSilenceSamples;

    public SilenceSplitState(
        int sampleRateHz = AudioSpectrumAnalyzer.SampleRateHz,
        double speechThreshold = AudioSpectrumAnalyzer.DefaultSpeechThreshold,
        int trailingSilenceMs = 600,
        int maxChunkMs = 15_000,
        int overlapMs = 500)
    {
        if (sampleRateHz <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRateHz), "Sample rate must be positive.");
        }
        if (trailingSilenceMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(trailingSilenceMs), "Trailing silence duration must be positive.");
        }
        if (maxChunkMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChunkMs), "Max chunk duration must be positive.");
        }
        if (overlapMs < 0 || overlapMs >= maxChunkMs)
        {
            throw new ArgumentOutOfRangeException(nameof(overlapMs), "Overlap duration must be in [0, maxChunkMs).");
        }

        SampleRateHz = sampleRateHz;
        SpeechThreshold = double.IsFinite(speechThreshold) ? Math.Max(0.0, speechThreshold) : AudioSpectrumAnalyzer.DefaultSpeechThreshold;
        TrailingSilenceMs = trailingSilenceMs;
        MaxChunkMs = maxChunkMs;
        OverlapMs = overlapMs;

        _frameSizeSamples = Math.Max(1, sampleRateHz / 50); // 20ms analysis sub-frames
        _trailingSilenceSamplesThreshold = Math.Max(1, (int)Math.Round(sampleRateHz * (trailingSilenceMs / 1000.0)));
        _maxChunkSamples = Math.Max(1, (int)Math.Round(sampleRateHz * (maxChunkMs / 1000.0)));
        _overlapSamples = Math.Clamp((int)Math.Round(sampleRateHz * (overlapMs / 1000.0)), 0, Math.Max(0, _maxChunkSamples - 1));
    }

    /// <summary>
    /// Feeds a span of mono float32 PCM samples into the chunker and returns any completed speech chunks.
    /// </summary>
    public IReadOnlyList<float[]> Push(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return [];

        List<float[]>? emitted = null;
        var offset = 0;

        while (offset < samples.Length)
        {
            var len = Math.Min(_frameSizeSamples, samples.Length - offset);
            var frame = samples.Slice(offset, len);
            offset += len;

            var speech = AudioSpectrumAnalyzer.IsSpeech(frame, SpeechThreshold);

            if (speech)
            {
                _hasSpeech = true;
                _hasFreshSpeechSinceEmit = true;
                _trailingSilenceSamples = 0;
                AppendFrame(frame);
            }
            else if (_hasSpeech)
            {
                AppendFrame(frame);
                _trailingSilenceSamples += frame.Length;
            }
            else
            {
                // Ignore idle silence before speech begins.
                continue;
            }

            // Force-split on max chunk length while keeping the configured overlap for boundary deduplication.
            while (_buffer.Count >= _maxChunkSamples)
            {
                var chunk = new float[_maxChunkSamples];
                _buffer.CopyTo(0, chunk, 0, _maxChunkSamples);

                if (_hasFreshSpeechSinceEmit)
                {
                    emitted ??= [];
                    emitted.Add(chunk);
                }

                var dropCount = _maxChunkSamples - _overlapSamples;
                _buffer.RemoveRange(0, dropCount);
                _hasFreshSpeechSinceEmit = false;
            }

            // Emit cleanly when trailing silence crosses the boundary threshold.
            if (_hasSpeech && _trailingSilenceSamples >= _trailingSilenceSamplesThreshold)
            {
                if (_hasFreshSpeechSinceEmit && _buffer.Count > 0)
                {
                    emitted ??= [];
                    emitted.Add(_buffer.ToArray());
                }

                Reset();
            }
        }

        return emitted is null ? [] : emitted;
    }

    /// <summary>Flushes any buffered active speech at the end of a dictation session and resets internal state.</summary>
    public float[]? Flush()
    {
        if (!_hasSpeech || !_hasFreshSpeechSinceEmit || _buffer.Count == 0)
        {
            Reset();
            return null;
        }

        var result = _buffer.ToArray();
        Reset();
        return result;
    }

    /// <summary>Clears buffered audio and resets silence/speech tracking state.</summary>
    public void Reset()
    {
        _buffer.Clear();
        _hasSpeech = false;
        _hasFreshSpeechSinceEmit = false;
        _trailingSilenceSamples = 0;
    }

    private void AppendFrame(ReadOnlySpan<float> frame)
    {
        for (var i = 0; i < frame.Length; i++)
        {
            _buffer.Add(frame[i]);
        }
    }
}

/// <summary>
/// Merges consecutive dictation transcript chunks with exact case-insensitive word-overlap
/// and CJK character-boundary overlap deduplication.
/// </summary>
public static class TranscriptMerger
{
    private readonly record struct Token(string Normalized, int Start, int End, bool IsCjk);

    /// <summary>
    /// Merges <paramref name="incoming"/> onto <paramref name="existing"/>, deduplicating the longest
    /// case-insensitive overlapping suffix/prefix across both space-delimited words and CJK characters.
    /// </summary>
    public static string Merge(string? existing, string? incoming)
    {
        var left = (existing ?? string.Empty).Trim();
        var right = (incoming ?? string.Empty).Trim();

        if (left.Length == 0) return right;
        if (right.Length == 0) return left;

        var leftTokens = Tokenize(left);
        var rightTokens = Tokenize(right);

        var maxOverlap = Math.Min(leftTokens.Count, rightTokens.Count);
        var overlapCount = 0;

        for (var candidate = maxOverlap; candidate >= 1; candidate--)
        {
            var leftStart = leftTokens.Count - candidate;
            var allMatch = true;
            for (var i = 0; i < candidate; i++)
            {
                if (!string.Equals(leftTokens[leftStart + i].Normalized, rightTokens[i].Normalized, StringComparison.Ordinal))
                {
                    allMatch = false;
                    break;
                }
            }

            if (allMatch)
            {
                overlapCount = candidate;
                break;
            }
        }

        if (overlapCount > 0)
        {
            var lastMatchedLeft = leftTokens[^1];
            var lastMatchedRight = rightTokens[overlapCount - 1];
            var incomingSuffix = right[lastMatchedRight.End..];

            // If incoming was completely covered and adds no non-whitespace punctuation/text, preserve existing intact.
            if (overlapCount == rightTokens.Count && string.IsNullOrWhiteSpace(incomingSuffix))
            {
                return left;
            }

            var leftPrefix = left[..lastMatchedLeft.End];

            // If incoming continues immediately with another word/CJK token without leading space/punctuation,
            // ensure appropriate spacing between non-CJK words.
            if (incomingSuffix.Length > 0
                && !char.IsWhiteSpace(incomingSuffix[0])
                && !IsAttachingPunctuation(incomingSuffix[0])
                && NeedsSpaceBetween(leftPrefix[^1], incomingSuffix[0]))
            {
                return string.Concat(leftPrefix, " ", incomingSuffix);
            }

            return string.Concat(leftPrefix, incomingSuffix);
        }

        return NeedsSpaceBetween(left[^1], right[0])
            ? string.Concat(left, " ", right)
            : string.Concat(left, right);
    }

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;

        while (i < text.Length)
        {
            var c = text[i];
            if (IsCjkCharacter(c))
            {
                tokens.Add(new Token(char.ToLowerInvariant(c).ToString(), i, i + 1, IsCjk: true));
                i++;
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                var start = i;
                var sb = new StringBuilder();
                while (i < text.Length)
                {
                    var ch = text[i];
                    if (IsCjkCharacter(ch)) break;

                    if (char.IsLetterOrDigit(ch))
                    {
                        sb.Append(char.ToLowerInvariant(ch));
                        i++;
                    }
                    else if ((ch is '\'' or '\u2019' or '-')
                             && i + 1 < text.Length
                             && char.IsLetterOrDigit(text[i + 1])
                             && !IsCjkCharacter(text[i + 1]))
                    {
                        // Normalize smart apostrophe to ASCII apostrophe for consistent comparison.
                        sb.Append(ch == '\u2019' ? '\'' : ch);
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }

                tokens.Add(new Token(sb.ToString(), start, i, IsCjk: false));
                continue;
            }

            i++;
        }

        return tokens;
    }

    internal static bool IsCjkCharacter(char c) =>
        (c >= '\u4E00' && c <= '\u9FFF')       // CJK Unified Ideographs
        || (c >= '\u3400' && c <= '\u4DBF')    // CJK Extension A
        || (c >= '\uF900' && c <= '\uFAFF')    // CJK Compatibility Ideographs
        || (c >= '\u3040' && c <= '\u309F')    // Hiragana
        || (c >= '\u30A0' && c <= '\u30FF')    // Katakana
        || (c >= '\uAC00' && c <= '\uD7AF');   // Hangul Syllables

    internal static bool IsCjkPunctuation(char c) =>
        c is '。' or '，' or '！' or '？' or '、' or '：' or '；'
            or '（' or '）' or '【' or '】' or '「' or '」' or '『' or '』'
            or '《' or '》' or '“' or '”' or '‘' or '’' or '—' or '…';

    internal static bool IsAttachingPunctuation(char c) =>
        c is '.' or ',' or '!' or '?' or ';' or ':' or ')' or ']' or '}'
            or '。' or '，' or '！' or '？' or '、' or '：' or '；'
            or '）' or '】' or '」' or '』' or '》' or '”' or '’';

    internal static bool NeedsSpaceBetween(char leftLast, char rightFirst)
    {
        if (char.IsWhiteSpace(leftLast) || char.IsWhiteSpace(rightFirst)) return false;
        if (IsAttachingPunctuation(rightFirst)) return false;
        if (IsOpeningDelimiter(leftLast)) return false;
        if (IsCjkPunctuation(leftLast)) return false;
        if (IsCjkCharacter(leftLast) && IsCjkCharacter(rightFirst)) return false;
        return true;
    }

    internal static bool IsOpeningDelimiter(char c) =>
        c is '(' or '[' or '{' or '<' or '/' or '\\' or '-'
            or '（' or '【' or '「' or '『' or '《' or '“' or '‘';
}

/// <summary>
/// Adapts leading capitalization and inter-word spacing of dictated text based on the surrounding editor context.
/// </summary>
public static class ContextualCapitalization
{
    /// <summary>
    /// Formats <paramref name="text"/> relative to the immediately preceding character <paramref name="precedingChar"/>.
    /// </summary>
    /// <param name="text">Newly recognized dictation text.</param>
    /// <param name="precedingChar">Character directly before the insertion caret, or <c>null</c> at the start of a field.</param>
    /// <param name="adaptCapitalization">When true, capitalizes after sentence boundaries/newlines/start-of-field and lowercases mid-sentence continuations (preserving acronyms and pronoun <c>I</c>).</param>
    public static string Format(string? text, char? precedingChar, bool adaptCapitalization = true)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var trimmed = text.Trim();

        var isSentenceStart = precedingChar is null || IsSentenceBoundaryChar(precedingChar.Value);
        var formatted = adaptCapitalization ? AdaptLeadingCase(trimmed, isSentenceStart) : trimmed;

        if (precedingChar is { } prev && NeedsLeadingSpace(prev, formatted[0]))
        {
            return " " + formatted;
        }

        return formatted;
    }

    /// <summary>
    /// Formats <paramref name="text"/> using a trailing context snippet (for example <c>"Done. "</c> vs <c>"Hello "</c>)
    /// so both sentence punctuation before spaces and existing trailing whitespace are handled cleanly.
    /// </summary>
    public static string FormatWithContext(string? text, string? precedingContext, bool adaptCapitalization = true)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        if (string.IsNullOrEmpty(precedingContext))
        {
            return Format(text, precedingChar: null, adaptCapitalization);
        }

        var trimmed = text.Trim();
        var immediateChar = precedingContext[^1];

        // Look past horizontal spaces/tabs to detect sentence boundaries such as ". ", "! ", "? ".
        var idx = precedingContext.Length - 1;
        while (idx >= 0 && precedingContext[idx] is ' ' or '\t')
        {
            idx--;
        }

        var isSentenceStart = idx < 0 || IsSentenceBoundaryChar(precedingContext[idx]);
        var formatted = adaptCapitalization ? AdaptLeadingCase(trimmed, isSentenceStart) : trimmed;

        if (NeedsLeadingSpace(immediateChar, formatted[0]))
        {
            return " " + formatted;
        }

        return formatted;
    }

    private static bool IsSentenceBoundaryChar(char c) =>
        c is '.' or '!' or '?' or '\n' or '\r' or '。' or '！' or '？' or '\u2026';

    private static bool NeedsLeadingSpace(char precedingChar, char firstChar)
    {
        if (char.IsWhiteSpace(precedingChar)) return false;
        if (TranscriptMerger.IsOpeningDelimiter(precedingChar)) return false;
        if (TranscriptMerger.IsCjkPunctuation(precedingChar)) return false;
        if (TranscriptMerger.IsAttachingPunctuation(firstChar)) return false;
        if (TranscriptMerger.IsCjkCharacter(precedingChar) && TranscriptMerger.IsCjkCharacter(firstChar)) return false;
        return true;
    }

    private static string AdaptLeadingCase(string text, bool capitalize)
    {
        if (text.Length == 0) return text;
        var first = text[0];

        if (capitalize)
        {
            if (char.IsLower(first))
            {
                var upper = char.ToUpperInvariant(first);
                return string.Concat(new ReadOnlySpan<char>(in upper), text.AsSpan(1));
            }
            return text;
        }

        // Mid-sentence continuation: lowercase unless acronym (e.g., "API", "JSON") or English pronoun "I" / "I'm".
        if (!char.IsUpper(first)) return text;
        if (ShouldPreserveUppercaseWord(text)) return text;

        var lower = char.ToLowerInvariant(first);
        return string.Concat(new ReadOnlySpan<char>(in lower), text.AsSpan(1));
    }

    private static bool ShouldPreserveUppercaseWord(string text)
    {
        // Preserve standalone pronoun "I" and its contractions ("I'm", "I've", "I'd", "I'll").
        if (text[0] == 'I')
        {
            if (text.Length == 1) return true;
            var second = text[1];
            if (!char.IsLetter(second)) return true;
        }

        // Preserve ALL-CAPS or multi-cap acronyms like "API", "AI", "HTTP", "USA", "ONNX".
        if (text.Length >= 2 && char.IsUpper(text[1]))
        {
            return true;
        }

        return false;
    }
}
