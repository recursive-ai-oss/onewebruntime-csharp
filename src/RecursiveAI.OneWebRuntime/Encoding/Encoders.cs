using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Encoding;

/// <summary>
/// The encoders of the Encoding Standard, for what a document in a legacy encoding sends back: form submissions and URL queries.
/// Lone surrogates are read as U+FFFD.
/// </summary>
internal static class Encoders
{
    private static readonly ConcurrentDictionary<string, Dictionary<int, int>> s_pointers = new(StringComparer.Ordinal);

    // index ISO-2022-JP katakana: the full-width form of each of U+FF61 to U+FF9F.
    private const string FullWidthKatakana =
        "。「」、・ヲァィゥェォャュョッーアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワン゛゜";

    /// <summary>"Get an output encoding" (§4.3): what is encoded for a document in <paramref name="encoding"/>; null stands for UTF-8.</summary>
    internal static WebEncoding? Output(WebEncoding? encoding) =>
        encoding is null || encoding.Kind is "utf-8" or "utf-16be" or "utf-16le" or "replacement" ? null : encoding;

    /// <summary>Encodes, writing each character the encoding lacks as a decimal numeric character reference (the "html" error mode).</summary>
    internal static byte[] Encode(string text, WebEncoding? encoding)
    {
        if (Output(encoding) is not { } legacy)
        {
            return System.Text.Encoding.UTF8.GetBytes(text);
        }

        List<byte> output = new(text.Length * 2);
        Run(text, legacy, output, cp =>
        {
            foreach (char c in "&#" + cp.ToString(CultureInfo.InvariantCulture) + ";")
            {
                output.Add((byte)c);
            }
        });
        return [.. output];
    }

    /// <summary>
    /// The encoder of a legacy encoding over a whole string: bytes go to <paramref name="output"/>, and a code point that has none goes to
    /// <paramref name="error"/>, which writes what stands for it (in ASCII) at that place.
    /// </summary>
    internal static void Run(string text, WebEncoding encoding, List<byte> output, Action<int> error)
    {
        int state = 0; // ISO-2022-JP only: 0 ASCII, 1 Roman, 2 jis0208.
        foreach (Rune rune in text.EnumerateRunes())
        {
            int cp = rune.Value;
            if (encoding.Kind == "iso-2022-jp")
            {
                Iso2022Jp(cp, ref state, output, error);
            }
            else if (cp < 0x80)
            {
                output.Add((byte)cp);
            }
            else if (!Encode(cp, encoding, output))
            {
                error(cp);
            }
        }

        if (state != 0)
        {
            output.AddRange([0x1B, 0x28, 0x42]);
        }
    }

    private static bool Encode(int cp, WebEncoding encoding, List<byte> output)
    {
        switch (encoding.Kind)
        {
            case "single-byte":
                return Single(Pointer(encoding.Index!, cp) is int p ? p + 0x80 : -1, output);
            case "x-user-defined":
                return Single(cp is >= 0xF780 and <= 0xF7FF ? cp - 0xF700 : -1, output);
            case "gb18030":
                return Gb18030(cp, encoding.Name == "GBK", output);
            case "big5":
                if (Pointer("big5", cp) is not int big5)
                {
                    return false;
                }

                return Pair((big5 / 157) + 0x81, (big5 % 157) + (big5 % 157 < 0x3F ? 0x40 : 0x62), output);
            case "euc-kr":
                return Pointer("euc-kr", cp) is int kr && Pair((kr / 190) + 0x81, (kr % 190) + 0x41, output);
            case "euc-jp":
                if (cp is 0xA5 or 0x203E)
                {
                    return Single(cp == 0xA5 ? 0x5C : 0x7E, output);
                }

                if (cp is >= 0xFF61 and <= 0xFF9F)
                {
                    return Pair(0x8E, cp - 0xFF61 + 0xA1, output);
                }

                return Pointer("jis0208", cp == 0x2212 ? 0xFF0D : cp) is int jp && Pair((jp / 94) + 0xA1, (jp % 94) + 0xA1, output);
            case "shift_jis":
                if (cp is 0x80 or 0xA5 or 0x203E)
                {
                    return Single(cp == 0x80 ? 0x80 : cp == 0xA5 ? 0x5C : 0x7E, output);
                }

                if (cp is >= 0xFF61 and <= 0xFF9F)
                {
                    return Single(cp - 0xFF61 + 0xA1, output);
                }

                if (Pointer("shift_jis", cp == 0x2212 ? 0xFF0D : cp) is not int sjis)
                {
                    return false;
                }

                int lead = sjis / 188, trail = sjis % 188;
                return Pair(lead + (lead < 0x1F ? 0x81 : 0xC1), trail + (trail < 0x3F ? 0x40 : 0x41), output);
            default:
                return false;
        }
    }

    private static bool Single(int value, List<byte> output)
    {
        if (value < 0)
        {
            return false;
        }

        output.Add((byte)value);
        return true;
    }

    private static bool Pair(int first, int second, List<byte> output)
    {
        output.Add((byte)first);
        output.Add((byte)second);
        return true;
    }

    private static bool Gb18030(int cp, bool gbk, List<byte> output)
    {
        if (cp == 0xE5E5)
        {
            return false;
        }

        if (gbk && cp == 0x20AC)
        {
            return Single(0x80, output);
        }

        // The private-use code points that GB18030-2022 keeps at their former bytes.
        int kept = cp switch
        {
            >= 0xE78D and <= 0xE793 => 0xA6D9 + (cp - 0xE78D),
            0xE794 => 0xA6EC,
            0xE795 => 0xA6ED,
            0xE796 => 0xA6F3,
            0xE81E => 0xFE59,
            0xE826 => 0xFE61,
            0xE82B => 0xFE66,
            0xE82C => 0xFE67,
            0xE832 => 0xFE6D,
            0xE843 => 0xFE7E,
            0xE854 => 0xFE90,
            0xE864 => 0xFEA0,
            _ => 0,
        };
        if (kept != 0)
        {
            return Pair(kept >> 8, kept & 0xFF, output);
        }

        if (Pointer("gb18030", cp) is int p)
        {
            return Pair((p / 190) + 0x81, (p % 190) + (p % 190 < 0x3F ? 0x40 : 0x41), output);
        }

        if (gbk)
        {
            return false;
        }

        int pointer = 7457;
        if (cp != 0xE7C7)
        {
            int[] ranges = EncodingIndexes.Get("gb18030-ranges");
            int at = 0;
            while (at + 2 < ranges.Length && ranges[at + 3] <= cp)
            {
                at += 2;
            }

            pointer = ranges[at] + cp - ranges[at + 1];
        }

        Pair((pointer / 12600) + 0x81, (pointer / 1260 % 10) + 0x30, output);
        return Pair((pointer / 10 % 126) + 0x81, (pointer % 10) + 0x30, output);
    }

    private static void Iso2022Jp(int cp, ref int state, List<byte> output, Action<int> error)
    {
        if (state != 2 && cp is 0x0E or 0x0F or 0x1B)
        {
            error(0xFFFD);
            return;
        }

        if (cp < 0x80)
        {
            // Roman is ASCII but for two bytes, so it is kept for the rest.
            if (state == 2 || (state == 1 && cp is 0x5C or 0x7E))
            {
                output.AddRange([0x1B, 0x28, 0x42]);
                state = 0;
            }

            if (cp is 0x0E or 0x0F or 0x1B)
            {
                error(0xFFFD);
                return;
            }

            output.Add((byte)cp);
            return;
        }

        if (cp is 0xA5 or 0x203E)
        {
            if (state != 1)
            {
                output.AddRange([0x1B, 0x28, 0x4A]);
                state = 1;
            }

            output.Add((byte)(cp == 0xA5 ? 0x5C : 0x7E));
            return;
        }

        int looked = cp == 0x2212 ? 0xFF0D : cp is >= 0xFF61 and <= 0xFF9F ? FullWidthKatakana[cp - 0xFF61] : cp;
        if (Pointer("jis0208", looked) is not int p)
        {
            if (state == 2)
            {
                output.AddRange([0x1B, 0x28, 0x42]);
                state = 0;
            }

            error(looked);
            return;
        }

        if (state != 2)
        {
            output.AddRange([0x1B, 0x24, 0x42]);
            state = 2;
        }

        Pair((p / 94) + 0x21, (p % 94) + 0x21, output);
    }

    // "index pointer" (§5), with the exceptions the Big5 and Shift_JIS pointers make.
    private static int? Pointer(string index, int cp) => s_pointers.GetOrAdd(index, static name =>
    {
        int[] table = EncodingIndexes.Get(name == "shift_jis" ? "jis0208" : name);
        Dictionary<int, int> map = new(table.Length);
        for (int i = name == "big5" ? (0xA1 - 0x81) * 157 : 0; i < table.Length; i++)
        {
            if (table[i] < 0 || (name == "shift_jis" && i is >= 8272 and <= 8835))
            {
                continue;
            }

            if (name == "big5" && table[i] is 0x2550 or 0x255E or 0x2561 or 0x256A or 0x5341 or 0x5345)
            {
                map[table[i]] = i;
            }
            else
            {
                map.TryAdd(table[i], i);
            }
        }

        return map;
    }).TryGetValue(cp, out int pointer) ? pointer : null;
}
