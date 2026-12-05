using System;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Value modes of an <c>input</c> type (HTML §4.10.5.4).</summary>
internal enum ValueMode
{
    /// <summary>The value is the element's own state.</summary>
    Value,
    /// <summary>The value reflects the <c>value</c> attribute.</summary>
    Default,
    /// <summary>As <see cref="Default"/>, with <c>on</c> when the attribute is absent.</summary>
    DefaultOn,
    /// <summary>The value is the file name of the selected file.</summary>
    Filename,
}

/// <summary>The states of the <c>type</c> attribute (HTML §4.10.5.1) and what depends on them: value sanitization, number and date conversions, the step algorithm.</summary>
internal static class InputTypes
{
    private static readonly string[] Known =
    [
        "hidden", "text", "search", "tel", "url", "email", "password", "date", "month", "week", "time", "datetime-local",
        "number", "range", "color", "checkbox", "radio", "file", "submit", "image", "reset", "button",
    ];

    /// <summary>The state keyword for a <c>type</c> attribute value: the matching keyword (ASCII case-insensitive), else <c>text</c>.</summary>
    public static string Normalize(string? attribute)
    {
        if (attribute is not null)
        {
            foreach (var k in Known)
            {
                if (Reflect.AsciiEqualsIgnoreCase(k, attribute))
                {
                    return k;
                }
            }
        }
        return "text";
    }

    public static ValueMode ModeOf(string type) => type switch
    {
        "hidden" or "submit" or "image" or "reset" or "button" => ValueMode.Default,
        "checkbox" or "radio" => ValueMode.DefaultOn,
        "file" => ValueMode.Filename,
        _ => ValueMode.Value,
    };

    /// <summary>Whether the type has a text entry area for which the selection APIs apply (text, search, tel, url, password).</summary>
    public static bool SupportsSelection(string type) => type is "text" or "search" or "tel" or "url" or "password";

    /// <summary>Whether <c>select()</c> applies to the type.</summary>
    public static bool SupportsSelect(string type) => SupportsSelection(type) || type is "email" or "number" or "date" or "month" or "week" or "time" or "datetime-local" or "color" or "file";

    /// <summary>Whether <c>valueAsNumber</c> applies (date, month, week, time, datetime-local, number, range).</summary>
    public static bool HasNumber(string type) => type is "date" or "month" or "week" or "time" or "datetime-local" or "number" or "range";

    /// <summary>Whether <c>valueAsDate</c> applies (date, month, week, time).</summary>
    public static bool HasDate(string type) => type is "date" or "month" or "week" or "time";

    /// <summary>Whether the type has <c>min</c>, <c>max</c> and <c>step</c> (the same set as <see cref="HasNumber"/>).</summary>
    public static bool HasRange(string type) => HasNumber(type);

    /// <summary>The value sanitization algorithm of the type (HTML §4.10.5.1.*), given the element's <c>multiple</c> and range attributes.</summary>
    public static string Sanitize(string type, string value, bool multiple, string? min, string? max, string? step)
    {
        switch (type)
        {
            case "text":
            case "search":
            case "tel":
            case "password":
                return StripNewlines(value);
            case "url":
                return TrimAscii(StripNewlines(value));
            case "email":
                if (!multiple)
                {
                    return TrimAscii(StripNewlines(value));
                }
                var parts = StripNewlines(value).Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    parts[i] = TrimAscii(parts[i]);
                }
                return string.Join(',', parts);
            case "date":
                return ParseDate(value, out _, out _, out _) ? value : string.Empty;
            case "month":
                return ParseMonth(value, out _, out _) ? value : string.Empty;
            case "week":
                return ParseWeek(value, out _, out _) ? value : string.Empty;
            case "time":
                return ParseTime(value, out _) ? value : string.Empty;
            case "datetime-local":
                return NormalizeLocalDateTime(value) ?? string.Empty;
            case "number":
                return IsValidFloat(value) ? value : string.Empty;
            case "range":
                return SanitizeRange(value, min, max, step);
            case "color":
                return IsSimpleColor(value) ? value.ToLowerInvariant() : "#000000";
            default:
                return value;
        }
    }

    private static string StripNewlines(string s) => s.IndexOfAny(['\r', '\n']) < 0 ? s : s.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);

    private static string TrimAscii(string s) => s.Trim(' ', '\t', '\n', '\f', '\r');

    private static bool IsSimpleColor(string s)
    {
        if (s.Length != 7 || s[0] != '#')
        {
            return false;
        }
        for (int i = 1; i < 7; i++)
        {
            if (!char.IsAsciiHexDigit(s[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>A valid floating-point number (HTML §2.3.4.3): optional minus, digits with an optional fraction or a fraction alone, optional exponent.</summary>
    public static bool IsValidFloat(string s)
    {
        int i = 0;
        if (i < s.Length && s[i] == '-')
        {
            i++;
        }
        int d = i;
        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            i++;
        }
        bool ints = i > d;
        if (i < s.Length && s[i] == '.')
        {
            i++;
            int f = i;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                i++;
            }
            if (i == f)
            {
                return false;
            }
        }
        else if (!ints)
        {
            return false;
        }
        if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
        {
            i++;
            if (i < s.Length && (s[i] == '-' || s[i] == '+'))
            {
                i++;
            }
            int x = i;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                i++;
            }
            if (i == x)
            {
                return false;
            }
        }
        return i == s.Length && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v);
    }

    private static string SanitizeRange(string value, string? minAttr, string? maxAttr, string? stepAttr)
    {
        double min = Reflect.ParseDouble(minAttr) ?? 0;
        double max = Reflect.ParseDouble(maxAttr) ?? 100;
        if (max < min)
        {
            max = min;
        }
        double v;
        if (IsValidFloat(value))
        {
            v = double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        else
        {
            // Default value: halfway between the minimum and maximum, or the minimum when the maximum is smaller.
            double dmax = Reflect.ParseDouble(maxAttr) ?? 100;
            v = dmax < min ? min : min + (dmax - min) / 2;
        }
        v = Math.Clamp(v, min, max);
        var step = StepInfo.For("range", minAttr, stepAttr, null);
        if (step.Step is { } s && s > 0)
        {
            double n = Math.Round((v - step.Base) / s);
            double nearest = step.Base + n * s;
            if (nearest < min)
            {
                nearest += s;
            }
            if (nearest > max)
            {
                nearest -= s;
            }
            if (!(Math.Abs(nearest - v) < 1e-12) && nearest >= min && nearest <= max)
            {
                v = nearest;
            }
        }
        return NumberToString(v);
    }

    /// <summary>The ECMAScript-style number text, with floating-point noise from step arithmetic removed (15 significant digits).</summary>
    public static string NumberToString(double v)
    {
        if (v == Math.Floor(v) && Math.Abs(v) < 1e21)
        {
            return v.ToString("0", CultureInfo.InvariantCulture);
        }
        var g = double.Parse(v.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return Reflect.NumberToString(g);
    }

    // ---- dates and times (HTML §2.3.5) ----

    private static bool Digits(string s, ref int pos, int count, out int value)
    {
        value = 0;
        if (pos + count > s.Length)
        {
            return false;
        }
        for (int i = 0; i < count; i++)
        {
            char c = s[pos + i];
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
            value = value * 10 + (c - '0');
        }
        pos += count;
        return true;
    }

    private static bool Year(string s, ref int pos, out int year)
    {
        int start = pos;
        long y = 0;
        while (pos < s.Length && char.IsAsciiDigit(s[pos]) && pos - start < 9)
        {
            y = y * 10 + (s[pos] - '0');
            pos++;
        }
        year = (int)y;
        return pos - start >= 4 && y > 0;
    }

    public static int DaysInMonth(int year, int month) => month switch
    {
        2 => IsLeap(year) ? 29 : 28,
        4 or 6 or 9 or 11 => 30,
        _ => 31,
    };

    public static bool IsLeap(int year) => (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;

    /// <summary>Parses <c>yyyy-mm-dd</c>.</summary>
    public static bool ParseDate(string s, out int year, out int month, out int day)
    {
        year = month = day = 0;
        int p = 0;
        if (!Year(s, ref p, out year) || p >= s.Length || s[p++] != '-' || !Digits(s, ref p, 2, out month) || month < 1 || month > 12
            || p >= s.Length || s[p++] != '-' || !Digits(s, ref p, 2, out day) || p != s.Length)
        {
            return false;
        }
        return day >= 1 && day <= DaysInMonth(year, month);
    }

    /// <summary>Parses <c>yyyy-mm</c>.</summary>
    public static bool ParseMonth(string s, out int year, out int month)
    {
        month = 0;
        int p = 0;
        return Year(s, ref p, out year) && p < s.Length && s[p++] == '-' && Digits(s, ref p, 2, out month) && month >= 1 && month <= 12 && p == s.Length;
    }

    /// <summary>The number of weeks in a year (HTML §2.3.5.8): 53 when January 1 is a Thursday, or a Wednesday in a leap year.</summary>
    public static int WeeksInYear(int year)
    {
        int dow = DayOfWeek(year, 1, 1);
        return dow == 4 || (dow == 3 && IsLeap(year)) ? 53 : 52;
    }

    /// <summary>Parses <c>yyyy-Www</c>.</summary>
    public static bool ParseWeek(string s, out int year, out int week)
    {
        week = 0;
        int p = 0;
        if (!Year(s, ref p, out year) || p >= s.Length || s[p++] != '-' || p >= s.Length || s[p++] != 'W' || !Digits(s, ref p, 2, out week) || p != s.Length)
        {
            return false;
        }
        return week >= 1 && week <= WeeksInYear(year);
    }

    /// <summary>Parses <c>hh:mm</c>, <c>hh:mm:ss</c> or <c>hh:mm:ss.fff</c> into milliseconds since midnight.</summary>
    public static bool ParseTime(string s, out long ms)
    {
        ms = 0;
        int p = 0;
        if (!Digits(s, ref p, 2, out int h) || h > 23 || p >= s.Length || s[p++] != ':' || !Digits(s, ref p, 2, out int m) || m > 59)
        {
            return false;
        }
        int sec = 0, frac = 0;
        if (p < s.Length)
        {
            if (s[p++] != ':' || !Digits(s, ref p, 2, out sec) || sec > 59)
            {
                return false;
            }
            if (p < s.Length)
            {
                if (s[p++] != '.')
                {
                    return false;
                }
                int start = p;
                int f = 0;
                while (p < s.Length && char.IsAsciiDigit(s[p]) && p - start < 3)
                {
                    f = f * 10 + (s[p] - '0');
                    p++;
                }
                int n = p - start;
                if (n == 0 || p != s.Length)
                {
                    return false;
                }
                frac = f * (n == 1 ? 100 : n == 2 ? 10 : 1);
            }
        }
        ms = ((h * 60L + m) * 60 + sec) * 1000 + frac;
        return true;
    }

    /// <summary>Formats milliseconds since midnight as the shortest valid time string.</summary>
    public static string FormatTime(long ms)
    {
        long totalSeconds = ms / 1000;
        int frac = (int)(ms % 1000);
        var sb = new StringBuilder();
        sb.Append((totalSeconds / 3600).ToString("00", CultureInfo.InvariantCulture)).Append(':').Append((totalSeconds / 60 % 60).ToString("00", CultureInfo.InvariantCulture));
        if (totalSeconds % 60 != 0 || frac != 0)
        {
            sb.Append(':').Append((totalSeconds % 60).ToString("00", CultureInfo.InvariantCulture));
            if (frac != 0)
            {
                sb.Append('.').Append(frac.ToString("000", CultureInfo.InvariantCulture).TrimEnd('0'));
            }
        }
        return sb.ToString();
    }

    /// <summary>Days since 1970-01-01 of a proleptic Gregorian date.</summary>
    public static long DaysFromCivil(int y, int m, int d)
    {
        long yy = m <= 2 ? y - 1 : y;
        long era = (yy >= 0 ? yy : yy - 399) / 400;
        long yoe = yy - era * 400;
        long doy = (153 * (m + (m > 2 ? -3 : 9)) + 2) / 5 + d - 1;
        long doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return era * 146097 + doe - 719468;
    }

    /// <summary>The date of a day count since 1970-01-01.</summary>
    public static (int Year, int Month, int Day) CivilFromDays(long z)
    {
        z += 719468;
        long era = (z >= 0 ? z : z - 146096) / 146097;
        long doe = z - era * 146097;
        long yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        long y = yoe + era * 400;
        long doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        long mp = (5 * doy + 2) / 153;
        long d = doy - (153 * mp + 2) / 5 + 1;
        long m = mp < 10 ? mp + 3 : mp - 9;
        return ((int)(m <= 2 ? y + 1 : y), (int)m, (int)d);
    }

    /// <summary>Day of week of a date, 0 = Sunday.</summary>
    public static int DayOfWeek(int y, int m, int d) => (int)(((DaysFromCivil(y, m, d) % 7) + 11) % 7);

    // Monday of week 1 of a year: the week that has the year's first Thursday.
    private static long Week1MondayDays(int year)
    {
        long jan1 = DaysFromCivil(year, 1, 1);
        int dow = DayOfWeek(year, 1, 1);
        int back = (dow + 6) % 7; // days since Monday
        return dow is 1 or 2 or 3 or 4 ? jan1 - back : jan1 + (7 - back);
    }

    /// <summary>Normalizes a valid local date and time string to the shortest form, null when invalid (HTML §2.3.5.6).</summary>
    public static string? NormalizeLocalDateTime(string s)
    {
        int sep = s.IndexOf('T', StringComparison.Ordinal);
        if (sep < 0)
        {
            sep = s.IndexOf(' ', StringComparison.Ordinal);
        }
        if (sep < 0 || !ParseDate(s.Substring(0, sep), out _, out _, out _) || !ParseTime(s.Substring(sep + 1), out long ms))
        {
            return null;
        }
        return string.Concat(s.AsSpan(0, sep), "T", FormatTime(ms));
    }

    /// <summary>The value as a number for the type (HTML §4.10.5.? "convert a string to a number"); null when the string is not valid for it.</summary>
    public static double? ToNumber(string type, string value)
    {
        switch (type)
        {
            case "date":
                return ParseDate(value, out int y, out int m, out int d) ? DaysFromCivil(y, m, d) * 86400000.0 : null;
            case "month":
                return ParseMonth(value, out int my, out int mm) ? (my - 1970) * 12.0 + (mm - 1) : null;
            case "week":
                return ParseWeek(value, out int wy, out int wk) ? (Week1MondayDays(wy) + (wk - 1) * 7L) * 86400000.0 : null;
            case "time":
                return ParseTime(value, out long ms) ? ms : null;
            case "datetime-local":
                var n = NormalizeLocalDateTime(value);
                if (n is null)
                {
                    return null;
                }
                int t = n.IndexOf('T', StringComparison.Ordinal);
                ParseDate(n.Substring(0, t), out int dy, out int dm, out int dd);
                ParseTime(n.Substring(t + 1), out long tms);
                return DaysFromCivil(dy, dm, dd) * 86400000.0 + tms;
            case "number":
            case "range":
                return IsValidFloat(value) ? double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture) : null;
            default:
                return null;
        }
    }

    /// <summary>The string for a number in the type (HTML §4.10.5.? "convert a number to a string").</summary>
    public static string FromNumber(string type, double v)
    {
        switch (type)
        {
            case "date":
            {
                var (y, m, d) = CivilFromDays((long)Math.Floor(v / 86400000.0));
                return Pad(y) + "-" + m.ToString("00", CultureInfo.InvariantCulture) + "-" + d.ToString("00", CultureInfo.InvariantCulture);
            }
            case "month":
            {
                long months = (long)Math.Floor(v);
                long y = 1970 + (long)Math.Floor(months / 12.0);
                int m = (int)(months - (y - 1970) * 12) + 1;
                return Pad((int)y) + "-" + m.ToString("00", CultureInfo.InvariantCulture);
            }
            case "week":
            {
                var (y, _, _) = CivilFromDays((long)Math.Floor(v / 86400000.0) + 3);
                if (Week1MondayDays(y + 1) <= (long)Math.Floor(v / 86400000.0))
                {
                    y++;
                }
                else if (Week1MondayDays(y) > (long)Math.Floor(v / 86400000.0))
                {
                    y--;
                }
                long week = ((long)Math.Floor(v / 86400000.0) - Week1MondayDays(y)) / 7 + 1;
                return Pad(y) + "-W" + week.ToString("00", CultureInfo.InvariantCulture);
            }
            case "time":
                return FormatTime((long)Math.Floor(v));
            case "datetime-local":
            {
                long days = (long)Math.Floor(v / 86400000.0);
                var (y, m, d) = CivilFromDays(days);
                long ms = (long)(v - days * 86400000.0);
                return Pad(y) + "-" + m.ToString("00", CultureInfo.InvariantCulture) + "-" + d.ToString("00", CultureInfo.InvariantCulture) + "T" + FormatTime(ms);
            }
            default:
                return NumberToString(v);
        }
    }

    private static string Pad(int year) => year.ToString("0000", CultureInfo.InvariantCulture);
}

/// <summary>The step algorithm's inputs for a type (HTML §4.10.5.? "the step attribute"): the step base and the allowed value step in the type's units.</summary>
internal readonly record struct StepInfo(double Base, double? Step)
{
    /// <summary>Computes the step base and allowed value step. <paramref name="valueAttr"/> is the <c>value</c> attribute, the fallback for the step base.</summary>
    public static StepInfo For(string type, string? min, string? step, string? valueAttr)
    {
        (double defaultStep, double scale) = type switch
        {
            "date" => (1.0, 86400000.0),
            "month" => (1.0, 1.0),
            "week" => (1.0, 604800000.0),
            "time" => (60.0, 1000.0),
            "datetime-local" => (60.0, 1000.0),
            _ => (1.0, 1.0),
        };
        double stepBase = type == "week" ? -259200000.0 : 0;
        if (min is not null && InputTypes.ToNumber(type, min) is { } mn)
        {
            stepBase = mn;
        }
        else if (valueAttr is not null && InputTypes.ToNumber(type, valueAttr) is { } vn)
        {
            stepBase = vn;
        }
        double? allowed;
        if (step is not null && Reflect.AsciiEqualsIgnoreCase(step, "any"))
        {
            allowed = null;
        }
        else
        {
            double parsed = Reflect.ParseDouble(step) is { } p && p > 0 ? p : defaultStep;
            allowed = parsed * scale;
            if (type == "month")
            {
                allowed = Math.Max(1, Math.Round(parsed));
            }
        }
        return new StepInfo(stepBase, allowed);
    }
}
