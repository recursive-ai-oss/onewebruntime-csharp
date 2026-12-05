using System;
using System.Collections.Generic;
using System.Globalization;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>A syntax error in a Web IDL file, with its position.</summary>
internal sealed class IdlParseException : Exception
{
    /// <summary>Creates the exception.</summary>
    public IdlParseException(string file, int line, int column, string message)
        : base(string.Create(CultureInfo.InvariantCulture, $"{file}({line},{column}): {message}"))
    {
        File = file;
        Line = line;
        Column = column;
    }

    /// <summary>The file name given to the parser.</summary>
    public string File { get; }

    /// <summary>One-based line.</summary>
    public int Line { get; }

    /// <summary>One-based column.</summary>
    public int Column { get; }
}

internal enum TokenKind
{
    Identifier,
    Integer,
    Decimal,
    String,
    Ellipsis,
    Other,
    End,
}

internal readonly record struct Token(TokenKind Kind, string Text, int Line, int Column);

/// <summary>The Web IDL tokenizer (Web IDL §2.1 "Lexical grammar"): integers, decimals, identifiers, strings, comments and whitespace.</summary>
internal static class IdlLexer
{
    // Bounds: the input is a trusted data file, but the lexer still allocates one token per lexeme only.
    public static List<Token> Tokenize(string text, string file)
    {
        var tokens = new List<Token>();
        int i = 0, line = 1, lineStart = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\n')
            {
                line++;
                i++;
                lineStart = i;
                continue;
            }
            if (c is ' ' or '\t' or '\r')
            {
                i++;
                continue;
            }
            int col = i - lineStart + 1;
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    throw new IdlParseException(file, line, col, "unterminated comment");
                }
                for (int k = i; k < end; k++)
                {
                    if (text[k] == '\n')
                    {
                        line++;
                        lineStart = k + 1;
                    }
                }
                i = end + 2;
                continue;
            }
            if (c == '"')
            {
                int end = text.IndexOf('"', i + 1);
                if (end < 0)
                {
                    throw new IdlParseException(file, line, col, "unterminated string");
                }
                tokens.Add(new Token(TokenKind.String, text.Substring(i + 1, end - i - 1), line, col));
                i = end + 1;
                continue;
            }
            if (c == '.' && i + 2 < text.Length && text[i + 1] == '.' && text[i + 2] == '.')
            {
                tokens.Add(new Token(TokenKind.Ellipsis, "...", line, col));
                i += 3;
                continue;
            }
            if (IsDigit(c) || ((c == '-' || c == '.') && StartsNumber(text, i)))
            {
                int start = i;
                var kind = ScanNumber(text, ref i);
                tokens.Add(new Token(kind, text.Substring(start, i - start), line, col));
                continue;
            }
            if (c == '-' && string.CompareOrdinal(text, i, "-Infinity", 0, 9) == 0 && (i + 9 >= text.Length || !IsIdentPart(text[i + 9])))
            {
                tokens.Add(new Token(TokenKind.Identifier, "-Infinity", line, col));
                i += 9;
                continue;
            }
            if (IsAsciiLetter(c) || ((c == '_' || c == '-') && i + 1 < text.Length && IsAsciiLetter(text[i + 1])))
            {
                int start = i;
                i++;
                while (i < text.Length && IsIdentPart(text[i]))
                {
                    i++;
                }
                tokens.Add(new Token(TokenKind.Identifier, text.Substring(start, i - start), line, col));
                continue;
            }
            tokens.Add(new Token(TokenKind.Other, c.ToString(), line, col));
            i++;
        }
        tokens.Add(new Token(TokenKind.End, "", line, text.Length - lineStart + 1));
        return tokens;
    }

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private static bool IsAsciiLetter(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

    private static bool IsIdentPart(char c) => IsAsciiLetter(c) || IsDigit(c) || c == '_' || c == '-';

    private static bool StartsNumber(string t, int i)
    {
        int j = i;
        if (t[j] == '-')
        {
            j++;
        }
        if (j < t.Length && t[j] == '.')
        {
            j++;
        }
        return j < t.Length && IsDigit(t[j]);
    }

    // Integer: -?([1-9][0-9]*|0[Xx][0-9A-Fa-f]+|0[0-7]*); decimal: -?(([0-9]+\.[0-9]*|[0-9]*\.[0-9]+)([Ee][+-]?[0-9]+)?|[0-9]+[Ee][+-]?[0-9]+)
    private static TokenKind ScanNumber(string t, ref int i)
    {
        int p = i;
        if (t[p] == '-')
        {
            p++;
        }
        if (p + 1 < t.Length && t[p] == '0' && (t[p + 1] == 'x' || t[p + 1] == 'X'))
        {
            p += 2;
            while (p < t.Length && Uri.IsHexDigit(t[p]))
            {
                p++;
            }
            i = p;
            return TokenKind.Integer;
        }
        bool isDecimal = false;
        while (p < t.Length && IsDigit(t[p]))
        {
            p++;
        }
        if (p < t.Length && t[p] == '.')
        {
            isDecimal = true;
            p++;
            while (p < t.Length && IsDigit(t[p]))
            {
                p++;
            }
        }
        if (p < t.Length && (t[p] == 'e' || t[p] == 'E'))
        {
            int q = p + 1;
            if (q < t.Length && (t[q] == '+' || t[q] == '-'))
            {
                q++;
            }
            if (q < t.Length && IsDigit(t[q]))
            {
                while (q < t.Length && IsDigit(t[q]))
                {
                    q++;
                }
                isDecimal = true;
                p = q;
            }
        }
        i = p;
        return isDecimal ? TokenKind.Decimal : TokenKind.Integer;
    }
}
