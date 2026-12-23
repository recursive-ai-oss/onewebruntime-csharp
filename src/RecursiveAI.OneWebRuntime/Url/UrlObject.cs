using RecursiveAI.OneWebRuntime.Encoding;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>The application/x-www-form-urlencoded parser and serializer (URL Standard §5.1).</summary>
internal static class FormUrlEncoded
{
    /// <summary>Parses bytes into a list of name-value pairs.</summary>
    internal static List<KeyValuePair<string, string>> Parse(ReadOnlySpan<byte> input)
    {
        List<KeyValuePair<string, string>> output = [];
        int start = 0;
        while (start <= input.Length)
        {
            int amp = input[start..].IndexOf((byte)'&');
            ReadOnlySpan<byte> sequence = amp < 0 ? input[start..] : input.Slice(start, amp);
            start += (amp < 0 ? input.Length - start : amp) + 1;
            if (sequence.IsEmpty)
            {
                continue;
            }

            int eq = sequence.IndexOf((byte)'=');
            ReadOnlySpan<byte> name = eq < 0 ? sequence : sequence[..eq];
            ReadOnlySpan<byte> value = eq < 0 ? default : sequence[(eq + 1)..];
            output.Add(new KeyValuePair<string, string>(DecodePart(name), DecodePart(value)));
        }

        return output;
    }

    /// <summary>Parses a string (UTF-8 encoded first).</summary>
    internal static List<KeyValuePair<string, string>> Parse(string input) => Parse(System.Text.Encoding.UTF8.GetBytes(PercentEncoding.ScrubSurrogates(input)));

    private static string DecodePart(ReadOnlySpan<byte> part)
    {
        byte[] copy = part.ToArray();
        for (int i = 0; i < copy.Length; i++)
        {
            if (copy[i] == '+')
            {
                copy[i] = (byte)' ';
            }
        }

        return PercentEncoding.Utf8DecodeWithoutBom(PercentEncoding.DecodeBytes(copy));
    }

    /// <summary>The application/x-www-form-urlencoded byte serializer for one string: space becomes plus.</summary>
    internal static string SerializeString(string s, WebEncoding? encoding = null)
    {
        StringBuilder sb = new(s.Length + 8);
        byte[] bytes = Encoders.Encode(PercentEncoding.ScrubSurrogates(s), encoding);
        foreach (byte b in bytes)
        {
            if (b == ' ')
            {
                sb.Append('+');
            }
            else if (PercentEncoding.InSet(b, PercentEncodeSet.FormUrlEncoded))
            {
                PercentEncoding.AppendByte(sb, b);
            }
            else
            {
                sb.Append((char)b);
            }
        }

        return sb.ToString();
    }

    /// <summary>Serializes pairs: name=value joined by &amp;.</summary>
    internal static string Serialize(IReadOnlyList<KeyValuePair<string, string>> pairs, WebEncoding? encoding = null)
    {
        StringBuilder sb = new();
        foreach (KeyValuePair<string, string> p in pairs)
        {
            if (sb.Length > 0)
            {
                sb.Append('&');
            }

            sb.Append(SerializeString(p.Key, encoding)).Append('=').Append(SerializeString(p.Value, encoding));
        }

        return sb.ToString();
    }
}

/// <summary>
/// The behaviour of <c>URLSearchParams</c> (URL Standard §6.2): a list of pairs, optionally attached to a <see cref="UrlObject"/> whose
/// query it keeps up to date. Threading: event-loop thread only.
/// </summary>
internal sealed class UrlSearchParamsData
{
    private readonly UrlObject? _url;

    internal UrlSearchParamsData(UrlObject? url = null) => _url = url;

    /// <summary>The list of name-value pairs.</summary>
    internal List<KeyValuePair<string, string>> List { get; set; } = [];

    /// <summary>Creates from a query string (a leading '?' is removed).</summary>
    internal static UrlSearchParamsData FromString(string init)
    {
        UrlSearchParamsData d = new();
        d.List = FormUrlEncoded.Parse(init.StartsWith('?') ? init[1..] : init);
        return d;
    }

    /// <summary>Creates from a sequence of pairs; a pair of any other length throws a TypeError.</summary>
    internal static UrlSearchParamsData FromPairs(IEnumerable<IReadOnlyList<string>> pairs)
    {
        UrlSearchParamsData d = new();
        foreach (IReadOnlyList<string> pair in pairs)
        {
            if (pair.Count != 2)
            {
                throw WebErrors.TypeError("URLSearchParams: each pair of a sequence initializer must have exactly two elements");
            }

            d.List.Add(new KeyValuePair<string, string>(PercentEncoding.ScrubSurrogates(pair[0]), PercentEncoding.ScrubSurrogates(pair[1])));
        }

        return d;
    }

    /// <summary>Creates from a record.</summary>
    internal static UrlSearchParamsData FromRecord(IEnumerable<KeyValuePair<string, string>> record)
    {
        UrlSearchParamsData d = new();
        foreach (KeyValuePair<string, string> kv in record)
        {
            d.List.Add(new KeyValuePair<string, string>(PercentEncoding.ScrubSurrogates(kv.Key), PercentEncoding.ScrubSurrogates(kv.Value)));
        }

        return d;
    }

    /// <summary>The number of pairs (<c>size</c>).</summary>
    internal int Size => List.Count;

    /// <summary>The update steps (§6.2): writes the serialized list back to the URL's query.</summary>
    internal void Update()
    {
        if (_url is null)
        {
            return;
        }

        string serialized = FormUrlEncoded.Serialize(List);
        _url.Record.Query = serialized.Length == 0 ? null : serialized;
    }

    /// <summary><c>append(name, value)</c>.</summary>
    internal void Append(string name, string value)
    {
        List.Add(new KeyValuePair<string, string>(PercentEncoding.ScrubSurrogates(name), PercentEncoding.ScrubSurrogates(value)));
        Update();
    }

    /// <summary><c>delete(name, value)</c>: with a value, only pairs with both equal are removed.</summary>
    internal void Delete(string name, string? value = null)
    {
        name = PercentEncoding.ScrubSurrogates(name);
        value = value is null ? null : PercentEncoding.ScrubSurrogates(value);
        List.RemoveAll(p => p.Key == name && (value is null || p.Value == value));
        Update();
    }

    /// <summary><c>get(name)</c>.</summary>
    internal string? Get(string name)
    {
        name = PercentEncoding.ScrubSurrogates(name);
        foreach (KeyValuePair<string, string> p in List)
        {
            if (p.Key == name)
            {
                return p.Value;
            }
        }

        return null;
    }

    /// <summary><c>getAll(name)</c>.</summary>
    internal IReadOnlyList<string> GetAll(string name)
    {
        name = PercentEncoding.ScrubSurrogates(name);
        List<string> result = [];
        foreach (KeyValuePair<string, string> p in List)
        {
            if (p.Key == name)
            {
                result.Add(p.Value);
            }
        }

        return result;
    }

    /// <summary><c>has(name, value)</c>.</summary>
    internal bool Has(string name, string? value = null)
    {
        name = PercentEncoding.ScrubSurrogates(name);
        value = value is null ? null : PercentEncoding.ScrubSurrogates(value);
        foreach (KeyValuePair<string, string> p in List)
        {
            if (p.Key == name && (value is null || p.Value == value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary><c>set(name, value)</c>: replaces the first match in place and removes the rest, else appends.</summary>
    internal void Set(string name, string value)
    {
        name = PercentEncoding.ScrubSurrogates(name);
        value = PercentEncoding.ScrubSurrogates(value);
        bool found = false;
        for (int i = 0; i < List.Count; i++)
        {
            if (List[i].Key != name)
            {
                continue;
            }

            if (!found)
            {
                List[i] = new KeyValuePair<string, string>(name, value);
                found = true;
            }
            else
            {
                List.RemoveAt(i);
                i--;
            }
        }

        if (!found)
        {
            List.Add(new KeyValuePair<string, string>(name, value));
        }

        Update();
    }

    /// <summary><c>sort()</c>: stable sort by name's UTF-16 code units.</summary>
    internal void Sort()
    {
        KeyValuePair<string, string>[] arr = [.. List];
        // Array.Sort is unstable; sort an index-tagged copy so equal names keep their relative order.
        int[] order = new int[arr.Length];
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }

        Array.Sort(order, (a, b) =>
        {
            int c = string.CompareOrdinal(arr[a].Key, arr[b].Key);
            return c != 0 ? c : a.CompareTo(b);
        });
        List = [.. order.Select(i => arr[i])];
        Update();
    }

    /// <summary><c>toString()</c>.</summary>
    public override string ToString() => FormUrlEncoded.Serialize(List);
}

/// <summary>
/// The behaviour of <c>URL</c> (URL Standard §6.1): a URL record plus the <c>searchParams</c> object kept in step with its query.
/// Failures the specification calls TypeError throw an <see cref="ArgumentException"/>.
/// </summary>
internal sealed class UrlObject
{
    /// <summary>The URL record.</summary>
    internal UrlRecord Record { get; private set; }

    /// <summary>The associated URLSearchParams list.</summary>
    internal UrlSearchParamsData SearchParams { get; }

    private UrlObject(UrlRecord record)
    {
        Record = record;
        SearchParams = new UrlSearchParamsData(this);
        SearchParams.List = record.Query is null ? [] : FormUrlEncoded.Parse(record.Query);
    }

    /// <summary>The constructor <c>new URL(url, base)</c>: throws a TypeError when either does not parse.</summary>
    internal static UrlObject Create(string url, string? baseUrl = null)
    {
        UrlRecord? parsedBase = null;
        if (baseUrl is not null)
        {
            parsedBase = UrlParser.Parse(baseUrl, null) ?? throw WebErrors.TypeError("URL: the base URL \"" + baseUrl + "\" is not a valid URL");
        }

        UrlRecord parsed = UrlParser.Parse(url, parsedBase) ?? throw WebErrors.TypeError("URL: \"" + url + "\" is not a valid URL");
        return new UrlObject(parsed);
    }

    /// <summary><c>URL.parse</c>: null instead of throwing.</summary>
    internal static UrlObject? TryCreate(string url, string? baseUrl = null, WebEncoding? encoding = null)
    {
        UrlRecord? parsedBase = null;
        if (baseUrl is not null)
        {
            parsedBase = UrlParser.Parse(baseUrl, null);
            if (parsedBase is null)
            {
                return null;
            }
        }

        UrlRecord? parsed = UrlParser.Parse(url, parsedBase, encoding);
        return parsed is null ? null : new UrlObject(parsed);
    }

    /// <summary><c>URL.canParse</c>.</summary>
    internal static bool CanParse(string url, string? baseUrl = null)
    {
        UrlRecord? parsedBase = null;
        if (baseUrl is not null)
        {
            parsedBase = UrlParser.Parse(baseUrl, null);
            if (parsedBase is null)
            {
                return false;
            }
        }

        return UrlParser.Parse(url, parsedBase) is not null;
    }

    /// <summary><c>href</c>.</summary>
    internal string Href
    {
        get => Record.Serialize();
        set
        {
            UrlRecord parsed = UrlParser.Parse(value, null) ?? throw WebErrors.TypeError("URL.Href: \"" + value + "\" is not a valid URL");
            Record = parsed;
            SearchParams.List = parsed.Query is null ? [] : FormUrlEncoded.Parse(parsed.Query);
        }
    }

    /// <summary><c>origin</c>.</summary>
    internal string Origin => Record.SerializeOrigin();

    /// <summary><c>protocol</c>.</summary>
    internal string Protocol
    {
        get => Record.Scheme + ":";
        set => UrlParser.BasicParse(value + ":", null, Record, UrlParserState.SchemeStart);
    }

    /// <summary><c>username</c>.</summary>
    internal string Username
    {
        get => Record.Username;
        set
        {
            if (Record.CannotHaveUsernamePasswordPort)
            {
                return;
            }

            Record.Username = PercentEncoding.EncodeString(PercentEncoding.ScrubSurrogates(value), PercentEncodeSet.UserInfo);
        }
    }

    /// <summary><c>password</c>.</summary>
    internal string Password
    {
        get => Record.Password;
        set
        {
            if (Record.CannotHaveUsernamePasswordPort)
            {
                return;
            }

            Record.Password = PercentEncoding.EncodeString(PercentEncoding.ScrubSurrogates(value), PercentEncodeSet.UserInfo);
        }
    }

    /// <summary><c>host</c>.</summary>
    internal string Host
    {
        get => Record.Host is null ? "" : Record.Port is null ? Record.Host : Record.Host + ":" + Record.Port.Value.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (Record.HasOpaquePath)
            {
                return;
            }

            ApplyOverride(value, UrlParserState.Host);
        }
    }

    /// <summary><c>hostname</c>.</summary>
    internal string Hostname
    {
        get => Record.Host ?? "";
        set
        {
            if (Record.HasOpaquePath)
            {
                return;
            }

            ApplyOverride(value, UrlParserState.Hostname);
        }
    }

    /// <summary><c>port</c>.</summary>
    internal string Port
    {
        get => Record.Port?.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (Record.CannotHaveUsernamePasswordPort)
            {
                return;
            }

            if (value.Length == 0)
            {
                Record.Port = null;
            }
            else
            {
                ApplyOverride(value, UrlParserState.Port);
            }
        }
    }

    /// <summary><c>pathname</c>.</summary>
    internal string Pathname
    {
        get => Record.SerializePath();
        set
        {
            if (Record.HasOpaquePath)
            {
                return;
            }

            Record.Path = [];
            ApplyOverride(value, UrlParserState.PathStart);
        }
    }

    /// <summary><c>search</c>.</summary>
    internal string Search
    {
        get => Record.Query is null or "" ? "" : "?" + Record.Query;
        set
        {
            if (value.Length == 0)
            {
                Record.Query = null;
                SearchParams.List = [];
                return;
            }

            string input = value[0] == '?' ? value[1..] : value;
            Record.Query = "";
            ApplyOverride(input, UrlParserState.Query);
            // URL Standard §6.1 query setter step 7: the list is parsed from the stored query, which the parser has stripped of tabs and newlines.
            SearchParams.List = FormUrlEncoded.Parse(Record.Query ?? "");
        }
    }

    /// <summary><c>hash</c>.</summary>
    internal string Hash
    {
        get => Record.Fragment is null or "" ? "" : "#" + Record.Fragment;
        set
        {
            if (value.Length == 0)
            {
                Record.Fragment = null;
                return;
            }

            string input = value[0] == '#' ? value[1..] : value;
            Record.Fragment = "";
            ApplyOverride(input, UrlParserState.Fragment);
        }
    }

    /// <summary><c>toJSON()</c>.</summary>
    internal string ToJson() => Href;

    // The setters run the basic URL parser with a state override on the URL record itself; what the parser changed before it stopped
    // stays (a port that is out of range still keeps the host written before it), as the URL Standard's setters ignore the result.
    private void ApplyOverride(string value, UrlParserState state) => UrlParser.BasicParse(value, null, Record, state);
}
