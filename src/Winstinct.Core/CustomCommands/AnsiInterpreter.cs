using System.Text;

namespace Winstinct.Core.CustomCommands;

/// <summary>An immutable styled text run produced by <see cref="AnsiInterpreter"/>.</summary>
public sealed record AnsiSpan(
    string Text,
    uint? ForegroundArgb,
    uint? BackgroundArgb,
    bool Bold,
    bool Italic,
    bool Underline)
{
    /// <summary>True when SGR 2 (dim/faint) was active on this span.</summary>
    public bool Dim { get; init; }
}

/// <summary>An immutable rendered terminal line composed of merged <see cref="AnsiSpan"/> runs.</summary>
public sealed record AnsiLine(IReadOnlyList<AnsiSpan> Spans)
{
    /// <summary>Concatenated plain text of all spans on this line.</summary>
    public string PlainText
    {
        get
        {
            if (Spans.Count == 0) return string.Empty;
            if (Spans.Count == 1) return Spans[0].Text;
            var total = 0;
            foreach (var span in Spans) total += span.Text.Length;
            return string.Create(total, Spans, static (dest, spans) =>
            {
                var pos = 0;
                foreach (var span in spans)
                {
                    span.Text.AsSpan().CopyTo(dest[pos..]);
                    pos += span.Text.Length;
                }
            });
        }
    }

    public bool IsEmpty => Spans.Count == 0;
}

/// <summary>
/// Pure VT100/ANSI SGR terminal output interpreter supporting 16-color, 256-color, and 24-bit RGB
/// foreground/background colors, text attributes (bold/dim/italic/underline/inverse/reset),
/// carriage-return (<c>\r</c>) in-place redraw, backspace (<c>\b</c>), erase-in-line (<c>CSI K</c>),
/// and graceful stripping of unsupported CSI/OSC/DCS/ESC sequences.
/// </summary>
public sealed class AnsiInterpreter
{
    /// <summary>Default foreground ARGB used when inverting or dimming unspecified foreground cells.</summary>
    public const uint DefaultForegroundArgb = 0xFFCCCCCC;

    /// <summary>Default background ARGB used when inverting unspecified background cells.</summary>
    public const uint DefaultBackgroundArgb = 0xFF1E1E1E;

    private const uint DimAlphaMask = 0x99000000u;
    private const int MaxControlBufferLength = 4096;

    private static readonly uint[] Standard16Palette =
    [
        // Normal 0..7 (Windows Terminal Campbell palette)
        0xFF0C0C0C, // 0 Black
        0xFFC50F1F, // 1 Red
        0xFF13A10E, // 2 Green
        0xFFC19C00, // 3 Yellow
        0xFF0037DA, // 4 Blue
        0xFF881798, // 5 Magenta
        0xFF3A96DD, // 6 Cyan
        0xFFCCCCCC, // 7 White
        // Bright 8..15
        0xFF767676, // 8 Bright Black (Gray)
        0xFFE74856, // 9 Bright Red
        0xFF16C60C, // 10 Bright Green
        0xFFF9F1A5, // 11 Bright Yellow
        0xFF3B78FF, // 12 Bright Blue
        0xFFB4009E, // 13 Bright Magenta
        0xFF61D6D6, // 14 Bright Cyan
        0xFFF2F2F2, // 15 Bright White
    ];

    private static readonly byte[] CubeLevels = [0, 95, 135, 175, 215, 255];

    private enum ParseState
    {
        Ground,
        Escape,
        EscapeIntermediate,
        Csi,
        Osc,
        OscEscape,
        StringSequence,
        StringSequenceEscape,
    }

    private readonly record struct CellStyle(
        uint? ForegroundArgb,
        uint? BackgroundArgb,
        bool Bold,
        bool Dim,
        bool Italic,
        bool Underline,
        bool Inverse);

    private readonly record struct Cell(char Char, CellStyle Style);

    private readonly List<AnsiLine> _completedLines = [];
    private readonly List<Cell> _currentLine = [];
    private readonly StringBuilder _controlBuffer = new(64);
    private int _cursorColumn;
    private CellStyle _currentStyle;
    private ParseState _state = ParseState.Ground;
    private bool _hasContent;

    /// <summary>Parses a complete ANSI text buffer into immutable <see cref="AnsiLine"/> instances.</summary>
    public static IReadOnlyList<AnsiLine> Parse(string? text)
    {
        var interpreter = new AnsiInterpreter();
        interpreter.Write(text);
        return interpreter.GetLines();
    }

    /// <summary>Strips ANSI/VT100 escape sequences and returns the rendered plain text.</summary>
    public static string StripAnsi(string? text)
    {
        var lines = Parse(text);
        if (lines.Count == 0) return string.Empty;
        return string.Join('\n', lines.Select(l => l.PlainText));
    }

    /// <summary>Resolves a standard 256-color palette index (0–255) to an opaque ARGB color.</summary>
    public static uint GetPaletteColor(int index)
    {
        var clamped = Math.Clamp(index, 0, 255);
        if (clamped < 16)
        {
            return Standard16Palette[clamped];
        }

        if (clamped < 232)
        {
            var cube = clamped - 16;
            var r = CubeLevels[cube / 36];
            var g = CubeLevels[(cube / 6) % 6];
            var b = CubeLevels[cube % 6];
            return MakeRgb(r, g, b);
        }

        var gray = (byte)(8 + (clamped - 232) * 10);
        return MakeRgb(gray, gray, gray);
    }

    /// <summary>Resets all lines, cursor position, and active SGR state.</summary>
    public void Reset()
    {
        _completedLines.Clear();
        _currentLine.Clear();
        _controlBuffer.Clear();
        _cursorColumn = 0;
        _currentStyle = default;
        _state = ParseState.Ground;
        _hasContent = false;
    }

    /// <summary>Feeds a chunk of terminal output into the interpreter.</summary>
    public void Write(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Write(text.AsSpan());
    }

    /// <summary>Feeds a character span of terminal output into the interpreter.</summary>
    public void Write(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return;
        _hasContent = true;

        for (var i = 0; i < text.Length; i++)
        {
            ProcessChar(text[i]);
        }
    }

    /// <summary>Returns an immutable snapshot of all interpreted lines so far.</summary>
    public IReadOnlyList<AnsiLine> GetLines()
    {
        if (!_hasContent && _completedLines.Count == 0 && _currentLine.Count == 0)
        {
            return [];
        }

        var result = new List<AnsiLine>(_completedLines.Count + 1);
        result.AddRange(_completedLines);

        if (_currentLine.Count > 0 || _completedLines.Count == 0)
        {
            result.Add(MaterializeLine(_currentLine));
        }

        return result;
    }

    /// <summary>Returns the rendered plain text across all lines separated by <c>\n</c>.</summary>
    public string GetPlainText()
    {
        var lines = GetLines();
        if (lines.Count == 0) return string.Empty;
        return string.Join('\n', lines.Select(l => l.PlainText));
    }

    private void ProcessChar(char c)
    {
        switch (_state)
        {
            case ParseState.Ground:
                ProcessGround(c);
                break;

            case ParseState.Escape:
                ProcessEscape(c);
                break;

            case ParseState.EscapeIntermediate:
                if (c is >= (char)0x20 and <= (char)0x2F)
                {
                    // Continue collecting intermediate bytes.
                }
                else
                {
                    _state = ParseState.Ground;
                }
                break;

            case ParseState.Csi:
                ProcessCsi(c);
                break;

            case ParseState.Osc:
                if (c == '\x07')
                {
                    _controlBuffer.Clear();
                    _state = ParseState.Ground;
                }
                else if (c == '\x1B')
                {
                    _state = ParseState.OscEscape;
                }
                else if (_controlBuffer.Length < MaxControlBufferLength)
                {
                    _controlBuffer.Append(c);
                }
                else
                {
                    _controlBuffer.Clear();
                    _state = ParseState.Ground;
                }
                break;

            case ParseState.OscEscape:
                if (c == '\\')
                {
                    _controlBuffer.Clear();
                    _state = ParseState.Ground;
                }
                else if (c == '\x1B')
                {
                    _state = ParseState.OscEscape;
                }
                else
                {
                    _controlBuffer.Clear();
                    _state = ParseState.Escape;
                    ProcessEscape(c);
                }
                break;

            case ParseState.StringSequence:
                if (c == '\x1B')
                {
                    _state = ParseState.StringSequenceEscape;
                }
                else if (_controlBuffer.Length < MaxControlBufferLength)
                {
                    _controlBuffer.Append(c);
                }
                else
                {
                    _controlBuffer.Clear();
                    _state = ParseState.Ground;
                }
                break;

            case ParseState.StringSequenceEscape:
                if (c == '\\')
                {
                    _controlBuffer.Clear();
                    _state = ParseState.Ground;
                }
                else
                {
                    _controlBuffer.Clear();
                    _state = ParseState.Ground;
                }
                break;
        }
    }

    private void ProcessGround(char c)
    {
        switch (c)
        {
            case '\x1B':
                _state = ParseState.Escape;
                return;

            case '\r':
                _cursorColumn = 0;
                return;

            case '\n':
                _completedLines.Add(MaterializeLine(_currentLine));
                _currentLine.Clear();
                _cursorColumn = 0;
                return;

            case '\b':
                if (_cursorColumn > 0)
                {
                    _cursorColumn--;
                }
                return;

            case '\t':
                WriteCell('\t');
                return;

            default:
                // Strip remaining C0 control characters (BEL, NUL, etc.) while keeping printable/Unicode text.
                if (c < 0x20 || c == 0x7F) return;
                WriteCell(c);
                return;
        }
    }

    private void ProcessEscape(char c)
    {
        switch (c)
        {
            case '[':
                _controlBuffer.Clear();
                _state = ParseState.Csi;
                break;

            case ']':
                _controlBuffer.Clear();
                _state = ParseState.Osc;
                break;

            case 'P': // DCS
            case 'X': // SOS
            case '^': // PM
            case '_': // APC
                _controlBuffer.Clear();
                _state = ParseState.StringSequence;
                break;

            case >= (char)0x20 and <= (char)0x2F:
                _state = ParseState.EscapeIntermediate;
                break;

            case '\x1B':
                _state = ParseState.Escape;
                break;

            default:
                // 2-byte ESC sequence (e.g. ESC 7, ESC 8, ESC =, ESC >, ESC c): consume and return to ground.
                _state = ParseState.Ground;
                break;
        }
    }

    private void ProcessCsi(char c)
    {
        if (c is >= (char)0x40 and <= (char)0x7E)
        {
            var parameters = _controlBuffer.ToString();
            _controlBuffer.Clear();
            _state = ParseState.Ground;
            DispatchCsi(parameters, c);
            return;
        }

        if (c == '\x1B')
        {
            _controlBuffer.Clear();
            _state = ParseState.Escape;
            return;
        }

        if (c < 0x20)
        {
            // Embedded C0 control inside CSI: execute newline/CR gracefully without aborting state.
            if (c is '\n' or '\r' or '\b') ProcessGround(c);
            return;
        }

        if (_controlBuffer.Length < MaxControlBufferLength)
        {
            _controlBuffer.Append(c);
        }
        else
        {
            _controlBuffer.Clear();
            _state = ParseState.Ground;
        }
    }

    private void DispatchCsi(string rawParams, char finalByte)
    {
        switch (finalByte)
        {
            case 'm':
                ApplySgr(rawParams);
                break;

            case 'K':
                ApplyEraseInLine(rawParams);
                break;

            case 'G':
                ApplyCursorHorizontalAbsolute(rawParams);
                break;

            default:
                // Unsupported CSI sequences (cursor movement, private modes, etc.) are gracefully stripped.
                break;
        }
    }

    private void ApplyEraseInLine(string rawParams)
    {
        var mode = ParseSingleParam(rawParams, defaultValue: 0);
        switch (mode)
        {
            case 0:
                if (_cursorColumn < _currentLine.Count)
                {
                    _currentLine.RemoveRange(_cursorColumn, _currentLine.Count - _cursorColumn);
                }
                break;

            case 1:
                var end = Math.Min(_cursorColumn + 1, _currentLine.Count);
                for (var i = 0; i < end; i++)
                {
                    _currentLine[i] = new Cell(' ', _currentStyle);
                }
                break;

            case 2:
                _currentLine.Clear();
                _cursorColumn = 0;
                break;
        }
    }

    private void ApplyCursorHorizontalAbsolute(string rawParams)
    {
        var col = ParseSingleParam(rawParams, defaultValue: 1);
        _cursorColumn = Math.Max(0, col - 1);
    }

    private void ApplySgr(string rawParams)
    {
        if (rawParams.Length == 0)
        {
            _currentStyle = default;
            return;
        }

        // Reject private/intermediate SGR extensions (e.g. `?` or `>`) gracefully.
        foreach (var ch in rawParams)
        {
            if (ch is not (>= '0' and <= '9' or ';' or ':'))
            {
                return;
            }
        }

        var segments = rawParams.Split(';');
        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (seg.Contains(':'))
            {
                ApplyColonSgr(seg);
                continue;
            }

            var code = seg.Length == 0 ? 0 : ParseNonNegativeInt(seg);
            if (code < 0) continue;

            switch (code)
            {
                case 0:
                    _currentStyle = default;
                    break;
                case 1:
                    _currentStyle = _currentStyle with { Bold = true };
                    break;
                case 2:
                    _currentStyle = _currentStyle with { Dim = true };
                    break;
                case 3:
                    _currentStyle = _currentStyle with { Italic = true };
                    break;
                case 4:
                    _currentStyle = _currentStyle with { Underline = true };
                    break;
                case 7:
                    _currentStyle = _currentStyle with { Inverse = true };
                    break;
                case 22:
                    _currentStyle = _currentStyle with { Bold = false, Dim = false };
                    break;
                case 23:
                    _currentStyle = _currentStyle with { Italic = false };
                    break;
                case 24:
                    _currentStyle = _currentStyle with { Underline = false };
                    break;
                case 27:
                    _currentStyle = _currentStyle with { Inverse = false };
                    break;

                case >= 30 and <= 37:
                    _currentStyle = _currentStyle with { ForegroundArgb = Standard16Palette[code - 30] };
                    break;
                case 38:
                    i = ParseExtendedColor(segments, i, isBackground: false);
                    break;
                case 39:
                    _currentStyle = _currentStyle with { ForegroundArgb = null };
                    break;

                case >= 40 and <= 47:
                    _currentStyle = _currentStyle with { BackgroundArgb = Standard16Palette[code - 40] };
                    break;
                case 48:
                    i = ParseExtendedColor(segments, i, isBackground: true);
                    break;
                case 49:
                    _currentStyle = _currentStyle with { BackgroundArgb = null };
                    break;

                case >= 90 and <= 97:
                    _currentStyle = _currentStyle with { ForegroundArgb = Standard16Palette[8 + (code - 90)] };
                    break;
                case >= 100 and <= 107:
                    _currentStyle = _currentStyle with { BackgroundArgb = Standard16Palette[8 + (code - 100)] };
                    break;
            }
        }
    }

    private void ApplyColonSgr(string segment)
    {
        var parts = segment.Split(':');
        if (parts.Length < 3) return;
        var head = ParseNonNegativeInt(parts[0]);
        if (head is not (38 or 48)) return;

        var isBackground = head == 48;
        var mode = ParseNonNegativeInt(parts[1]);

        if (mode == 5)
        {
            var idx = ParseNonNegativeInt(parts[2]);
            if (idx >= 0)
            {
                SetExtendedColor(GetPaletteColor(idx), isBackground);
            }
        }
        else if (mode == 2)
        {
            // ISO-8613-3 allows `38:2:colorspace:r:g:b` (6 parts) or `38:2:r:g:b` (5 parts).
            var offset = parts.Length >= 6 ? 3 : 2;
            if (parts.Length >= offset + 3)
            {
                var r = ParseNonNegativeInt(parts[offset]);
                var g = ParseNonNegativeInt(parts[offset + 1]);
                var b = ParseNonNegativeInt(parts[offset + 2]);
                if (r >= 0 && g >= 0 && b >= 0)
                {
                    SetExtendedColor(MakeRgb((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255)), isBackground);
                }
            }
        }
    }

    private int ParseExtendedColor(string[] segments, int index, bool isBackground)
    {
        if (index + 1 >= segments.Length) return index;
        var mode = ParseNonNegativeInt(segments[index + 1]);

        if (mode == 5)
        {
            if (index + 2 >= segments.Length) return segments.Length - 1;
            var paletteIndex = ParseNonNegativeInt(segments[index + 2]);
            if (paletteIndex >= 0)
            {
                SetExtendedColor(GetPaletteColor(paletteIndex), isBackground);
            }
            return index + 2;
        }

        if (mode == 2)
        {
            if (index + 4 >= segments.Length) return segments.Length - 1;
            var r = ParseNonNegativeInt(segments[index + 2]);
            var g = ParseNonNegativeInt(segments[index + 3]);
            var b = ParseNonNegativeInt(segments[index + 4]);
            if (r >= 0 && g >= 0 && b >= 0)
            {
                SetExtendedColor(
                    MakeRgb(
                        (byte)Math.Clamp(r, 0, 255),
                        (byte)Math.Clamp(g, 0, 255),
                        (byte)Math.Clamp(b, 0, 255)),
                    isBackground);
            }
            return index + 4;
        }

        return index;
    }

    private void SetExtendedColor(uint argb, bool isBackground)
    {
        _currentStyle = isBackground
            ? _currentStyle with { BackgroundArgb = argb }
            : _currentStyle with { ForegroundArgb = argb };
    }

    private void WriteCell(char c)
    {
        while (_currentLine.Count < _cursorColumn)
        {
            _currentLine.Add(new Cell(' ', default));
        }

        var cell = new Cell(c, _currentStyle);
        if (_cursorColumn < _currentLine.Count)
        {
            _currentLine[_cursorColumn] = cell;
        }
        else
        {
            _currentLine.Add(cell);
        }

        _cursorColumn++;
    }

    private static AnsiLine MaterializeLine(List<Cell> cells)
    {
        if (cells.Count == 0)
        {
            return new AnsiLine([]);
        }

        var spans = new List<AnsiSpan>();
        var textBuilder = new StringBuilder();
        var activeResolved = ResolveSpanStyle(cells[0].Style);

        foreach (var cell in cells)
        {
            var resolved = ResolveSpanStyle(cell.Style);
            if (resolved != activeResolved)
            {
                spans.Add(CreateSpan(textBuilder.ToString(), activeResolved));
                textBuilder.Clear();
                activeResolved = resolved;
            }
            textBuilder.Append(cell.Char);
        }

        if (textBuilder.Length > 0)
        {
            spans.Add(CreateSpan(textBuilder.ToString(), activeResolved));
        }

        return new AnsiLine(spans);
    }

    private readonly record struct ResolvedSpanStyle(
        uint? ForegroundArgb,
        uint? BackgroundArgb,
        bool Bold,
        bool Italic,
        bool Underline,
        bool Dim);

    private static ResolvedSpanStyle ResolveSpanStyle(CellStyle style)
    {
        var fg = style.ForegroundArgb;
        var bg = style.BackgroundArgb;

        if (style.Inverse)
        {
            var effectiveFg = fg ?? DefaultForegroundArgb;
            var effectiveBg = bg ?? DefaultBackgroundArgb;
            fg = effectiveBg;
            bg = effectiveFg;
        }

        if (style.Dim)
        {
            var baseFg = fg ?? DefaultForegroundArgb;
            fg = (baseFg & 0x00FFFFFFu) | DimAlphaMask;
        }

        return new ResolvedSpanStyle(fg, bg, style.Bold, style.Italic, style.Underline, style.Dim);
    }

    private static AnsiSpan CreateSpan(string text, ResolvedSpanStyle style) =>
        new(text, style.ForegroundArgb, style.BackgroundArgb, style.Bold, style.Italic, style.Underline)
        {
            Dim = style.Dim,
        };

    private static int ParseSingleParam(string rawParams, int defaultValue)
    {
        if (string.IsNullOrEmpty(rawParams)) return defaultValue;
        var sep = rawParams.IndexOf(';');
        var first = sep >= 0 ? rawParams[..sep] : rawParams;
        if (first.Length == 0) return defaultValue;
        var parsed = ParseNonNegativeInt(first);
        return parsed >= 0 ? parsed : defaultValue;
    }

    private static int ParseNonNegativeInt(string value)
    {
        if (value.Length == 0) return -1;
        var result = 0;
        foreach (var ch in value)
        {
            if (ch is < '0' or > '9') return -1;
            if (result > 100_000) continue;
            result = result * 10 + (ch - '0');
        }
        return result;
    }

    private static uint MakeRgb(byte r, byte g, byte b) =>
        0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
}
