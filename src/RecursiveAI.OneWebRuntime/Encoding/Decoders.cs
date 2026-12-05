using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Encoding;

/// <summary>
/// A decoder of the Encoding Standard (§4.3, §10-§14), written as the spec's per-byte handlers. A handler returns a code point (zero or
/// more), <see cref="Continue"/>, <see cref="Finished"/> or <see cref="Error"/>, and may prepend bytes to the stream to be read again.
/// State survives between <see cref="Run"/> calls, which is what streaming decode needs.
/// </summary>
internal abstract class EncodingDecoder
{
    /// <summary>No code point yet; read the next byte.</summary>
    protected const int Continue = -1;

    /// <summary>The end of the stream was handled.</summary>
    protected const int Finished = -2;

    /// <summary>A decoding error.</summary>
    protected const int Error = -3;

    /// <summary>Two code points: the first is in <see cref="Second"/>'s companion; see <see cref="Pair"/>.</summary>
    protected const int Pair = -4;

    /// <summary>The end-of-stream token.</summary>
    protected const int EndOfStream = -1;

    private readonly Stack<int> _prepended = new();

    /// <summary>The two code points of a <see cref="Pair"/> result.</summary>
    protected int PairFirst;

    /// <summary>The second code point of a <see cref="Pair"/> result.</summary>
    protected int Second;

    /// <summary>Handles one byte (0-255) or <see cref="EndOfStream"/>.</summary>
    protected abstract int Handle(int b);

    /// <summary>Pushes bytes in front of the rest of the stream; an end-of-stream token is dropped as the spec says.</summary>
    protected void Prepend(params int[] bytes)
    {
        for (int i = bytes.Length - 1; i >= 0; i--)
        {
            if (bytes[i] != EndOfStream)
            {
                _prepended.Push(bytes[i]);
            }
        }
    }

    /// <summary>
    /// Decodes <paramref name="input"/>, appending to <paramref name="output"/>. With <paramref name="flush"/> the end of the stream is
    /// handled, so an incomplete sequence at the end is an error. With <paramref name="fatal"/> the first error throws a TypeError.
    /// </summary>
    internal void Run(ReadOnlySpan<byte> input, bool flush, bool fatal, StringBuilder output)
    {
        int i = 0;
        while (true)
        {
            int token;
            if (_prepended.Count > 0)
            {
                token = _prepended.Pop();
            }
            else if (i < input.Length)
            {
                token = input[i++];
            }
            else if (flush)
            {
                token = EndOfStream;
            }
            else
            {
                return;
            }

            int result = Handle(token);
            switch (result)
            {
                case Continue:
                    break;
                case Finished:
                    return;
                case Error:
                    if (fatal)
                    {
                        throw new WebApiException(WebErrorKind.TypeError, "TextDecoder: the encoded data was not valid for this encoding");
                    }

                    output.Append('\uFFFD');
                    break;
                case Pair:
                    output.Append(char.ConvertFromUtf32(PairFirst));
                    output.Append(char.ConvertFromUtf32(Second));
                    break;
                default:
                    AppendCodePoint(output, result);
                    break;
            }
        }
    }

    private static void AppendCodePoint(StringBuilder sb, int cp)
    {
        if (cp < 0x10000)
        {
            sb.Append((char)cp);
        }
        else
        {
            sb.Append(char.ConvertFromUtf32(cp));
        }
    }

    /// <summary>Whether the byte is an ASCII byte (0x00-0x7F).</summary>
    protected static bool IsAscii(int b) => b is >= 0 and <= 0x7F;

    /// <summary>Whether <paramref name="b"/> is in the inclusive range.</summary>
    protected static bool In(int b, int lo, int hi) => b >= lo && b <= hi;
}

/// <summary>UTF-8 decoder (§9.1.1).</summary>
internal sealed class Utf8Decoder : EncodingDecoder
{
    private int _codePoint;
    private int _bytesSeen;
    private int _bytesNeeded;
    private int _lower = 0x80;
    private int _upper = 0xBF;

    protected override int Handle(int b)
    {
        if (b == EndOfStream)
        {
            if (_bytesNeeded != 0)
            {
                _bytesNeeded = 0;
                return Error;
            }

            return Finished;
        }

        if (_bytesNeeded == 0)
        {
            if (IsAscii(b))
            {
                return b;
            }

            if (In(b, 0xC2, 0xDF))
            {
                _bytesNeeded = 1;
                _codePoint = b & 0x1F;
            }
            else if (In(b, 0xE0, 0xEF))
            {
                if (b == 0xE0)
                {
                    _lower = 0xA0;
                }

                if (b == 0xED)
                {
                    _upper = 0x9F;
                }

                _bytesNeeded = 2;
                _codePoint = b & 0xF;
            }
            else if (In(b, 0xF0, 0xF4))
            {
                if (b == 0xF0)
                {
                    _lower = 0x90;
                }

                if (b == 0xF4)
                {
                    _upper = 0x8F;
                }

                _bytesNeeded = 3;
                _codePoint = b & 0x7;
            }
            else
            {
                return Error;
            }

            return Continue;
        }

        if (!In(b, _lower, _upper))
        {
            _codePoint = _bytesNeeded = _bytesSeen = 0;
            _lower = 0x80;
            _upper = 0xBF;
            Prepend(b);
            return Error;
        }

        _lower = 0x80;
        _upper = 0xBF;
        _codePoint = (_codePoint << 6) | (b & 0x3F);
        _bytesSeen++;
        if (_bytesSeen != _bytesNeeded)
        {
            return Continue;
        }

        int cp = _codePoint;
        _codePoint = _bytesNeeded = _bytesSeen = 0;
        return cp;
    }
}

/// <summary>Single-byte decoder (§10.1).</summary>
internal sealed class SingleByteDecoder(int[] index) : EncodingDecoder
{
    protected override int Handle(int b)
    {
        if (b == EndOfStream)
        {
            return Finished;
        }

        if (IsAscii(b))
        {
            return b;
        }

        int cp = index[b - 0x80];
        return cp < 0 ? Error : cp;
    }
}

/// <summary>gb18030 decoder (§11.2.1); GBK uses it too.</summary>
internal sealed class Gb18030Decoder : EncodingDecoder
{
    private static int[]? s_index;
    private static int[]? s_ranges;
    private int _first;
    private int _second;
    private int _third;

    protected override int Handle(int b)
    {
        if (b == EndOfStream && (_first | _second | _third) != 0)
        {
            _first = _second = _third = 0;
            return Error;
        }

        if (b == EndOfStream)
        {
            return Finished;
        }

        if (_third != 0)
        {
            if (!In(b, 0x30, 0x39))
            {
                Prepend(_second, _third, b);
                _first = _second = _third = 0;
                return Error;
            }

            int pointer = ((_first - 0x81) * (10 * 126 * 10)) + ((_second - 0x30) * (10 * 126)) + ((_third - 0x81) * 10) + b - 0x30;
            _first = _second = _third = 0;
            int cp = RangesCodePoint(pointer);
            return cp < 0 ? Error : cp;
        }

        if (_second != 0)
        {
            if (In(b, 0x81, 0xFE))
            {
                _third = b;
                return Continue;
            }

            Prepend(_second, b);
            _first = _second = 0;
            return Error;
        }

        if (_first != 0)
        {
            if (In(b, 0x30, 0x39))
            {
                _second = b;
                return Continue;
            }

            int lead = _first;
            _first = 0;
            int pointer = -1;
            int offset = b < 0x7F ? 0x40 : 0x41;
            if (In(b, 0x40, 0x7E) || In(b, 0x80, 0xFE))
            {
                pointer = ((lead - 0x81) * 190) + (b - offset);
            }

            s_index ??= EncodingIndexes.Get("gb18030");
            int cp = pointer >= 0 && pointer < s_index.Length ? s_index[pointer] : -1;
            if (cp < 0 && IsAscii(b))
            {
                Prepend(b);
            }

            return cp < 0 ? Error : cp;
        }

        if (IsAscii(b))
        {
            return b;
        }

        if (b == 0x80)
        {
            return 0x20AC;
        }

        if (In(b, 0x81, 0xFE))
        {
            _first = b;
            return Continue;
        }

        return Error;
    }

    /// <summary>The index gb18030 ranges code point for a pointer (§9.2): null outside the defined ranges.</summary>
    private static int RangesCodePoint(int pointer)
    {
        if ((pointer > 39419 && pointer < 189000) || pointer > 1237575)
        {
            return -1;
        }

        if (pointer == 7457)
        {
            return 0xE7C7;
        }

        s_ranges ??= EncodingIndexes.Get("gb18030-ranges");
        int best = 0;
        for (int i = 0; i < s_ranges.Length; i += 2)
        {
            if (s_ranges[i] <= pointer)
            {
                best = i;
            }
            else
            {
                break;
            }
        }

        return s_ranges[best + 1] + pointer - s_ranges[best];
    }
}

/// <summary>Big5 decoder (§12.1.1).</summary>
internal sealed class Big5Decoder : EncodingDecoder
{
    private static int[]? s_index;
    private int _lead;

    protected override int Handle(int b)
    {
        if (b == EndOfStream && _lead != 0)
        {
            _lead = 0;
            return Error;
        }

        if (b == EndOfStream)
        {
            return Finished;
        }

        if (_lead != 0)
        {
            int lead = _lead;
            _lead = 0;
            int pointer = -1;
            int offset = b < 0x7F ? 0x40 : 0x62;
            if (In(b, 0x40, 0x7E) || In(b, 0xA1, 0xFE))
            {
                pointer = ((lead - 0x81) * 157) + (b - offset);
            }

            switch (pointer)
            {
                case 1133:
                    PairFirst = 0x00CA;
                    Second = 0x0304;
                    return Pair;
                case 1135:
                    PairFirst = 0x00CA;
                    Second = 0x030C;
                    return Pair;
                case 1164:
                    PairFirst = 0x00EA;
                    Second = 0x0304;
                    return Pair;
                case 1166:
                    PairFirst = 0x00EA;
                    Second = 0x030C;
                    return Pair;
            }

            s_index ??= EncodingIndexes.Get("big5");
            int cp = pointer >= 0 && pointer < s_index.Length ? s_index[pointer] : -1;
            if (cp < 0 && IsAscii(b))
            {
                Prepend(b);
            }

            return cp < 0 ? Error : cp;
        }

        if (IsAscii(b))
        {
            return b;
        }

        if (In(b, 0x81, 0xFE))
        {
            _lead = b;
            return Continue;
        }

        return Error;
    }
}

/// <summary>EUC-JP decoder (§13.1.1).</summary>
internal sealed class EucJpDecoder : EncodingDecoder
{
    private static int[]? s_jis0208;
    private static int[]? s_jis0212;
    private bool _jis0212;
    private int _lead;

    protected override int Handle(int b)
    {
        if (b == EndOfStream && _lead != 0)
        {
            _lead = 0;
            return Error;
        }

        if (b == EndOfStream)
        {
            return Finished;
        }

        if (_lead == 0x8E && In(b, 0xA1, 0xDF))
        {
            _lead = 0;
            return 0xFF61 - 0xA1 + b;
        }

        if (_lead == 0x8F && In(b, 0xA1, 0xFE))
        {
            _jis0212 = true;
            _lead = b;
            return Continue;
        }

        if (_lead != 0)
        {
            int lead = _lead;
            _lead = 0;
            int cp = -1;
            if (In(lead, 0xA1, 0xFE) && In(b, 0xA1, 0xFE))
            {
                int[] index = _jis0212 ? s_jis0212 ??= EncodingIndexes.Get("jis0212") : s_jis0208 ??= EncodingIndexes.Get("jis0208");
                int pointer = ((lead - 0xA1) * 94) + b - 0xA1;
                cp = pointer < index.Length ? index[pointer] : -1;
            }

            _jis0212 = false;
            if (cp < 0 && IsAscii(b))
            {
                Prepend(b);
            }

            return cp < 0 ? Error : cp;
        }

        if (IsAscii(b))
        {
            return b;
        }

        if (b == 0x8E || b == 0x8F || In(b, 0xA1, 0xFE))
        {
            _lead = b;
            return Continue;
        }

        return Error;
    }
}

/// <summary>Shift_JIS decoder (§13.3.1).</summary>
internal sealed class ShiftJisDecoder : EncodingDecoder
{
    private static int[]? s_index;
    private int _lead;

    protected override int Handle(int b)
    {
        if (b == EndOfStream && _lead != 0)
        {
            _lead = 0;
            return Error;
        }

        if (b == EndOfStream)
        {
            return Finished;
        }

        if (_lead != 0)
        {
            int lead = _lead;
            _lead = 0;
            int pointer = -1;
            int offset = b < 0x7F ? 0x40 : 0x41;
            int leadOffset = lead < 0xA0 ? 0x81 : 0xC1;
            if (In(b, 0x40, 0x7E) || In(b, 0x80, 0xFC))
            {
                pointer = ((lead - leadOffset) * 188) + b - offset;
            }

            if (In(pointer, 8836, 10715))
            {
                return 0xE000 - 8836 + pointer;
            }

            s_index ??= EncodingIndexes.Get("jis0208");
            int cp = pointer >= 0 && pointer < s_index.Length ? s_index[pointer] : -1;
            if (cp < 0 && IsAscii(b))
            {
                Prepend(b);
            }

            return cp < 0 ? Error : cp;
        }

        if (IsAscii(b) || b == 0x80)
        {
            return b;
        }

        if (In(b, 0xA1, 0xDF))
        {
            return 0xFF61 - 0xA1 + b;
        }

        if (In(b, 0x81, 0x9F) || In(b, 0xE0, 0xFC))
        {
            _lead = b;
            return Continue;
        }

        return Error;
    }
}

/// <summary>EUC-KR decoder (§14.1.1).</summary>
internal sealed class EucKrDecoder : EncodingDecoder
{
    private static int[]? s_index;
    private int _lead;

    protected override int Handle(int b)
    {
        if (b == EndOfStream && _lead != 0)
        {
            _lead = 0;
            return Error;
        }

        if (b == EndOfStream)
        {
            return Finished;
        }

        if (_lead != 0)
        {
            int lead = _lead;
            _lead = 0;
            int pointer = -1;
            if (In(b, 0x41, 0xFE))
            {
                pointer = ((lead - 0x81) * 190) + (b - 0x41);
            }

            s_index ??= EncodingIndexes.Get("euc-kr");
            int cp = pointer >= 0 && pointer < s_index.Length ? s_index[pointer] : -1;
            if (cp < 0 && IsAscii(b))
            {
                Prepend(b);
            }

            return cp < 0 ? Error : cp;
        }

        if (IsAscii(b))
        {
            return b;
        }

        if (In(b, 0x81, 0xFE))
        {
            _lead = b;
            return Continue;
        }

        return Error;
    }
}

/// <summary>ISO-2022-JP decoder (§13.2.1).</summary>
internal sealed class Iso2022JpDecoder : EncodingDecoder
{
    private enum State
    {
        Ascii,
        Roman,
        Katakana,
        LeadByte,
        TrailByte,
        EscapeStart,
        Escape,
    }

    private static int[]? s_index;
    private State _state = State.Ascii;
    private State _outputState = State.Ascii;
    private int _lead;
    private bool _output;

    protected override int Handle(int b)
    {
        switch (_state)
        {
            case State.Ascii:
                if (b == 0x1B)
                {
                    _state = State.EscapeStart;
                    return Continue;
                }

                if (In(b, 0, 0x7F) && b is not (0x0E or 0x0F))
                {
                    _output = false;
                    return b;
                }

                if (b == EndOfStream)
                {
                    return Finished;
                }

                _output = false;
                return Error;

            case State.Roman:
                if (b == 0x1B)
                {
                    _state = State.EscapeStart;
                    return Continue;
                }

                if (b == 0x5C)
                {
                    _output = false;
                    return 0xA5;
                }

                if (b == 0x7E)
                {
                    _output = false;
                    return 0x203E;
                }

                if (In(b, 0, 0x7F) && b is not (0x0E or 0x0F))
                {
                    _output = false;
                    return b;
                }

                if (b == EndOfStream)
                {
                    return Finished;
                }

                _output = false;
                return Error;

            case State.Katakana:
                if (b == 0x1B)
                {
                    _state = State.EscapeStart;
                    return Continue;
                }

                if (In(b, 0x21, 0x5F))
                {
                    _output = false;
                    return 0xFF61 - 0x21 + b;
                }

                if (b == EndOfStream)
                {
                    return Finished;
                }

                _output = false;
                return Error;

            case State.LeadByte:
                if (b == 0x1B)
                {
                    _state = State.EscapeStart;
                    return Continue;
                }

                if (In(b, 0x21, 0x7E))
                {
                    _output = false;
                    _lead = b;
                    _state = State.TrailByte;
                    return Continue;
                }

                if (b == EndOfStream)
                {
                    return Finished;
                }

                _output = false;
                return Error;

            case State.TrailByte:
                if (b == 0x1B)
                {
                    _state = State.EscapeStart;
                    return Error;
                }

                if (In(b, 0x21, 0x7E))
                {
                    _state = State.LeadByte;
                    int pointer = ((_lead - 0x21) * 94) + b - 0x21;
                    s_index ??= EncodingIndexes.Get("jis0208");
                    int cp = pointer < s_index.Length ? s_index[pointer] : -1;
                    return cp < 0 ? Error : cp;
                }

                _state = State.LeadByte;
                if (b == EndOfStream)
                {
                    Prepend(b);
                }
                else
                {
                    Prepend(b);
                }

                return Error;

            case State.EscapeStart:
                if (b == 0x24 || b == 0x28)
                {
                    _lead = b;
                    _state = State.Escape;
                    return Continue;
                }

                Prepend(b);
                _output = false;
                _state = _outputState;
                return Error;

            default:
                {
                    int lead = _lead;
                    _lead = 0;
                    State? next = null;
                    if (lead == 0x28 && b == 0x42)
                    {
                        next = State.Ascii;
                    }
                    else if (lead == 0x28 && b == 0x4A)
                    {
                        next = State.Roman;
                    }
                    else if (lead == 0x28 && b == 0x49)
                    {
                        next = State.Katakana;
                    }
                    else if (lead == 0x24 && (b == 0x40 || b == 0x42))
                    {
                        next = State.LeadByte;
                    }

                    if (next is not null)
                    {
                        _state = _outputState = next.Value;
                        bool wasOutput = _output;
                        _output = true;
                        return wasOutput ? Error : Continue;
                    }

                    Prepend(lead, b);
                    _output = false;
                    _state = _outputState;
                    return Error;
                }
        }
    }
}

/// <summary>UTF-16 decoder (§15.1.1).</summary>
internal sealed class Utf16Decoder(bool bigEndian) : EncodingDecoder
{
    private int _leadByte = -1;
    private int _leadSurrogate = -1;

    protected override int Handle(int b)
    {
        if (b == EndOfStream && (_leadByte != -1 || _leadSurrogate != -1))
        {
            _leadByte = _leadSurrogate = -1;
            return Error;
        }

        if (b == EndOfStream)
        {
            return Finished;
        }

        if (_leadByte == -1)
        {
            _leadByte = b;
            return Continue;
        }

        int unit = bigEndian ? (_leadByte << 8) | b : (b << 8) | _leadByte;
        int first = _leadByte;
        _leadByte = -1;
        if (_leadSurrogate != -1)
        {
            int lead = _leadSurrogate;
            _leadSurrogate = -1;
            if (In(unit, 0xDC00, 0xDFFF))
            {
                return 0x10000 + ((lead - 0xD800) << 10) + (unit - 0xDC00);
            }

            Prepend(first, b);
            return Error;
        }

        if (In(unit, 0xD800, 0xDBFF))
        {
            _leadSurrogate = unit;
            return Continue;
        }

        if (In(unit, 0xDC00, 0xDFFF))
        {
            return Error;
        }

        return unit;
    }
}

/// <summary>x-user-defined decoder (§15.5.1).</summary>
internal sealed class XUserDefinedDecoder : EncodingDecoder
{
    protected override int Handle(int b)
    {
        if (b == EndOfStream)
        {
            return Finished;
        }

        return IsAscii(b) ? b : 0xF780 + b - 0x80;
    }
}

/// <summary>The replacement decoder (§10.2.1): one error for any non-empty input.</summary>
internal sealed class ReplacementDecoder : EncodingDecoder
{
    private bool _errorReturned;

    protected override int Handle(int b)
    {
        if (b == EndOfStream)
        {
            return Finished;
        }

        if (!_errorReturned)
        {
            _errorReturned = true;
            return Error;
        }

        return Continue;
    }
}
