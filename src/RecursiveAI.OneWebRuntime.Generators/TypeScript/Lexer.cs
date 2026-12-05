using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Generators.TypeScript;

/// <summary>The kinds of token a declaration file is made of (TypeScript handbook, "Declaration Files").</summary>
internal enum TokenKind
{
    /// <summary>An identifier or a keyword; the parser decides by text, because every keyword is also a legal property name.</summary>
    Identifier,
    /// <summary>A string literal; <see cref="Token.Text"/> holds the unescaped value.</summary>
    String,
    /// <summary>A numeric literal; <see cref="Token.Text"/> holds the source text.</summary>
    Number,
    /// <summary>A bigint literal such as <c>10n</c>.</summary>
    BigInt,
    /// <summary>A template literal with its raw text between the backticks.</summary>
    Template,
    /// <summary>Punctuation; one token per character except <c>=&gt;</c>, <c>...</c>, <c>?.</c>, <c>==</c> style pairs the parser never needs.</summary>
    Punct,
    /// <summary>End of file.</summary>
    End,
}

/// <summary>One lexical token with the position and trivia facts the parser needs.</summary>
internal sealed class Token
{
    public TokenKind Kind;
    public string Text = "";
    public int Start;
    public int End;
    public int Line;
    /// <summary>A line terminator sits between the previous token and this one (automatic semicolon insertion).</summary>
    public bool NewLineBefore;
    /// <summary>The text of the last <c>/** */</c> comment directly before this token, or null.</summary>
    public string? Doc;

    public bool Is(string text) => (Kind == TokenKind.Punct || Kind == TokenKind.Identifier) && Text == text;
}

/// <summary>A <c>/// &lt;reference .../&gt;</c> directive.</summary>
internal sealed class ReferenceDirective
{
    public string Kind = "";
    public string Value = "";
}

/// <summary>Splits declaration-file text into tokens. Errors are reported through <see cref="Error"/>, never thrown.</summary>
internal sealed class Lexer
{
    private readonly string _text;
    private int _pos;
    private int _line = 1;

    public string? Error;
    public int ErrorLine;
    public List<ReferenceDirective> References { get; } = new List<ReferenceDirective>();

    public Lexer(string text) { _text = text; }

    public static List<Token> Tokenize(string text, out Lexer lexer)
    {
        lexer = new Lexer(text);
        return lexer.Run();
    }

    private List<Token> Run()
    {
        var tokens = new List<Token>();
        string? doc = null;
        bool nl = false;
        if (_text.StartsWith("#!", StringComparison.Ordinal))
        {
            while (_pos < _text.Length && _text[_pos] != '\n') _pos++;
        }
        while (true)
        {
            // Trivia.
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (c == '\n') { _line++; nl = true; _pos++; }
                else if (c == ' ' || c == '\t' || c == '\r' || c == '\uFEFF' || c == '\u00A0' || c == '\v' || c == '\f' || c == '\u2028' || c == '\u2029') _pos++;
                else if (c == '/' && _pos + 1 < _text.Length && _text[_pos + 1] == '/')
                {
                    int s = _pos;
                    while (_pos < _text.Length && _text[_pos] != '\n') _pos++;
                    if (_text.Length - s > 3 && _text[s + 2] == '/') ParseReference(_text.Substring(s + 3, _pos - s - 3));
                }
                else if (c == '/' && _pos + 1 < _text.Length && _text[_pos + 1] == '*')
                {
                    int s = _pos;
                    int e = _text.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
                    if (e < 0) { Fail("Unterminated comment"); _pos = _text.Length; break; }
                    for (int i = s; i < e; i++) if (_text[i] == '\n') { _line++; nl = true; }
                    if (_text.Length > s + 2 && _text[s + 2] == '*' && e > s + 2) doc = _text.Substring(s + 3, e - s - 3);
                    _pos = e + 2;
                }
                else break;
            }
            if (_pos >= _text.Length)
            {
                tokens.Add(new Token { Kind = TokenKind.End, Start = _pos, End = _pos, Line = _line, NewLineBefore = nl });
                return tokens;
            }
            var t = new Token { Start = _pos, Line = _line, NewLineBefore = nl, Doc = doc };
            doc = null;
            nl = false;
            ScanToken(t);
            t.End = _pos;
            tokens.Add(t);
            if (Error != null) { tokens.Add(new Token { Kind = TokenKind.End, Start = _pos, End = _pos, Line = _line }); return tokens; }
        }
    }

    private void ParseReference(string body)
    {
        // /// <reference types="node" />
        int i = body.IndexOf("<reference", StringComparison.Ordinal);
        if (i < 0) return;
        foreach (string kind in new[] { "types", "path", "lib" })
        {
            int k = body.IndexOf(kind + "=", i, StringComparison.Ordinal);
            if (k < 0) continue;
            int q = k + kind.Length + 1;
            if (q >= body.Length) continue;
            char quote = body[q];
            if (quote != '"' && quote != '\'') continue;
            int e = body.IndexOf(quote, q + 1);
            if (e < 0) continue;
            References.Add(new ReferenceDirective { Kind = kind, Value = body.Substring(q + 1, e - q - 1) });
        }
    }

    private void Fail(string message)
    {
        if (Error == null) { Error = message; ErrorLine = _line; }
    }

    private static bool IsIdStart(char c) => c == '_' || c == '$' || char.IsLetter(c);
    private static bool IsIdPart(char c) => c == '_' || c == '$' || char.IsLetterOrDigit(c) || c == '\u200C' || c == '\u200D';

    private void ScanToken(Token t)
    {
        char c = _text[_pos];
        if (IsIdStart(c) || c == '#' && _pos + 1 < _text.Length && IsIdStart(_text[_pos + 1]))
        {
            int s = _pos++;
            while (_pos < _text.Length && IsIdPart(_text[_pos])) _pos++;
            t.Kind = TokenKind.Identifier;
            t.Text = _text.Substring(s, _pos - s);
            return;
        }
        if (c == '\\')
        {
            // Unicode escape in an identifier is vanishingly rare in declaration files; treat as an error.
            Fail("Unsupported escape in identifier");
            _pos++;
            return;
        }
        if (char.IsDigit(c) || c == '.' && _pos + 1 < _text.Length && char.IsDigit(_text[_pos + 1]))
        {
            ScanNumber(t);
            return;
        }
        if (c == '"' || c == '\'')
        {
            ScanString(t, c);
            return;
        }
        if (c == '`')
        {
            ScanTemplate(t);
            return;
        }
        t.Kind = TokenKind.Punct;
        if (c == '.' && Peek(1) == '.' && Peek(2) == '.') { t.Text = "..."; _pos += 3; return; }
        if (c == '=' && Peek(1) == '>') { t.Text = "=>"; _pos += 2; return; }
        if ("{}()[];,<>:?=.|&*+-/%!~^@".IndexOf(c) >= 0) { t.Text = c.ToString(); _pos++; return; }
        Fail("Unexpected character '" + c + "'");
        _pos++;
    }

    private char Peek(int n) => _pos + n < _text.Length ? _text[_pos + n] : '\0';

    private void ScanNumber(Token t)
    {
        int s = _pos;
        if (_text[_pos] == '0' && (Peek(1) == 'x' || Peek(1) == 'X' || Peek(1) == 'b' || Peek(1) == 'B' || Peek(1) == 'o' || Peek(1) == 'O'))
        {
            _pos += 2;
            while (_pos < _text.Length && (Uri.IsHexDigit(_text[_pos]) || _text[_pos] == '_')) _pos++;
        }
        else
        {
            while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '_')) _pos++;
            if (_pos < _text.Length && _text[_pos] == '.')
            {
                _pos++;
                while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '_')) _pos++;
            }
            if (_pos < _text.Length && (_text[_pos] == 'e' || _text[_pos] == 'E'))
            {
                int save = _pos++;
                if (_pos < _text.Length && (_text[_pos] == '+' || _text[_pos] == '-')) _pos++;
                if (_pos < _text.Length && char.IsDigit(_text[_pos])) { while (_pos < _text.Length && char.IsDigit(_text[_pos])) _pos++; }
                else _pos = save;
            }
        }
        t.Kind = TokenKind.Number;
        if (_pos < _text.Length && _text[_pos] == 'n') { _pos++; t.Kind = TokenKind.BigInt; }
        t.Text = _text.Substring(s, _pos - s).Replace("_", "");
    }

    private void ScanString(Token t, char quote)
    {
        _pos++;
        var sb = new StringBuilder();
        while (true)
        {
            if (_pos >= _text.Length || _text[_pos] == '\n') { Fail("Unterminated string literal"); break; }
            char c = _text[_pos++];
            if (c == quote) break;
            if (c != '\\') { sb.Append(c); continue; }
            if (_pos >= _text.Length) { Fail("Unterminated string literal"); break; }
            char e = _text[_pos++];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'v': sb.Append('\v'); break;
                case '0': sb.Append('\0'); break;
                case '\r': if (Peek(0) == '\n') _pos++; _line++; break;
                case '\n': _line++; break;
                case 'x':
                    if (_pos + 2 <= _text.Length && int.TryParse(_text.Substring(_pos, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int x)) { sb.Append((char)x); _pos += 2; }
                    else Fail("Bad \\x escape");
                    break;
                case 'u':
                    if (Peek(0) == '{')
                    {
                        int close = _text.IndexOf('}', _pos);
                        if (close > _pos && int.TryParse(_text.Substring(_pos + 1, close - _pos - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp) && cp <= 0x10FFFF)
                        {
                            sb.Append(char.ConvertFromUtf32(cp >= 0xD800 && cp <= 0xDFFF ? 0xFFFD : cp));
                            _pos = close + 1;
                        }
                        else Fail("Bad \\u escape");
                    }
                    else if (_pos + 4 <= _text.Length && int.TryParse(_text.Substring(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int u)) { sb.Append((char)u); _pos += 4; }
                    else Fail("Bad \\u escape");
                    break;
                default: sb.Append(e); break;
            }
        }
        t.Kind = TokenKind.String;
        t.Text = sb.ToString();
    }

    private void ScanTemplate(Token t)
    {
        // Template literal types: keep the raw text. Substitutions may nest further templates and braces.
        int start = ++_pos;
        int depth = 0;
        while (true)
        {
            if (_pos >= _text.Length) { Fail("Unterminated template literal"); break; }
            char c = _text[_pos];
            if (c == '\n') _line++;
            if (c == '\\') { _pos += 2; continue; }
            if (depth == 0 && c == '`') break;
            if (c == '$' && Peek(1) == '{') { depth++; _pos += 2; continue; }
            if (depth > 0 && c == '}') { depth--; _pos++; continue; }
            if (depth > 0 && c == '`')
            {
                // A nested template inside a substitution.
                _pos++;
                int inner = 0;
                while (_pos < _text.Length && !(inner == 0 && _text[_pos] == '`'))
                {
                    if (_text[_pos] == '\\') _pos++;
                    else if (_text[_pos] == '$' && Peek(1) == '{') { inner++; _pos++; }
                    else if (inner > 0 && _text[_pos] == '}') inner--;
                    _pos++;
                }
                _pos++;
                continue;
            }
            _pos++;
        }
        t.Kind = TokenKind.Template;
        t.Text = _pos <= _text.Length ? _text.Substring(start, Math.Min(_pos, _text.Length) - start) : "";
        _pos++;
        if (_pos > _text.Length) _pos = _text.Length;
    }
}
