using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Cookies;

/// <summary>The cookie date parsing algorithm of RFC 6265bis §5.1.1, which tolerates the many date formats servers send.</summary>
internal static class CookieDate
{
    private static readonly string[] s_months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static bool IsDelimiter(char c) => c == '\t' || (c >= ' ' && c <= '/') || (c >= ';' && c <= '@') || (c >= '[' && c <= '`') || (c >= '{' && c <= '~');

    public static bool TryParse(string text, out DateTimeOffset result)
    {
        result = default;
        int hour = -1, minute = -1, second = -1, day = -1, month = -1, year = -1;
        foreach (string token in Tokens(text))
        {
            if (hour < 0 && TryTime(token, out int h, out int mi, out int s))
            {
                (hour, minute, second) = (h, mi, s);
            }
            else if (day < 0 && TryLeadingDigits(token, 1, 2, out int d))
            {
                day = d;
            }
            else if (month < 0 && token.Length >= 3 && Array.IndexOf(s_months, token[..3].ToLowerInvariant()) is var m and >= 0)
            {
                month = m + 1;
            }
            else if (year < 0 && TryLeadingDigits(token, 2, 4, out int y))
            {
                year = y;
            }
        }

        if (year is >= 70 and <= 99)
        {
            year += 1900;
        }
        else if (year is >= 0 and <= 69)
        {
            year += 2000;
        }

        if (hour < 0 || day < 0 || month < 0 || year < 0 || day is < 1 or > 31 || year < 1601 || hour > 23 || minute > 59 || second > 59)
        {
            return false;
        }

        if (day > DateTime.DaysInMonth(Math.Min(year, 9999), month))
        {
            return false;
        }

        result = new DateTimeOffset(Math.Min(year, 9999), month, day, hour, minute, second, TimeSpan.Zero);
        return true;
    }

    private static IEnumerable<string> Tokens(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && IsDelimiter(text[i]))
            {
                i++;
            }

            int start = i;
            while (i < text.Length && !IsDelimiter(text[i]))
            {
                i++;
            }

            if (i > start)
            {
                yield return text[start..i];
            }
        }
    }

    // time = hms-time [ non-digit *OCTET ]; hms-time = time-field ":" time-field ":" time-field; time-field = 1*2DIGIT
    private static bool TryTime(string token, out int hour, out int minute, out int second)
    {
        hour = minute = second = 0;
        int pos = 0;
        return Field(token, ref pos, out hour) && Colon(token, ref pos) && Field(token, ref pos, out minute) && Colon(token, ref pos) && Field(token, ref pos, out second)
            && (pos == token.Length || !char.IsAsciiDigit(token[pos]));
    }

    private static bool Colon(string s, ref int pos)
    {
        if (pos < s.Length && s[pos] == ':')
        {
            pos++;
            return true;
        }

        return false;
    }

    private static bool Field(string s, ref int pos, out int value)
    {
        value = 0;
        int n = 0;
        while (pos < s.Length && n < 2 && char.IsAsciiDigit(s[pos]))
        {
            value = value * 10 + (s[pos] - '0');
            pos++;
            n++;
        }

        return n > 0;
    }

    // 1*2DIGIT / 2*4DIGIT followed by a non-digit and anything.
    private static bool TryLeadingDigits(string token, int min, int max, out int value)
    {
        value = 0;
        int n = 0;
        while (n < token.Length && char.IsAsciiDigit(token[n]))
        {
            if (n < max)
            {
                value = value * 10 + (token[n] - '0');
            }

            n++;
        }

        return n >= min && n <= max;
    }
}
