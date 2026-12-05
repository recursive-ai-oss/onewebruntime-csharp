using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>
/// The URL Standard's host parser and the IPv4 and IPv6 parsers and serializers (§3). A host is kept in its serialized form: a domain
/// or opaque host as written, an IPv4 address as dotted decimal, an IPv6 address in square brackets, the empty host as "".
/// </summary>
internal static class HostParser
{
    /// <summary>Whether the code point is a forbidden host code point (§3.1).</summary>
    internal static bool IsForbiddenHost(int c) =>
        c is 0 or 9 or 0xA or 0xD or ' ' or '#' or '/' or ':' or '<' or '>' or '?' or '@' or '[' or '\\' or ']' or '^' or '|';

    /// <summary>Whether the code point is a forbidden domain code point (§3.1).</summary>
    internal static bool IsForbiddenDomain(int c) => IsForbiddenHost(c) || c <= 0x1F || c == '%' || c == 0x7F;

    /// <summary>The host parser (§3.5). Returns the serialized host, or null on failure.</summary>
    internal static string? Parse(string input, bool isOpaque)
    {
        if (input.Length > 0 && input[0] == '[')
        {
            if (input[^1] != ']')
            {
                return null;
            }

            string? v6 = ParseIpv6(input.Substring(1, input.Length - 2));
            return v6 is null ? null : "[" + v6 + "]";
        }

        if (isOpaque)
        {
            return ParseOpaque(input);
        }

        string domain = PercentEncoding.Utf8DecodeWithoutBom(PercentEncoding.Decode(input));
        string? ascii = Idna.DomainToAscii(domain, false);
        if (ascii is null)
        {
            return null;
        }

        foreach (char c in ascii)
        {
            if (IsForbiddenDomain(c))
            {
                return null;
            }
        }

        if (EndsInANumber(ascii))
        {
            uint? v4 = ParseIpv4(ascii);
            return v4 is null ? null : SerializeIpv4(v4.Value);
        }

        return ascii;
    }

    /// <summary>The opaque-host parser (§3.5).</summary>
    internal static string? ParseOpaque(string input)
    {
        foreach (char c in input)
        {
            if (IsForbiddenHost(c))
            {
                return null;
            }
        }

        return PercentEncoding.EncodeString(input, PercentEncodeSet.C0Control);
    }

    /// <summary>The "ends in a number" checker (§3.5).</summary>
    internal static bool EndsInANumber(string input)
    {
        List<string> parts = [.. input.Split('.')];
        if (parts[^1].Length == 0)
        {
            if (parts.Count == 1)
            {
                return false;
            }

            parts.RemoveAt(parts.Count - 1);
        }

        string last = parts[^1];
        if (last.Length > 0 && IsAllAsciiDigits(last))
        {
            return true;
        }

        return ParseIpv4Number(last, out _);
    }

    private static bool IsAllAsciiDigits(string s)
    {
        foreach (char c in s)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The IPv4 number parser (§3.5). Values beyond 2^40 saturate: every caller rejects anything above 2^32 anyway.</summary>
    private static bool ParseIpv4Number(string input, out ulong value)
    {
        value = 0;
        if (input.Length == 0)
        {
            return false;
        }

        int radix = 10;
        ReadOnlySpan<char> s = input;
        if (s.Length >= 2 && s[0] == '0' && (s[1] == 'x' || s[1] == 'X'))
        {
            s = s[2..];
            radix = 16;
        }
        else if (s.Length >= 2 && s[0] == '0')
        {
            s = s[1..];
            radix = 8;
        }

        foreach (char c in s)
        {
            int d = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c is >= 'A' and <= 'F' ? c - 'A' + 10 : 99;
            if (d >= radix)
            {
                return false;
            }

            value = Math.Min((value * (ulong)radix) + (ulong)d, 1UL << 40);
        }

        return true;
    }

    /// <summary>The IPv4 parser (§3.5). Returns null on failure.</summary>
    internal static uint? ParseIpv4(string input)
    {
        List<string> parts = [.. input.Split('.')];
        if (parts[^1].Length == 0 && parts.Count > 1)
        {
            parts.RemoveAt(parts.Count - 1);
        }

        if (parts.Count > 4)
        {
            return null;
        }

        List<ulong> numbers = new(4);
        foreach (string part in parts)
        {
            if (!ParseIpv4Number(part, out ulong n))
            {
                return null;
            }

            numbers.Add(n);
        }

        for (int i = 0; i < numbers.Count - 1; i++)
        {
            if (numbers[i] > 255)
            {
                return null;
            }
        }

        ulong last = numbers[^1];
        if (last >= Math.Pow(256, 5 - numbers.Count))
        {
            return null;
        }

        ulong ipv4 = last;
        for (int i = 0; i < numbers.Count - 1; i++)
        {
            ipv4 += numbers[i] * (1UL << (8 * (3 - i)));
        }

        return (uint)ipv4;
    }

    /// <summary>The IPv4 serializer (§3.3).</summary>
    internal static string SerializeIpv4(uint address) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{address >> 24}.{(address >> 16) & 255}.{(address >> 8) & 255}.{address & 255}");

    /// <summary>The IPv6 parser (§3.5). Returns the serialized address without brackets, or null on failure.</summary>
    internal static string? ParseIpv6(string input)
    {
        ushort[] address = new ushort[8];
        int pieceIndex = 0;
        int compress = -1;
        int pointer = 0;
        int Cur() => pointer < input.Length ? input[pointer] : -1;
        if (Cur() == ':')
        {
            if (pointer + 1 >= input.Length || input[pointer + 1] != ':')
            {
                return null;
            }

            pointer += 2;
            pieceIndex++;
            compress = pieceIndex;
        }

        while (Cur() != -1)
        {
            if (pieceIndex == 8)
            {
                return null;
            }

            if (Cur() == ':')
            {
                if (compress != -1)
                {
                    return null;
                }

                pointer++;
                pieceIndex++;
                compress = pieceIndex;
                continue;
            }

            int value = 0;
            int length = 0;
            while (length < 4 && Cur() != -1 && PercentEncoding.IsHex(Cur()))
            {
                value = (value * 0x10) + PercentEncoding.HexValue(Cur());
                pointer++;
                length++;
            }

            if (Cur() == '.')
            {
                if (length == 0)
                {
                    return null;
                }

                pointer -= length;
                if (pieceIndex > 6)
                {
                    return null;
                }

                int numbersSeen = 0;
                while (Cur() != -1)
                {
                    int? ipv4Piece = null;
                    if (numbersSeen > 0)
                    {
                        if (Cur() == '.' && numbersSeen < 4)
                        {
                            pointer++;
                        }
                        else
                        {
                            return null;
                        }
                    }

                    if (Cur() is -1 or < '0' or > '9')
                    {
                        return null;
                    }

                    while (Cur() is >= '0' and <= '9')
                    {
                        int number = Cur() - '0';
                        if (ipv4Piece is null)
                        {
                            ipv4Piece = number;
                        }
                        else if (ipv4Piece == 0)
                        {
                            return null;
                        }
                        else
                        {
                            ipv4Piece = (ipv4Piece * 10) + number;
                        }

                        if (ipv4Piece > 255)
                        {
                            return null;
                        }

                        pointer++;
                    }

                    address[pieceIndex] = (ushort)((address[pieceIndex] * 0x100) + ipv4Piece!.Value);
                    numbersSeen++;
                    if (numbersSeen is 2 or 4)
                    {
                        pieceIndex++;
                    }
                }

                if (numbersSeen != 4)
                {
                    return null;
                }

                break;
            }
            else if (Cur() == ':')
            {
                pointer++;
                if (Cur() == -1)
                {
                    return null;
                }
            }
            else if (Cur() != -1)
            {
                return null;
            }

            address[pieceIndex] = (ushort)value;
            pieceIndex++;
        }

        if (compress != -1)
        {
            int swaps = pieceIndex - compress;
            pieceIndex = 7;
            while (pieceIndex != 0 && swaps > 0)
            {
                (address[pieceIndex], address[compress + swaps - 1]) = (address[compress + swaps - 1], address[pieceIndex]);
                pieceIndex--;
                swaps--;
            }
        }
        else if (pieceIndex != 8)
        {
            return null;
        }

        return SerializeIpv6(address);
    }

    /// <summary>The IPv6 serializer (§3.3): the first longest run of two or more zero pieces becomes "::".</summary>
    internal static string SerializeIpv6(ushort[] address)
    {
        int compress = -1;
        int bestLength = 1;
        for (int i = 0; i < 8;)
        {
            if (address[i] != 0)
            {
                i++;
                continue;
            }

            int j = i;
            while (j < 8 && address[j] == 0)
            {
                j++;
            }

            if (j - i > bestLength)
            {
                bestLength = j - i;
                compress = i;
            }

            i = j;
        }

        StringBuilder sb = new();
        bool ignore0 = false;
        for (int i = 0; i < 8; i++)
        {
            if (ignore0 && address[i] == 0)
            {
                continue;
            }

            ignore0 = false;
            if (compress == i)
            {
                sb.Append(i == 0 ? "::" : ":");
                ignore0 = true;
                continue;
            }

            sb.Append(address[i].ToString("x", System.Globalization.CultureInfo.InvariantCulture));
            if (i != 7)
            {
                sb.Append(':');
            }
        }

        return sb.ToString();
    }
}
