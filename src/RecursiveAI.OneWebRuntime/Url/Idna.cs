using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>Unicode normalization form C (UAX #15) over the embedded data.</summary>
internal static class Nfc
{
    private const int SBase = 0xAC00;
    private const int LBase = 0x1100;
    private const int VBase = 0x1161;
    private const int TBase = 0x11A7;
    private const int LCount = 19;
    private const int VCount = 21;
    private const int TCount = 28;
    private const int NCount = VCount * TCount;
    private const int SCount = LCount * NCount;

    /// <summary>Normalizes a list of code points to NFC.</summary>
    internal static List<int> Normalize(List<int> input)
    {
        UnicodeData data = UnicodeData.Instance;
        List<int> decomposed = new(input.Count);
        foreach (int cp in input)
        {
            Decompose(cp, decomposed, data, 0);
        }

        // Canonical ordering: stable sort of each run of non-starters by combining class.
        for (int i = 1; i < decomposed.Count; i++)
        {
            int ccc = data.CombiningClass.Get(decomposed[i]);
            if (ccc == 0)
            {
                continue;
            }

            int j = i;
            while (j > 0)
            {
                int prevCcc = data.CombiningClass.Get(decomposed[j - 1]);
                if (prevCcc <= ccc)
                {
                    break;
                }

                (decomposed[j], decomposed[j - 1]) = (decomposed[j - 1], decomposed[j]);
                j--;
            }
        }

        // Canonical composition.
        List<int> result = new(decomposed.Count);
        int starterIndex = -1;
        int lastCcc = -1;
        foreach (int cp in decomposed)
        {
            int ccc = data.CombiningClass.Get(cp);
            if (starterIndex >= 0 && (result.Count - 1 == starterIndex || lastCcc < ccc))
            {
                int composed = Compose(result[starterIndex], cp, data);
                if (composed >= 0)
                {
                    result[starterIndex] = composed;
                    continue;
                }
            }

            if (ccc == 0)
            {
                starterIndex = result.Count;
            }

            lastCcc = ccc;
            result.Add(cp);
        }

        return result;
    }

    private static void Decompose(int cp, List<int> output, UnicodeData data, int depth)
    {
        if (cp is >= SBase and < SBase + SCount)
        {
            int s = cp - SBase;
            output.Add(LBase + (s / NCount));
            output.Add(VBase + (s % NCount / TCount));
            int t = TBase + (s % TCount);
            if (t != TBase)
            {
                output.Add(t);
            }

            return;
        }

        if (depth < 8 && data.Decomposition.TryGetValue(cp, out int[]? d))
        {
            foreach (int x in d)
            {
                Decompose(x, output, data, depth + 1);
            }

            return;
        }

        output.Add(cp);
    }

    private static int Compose(int a, int b, UnicodeData data)
    {
        if (a is >= LBase and < LBase + LCount && b is >= VBase and < VBase + VCount)
        {
            return SBase + (((a - LBase) * VCount) + (b - VBase)) * TCount;
        }

        if (a is >= SBase and < SBase + SCount && (a - SBase) % TCount == 0 && b is > TBase and < TBase + TCount)
        {
            return a + (b - TBase);
        }

        return data.Composition.TryGetValue(((long)a << 32) | (uint)b, out int c) ? c : -1;
    }
}

/// <summary>Punycode (RFC 3492) encoding and decoding with bounded arithmetic.</summary>
internal static class Punycode
{
    private const int Base = 36;
    private const int TMin = 1;
    private const int TMax = 26;
    private const int Skew = 38;
    private const int Damp = 700;
    private const int InitialBias = 72;
    private const int InitialN = 128;

    private static int Adapt(int delta, int numPoints, bool first)
    {
        delta = first ? delta / Damp : delta / 2;
        delta += delta / numPoints;
        int k = 0;
        while (delta > (((Base - TMin) * TMax) / 2))
        {
            delta /= Base - TMin;
            k += Base;
        }

        return k + ((Base - TMin + 1) * delta / (delta + Skew));
    }

    private static char Digit(int d) => (char)(d < 26 ? 'a' + d : '0' + d - 26);

    /// <summary>Decodes the part after "xn--". Returns null on any error (overflow, bad digit, bad code point).</summary>
    internal static List<int>? Decode(string input)
    {
        List<int> output = [];
        int b = input.LastIndexOf('-');
        if (b > 0)
        {
            for (int j = 0; j < b; j++)
            {
                if (input[j] >= 0x80)
                {
                    return null;
                }

                output.Add(input[j]);
            }
        }

        int n = InitialN;
        int i = 0;
        int bias = InitialBias;
        int pos = b > 0 ? b + 1 : 0;
        while (pos < input.Length)
        {
            int oldi = i;
            int w = 1;
            for (int k = Base; ; k += Base)
            {
                if (pos >= input.Length)
                {
                    return null;
                }

                char c = input[pos++];
                int digit = c is >= 'a' and <= 'z' ? c - 'a' : c is >= 'A' and <= 'Z' ? c - 'A' : c is >= '0' and <= '9' ? c - '0' + 26 : -1;
                if (digit < 0)
                {
                    return null;
                }

                long inc = (long)digit * w;
                if (inc > int.MaxValue - i)
                {
                    return null;
                }

                i += (int)inc;
                int t = k <= bias ? TMin : k >= bias + TMax ? TMax : k - bias;
                if (digit < t)
                {
                    break;
                }

                long nw = (long)w * (Base - t);
                if (nw > int.MaxValue)
                {
                    return null;
                }

                w = (int)nw;
            }

            bias = Adapt(i - oldi, output.Count + 1, oldi == 0);
            long nn = n + (i / (output.Count + 1));
            if (nn > 0x10FFFF)
            {
                return null;
            }

            n = (int)nn;
            i %= output.Count + 1;
            if (n is >= 0xD800 and <= 0xDFFF)
            {
                return null;
            }

            output.Insert(i, n);
            i++;
        }

        return output;
    }

    /// <summary>Encodes code points (all labels with non-ASCII content). Returns the text after "xn--".</summary>
    internal static string Encode(List<int> input)
    {
        StringBuilder output = new();
        foreach (int c in input)
        {
            if (c < 0x80)
            {
                output.Append((char)c);
            }
        }

        int b = output.Length;
        int h = b;
        if (b > 0)
        {
            output.Append('-');
        }

        int n = InitialN;
        long delta = 0;
        int bias = InitialBias;
        while (h < input.Count)
        {
            int m = int.MaxValue;
            foreach (int c in input)
            {
                if (c >= n && c < m)
                {
                    m = c;
                }
            }

            delta += (long)(m - n) * (h + 1);
            n = m;
            foreach (int c in input)
            {
                if (c < n)
                {
                    delta++;
                }

                if (c == n)
                {
                    long q = delta;
                    for (int k = Base; ; k += Base)
                    {
                        int t = k <= bias ? TMin : k >= bias + TMax ? TMax : k - bias;
                        if (q < t)
                        {
                            break;
                        }

                        output.Append(Digit((int)(t + ((q - t) % (Base - t)))));
                        q = (q - t) / (Base - t);
                    }

                    output.Append(Digit((int)q));
                    bias = Adapt((int)delta, h + 1, h == b);
                    delta = 0;
                    h++;
                }
            }

            delta++;
            n++;
        }

        return output.ToString();
    }
}

/// <summary>
/// UTS #46 processing for the URL Standard's "domain to ASCII" (§3.3): non-transitional, CheckHyphens off, CheckBidi and CheckJoiners
/// on, UseSTD3ASCIIRules and VerifyDnsLength per <c>beStrict</c>. The runtime's IdnMapping is not used: with invariant globalization
/// it neither maps case outside ASCII nor normalizes, and with ICU its answers depend on the installed ICU version.
/// </summary>
internal static class Idna
{
    /// <summary>The domain to ASCII algorithm. Returns the ASCII domain, or null on failure.</summary>
    internal static string? DomainToAscii(string domain, bool beStrict)
    {
        string? result = ToAscii(domain, beStrict);
        return string.IsNullOrEmpty(result) ? null : result;
    }

    private static bool IsPlainAscii(string s)
    {
        foreach (char c in s)
        {
            if (c >= 0x80)
            {
                return false;
            }
        }

        return true;
    }

    private static string? ToAscii(string domain, bool beStrict)
    {
        // Fast path: ASCII input without a punycode label maps by lower-casing alone (every ASCII code point is valid or maps to
        // its lower-case letter) and needs no further checks when CheckHyphens is off.
        if (IsPlainAscii(domain) && domain.IndexOf("xn--", StringComparison.OrdinalIgnoreCase) < 0)
        {
            string lower = domain.ToLowerInvariant();
            return beStrict && !DnsLengthOk(lower) ? null : lower;
        }

        UnicodeData data = UnicodeData.Instance;
        List<int> mapped = [];
        for (int i = 0; i < domain.Length; i++)
        {
            int cp = domain[i];
            if (char.IsHighSurrogate(domain[i]) && i + 1 < domain.Length && char.IsLowSurrogate(domain[i + 1]))
            {
                cp = char.ConvertToUtf32(domain[i], domain[i + 1]);
                i++;
            }
            else if (char.IsSurrogate(domain[i]))
            {
                cp = 0xFFFD;
            }

            int idx = data.Mapping.Find(cp);
            int value = idx < 0 ? UnicodeData.Disallowed : data.Mapping.ValueAt(idx);
            switch (value & 3)
            {
                case UnicodeData.Valid:
                    mapped.Add(cp);
                    break;
                case UnicodeData.Mapped:
                    mapped.AddRange(data.MappingPool[value >> 2]);
                    break;
                case UnicodeData.Ignored:
                    break;
                default:
                    return null;
            }
        }

        List<int> normalized = Nfc.Normalize(mapped);
        List<List<int>> labels = [[]];
        foreach (int cp in normalized)
        {
            if (cp == '.')
            {
                labels.Add([]);
            }
            else
            {
                labels[^1].Add(cp);
            }
        }

        // Convert and validate each label (UTS #46 §4 processing step 4).
        bool anyRtl = false;
        for (int i = 0; i < labels.Count; i++)
        {
            List<int> label = labels[i];
            if (StartsWithXn(label))
            {
                string? rest = AsciiString(label, 4);
                if (rest is null)
                {
                    return null;
                }

                List<int>? decoded = Punycode.Decode(rest);
                if (decoded is null || decoded.Count == 0 || AllAscii(decoded))
                {
                    return null;
                }

                label = decoded;
                labels[i] = decoded;
            }

            if (!ValidLabel(label, data))
            {
                return null;
            }

            if (HasRtl(label, data))
            {
                anyRtl = true;
            }
        }

        if (anyRtl)
        {
            foreach (List<int> label in labels)
            {
                if (!BidiOk(label, data))
                {
                    return null;
                }
            }
        }

        StringBuilder sb = new();
        for (int i = 0; i < labels.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('.');
            }

            List<int> label = labels[i];
            if (AllAscii(label))
            {
                foreach (int cp in label)
                {
                    sb.Append((char)cp);
                }
            }
            else
            {
                sb.Append("xn--").Append(Punycode.Encode(label));
            }
        }

        string output = sb.ToString();
        return beStrict && !DnsLengthOk(output) ? null : output;
    }

    private static bool DnsLengthOk(string domain)
    {
        string d = domain.EndsWith('.') ? domain[..^1] : domain;
        if (d.Length is 0 or > 253)
        {
            return false;
        }

        foreach (string label in d.Split('.'))
        {
            if (label.Length is 0 or > 63)
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsWithXn(List<int> label) =>
        label.Count >= 4 && (label[0] | 0x20) == 'x' && (label[1] | 0x20) == 'n' && label[2] == '-' && label[3] == '-';

    private static string? AsciiString(List<int> label, int from)
    {
        StringBuilder sb = new();
        for (int i = from; i < label.Count; i++)
        {
            if (label[i] >= 0x80)
            {
                return null;
            }

            sb.Append((char)label[i]);
        }

        return sb.ToString();
    }

    private static bool AllAscii(List<int> label)
    {
        foreach (int cp in label)
        {
            if (cp >= 0x80)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The validity criteria of UTS #46 §4.1 for non-transitional processing with CheckHyphens off and CheckJoiners on.</summary>
    private static bool ValidLabel(List<int> label, UnicodeData data)
    {
        if (label.Count == 0)
        {
            return true;
        }

        // Criterion 1: NFC.
        List<int> nfc = Nfc.Normalize(label);
        if (nfc.Count != label.Count)
        {
            return false;
        }

        for (int i = 0; i < nfc.Count; i++)
        {
            if (nfc[i] != label[i])
            {
                return false;
            }
        }

        // Criterion 3 with CheckHyphens off: must not begin with "xn--".
        if (StartsWithXn(label))
        {
            return false;
        }

        // Criterion 5: must not begin with a combining mark.
        if (data.Marks.Find(label[0]) >= 0)
        {
            return false;
        }

        // Criterion 6: every code point valid (a mapped, ignored or disallowed one must not survive a punycode round trip).
        foreach (int cp in label)
        {
            int idx = data.Mapping.Find(cp);
            if (idx < 0 || (data.Mapping.ValueAt(idx) & 3) != UnicodeData.Valid)
            {
                return false;
            }
        }

        // Criterion 7: CheckJoiners (RFC 5892 appendix A.1 and A.2).
        for (int i = 0; i < label.Count; i++)
        {
            if (label[i] == 0x200C)
            {
                if (i > 0 && data.CombiningClass.Get(label[i - 1]) == 9)
                {
                    continue;
                }

                if (!JoinerContext(label, i, data))
                {
                    return false;
                }
            }
            else if (label[i] == 0x200D)
            {
                if (i == 0 || data.CombiningClass.Get(label[i - 1]) != 9)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool JoinerContext(List<int> label, int i, UnicodeData data)
    {
        int j = i - 1;
        while (j >= 0 && data.Joining.Get(label[j]) == UnicodeData.JoinT)
        {
            j--;
        }

        if (j < 0 || data.Joining.Get(label[j]) is not (UnicodeData.JoinL or UnicodeData.JoinD))
        {
            return false;
        }

        j = i + 1;
        while (j < label.Count && data.Joining.Get(label[j]) == UnicodeData.JoinT)
        {
            j++;
        }

        return j < label.Count && data.Joining.Get(label[j]) is UnicodeData.JoinR or UnicodeData.JoinD;
    }

    private static string BidiOf(int cp, UnicodeData data) => UnicodeData.BidiNames[data.Bidi.Get(cp)];

    private static bool HasRtl(List<int> label, UnicodeData data)
    {
        foreach (int cp in label)
        {
            if (BidiOf(cp, data) is "R" or "AL" or "AN")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The Bidi rule (RFC 5893 §2) for one label of a Bidi domain name.</summary>
    private static bool BidiOk(List<int> label, UnicodeData data)
    {
        if (label.Count == 0)
        {
            return true;
        }

        string first = BidiOf(label[0], data);
        bool rtl;
        if (first is "R" or "AL")
        {
            rtl = true;
        }
        else if (first == "L")
        {
            rtl = false;
        }
        else
        {
            return false;
        }

        bool hasEn = false;
        bool hasAn = false;
        string last = "";
        foreach (int cp in label)
        {
            string cls = BidiOf(cp, data);
            if (rtl)
            {
                if (cls is not ("R" or "AL" or "AN" or "EN" or "ES" or "CS" or "ET" or "ON" or "BN" or "NSM"))
                {
                    return false;
                }
            }
            else if (cls is not ("L" or "EN" or "ES" or "CS" or "ET" or "ON" or "BN" or "NSM"))
            {
                return false;
            }

            hasEn |= cls == "EN";
            hasAn |= cls == "AN";
            if (cls != "NSM")
            {
                last = cls;
            }
        }

        if (rtl)
        {
            return last is "R" or "AL" or "EN" or "AN" && !(hasEn && hasAn);
        }

        return last is "L" or "EN";
    }
}
