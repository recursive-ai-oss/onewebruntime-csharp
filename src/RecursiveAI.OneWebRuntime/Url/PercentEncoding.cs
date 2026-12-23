using RecursiveAI.OneWebRuntime.Encoding;
using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>The percent-encode sets of the URL Standard (§1.3 "Percent-encoded bytes").</summary>
internal enum PercentEncodeSet
{
    /// <summary>The C0 control percent-encode set: C0 controls and everything above U+007E.</summary>
    C0Control,

    /// <summary>The fragment percent-encode set: C0 control plus space, ", &lt;, &gt; and `.</summary>
    Fragment,

    /// <summary>The query percent-encode set: C0 control plus space, ", #, &lt; and &gt;.</summary>
    Query,

    /// <summary>The special-query percent-encode set: the query set plus '.</summary>
    SpecialQuery,

    /// <summary>The path percent-encode set: the query set plus ?, ^, `, { and }.</summary>
    Path,

    /// <summary>The userinfo percent-encode set: the path set plus /, :, ;, =, @, [ to ], and |.</summary>
    UserInfo,

    /// <summary>The component percent-encode set: the userinfo set plus $ to &amp;, + and ,.</summary>
    Component,

    /// <summary>The application/x-www-form-urlencoded percent-encode set: the component set plus !, ' to ), and ~.</summary>
    FormUrlEncoded,
}

/// <summary>Percent-encoding and percent-decoding over UTF-8 (URL Standard §1.3).</summary>
internal static class PercentEncoding
{
    private const string Hex = "0123456789ABCDEF";

    /// <summary>Whether the code point is in the given percent-encode set. Every code point above U+007E is in every set.</summary>
    internal static bool InSet(int cp, PercentEncodeSet set)
    {
        if (cp <= 0x1F || cp > 0x7E)
        {
            return true;
        }

        if (set == PercentEncodeSet.C0Control)
        {
            return false;
        }

        if (set == PercentEncodeSet.Fragment)
        {
            return cp is ' ' or '"' or '<' or '>' or '`';
        }

        // The query set and every set built on it.
        bool inQuery = cp is ' ' or '"' or '#' or '<' or '>';
        if (set == PercentEncodeSet.Query)
        {
            return inQuery;
        }

        if (set == PercentEncodeSet.SpecialQuery)
        {
            return inQuery || cp == '\'';
        }

        bool inPath = inQuery || cp is '?' or '^' or '`' or '{' or '}';
        if (set == PercentEncodeSet.Path)
        {
            return inPath;
        }

        bool inUserInfo = inPath || cp is '/' or ':' or ';' or '=' or '@' or (>= '[' and <= ']') or '|';
        if (set == PercentEncodeSet.UserInfo)
        {
            return inUserInfo;
        }

        bool inComponent = inUserInfo || cp is (>= '$' and <= '&') or '+' or ',';
        if (set == PercentEncodeSet.Component)
        {
            return inComponent;
        }

        return inComponent || cp is '!' or (>= '\'' and <= ')') or '~';
    }

    /// <summary>UTF-8 percent-encodes one code point into <paramref name="sb"/> (a lone surrogate encodes as U+FFFD).</summary>
    internal static void EncodeCodePoint(StringBuilder sb, int cp, PercentEncodeSet set)
    {
        if (cp < 0x80)
        {
            if (!InSet(cp, set))
            {
                sb.Append((char)cp);
                return;
            }

            AppendByte(sb, (byte)cp);
            return;
        }

        if (cp is >= 0xD800 and <= 0xDFFF)
        {
            cp = 0xFFFD;
        }

        if (cp < 0x800)
        {
            AppendByte(sb, (byte)(0xC0 | (cp >> 6)));
            AppendByte(sb, (byte)(0x80 | (cp & 0x3F)));
        }
        else if (cp < 0x10000)
        {
            AppendByte(sb, (byte)(0xE0 | (cp >> 12)));
            AppendByte(sb, (byte)(0x80 | ((cp >> 6) & 0x3F)));
            AppendByte(sb, (byte)(0x80 | (cp & 0x3F)));
        }
        else
        {
            AppendByte(sb, (byte)(0xF0 | (cp >> 18)));
            AppendByte(sb, (byte)(0x80 | ((cp >> 12) & 0x3F)));
            AppendByte(sb, (byte)(0x80 | ((cp >> 6) & 0x3F)));
            AppendByte(sb, (byte)(0x80 | (cp & 0x3F)));
        }
    }

    /// <summary>UTF-8 percent-encodes a string (the "UTF-8 percent-encode" algorithm applied to every code point).</summary>
    internal static string EncodeString(string input, PercentEncodeSet set)
    {
        StringBuilder sb = new(input.Length + 8);
        for (int i = 0; i < input.Length; i++)
        {
            int cp = input[i];
            if (char.IsHighSurrogate(input[i]) && i + 1 < input.Length && char.IsLowSurrogate(input[i + 1]))
            {
                cp = char.ConvertToUtf32(input[i], input[i + 1]);
                i++;
            }

            EncodeCodePoint(sb, cp, set);
        }

        return sb.ToString();
    }

    /// <summary>
    /// "Percent-encode after encoding" (§1.3) in a legacy encoding: a code point it lacks becomes the percent-encoded form of its decimal
    /// numeric character reference.
    /// </summary>
    internal static string EncodeString(string input, PercentEncodeSet set, WebEncoding encoding)
    {
        StringBuilder sb = new(input.Length + 8);
        List<byte> bytes = [];
        void Flush()
        {
            EncodeBytes(sb, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bytes), set);
            bytes.Clear();
        }

        Encoders.Run(input, encoding, bytes, cp =>
        {
            Flush();
            sb.Append("%26%23").Append(cp).Append("%3B");
        });
        Flush();
        return sb.ToString();
    }

    /// <summary>Percent-encodes bytes: each byte in the set (or above 0x7E) becomes %XX.</summary>
    internal static void EncodeBytes(StringBuilder sb, ReadOnlySpan<byte> bytes, PercentEncodeSet set)
    {
        foreach (byte b in bytes)
        {
            if (InSet(b, set))
            {
                AppendByte(sb, b);
            }
            else
            {
                sb.Append((char)b);
            }
        }
    }

    internal static void AppendByte(StringBuilder sb, byte b)
    {
        sb.Append('%').Append(Hex[b >> 4]).Append(Hex[b & 15]);
    }

    internal static bool IsHex(int c) => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    internal static int HexValue(int c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

    /// <summary>Percent-decodes a string to bytes: its UTF-8 bytes with each %XX sequence replaced by the byte.</summary>
    internal static byte[] Decode(string input)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(input);
        return DecodeBytes(bytes);
    }

    /// <summary>Percent-decodes a byte sequence (URL Standard §1.3 "percent-decode").</summary>
    internal static byte[] DecodeBytes(ReadOnlySpan<byte> input)
    {
        List<byte> output = new(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            byte b = input[i];
            if (b != '%' || i + 2 >= input.Length || !IsHex(input[i + 1]) || !IsHex(input[i + 2]))
            {
                output.Add(b);
                continue;
            }

            output.Add((byte)((HexValue(input[i + 1]) << 4) | HexValue(input[i + 2])));
            i += 2;
        }

        return output.ToArray();
    }

    /// <summary>UTF-8 decode without BOM, replacing errors with U+FFFD.</summary>
    internal static string Utf8DecodeWithoutBom(ReadOnlySpan<byte> bytes) => new UTF8Encoding(false, false).GetString(bytes);

    /// <summary>Replaces lone surrogates with U+FFFD (the USVString conversion).</summary>
    internal static string ScrubSurrogates(string s)
    {
        StringBuilder? sb = null;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                sb?.Append(c).Append(s[i + 1]);
                i++;
                continue;
            }

            if (char.IsSurrogate(c))
            {
                sb ??= new StringBuilder(s, 0, i, s.Length);
                sb.Append('\uFFFD');
                continue;
            }

            sb?.Append(c);
        }

        return sb?.ToString() ?? s;
    }
}
