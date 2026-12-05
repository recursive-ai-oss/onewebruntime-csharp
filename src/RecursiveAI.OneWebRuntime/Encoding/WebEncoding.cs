using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Encoding;

/// <summary>The index tables of the Encoding Standard (§9), loaded lazily from the embedded data generated from its published indexes.</summary>
internal static class EncodingIndexes
{
    private static Dictionary<string, int[]>? s_tables;
    private static readonly object s_lock = new();

    /// <summary>The table for an index name: entry n is the code point at pointer n, or -1 when the pointer is unassigned.</summary>
    /// <remarks>"gb18030-ranges" is stored as (pointer, code point) pairs in one array.</remarks>
    internal static int[] Get(string name)
    {
        Dictionary<string, int[]> tables = s_tables ?? Load();
        return tables[name];
    }

    private static Dictionary<string, int[]> Load()
    {
        lock (s_lock)
        {
            if (s_tables is not null)
            {
                return s_tables;
            }

            Url.DataReader r = new(Url.DataReader.LoadResource("RecursiveAI.OneWebRuntime.Data.encoding-indexes.bin"));
            int count = r.Varint();
            Dictionary<string, int[]> tables = [];
            for (int i = 0; i < count; i++)
            {
                int nameLength = r.Varint();
                string name = System.Text.Encoding.ASCII.GetString(r.Bytes(nameLength));
                int n = r.Varint();
                int[] values;
                if (name == "gb18030-ranges")
                {
                    values = new int[n * 2];
                    for (int j = 0; j < n; j++)
                    {
                        values[j * 2] = r.Varint();
                        values[(j * 2) + 1] = r.Varint();
                    }
                }
                else
                {
                    values = new int[n];
                    long prev = 0;
                    for (int j = 0; j < n; j++)
                    {
                        int z = r.Varint();
                        long d = (z >> 1) ^ -(z & 1);
                        prev += d;
                        values[j] = (int)(prev - 1);
                    }
                }

                tables[name] = values;
            }

            s_tables = tables;
            return tables;
        }
    }
}

/// <summary>A named encoding of the Encoding Standard (§4.2) and the label lookup that finds it (§4.3 "get an encoding").</summary>
internal sealed class WebEncoding
{
    private static readonly Dictionary<string, WebEncoding> s_byLabel = BuildLabels();

    private WebEncoding(string name, string kind, string? index)
    {
        Name = name;
        Kind = kind;
        Index = index;
    }

    /// <summary>The encoding's name (<c>TextDecoder.encoding</c>).</summary>
    internal string Name { get; }

    /// <summary>The decoder family, such as utf-8, single-byte, gb18030, big5 or replacement.</summary>
    internal string Kind { get; }

    /// <summary>The index table a single-byte decoder uses.</summary>
    internal string? Index { get; }

    /// <summary>Whether a BOM is removed by default: UTF-8 and the two UTF-16s.</summary>
    internal bool HasBom => Kind is "utf-8" or "utf-16be" or "utf-16le";

    /// <summary>UTF-8.</summary>
    internal static WebEncoding Utf8 { get; } = s_byLabel["utf-8"];

    /// <summary>Get an encoding: trims ASCII whitespace, lower-cases and looks the label up. Null when it names nothing.</summary>
    internal static WebEncoding? ForLabel(string label)
    {
        int s = 0;
        int e = label.Length;
        while (s < e && label[s] is ' ' or '\t' or '\n' or '\f' or '\r')
        {
            s++;
        }

        while (e > s && label[e - 1] is ' ' or '\t' or '\n' or '\f' or '\r')
        {
            e--;
        }

        string key = label[s..e];
        foreach (char c in key)
        {
            if (c is >= 'A' and <= 'Z')
            {
                key = key.ToLowerInvariant();
                break;
            }
        }

        return s_byLabel.GetValueOrDefault(key);
    }

    /// <summary>Creates a decoder for this encoding (§4.3 "decoder").</summary>
    internal EncodingDecoder CreateDecoder() => Kind switch
    {
        "utf-8" => new Utf8Decoder(),
        "single-byte" => new SingleByteDecoder(EncodingIndexes.Get(Index!)),
        "gb18030" => new Gb18030Decoder(),
        "big5" => new Big5Decoder(),
        "euc-jp" => new EucJpDecoder(),
        "iso-2022-jp" => new Iso2022JpDecoder(),
        "shift_jis" => new ShiftJisDecoder(),
        "euc-kr" => new EucKrDecoder(),
        "utf-16be" => new Utf16Decoder(true),
        "utf-16le" => new Utf16Decoder(false),
        "x-user-defined" => new XUserDefinedDecoder(),
        _ => new ReplacementDecoder(),
    };

    private static Dictionary<string, WebEncoding> BuildLabels()
    {
        Dictionary<string, WebEncoding> map = [];

        void Add(string name, string kind, string? index, string labels)
        {
            WebEncoding enc = new(name, kind, index);
            foreach (string l in labels.Split(' '))
            {
                map[l] = enc;
            }
        }

        void Single(string name, string labels) => Add(name, "single-byte", name.ToLowerInvariant(), labels);

        Add("UTF-8", "utf-8", null, "unicode-1-1-utf-8 unicode11utf8 unicode20utf8 utf-8 utf8 x-unicode20utf8");
        Single("IBM866", "866 cp866 csibm866 ibm866");
        Single("ISO-8859-2", "csisolatin2 iso-8859-2 iso-ir-101 iso8859-2 iso88592 iso_8859-2 iso_8859-2:1987 l2 latin2");
        Single("ISO-8859-3", "csisolatin3 iso-8859-3 iso-ir-109 iso8859-3 iso88593 iso_8859-3 iso_8859-3:1988 l3 latin3");
        Single("ISO-8859-4", "csisolatin4 iso-8859-4 iso-ir-110 iso8859-4 iso88594 iso_8859-4 iso_8859-4:1988 l4 latin4");
        Single("ISO-8859-5", "csisolatincyrillic cyrillic iso-8859-5 iso-ir-144 iso8859-5 iso88595 iso_8859-5 iso_8859-5:1988");
        Single("ISO-8859-6", "arabic asmo-708 csiso88596e csiso88596i csisolatinarabic ecma-114 iso-8859-6 iso-8859-6-e iso-8859-6-i iso-ir-127 iso8859-6 iso88596 iso_8859-6 iso_8859-6:1987");
        Single("ISO-8859-7", "csisolatingreek ecma-118 elot_928 greek greek8 iso-8859-7 iso-ir-126 iso8859-7 iso88597 iso_8859-7 iso_8859-7:1987 sun_eu_greek");
        Single("ISO-8859-8", "csiso88598e csisolatinhebrew hebrew iso-8859-8 iso-8859-8-e iso-ir-138 iso8859-8 iso88598 iso_8859-8 iso_8859-8:1988 visual");
        Add("ISO-8859-8-I", "single-byte", "iso-8859-8", "csiso88598i iso-8859-8-i logical");
        Single("ISO-8859-10", "csisolatin6 iso-8859-10 iso-ir-157 iso8859-10 iso885910 l6 latin6");
        Single("ISO-8859-13", "iso-8859-13 iso8859-13 iso885913");
        Single("ISO-8859-14", "iso-8859-14 iso8859-14 iso885914");
        Single("ISO-8859-15", "csisolatin9 iso-8859-15 iso8859-15 iso885915 iso_8859-15 l9");
        Single("ISO-8859-16", "iso-8859-16");
        Single("KOI8-R", "cskoi8r koi koi8 koi8-r koi8_r");
        Single("KOI8-U", "koi8-ru koi8-u");
        Single("macintosh", "csmacintosh mac macintosh x-mac-roman");
        Single("windows-874", "dos-874 iso-8859-11 iso8859-11 iso885911 tis-620 windows-874");
        Single("windows-1250", "cp1250 windows-1250 x-cp1250");
        Single("windows-1251", "cp1251 windows-1251 x-cp1251");
        Single("windows-1252", "ansi_x3.4-1968 ascii cp1252 cp819 csisolatin1 ibm819 iso-8859-1 iso-ir-100 iso8859-1 iso88591 iso_8859-1 iso_8859-1:1987 l1 latin1 us-ascii windows-1252 x-cp1252");
        Single("windows-1253", "cp1253 windows-1253 x-cp1253");
        Single("windows-1254", "cp1254 csisolatin5 iso-8859-9 iso-ir-148 iso8859-9 iso88599 iso_8859-9 iso_8859-9:1989 l5 latin5 windows-1254 x-cp1254");
        Single("windows-1255", "cp1255 windows-1255 x-cp1255");
        Single("windows-1256", "cp1256 windows-1256 x-cp1256");
        Single("windows-1257", "cp1257 windows-1257 x-cp1257");
        Single("windows-1258", "cp1258 windows-1258 x-cp1258");
        Single("x-mac-cyrillic", "x-mac-cyrillic x-mac-ukrainian");
        Add("GBK", "gb18030", null, "chinese csgb2312 csiso58gb231280 gb2312 gb_2312 gb_2312-80 gbk iso-ir-58 x-gbk");
        Add("gb18030", "gb18030", null, "gb18030");
        Add("Big5", "big5", null, "big5 big5-hkscs cn-big5 csbig5 x-x-big5");
        Add("EUC-JP", "euc-jp", null, "cseucpkdfmtjapanese euc-jp x-euc-jp");
        Add("ISO-2022-JP", "iso-2022-jp", null, "csiso2022jp iso-2022-jp");
        Add("Shift_JIS", "shift_jis", null, "csshiftjis ms932 ms_kanji shift-jis shift_jis sjis windows-31j x-sjis");
        Add("EUC-KR", "euc-kr", null, "cseuckr csksc56011987 euc-kr iso-ir-149 korean ks_c_5601-1987 ks_c_5601-1989 ksc5601 ksc_5601 windows-949");
        Add("replacement", "replacement", null, "csiso2022kr hz-gb-2312 iso-2022-cn iso-2022-cn-ext iso-2022-kr replacement");
        Add("UTF-16BE", "utf-16be", null, "unicodefffe utf-16be");
        Add("UTF-16LE", "utf-16le", null, "csunicode iso-10646-ucs-2 ucs-2 unicode unicodefeff utf-16 utf-16le");
        Add("x-user-defined", "x-user-defined", null, "x-user-defined");
        return map;
    }

    /// <summary>Decodes with a fresh decoder, replacing errors with U+FFFD; optionally removes a leading BOM.</summary>
    internal string Decode(ReadOnlySpan<byte> bytes, bool stripBom)
    {
        EncodingDecoder d = CreateDecoder();
        StringBuilder sb = new(bytes.Length);
        d.Run(bytes, true, false, sb);
        if (stripBom && HasBom && sb.Length > 0 && sb[0] == '\uFEFF')
        {
            sb.Remove(0, 1);
        }

        return sb.ToString();
    }

    /// <summary>The UTF-8 decode algorithm (§4.3): remove a leading BOM, replace errors.</summary>
    internal static string Utf8Decode(ReadOnlySpan<byte> bytes) => Utf8.Decode(bytes, true);

    /// <summary>The "decode" algorithm with BOM sniffing (§4.3): a UTF-8 or UTF-16 BOM overrides <paramref name="fallback"/> and is removed.</summary>
    internal static string DecodeWithSniffing(ReadOnlySpan<byte> bytes, WebEncoding fallback)
    {
        WebEncoding enc = fallback;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            enc = Utf8;
            bytes = bytes[3..];
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            enc = ForLabel("utf-16be")!;
            bytes = bytes[2..];
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            enc = ForLabel("utf-16le")!;
            bytes = bytes[2..];
        }

        return enc.Decode(bytes, false);
    }
}
