namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>HTML 4.13.3 "valid custom element name".</summary>
internal static class CustomElementNames
{
    /// <summary>Whether <paramref name="name"/> matches the <c>PotentialCustomElementName</c> production and is not one of the eight reserved names.</summary>
    public static bool IsValid(string name)
    {
        if (name.Length == 0 || name[0] is < 'a' or > 'z')
        {
            return false;
        }

        bool hyphen = false;
        for (int i = 1; i < name.Length; i++)
        {
            int c = name[i];
            if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
            {
                c = char.ConvertToUtf32(name[i], name[i + 1]);
                i++;
            }

            if (c == '-')
            {
                hyphen = true;
            }
            else if (!IsPcenChar(c))
            {
                return false;
            }
        }

        return hyphen && !IsReserved(name);
    }

    private static bool IsPcenChar(int c) =>
        c is '.' or '_' or (>= '0' and <= '9') or (>= 'a' and <= 'z') or 0xB7
            or (>= 0xC0 and <= 0xD6) or (>= 0xD8 and <= 0xF6) or (>= 0xF8 and <= 0x37D) or (>= 0x37F and <= 0x1FFF)
            or (>= 0x200C and <= 0x200D) or (>= 0x203F and <= 0x2040) or (>= 0x2070 and <= 0x218F) or (>= 0x2C00 and <= 0x2FEF)
            or (>= 0x3001 and <= 0xD7FF) or (>= 0xF900 and <= 0xFDCF) or (>= 0xFDF0 and <= 0xFFFD) or (>= 0x10000 and <= 0xEFFFF);

    private static bool IsReserved(string name) =>
        name is "annotation-xml" or "color-profile" or "font-face" or "font-face-src" or "font-face-uri" or "font-face-format"
            or "font-face-name" or "missing-glyph";
}
