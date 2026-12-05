using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>
/// A Fetch "header list" (Fetch Standard §2.2): an ordered list of name/value pairs where names compare case-insensitively. Several
/// requests and responses, and the <see cref="Headers"/> object that shows them, share one list by reference.
/// </summary>
internal sealed class HeaderList
{
    private readonly List<KeyValuePair<string, string>> _items = [];

    /// <summary>Changes with every mutation; an iteration over the sorted view compares it to notice that the list changed under it.</summary>
    internal int Version { get; private set; }

    /// <summary>The number of pairs.</summary>
    internal int Count => _items.Count;

    /// <summary>The pairs in order, with the names as they were given.</summary>
    internal IReadOnlyList<KeyValuePair<string, string>> Items => _items;

    /// <summary>Whether a pair with the name exists (Fetch "header list contains").</summary>
    internal bool Contains(string name)
    {
        foreach (KeyValuePair<string, string> p in _items)
        {
            if (string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The values of every pair with the name joined by <c>, </c> (Fetch "get"), or null when there is none.</summary>
    internal string? Get(string name)
    {
        string? result = null;
        foreach (KeyValuePair<string, string> p in _items)
        {
            if (string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                result = result is null ? p.Value : result + ", " + p.Value;
            }
        }

        return result;
    }

    /// <summary>Fetch "append": adds a pair; when a pair with the name exists, its first spelling of the name is used.</summary>
    internal void Append(string name, string value)
    {
        foreach (KeyValuePair<string, string> p in _items)
        {
            if (string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                name = p.Key;
                break;
            }
        }

        Version++;
        _items.Add(new KeyValuePair<string, string>(name, value));
    }

    /// <summary>Fetch "set": replaces the first pair with the name and removes the others, or appends.</summary>
    internal void Set(string name, string value)
    {
        Version++;
        for (int i = 0; i < _items.Count; i++)
        {
            if (string.Equals(_items[i].Key, name, StringComparison.OrdinalIgnoreCase))
            {
                _items[i] = new KeyValuePair<string, string>(_items[i].Key, value);
                for (int j = _items.Count - 1; j > i; j--)
                {
                    if (string.Equals(_items[j].Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        _items.RemoveAt(j);
                    }
                }

                return;
            }
        }

        Version++;
        _items.Add(new KeyValuePair<string, string>(name, value));
    }

    /// <summary>Fetch "delete": removes every pair with the name.</summary>
    internal void Delete(string name)
    {
        Version++;
        _items.RemoveAll(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Removes every pair.</summary>
    internal void Clear()
    {
        Version++;
        _items.Clear();
    }

    /// <summary>A copy of the list.</summary>
    internal HeaderList Clone()
    {
        HeaderList copy = new();
        copy._items.AddRange(_items);
        return copy;
    }

    /// <summary>
    /// Fetch "sort and combine": names lower-cased and sorted by code unit, values of one name joined by <c>, </c>; every
    /// <c>set-cookie</c> pair stays separate.
    /// </summary>
    internal List<KeyValuePair<string, string>> SortAndCombine()
    {
        List<string> names = [];
        foreach (KeyValuePair<string, string> p in _items)
        {
            string lower = p.Key.ToLowerInvariant();
            if (!names.Contains(lower))
            {
                names.Add(lower);
            }
        }

        names.Sort(StringComparer.Ordinal);
        List<KeyValuePair<string, string>> result = [];
        foreach (string name in names)
        {
            if (name == "set-cookie")
            {
                foreach (KeyValuePair<string, string> p in _items)
                {
                    if (string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(new KeyValuePair<string, string>(name, p.Value));
                    }
                }
            }
            else
            {
                result.Add(new KeyValuePair<string, string>(name, Get(name)!));
            }
        }

        return result;
    }

    /// <summary>Fetch "extract header values" then "get, decode, and split": the comma-separated list values of a header, or null when it is absent.</summary>
    internal List<string>? GetDecodeAndSplit(string name)
    {
        string? value = Get(name);
        return value is null ? null : HeaderValueParser.GetDecodeAndSplit(value);
    }
}

/// <summary>Header names and values as Fetch defines them: validity, normalization and the lists of special names.</summary>
internal static class HeaderRules
{
    /// <summary>The most characters a header name or value may have before the engine refuses it; a bound on untrusted input.</summary>
    internal const int MaxLength = 1 << 20;

    /// <summary>An HTTP token (RFC 9110 §5.6.2): one or more of the token characters. Used for header names and methods.</summary>
    internal static bool IsToken(string s)
    {
        if (s.Length == 0)
        {
            return false;
        }

        foreach (char c in s)
        {
            if (!IsTokenChar(c))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsTokenChar(char c) =>
        c < 0x80 && (char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal));

    /// <summary>Fetch "normalize a byte sequence": strips leading and trailing HTTP whitespace (tab, LF, CR, space).</summary>
    internal static string Normalize(string value)
    {
        int start = 0;
        int end = value.Length;
        while (start < end && IsHttpWhitespace(value[start]))
        {
            start++;
        }

        while (end > start && IsHttpWhitespace(value[end - 1]))
        {
            end--;
        }

        return value[start..end];
    }

    internal static bool IsHttpWhitespace(char c) => c is '\t' or '\n' or '\r' or ' ';

    /// <summary>Fetch "header value" validity: no NUL, CR or LF, and no leading or trailing HTTP whitespace.</summary>
    internal static bool IsValidValue(string value)
    {
        if (value.Length > MaxLength)
        {
            return false;
        }

        if (value.Length > 0 && (IsHttpWhitespace(value[0]) || IsHttpWhitespace(value[^1])))
        {
            return false;
        }

        foreach (char c in value)
        {
            if (c is '\0' or '\n' or '\r')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True when every code unit is at most U+00FF (the Web IDL <c>ByteString</c> condition).</summary>
    internal static bool IsByteString(string s)
    {
        foreach (char c in s)
        {
            if (c > 0xFF)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Fetch "forbidden method": <c>CONNECT</c>, <c>TRACE</c> or <c>TRACK</c>, ignoring case.</summary>
    internal static bool IsForbiddenMethod(string method) =>
        string.Equals(method, "CONNECT", StringComparison.OrdinalIgnoreCase)
        || string.Equals(method, "TRACE", StringComparison.OrdinalIgnoreCase)
        || string.Equals(method, "TRACK", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fetch "normalize a method": the methods HTTP defines in upper case, anything else as given.</summary>
    internal static string NormalizeMethod(string method) =>
        method.ToUpperInvariant() is "DELETE" or "GET" or "HEAD" or "OPTIONS" or "POST" or "PUT" ? method.ToUpperInvariant() : method;

    /// <summary>Fetch "CORS-safelisted method".</summary>
    internal static bool IsCorsSafelistedMethod(string method) => method is "GET" or "HEAD" or "POST";

    /// <summary>Fetch "forbidden request-header" (§2.2.2): names the user agent controls, with the method-override headers judged by value.</summary>
    internal static bool IsForbiddenRequestHeader(string name, string value)
    {
        string lower = name.ToLowerInvariant();
        if (lower is "accept-charset" or "accept-encoding" or "access-control-request-headers" or "access-control-request-method"
            or "connection" or "content-length" or "cookie" or "cookie2" or "date" or "dnt" or "expect" or "host" or "keep-alive"
            or "origin" or "referer" or "set-cookie" or "te" or "trailer" or "transfer-encoding" or "upgrade" or "via")
        {
            return true;
        }

        if (lower.StartsWith("proxy-", StringComparison.Ordinal) || lower.StartsWith("sec-", StringComparison.Ordinal))
        {
            return true;
        }

        if (lower is "x-http-method" or "x-http-method-override" or "x-method-override")
        {
            foreach (string method in HeaderValueParser.GetDecodeAndSplit(value))
            {
                if (IsForbiddenMethod(method))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Fetch "forbidden response-header name": <c>set-cookie</c> and <c>set-cookie2</c>.</summary>
    internal static bool IsForbiddenResponseHeaderName(string name) =>
        string.Equals(name, "set-cookie", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "set-cookie2", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fetch "no-CORS-safelisted request-header" (§2.2.2): <c>accept</c>, <c>accept-language</c>, <c>content-language</c> and a form-like <c>content-type</c>, with limited values.</summary>
    internal static bool IsNoCorsSafelistedRequestHeader(string name, string value)
    {
        if (!(name.ToLowerInvariant() is "accept" or "accept-language" or "content-language" or "content-type"))
        {
            return false;
        }

        return IsCorsSafelistedRequestHeader(name, value);
    }

    /// <summary>Fetch "CORS-safelisted request-header": a value of at most 128 bytes without unsafe bytes, and for <c>content-type</c> a form-like essence.</summary>
    internal static bool IsCorsSafelistedRequestHeader(string name, string value)
    {
        if (value.Length > 128)
        {
            return false;
        }

        switch (name.ToLowerInvariant())
        {
            case "accept":
                return !HasCorsUnsafeByte(value);
            case "accept-language":
            case "content-language":
                foreach (char c in value)
                {
                    bool ok = char.IsAsciiLetterOrDigit(c) || c is ' ' or '*' or ',' or '-' or '.' or ';' or '=';
                    if (!ok)
                    {
                        return false;
                    }
                }

                return true;
            case "content-type":
                if (HasCorsUnsafeByte(value))
                {
                    return false;
                }

                MimeType? mime = MimeType.Parse(value);
                return mime is not null && mime.Essence is "application/x-www-form-urlencoded" or "multipart/form-data" or "text/plain";
            case "range":
                return false;
            default:
                return false;
        }
    }

    private static bool HasCorsUnsafeByte(string value)
    {
        foreach (char c in value)
        {
            if ((c < 0x20 && c != '\t') || c is '"' or '(' or ')' or ':' or '<' or '>' or '?' or '@' or '[' or '\\' or ']' or '{' or '}' or (char)0x7F)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Fetch "CORS-safelisted response-header name" and the names a response lists in <c>Access-Control-Expose-Headers</c>: what a CORS-filtered response keeps.</summary>
    internal static bool IsCorsSafelistedResponseHeaderName(string name) =>
        name.ToLowerInvariant() is "cache-control" or "content-language" or "content-length" or "content-type" or "expires" or "last-modified" or "pragma";

    /// <summary>Whether a status is a redirect status (Fetch §2.2.3): 301, 302, 303, 307 or 308.</summary>
    internal static bool IsRedirectStatus(int status) => status is 301 or 302 or 303 or 307 or 308;

    /// <summary>Whether a status is a null body status: 101, 103, 204, 205 or 304.</summary>
    internal static bool IsNullBodyStatus(int status) => status is 101 or 103 or 204 or 205 or 304;

    /// <summary>The reason-phrase production (RFC 9112 §4): tab, space to tilde, and bytes above 0x7F.</summary>
    internal static bool IsReasonPhrase(string s)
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

    /// <summary>Isomorphic decode of bytes to a string: each byte becomes the code unit of the same value.</summary>
    internal static string IsomorphicDecode(ReadOnlySpan<byte> bytes)
    {
        return string.Create(bytes.Length, bytes.ToArray(), static (span, b) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                span[i] = (char)b[i];
            }
        });
    }

    /// <summary>The UTF-8 bytes of a string whose code units are all at most U+00FF read as bytes (the inverse of <see cref="IsomorphicDecode"/>).</summary>
    internal static byte[] IsomorphicEncode(string s)
    {
        byte[] bytes = new byte[s.Length];
        for (int i = 0; i < s.Length; i++)
        {
            bytes[i] = (byte)s[i];
        }

        return bytes;
    }
}

/// <summary>Parsing of header values that are lists (Fetch "get, decode, and split", §2.2).</summary>
internal static class HeaderValueParser
{
    /// <summary>
    /// Fetch "get, decode, and split a header value": decodes the value as UTF-8 when it holds bytes (an isomorphic-decoded string
    /// is converted back), then splits at commas outside double-quoted strings, trimming HTTP whitespace. Linear in the input and
    /// total: no input fails.
    /// </summary>
    internal static List<string> GetDecodeAndSplit(string value)
    {
        string input = DecodeIfUtf8(value);
        List<string> values = [];
        StringBuilder current = new();
        int i = 0;
        while (i < input.Length)
        {
            // Collect a sequence of code points that are neither a quote nor a comma.
            while (i < input.Length && input[i] is not ('"' or ','))
            {
                current.Append(input[i]);
                i++;
            }

            if (i < input.Length && input[i] == '"')
            {
                // Collect an HTTP quoted string, exact-value mode: the quotes and escapes stay in the output.
                int start = i;
                i++;
                while (i < input.Length)
                {
                    if (input[i] == '\\' && i + 1 < input.Length)
                    {
                        i += 2;
                        continue;
                    }

                    if (input[i] == '"')
                    {
                        i++;
                        break;
                    }

                    i++;
                }

                current.Append(input, start, i - start);
                if (i < input.Length)
                {
                    continue;
                }
            }

            if (i < input.Length && input[i] == ',')
            {
                values.Add(HeaderRules.Normalize(current.ToString()));
                current.Clear();
                i++;
            }
        }

        values.Add(HeaderRules.Normalize(current.ToString()));
        return values;
    }

    // Header values reach C# as strings of Latin-1 code units when they came off the wire; a value whose code units are all at most
    // 0xFF and that is valid UTF-8 as bytes is decoded as UTF-8, as the specification's byte-sequence steps do.
    internal static string DecodeIfUtf8(string value)
    {
        bool high = false;
        foreach (char c in value)
        {
            if (c > 0xFF)
            {
                return value;
            }

            high |= c >= 0x80;
        }

        if (!high)
        {
            return value;
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(HeaderRules.IsomorphicEncode(value));
        }
        catch (ArgumentException)
        {
            return value;
        }
    }
}
