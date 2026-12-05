using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Generators.Json;

/// <summary>
/// A parsed JSON value (RFC 8259). The generator ships no dependencies, so it reads the small JSON files it needs
/// (package.json, custom-elements.json) with this reader. Object member order is kept: package.json "exports" conditions are order-sensitive.
/// </summary>
internal sealed class JsonValue
{
    public enum Kind { Null, Bool, Number, String, Array, Object }

    public Kind Type;
    public string? String;
    public double Number;
    public bool Bool;
    public List<JsonValue>? Items;
    public List<KeyValuePair<string, JsonValue>>? Members;

    public static readonly JsonValue Null = new JsonValue { Type = Kind.Null };

    public bool IsObject => Type == Kind.Object;
    public bool IsArray => Type == Kind.Array;
    public bool IsString => Type == Kind.String;

    /// <summary>The member with this name, or <see cref="Null"/> when absent or this is not an object. Never null, so chains read well.</summary>
    public JsonValue this[string name]
    {
        get
        {
            if (Members != null)
                foreach (var m in Members)
                    if (m.Key == name) return m.Value;
            return Null;
        }
    }

    /// <summary>The string value, or null when this is not a string.</summary>
    public string? AsString => Type == Kind.String ? String : null;

    /// <summary>The elements of an array; empty for anything else.</summary>
    public IReadOnlyList<JsonValue> AsArray => Items ?? (IReadOnlyList<JsonValue>)Array.Empty<JsonValue>();

    /// <summary>The members of an object in file order; empty for anything else.</summary>
    public IReadOnlyList<KeyValuePair<string, JsonValue>> AsObject => Members ?? (IReadOnlyList<KeyValuePair<string, JsonValue>>)Array.Empty<KeyValuePair<string, JsonValue>>();

    public bool IsTrue => Type == Kind.Bool && Bool;
}

/// <summary>A strict JSON parser with a nesting limit and a size limit. Failure is reported as null plus an error message, never an exception.</summary>
internal sealed class JsonReader
{
    private const int MaxDepth = 128;
    private const int MaxLength = 64 * 1024 * 1024;

    private readonly string _s;
    private int _p;
    private string? _error;

    private JsonReader(string s) { _s = s; }

    public static JsonValue? Parse(string text, out string? error)
    {
        if (text.Length > MaxLength) { error = "JSON text is too large"; return null; }
        var r = new JsonReader(text);
        r.SkipWs();
        var v = r.ParseValue(0);
        if (v != null) { r.SkipWs(); if (r._p != r._s.Length) { r._error = "Unexpected trailing characters"; v = null; } }
        error = r._error == null ? null : r._error + " at offset " + r._p.ToString(CultureInfo.InvariantCulture);
        return v;
    }

    private void SkipWs()
    {
        if (_p == 0 && _s.Length > 0 && _s[0] == '\uFEFF') _p = 1;
        while (_p < _s.Length && (_s[_p] == ' ' || _s[_p] == '\t' || _s[_p] == '\n' || _s[_p] == '\r')) _p++;
    }

    private JsonValue? Fail(string m) { if (_error == null) _error = m; return null; }

    private JsonValue? ParseValue(int depth)
    {
        if (depth > MaxDepth) return Fail("Nesting too deep");
        if (_p >= _s.Length) return Fail("Unexpected end");
        char c = _s[_p];
        switch (c)
        {
            case '{':
            {
                _p++;
                var v = new JsonValue { Type = JsonValue.Kind.Object, Members = new List<KeyValuePair<string, JsonValue>>() };
                SkipWs();
                if (_p < _s.Length && _s[_p] == '}') { _p++; return v; }
                while (true)
                {
                    SkipWs();
                    if (_p >= _s.Length || _s[_p] != '"') return Fail("Expected a property name");
                    string? key = ParseString();
                    if (key == null) return null;
                    SkipWs();
                    if (_p >= _s.Length || _s[_p] != ':') return Fail("Expected ':'");
                    _p++;
                    SkipWs();
                    var val = ParseValue(depth + 1);
                    if (val == null) return null;
                    v.Members.Add(new KeyValuePair<string, JsonValue>(key, val));
                    SkipWs();
                    if (_p < _s.Length && _s[_p] == ',') { _p++; continue; }
                    if (_p < _s.Length && _s[_p] == '}') { _p++; return v; }
                    return Fail("Expected ',' or '}'");
                }
            }
            case '[':
            {
                _p++;
                var v = new JsonValue { Type = JsonValue.Kind.Array, Items = new List<JsonValue>() };
                SkipWs();
                if (_p < _s.Length && _s[_p] == ']') { _p++; return v; }
                while (true)
                {
                    SkipWs();
                    var val = ParseValue(depth + 1);
                    if (val == null) return null;
                    v.Items.Add(val);
                    SkipWs();
                    if (_p < _s.Length && _s[_p] == ',') { _p++; continue; }
                    if (_p < _s.Length && _s[_p] == ']') { _p++; return v; }
                    return Fail("Expected ',' or ']'");
                }
            }
            case '"':
            {
                string? str = ParseString();
                return str == null ? null : new JsonValue { Type = JsonValue.Kind.String, String = str };
            }
            case 't': return Literal("true", new JsonValue { Type = JsonValue.Kind.Bool, Bool = true });
            case 'f': return Literal("false", new JsonValue { Type = JsonValue.Kind.Bool, Bool = false });
            case 'n': return Literal("null", JsonValue.Null);
            default:
                if (c == '-' || c >= '0' && c <= '9')
                {
                    int s = _p++;
                    while (_p < _s.Length && (char.IsDigit(_s[_p]) || ".eE+-".IndexOf(_s[_p]) >= 0)) _p++;
                    if (!double.TryParse(_s.Substring(s, _p - s), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return Fail("Bad number");
                    return new JsonValue { Type = JsonValue.Kind.Number, Number = d };
                }
                return Fail("Unexpected character");
        }
    }

    private JsonValue? Literal(string word, JsonValue v)
    {
        if (string.CompareOrdinal(_s, _p, word, 0, word.Length) != 0) return Fail("Bad literal");
        _p += word.Length;
        return v;
    }

    private string? ParseString()
    {
        _p++; // opening quote
        var sb = new StringBuilder();
        while (true)
        {
            if (_p >= _s.Length) { Fail("Unterminated string"); return null; }
            char c = _s[_p++];
            if (c == '"') return sb.ToString();
            if (c < ' ') { Fail("Control character in string"); return null; }
            if (c != '\\') { sb.Append(c); continue; }
            if (_p >= _s.Length) { Fail("Unterminated string"); return null; }
            char e = _s[_p++];
            switch (e)
            {
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    if (_p + 4 > _s.Length || !int.TryParse(_s.Substring(_p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int u)) { Fail("Bad \\u escape"); return null; }
                    sb.Append((char)u);
                    _p += 4;
                    break;
                default: Fail("Bad escape"); return null;
            }
        }
    }
}
