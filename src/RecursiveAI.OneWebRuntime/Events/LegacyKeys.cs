using System;

namespace RecursiveAI.OneWebRuntime.Events;

/// <summary>
/// The legacy <c>keyCode</c>, <c>charCode</c> and <c>location</c> of a key (UI Events "Legacy key models": the values are not defined by
/// the specification and follow the US layout as observed in Chrome). Events the renderer raises carry <c>key</c> and <c>code</c>; the
/// numbers are derived here when it does not set them.
/// </summary>
internal static class LegacyKeys
{
    /// <summary>The <c>keyCode</c> of a <c>keydown</c> or <c>keyup</c> for <paramref name="key"/>, or 0 when there is none.</summary>
    public static int KeyCode(string key, string code)
    {
        if (code.StartsWith("Numpad", StringComparison.Ordinal))
        {
            switch (code)
            {
                case "NumpadMultiply": return 106;
                case "NumpadAdd": return 107;
                case "NumpadSubtract": return 109;
                case "NumpadDecimal": return 110;
                case "NumpadDivide": return 111;
                case "NumpadEnter": return 13;
                default:
                    if (code.Length == 7 && code[6] is >= '0' and <= '9')
                    {
                        return 96 + (code[6] - '0');
                    }
                    break;
            }
        }
        if (key.Length == 1)
        {
            return KeyCodeOfChar(key[0]);
        }
        if (key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 24)
        {
            return 111 + n;
        }
        return key switch
        {
            "Backspace" => 8,
            "Tab" => 9,
            "Enter" => 13,
            "Shift" => 16,
            "Control" => 17,
            "Alt" => 18,
            "Pause" => 19,
            "CapsLock" => 20,
            "Escape" => 27,
            "PageUp" => 33,
            "PageDown" => 34,
            "End" => 35,
            "Home" => 36,
            "ArrowLeft" => 37,
            "ArrowUp" => 38,
            "ArrowRight" => 39,
            "ArrowDown" => 40,
            "PrintScreen" => 44,
            "Insert" => 45,
            "Delete" => 46,
            "Meta" => 91,
            "ContextMenu" => 93,
            "NumLock" => 144,
            "ScrollLock" => 145,
            "Dead" or "Process" or "Unidentified" => 229,
            _ => 0,
        };
    }

    private static int KeyCodeOfChar(char c)
    {
        if (c is >= 'a' and <= 'z')
        {
            return c - 'a' + 'A';
        }
        if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
        {
            return c;
        }
        return c switch
        {
            ' ' => 32,
            ')' => 48,
            '!' => 49,
            '@' => 50,
            '#' => 51,
            '$' => 52,
            '%' => 53,
            '^' => 54,
            '&' => 55,
            '*' => 56,
            '(' => 57,
            ';' or ':' => 186,
            '=' or '+' => 187,
            ',' or '<' => 188,
            '-' or '_' => 189,
            '.' or '>' => 190,
            '/' or '?' => 191,
            '`' or '~' => 192,
            '[' or '{' => 219,
            '\\' or '|' => 220,
            ']' or '}' => 221,
            '\'' or '"' => 222,
            _ => 0,
        };
    }

    /// <summary>The <c>charCode</c> of a <c>keypress</c>: the character a printable key produces, 13 for Enter, 0 otherwise.</summary>
    public static int CharCode(string key) => key.Length == 1 ? key[0] : key == "Enter" ? 13 : 0;

    /// <summary>The <c>location</c> of a key by its <c>code</c> (UI Events §3.7.3): 1 left, 2 right, 3 numpad, else 0.</summary>
    public static uint Location(string code)
    {
        if (code.StartsWith("Numpad", StringComparison.Ordinal))
        {
            return 3;
        }
        if (code.EndsWith("Left", StringComparison.Ordinal) && code.Length > 4 && code[0] is 'S' or 'C' or 'A' or 'M' && !code.StartsWith("Arrow", StringComparison.Ordinal))
        {
            return 1;
        }
        if (code.EndsWith("Right", StringComparison.Ordinal) && code.Length > 5 && code[0] is 'S' or 'C' or 'A' or 'M' && !code.StartsWith("Arrow", StringComparison.Ordinal))
        {
            return 2;
        }
        return 0;
    }
}
