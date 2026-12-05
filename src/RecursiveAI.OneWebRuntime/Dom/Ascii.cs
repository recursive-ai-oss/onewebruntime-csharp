namespace RecursiveAI.OneWebRuntime.Dom;

internal static class AsciiCase
{
    public static string ToLowerInvariantAscii(this string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'A' and <= 'Z')
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (int j = 0; j < span.Length; j++)
                    {
                        char c = src[j];
                        span[j] = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
                    }
                });
            }
        }
        return s;
    }

    public static string ToUpperInvariantAscii(this string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'a' and <= 'z')
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (int j = 0; j < span.Length; j++)
                    {
                        char c = src[j];
                        span[j] = c is >= 'a' and <= 'z' ? (char)(c - 32) : c;
                    }
                });
            }
        }
        return s;
    }
}
