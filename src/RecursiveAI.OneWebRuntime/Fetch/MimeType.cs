using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>A MIME type record (MIME Sniffing Standard §4): type, subtype and an ordered set of parameters.</summary>
internal sealed class MimeType
{
    private readonly List<KeyValuePair<string, string>> _parameters = [];

    private MimeType(string type, string subtype)
    {
        Type = type;
        Subtype = subtype;
    }

    /// <summary>The type, lower-cased.</summary>
    internal string Type { get; }

    /// <summary>The subtype, lower-cased.</summary>
    internal string Subtype { get; }

    /// <summary>The essence: <c>type/subtype</c>.</summary>
    internal string Essence => Type + "/" + Subtype;

    /// <summary>The parameters in the order they were first seen; names lower-cased.</summary>
    internal IReadOnlyList<KeyValuePair<string, string>> Parameters => _parameters;

    /// <summary>The value of a parameter, or null.</summary>
    internal string? GetParameter(string name)
    {
        foreach (KeyValuePair<string, string> p in _parameters)
        {
            if (p.Key == name)
            {
                return p.Value;
            }
        }

        return null;
    }

    /// <summary>Sets a parameter, replacing the value when the name exists.</summary>
    internal void SetParameter(string name, string value)
    {
        for (int i = 0; i < _parameters.Count; i++)
        {
            if (_parameters[i].Key == name)
            {
                _parameters[i] = new KeyValuePair<string, string>(name, value);
                return;
            }
        }

        _parameters.Add(new KeyValuePair<string, string>(name, value));
    }

    /// <summary>A <c>text/html</c>-style essence check: <c>text/html</c>.</summary>
    internal bool IsHtml => Essence == "text/html";

    /// <summary>An XML MIME type: <c>text/xml</c>, <c>application/xml</c> or any <c>+xml</c> subtype.</summary>
    internal bool IsXml => Essence is "text/xml" or "application/xml" || Subtype.EndsWith("+xml", StringComparison.Ordinal);

    /// <summary>A JSON MIME type: <c>application/json</c>, <c>text/json</c> or any <c>+json</c> subtype.</summary>
    internal bool IsJson => Essence is "application/json" or "text/json" || Subtype.EndsWith("+json", StringComparison.Ordinal);

    /// <summary>MIME Sniffing "parse a MIME type" (§4.4); null when the input does not parse.</summary>
    internal static MimeType? Parse(string input)
    {
        int pos = 0;
        int end = input.Length;
        while (pos < end && IsHttpWhitespace(input[pos]))
        {
            pos++;
        }

        while (end > pos && IsHttpWhitespace(input[end - 1]))
        {
            end--;
        }

        int slash = input.IndexOf('/', pos, end - pos);
        if (slash < 0)
        {
            return null;
        }

        string type = input[pos..slash];
        if (type.Length == 0 || !AllTokenChars(type))
        {
            return null;
        }

        pos = slash + 1;
        int semi = input.IndexOf(';', pos, end - pos);
        string subtype = TrimTrailingWhitespace(input[pos..(semi < 0 ? end : semi)]);
        if (subtype.Length == 0 || !AllTokenChars(subtype))
        {
            return null;
        }

        MimeType mime = new(type.ToLowerInvariant(), subtype.ToLowerInvariant());
        pos = semi < 0 ? end : semi;
        while (pos < end)
        {
            pos++; // the semicolon
            while (pos < end && IsHttpWhitespace(input[pos]))
            {
                pos++;
            }

            int nameStart = pos;
            while (pos < end && input[pos] is not (';' or '='))
            {
                pos++;
            }

            string name = input[nameStart..pos].ToLowerInvariant();
            if (pos < end && input[pos] == ';')
            {
                continue;
            }

            if (pos >= end)
            {
                break;
            }

            pos++; // the equals sign
            string value;
            if (pos < end && input[pos] == '"')
            {
                StringBuilder sb = new();
                pos++;
                while (pos < end)
                {
                    char c = input[pos++];
                    if (c == '\\' && pos < end)
                    {
                        sb.Append(input[pos++]);
                    }
                    else if (c == '"')
                    {
                        break;
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                value = sb.ToString();
                while (pos < end && input[pos] != ';')
                {
                    pos++;
                }
            }
            else
            {
                int valueStart = pos;
                while (pos < end && input[pos] != ';')
                {
                    pos++;
                }

                value = TrimTrailingWhitespace(input[valueStart..pos]);
                if (value.Length == 0)
                {
                    continue;
                }
            }

            if (name.Length > 0 && AllTokenChars(name) && IsQuotedStringTokenValue(value) && mime.GetParameter(name) is null)
            {
                mime._parameters.Add(new KeyValuePair<string, string>(name, value));
            }
        }

        return mime;
    }

    /// <summary>MIME Sniffing "serialize a MIME type" (§4.5).</summary>
    public override string ToString()
    {
        StringBuilder sb = new(Essence);
        foreach (KeyValuePair<string, string> p in _parameters)
        {
            sb.Append(';').Append(p.Key).Append('=');
            if (p.Value.Length == 0 || !AllTokenChars(p.Value))
            {
                sb.Append('"');
                foreach (char c in p.Value)
                {
                    if (c is '"' or '\\')
                    {
                        sb.Append('\\');
                    }

                    sb.Append(c);
                }

                sb.Append('"');
            }
            else
            {
                sb.Append(p.Value);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Fetch "extract a MIME type" (§3.3.? header list): the MIME type the <c>Content-Type</c> headers of a list name. The last
    /// parseable value wins, and a missing charset parameter is inherited from the previous value of the same essence.
    /// </summary>
    internal static MimeType? Extract(HeaderList headers)
    {
        List<string>? values = headers.GetDecodeAndSplit("content-type");
        if (values is null)
        {
            return null;
        }

        MimeType? result = null;
        string? charset = null;
        foreach (string value in values)
        {
            MimeType? parsed = Parse(value);
            if (parsed is null || parsed.Essence == "*/*")
            {
                continue;
            }

            if (result is null || result.Essence != parsed.Essence)
            {
                charset = null;
                string? cs = parsed.GetParameter("charset");
                if (cs is not null)
                {
                    charset = cs;
                }

                result = parsed;
            }
            else if (parsed.GetParameter("charset") is null && charset is not null)
            {
                parsed.SetParameter("charset", charset);
                result = parsed;
            }
            else
            {
                result = parsed;
            }
        }

        return result;
    }

    private static bool IsHttpWhitespace(char c) => c is '\t' or '\n' or '\r' or ' ';

    private static string TrimTrailingWhitespace(string s)
    {
        int end = s.Length;
        while (end > 0 && IsHttpWhitespace(s[end - 1]))
        {
            end--;
        }

        return s[..end];
    }

    private static bool AllTokenChars(string s)
    {
        foreach (char c in s)
        {
            if (!HeaderRules.IsTokenChar(c))
            {
                return false;
            }
        }

        return true;
    }

    // An HTTP quoted-string token code point: tab, space to tilde, and 0x80 to 0xFF.
    private static bool IsQuotedStringTokenValue(string s)
    {
        foreach (char c in s)
        {
            if (!(c == '\t' || (c >= 0x20 && c <= 0x7E) || (c >= 0x80 && c <= 0xFF)))
            {
                return false;
            }
        }

        return true;
    }
}
