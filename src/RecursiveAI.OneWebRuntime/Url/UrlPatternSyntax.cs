using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>The pattern string syntax of the URL Pattern Standard: its tokenizer, parser and the two strings made from a parsed pattern.</summary>
internal static class UrlPatternSyntax
{
    internal enum Kind
    {
        Open,
        Close,
        Regexp,
        Name,
        Char,
        EscapedChar,
        OtherModifier,
        Asterisk,
        End,
        InvalidChar,
    }

    internal readonly record struct Token(Kind Kind, int Index, string Value);

    internal enum PartType
    {
        Fixed,
        Regexp,
        SegmentWildcard,
        FullWildcard,
    }

    internal enum Modifier
    {
        None,
        Optional,
        ZeroOrMore,
        OneOrMore,
    }

    internal readonly record struct Part(PartType Type, string Value, Modifier Modifier, string Name = "", string Prefix = "", string Suffix = "");

    internal readonly record struct Options(char? Delimiter, char? Prefix, bool IgnoreCase = false);

    private const string FullWildcard = ".*";

    private static ArgumentException Invalid(string reason) => new("Invalid URL pattern: " + reason);

    private static bool IsNameChar(Rune rune, bool first)
    {
        // ECMA-262 IdentifierName: ID_Start and ID_Continue, with the few code points Unicode adds to them by hand.
        if (rune.Value is '$' or '_' or 0x1885 or 0x1886 or 0x2118 or 0x212E or 0x309B or 0x309C)
        {
            return true;
        }

        if (!first && rune.Value is 0x00B7 or 0x0387 or (>= 0x1369 and <= 0x1371) or 0x19DA or 0x200C or 0x200D)
        {
            return true;
        }

        switch (Rune.GetUnicodeCategory(rune))
        {
            case UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
                or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber:
                return true;
            case UnicodeCategory.DecimalDigitNumber or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.ConnectorPunctuation:
                return !first;
            default:
                return false;
        }
    }

    // The code point at i; a lone surrogate stands for itself and takes one unit.
    private static Rune At(string input, int i, out int next)
    {
        if (Rune.TryGetRuneAt(input, i, out Rune rune))
        {
            next = i + rune.Utf16SequenceLength;
            return rune;
        }

        next = i + 1;
        return Rune.ReplacementChar;
    }

    /// <summary>Tokenizes <paramref name="input"/>; with <paramref name="lenient"/> a bad sequence is a token of its own instead of an error.</summary>
    internal static List<Token> Tokenize(string input, bool lenient)
    {
        var tokens = new List<Token>(input.Length + 1);
        int index = 0;

        void Add(Kind kind, int next, int valueStart, int valueLength)
        {
            tokens.Add(new Token(kind, index, input.Substring(valueStart, valueLength)));
            index = next;
        }

        void Fail(int next, int valueStart)
        {
            if (!lenient)
            {
                throw Invalid("unexpected character at " + index.ToString(CultureInfo.InvariantCulture) + " of '" + input + "'.");
            }

            Add(Kind.InvalidChar, next, valueStart, next - valueStart);
        }

        while (index < input.Length)
        {
            At(input, index, out int next);
            switch (input[index])
            {
                case '*':
                    Add(Kind.Asterisk, next, index, 1);
                    break;
                case '+' or '?':
                    Add(Kind.OtherModifier, next, index, 1);
                    break;
                case '\\':
                    if (index == input.Length - 1)
                    {
                        Fail(next, index);
                        break;
                    }

                    At(input, next, out int after);
                    Add(Kind.EscapedChar, after, next, after - next);
                    break;
                case '{':
                    Add(Kind.Open, next, index, 1);
                    break;
                case '}':
                    Add(Kind.Close, next, index, 1);
                    break;
                case ':':
                    int end = next;
                    while (end < input.Length)
                    {
                        Rune rune = At(input, end, out int afterRune);
                        if (!IsNameChar(rune, end == next))
                        {
                            break;
                        }

                        end = afterRune;
                    }

                    if (end <= next)
                    {
                        Fail(next, index);
                    }
                    else
                    {
                        Add(Kind.Name, end, next, end - next);
                    }

                    break;
                case '(':
                    TokenizeGroup(next);
                    break;
                default:
                    Add(Kind.Char, next, index, next - index);
                    break;
            }
        }

        tokens.Add(new Token(Kind.End, index, ""));
        return tokens;

        void TokenizeGroup(int start)
        {
            int depth = 1;
            int position = start;
            while (position < input.Length)
            {
                char c = input[position];
                if (!char.IsAscii(c) || (position == start && c == '?'))
                {
                    break;
                }

                if (c == '\\')
                {
                    if (position == input.Length - 1 || !char.IsAscii(input[position + 1]))
                    {
                        break;
                    }

                    position += 2;
                    continue;
                }

                if (c == ')')
                {
                    if (--depth == 0)
                    {
                        position++;
                        break;
                    }
                }
                else if (c == '(')
                {
                    depth++;

                    // Only groups that do not capture may be nested.
                    if (position == input.Length - 1 || input[position + 1] != '?')
                    {
                        break;
                    }
                }

                position++;
            }

            int length = position - start - 1;
            if (depth != 0 || length <= 0)
            {
                Fail(start, index);
            }
            else
            {
                Add(Kind.Regexp, position, start, length);
            }
        }
    }

    private static string SegmentWildcard(Options options) =>
        "[^" + (options.Delimiter is { } d ? EscapeRegexp(d.ToString()) : "") + "]+?";

    /// <summary>Parses a component's pattern string into parts; <paramref name="encode"/> canonicalizes the fixed text.</summary>
    internal static List<Part> Parse(string input, Options options, Func<string, string> encode)
    {
        List<Token> tokens = Tokenize(input, lenient: false);
        var parts = new List<Part>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var pending = new StringBuilder();
        string segment = SegmentWildcard(options);
        int index = 0;
        int numeric = 0;

        Token? Take(Kind kind) => tokens[index].Kind == kind ? tokens[index++] : null;
        Token? TakeModifier() => Take(Kind.OtherModifier) ?? Take(Kind.Asterisk);
        Token? TakeMatcher(Token? name) => Take(Kind.Regexp) ?? (name is null ? Take(Kind.Asterisk) : null);
        string TakeText()
        {
            var text = new StringBuilder();
            while ((Take(Kind.Char) ?? Take(Kind.EscapedChar)) is { } token)
            {
                text.Append(token.Value);
            }

            return text.ToString();
        }

        void Flush()
        {
            if (pending.Length > 0)
            {
                parts.Add(new Part(PartType.Fixed, encode(pending.ToString()), Modifier.None));
                pending.Clear();
            }
        }

        void AddPart(string prefix, Token? name, Token? matcher, string suffix, Token? modifierToken)
        {
            Modifier modifier = modifierToken?.Value switch
            {
                "?" => Modifier.Optional,
                "*" => Modifier.ZeroOrMore,
                "+" => Modifier.OneOrMore,
                _ => Modifier.None,
            };
            if (name is null && matcher is null && modifier == Modifier.None)
            {
                pending.Append(prefix);
                return;
            }

            Flush();
            if (name is null && matcher is null)
            {
                if (prefix.Length > 0)
                {
                    parts.Add(new Part(PartType.Fixed, encode(prefix), modifier));
                }

                return;
            }

            string value = matcher is not { } m ? segment : m.Kind == Kind.Asterisk ? FullWildcard : m.Value;
            PartType type = PartType.Regexp;
            if (value == segment)
            {
                (type, value) = (PartType.SegmentWildcard, "");
            }
            else if (value == FullWildcard)
            {
                (type, value) = (PartType.FullWildcard, "");
            }

            string partName = name?.Value ?? (numeric++).ToString(CultureInfo.InvariantCulture);
            if (!names.Add(partName))
            {
                throw Invalid("the name '" + partName + "' is used twice.");
            }

            parts.Add(new Part(type, value, modifier, partName, encode(prefix), encode(suffix)));
        }

        void Require(Kind kind)
        {
            if (Take(kind) is null)
            {
                throw Invalid("'" + input + "' is not a pattern.");
            }
        }

        while (index < tokens.Count)
        {
            Token? character = Take(Kind.Char);
            Token? name = Take(Kind.Name);
            Token? matcher = TakeMatcher(name);
            if (name is not null || matcher is not null)
            {
                string prefix = character?.Value ?? "";
                if (prefix.Length > 0 && !(prefix.Length == 1 && prefix[0] == options.Prefix))
                {
                    pending.Append(prefix);
                    prefix = "";
                }

                Flush();
                AddPart(prefix, name, matcher, "", TakeModifier());
                continue;
            }

            if ((character ?? Take(Kind.EscapedChar)) is { } fixedText)
            {
                pending.Append(fixedText.Value);
                continue;
            }

            if (Take(Kind.Open) is not null)
            {
                string prefix = TakeText();
                name = Take(Kind.Name);
                matcher = TakeMatcher(name);
                string suffix = TakeText();
                Require(Kind.Close);
                AddPart(prefix, name, matcher, suffix, TakeModifier());
                continue;
            }

            Flush();
            Require(Kind.End);
        }

        return parts;
    }

    private static string Escape(string input, string special)
    {
        var result = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (special.Contains(c, StringComparison.Ordinal))
            {
                result.Append('\\');
            }

            result.Append(c);
        }

        return result.ToString();
    }

    private static string EscapeRegexp(string input) => Escape(input, ".+*?^${}()[]|/\\");

    internal static string EscapePattern(string input) => Escape(input, "+*?:{}()\\");

    private static string Text(Modifier modifier) => modifier switch
    {
        Modifier.Optional => "?",
        Modifier.ZeroOrMore => "*",
        Modifier.OneOrMore => "+",
        _ => "",
    };

    /// <summary>The regular expression source that matches a part list, and the names of its groups in order.</summary>
    internal static (string Source, List<string> Names) ToRegexp(List<Part> parts, Options options)
    {
        var result = new StringBuilder("^");
        var names = new List<string>();
        string segment = SegmentWildcard(options);
        foreach (Part part in parts)
        {
            string modifier = Text(part.Modifier);
            if (part.Type == PartType.Fixed)
            {
                if (part.Modifier == Modifier.None)
                {
                    result.Append(EscapeRegexp(part.Value));
                }
                else
                {
                    result.Append("(?:").Append(EscapeRegexp(part.Value)).Append(')').Append(modifier);
                }

                continue;
            }

            names.Add(part.Name);
            string value = part.Type switch
            {
                PartType.SegmentWildcard => segment,
                PartType.FullWildcard => FullWildcard,
                _ => part.Value,
            };
            bool once = part.Modifier is Modifier.None or Modifier.Optional;
            if (part.Prefix.Length == 0 && part.Suffix.Length == 0)
            {
                if (once)
                {
                    result.Append('(').Append(value).Append(')').Append(modifier);
                }
                else
                {
                    result.Append("((?:").Append(value).Append(')').Append(modifier).Append(')');
                }

                continue;
            }

            string prefix = EscapeRegexp(part.Prefix);
            string suffix = EscapeRegexp(part.Suffix);
            if (once)
            {
                result.Append("(?:").Append(prefix).Append('(').Append(value).Append(')').Append(suffix).Append(')').Append(modifier);
                continue;
            }

            result.Append("(?:").Append(prefix).Append("((?:").Append(value).Append(")(?:").Append(suffix).Append(prefix)
                .Append("(?:").Append(value).Append("))*)").Append(suffix).Append(')');
            if (part.Modifier == Modifier.ZeroOrMore)
            {
                result.Append('?');
            }
        }

        result.Append('$');
        return (result.ToString(), names);
    }

    /// <summary>The normalized pattern string of a part list, which the component attributes return.</summary>
    internal static string ToPattern(List<Part> parts, Options options)
    {
        var result = new StringBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            Part part = parts[i];
            string modifier = Text(part.Modifier);
            if (part.Type == PartType.Fixed)
            {
                if (part.Modifier == Modifier.None)
                {
                    result.Append(EscapePattern(part.Value));
                }
                else
                {
                    result.Append('{').Append(EscapePattern(part.Value)).Append('}').Append(modifier);
                }

                continue;
            }

            Part? previous = i > 0 ? parts[i - 1] : null;
            Part? next = i < parts.Count - 1 ? parts[i + 1] : null;
            bool custom = !char.IsAsciiDigit(part.Name[0]);
            bool grouped = part.Suffix.Length > 0 || (part.Prefix.Length > 0 && !(part.Prefix.Length == 1 && part.Prefix[0] == options.Prefix));
            if (!grouped && custom && part.Type == PartType.SegmentWildcard && part.Modifier == Modifier.None
                && next is { Prefix.Length: 0, Suffix.Length: 0 } following)
            {
                grouped = following.Type == PartType.Fixed
                    ? following.Value.Length > 0 && IsNameChar(At(following.Value, 0, out _), first: false)
                    : char.IsAsciiDigit(following.Name[0]);
            }

            if (!grouped && part.Prefix.Length == 0 && previous is { Type: PartType.Fixed, Value.Length: > 0 } before && before.Value[^1] == options.Prefix)
            {
                grouped = true;
            }

            if (grouped)
            {
                result.Append('{');
            }

            result.Append(EscapePattern(part.Prefix));
            if (custom)
            {
                result.Append(':').Append(part.Name);
            }

            if (part.Type == PartType.Regexp)
            {
                result.Append('(').Append(part.Value).Append(')');
            }
            else if (part.Type == PartType.SegmentWildcard && !custom)
            {
                result.Append('(').Append(SegmentWildcard(options)).Append(')');
            }
            else if (part.Type == PartType.FullWildcard)
            {
                bool bare = !custom && (previous is not { } p || p.Type == PartType.Fixed || p.Modifier != Modifier.None || grouped || part.Prefix.Length > 0);
                result.Append(bare ? "*" : "(.*)");
            }

            if (part.Type == PartType.SegmentWildcard && custom && part.Suffix.Length > 0 && IsNameChar(At(part.Suffix, 0, out _), first: false))
            {
                result.Append('\\');
            }

            result.Append(EscapePattern(part.Suffix));
            if (grouped)
            {
                result.Append('}');
            }

            result.Append(modifier);
        }

        return result.ToString();
    }
}
