using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>A sorted list of non-overlapping code point ranges with a small value each; lookup is a binary search.</summary>
internal sealed class RangeTable
{
    private readonly int[] _start;
    private readonly int[] _end;
    private readonly int[] _value;

    internal RangeTable(int[] start, int[] end, int[] value)
    {
        _start = start;
        _end = end;
        _value = value;
    }

    internal int Count => _start.Length;

    internal int StartAt(int i) => _start[i];

    internal int EndAt(int i) => _end[i];

    internal int ValueAt(int i) => _value[i];

    /// <summary>The index of the range containing <paramref name="cp"/>, or -1.</summary>
    internal int Find(int cp)
    {
        int lo = 0;
        int hi = _start.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (cp < _start[mid])
            {
                hi = mid - 1;
            }
            else if (cp > _end[mid])
            {
                lo = mid + 1;
            }
            else
            {
                return mid;
            }
        }

        return -1;
    }

    /// <summary>The value for <paramref name="cp"/>, or <paramref name="fallback"/> when no range holds it.</summary>
    internal int Get(int cp, int fallback = 0)
    {
        int i = Find(cp);
        return i < 0 ? fallback : _value[i];
    }
}

/// <summary>Reads the generated binary data files embedded in the assembly (LEB128 varints; see tools/data/gen-data.py).</summary>
internal sealed class DataReader
{
    private readonly byte[] _data;
    private int _pos;

    internal DataReader(byte[] data) => _data = data;

    internal static byte[] LoadResource(string name)
    {
        Assembly asm = typeof(DataReader).Assembly;
        using Stream s = asm.GetManifestResourceStream(name) ?? throw new InvalidOperationException("Missing embedded data " + name);
        using MemoryStream ms = new();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    internal int Varint()
    {
        long result = 0;
        int shift = 0;
        while (true)
        {
            byte b = _data[_pos++];
            result |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                break;
            }

            shift += 7;
        }

        return checked((int)result);
    }

    internal ReadOnlySpan<byte> Bytes(int n)
    {
        ReadOnlySpan<byte> r = _data.AsSpan(_pos, n);
        _pos += n;
        return r;
    }

    internal RangeTable Section()
    {
        int n = Varint();
        int[] s = new int[n];
        int[] e = new int[n];
        int[] v = new int[n];
        int prev = 0;
        for (int i = 0; i < n; i++)
        {
            s[i] = prev + Varint();
            e[i] = s[i] + Varint();
            v[i] = Varint();
            prev = e[i] + 1;
        }

        return new RangeTable(s, e, v);
    }
}

/// <summary>
/// The Unicode properties UTS #46 and Unicode normalization need, loaded lazily from the embedded data: the IDNA mapping table,
/// canonical decompositions and compositions, combining classes, combining marks, joining types and bidirectional classes.
/// The runtime's own tables are not used because they depend on the host's globalization mode and Unicode version.
/// </summary>
internal sealed class UnicodeData
{
    private static UnicodeData? s_instance;

    /// <summary>IDNA status codes in the mapping table.</summary>
    internal const int Valid = 0;
    internal const int Mapped = 1;
    internal const int Ignored = 2;
    internal const int Disallowed = 3;

    /// <summary>Joining types as stored: C=1 D=2 L=3 R=4 T=5.</summary>
    internal const int JoinC = 1;
    internal const int JoinD = 2;
    internal const int JoinL = 3;
    internal const int JoinR = 4;
    internal const int JoinT = 5;

    /// <summary>Bidi classes by stored index.</summary>
    internal static readonly string[] BidiNames =
        ["L", "R", "AL", "EN", "ES", "ET", "AN", "CS", "NSM", "BN", "B", "S", "WS", "ON", "LRE", "LRO", "RLE", "RLO", "PDF", "LRI", "RLI", "FSI", "PDI"];

    internal RangeTable Mapping { get; }

    internal Dictionary<int, int[]> MappingPool { get; }

    internal Dictionary<int, int[]> Decomposition { get; } = [];

    internal Dictionary<long, int> Composition { get; } = [];

    internal RangeTable Marks { get; }

    internal RangeTable CombiningClass { get; }

    internal RangeTable Joining { get; }

    internal RangeTable Bidi { get; }

    private UnicodeData()
    {
        DataReader r = new(DataReader.LoadResource("RecursiveAI.OneWebRuntime.Data.unicode-idna.bin"));
        Mapping = r.Section();
        int poolBytes = r.Varint();
        MappingPool = DecodePool(r.Bytes(poolBytes));
        int nd = r.Varint();
        int prev = 0;
        for (int i = 0; i < nd; i++)
        {
            int cp = prev + r.Varint();
            prev = cp;
            int len = r.Varint();
            int[] d = new int[len];
            for (int j = 0; j < len; j++)
            {
                d[j] = r.Varint();
            }

            Decomposition[cp] = d;
        }

        Marks = r.Section();
        CombiningClass = r.Section();
        RangeTable exclusions = r.Section();
        Joining = r.Section();
        Bidi = r.Section();
        foreach (KeyValuePair<int, int[]> kv in Decomposition)
        {
            if (kv.Value.Length == 2 && exclusions.Find(kv.Key) < 0)
            {
                Composition[((long)kv.Value[0] << 32) | (uint)kv.Value[1]] = kv.Key;
            }
        }
    }

    /// <summary>The loaded data.</summary>
    internal static UnicodeData Instance => s_instance ?? Interlocked.CompareExchange(ref s_instance, new UnicodeData(), null) ?? s_instance!;

    // The pool is a run of (length, code points...) entries; the mapping table refers to an entry by its byte offset.
    private static Dictionary<int, int[]> DecodePool(ReadOnlySpan<byte> raw)
    {
        Dictionary<int, int[]> result = [];
        int pos = 0;
        while (pos < raw.Length)
        {
            int entryStart = pos;
            int len = ReadVar(raw, ref pos);
            int[] cps = new int[len];
            for (int i = 0; i < len; i++)
            {
                cps[i] = ReadVar(raw, ref pos);
            }

            result[entryStart] = cps;
        }

        return result;
    }

    private static int ReadVar(ReadOnlySpan<byte> raw, ref int pos)
    {
        int result = 0;
        int shift = 0;
        while (true)
        {
            byte b = raw[pos++];
            result |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return result;
            }

            shift += 7;
        }
    }
}
