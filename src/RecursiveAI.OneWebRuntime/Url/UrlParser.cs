using RecursiveAI.OneWebRuntime.Encoding;
using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>The states of the basic URL parser (URL Standard §4.4).</summary>
internal enum UrlParserState
{
    None,
    SchemeStart,
    Scheme,
    NoScheme,
    SpecialRelativeOrAuthority,
    PathOrAuthority,
    Relative,
    RelativeSlash,
    SpecialAuthoritySlashes,
    SpecialAuthorityIgnoreSlashes,
    Authority,
    Host,
    Hostname,
    Port,
    File,
    FileSlash,
    FileHost,
    PathStart,
    Path,
    OpaquePath,
    Query,
    Fragment,
}

/// <summary>
/// The basic URL parser and the URL parser (URL Standard §4.4). Input is untrusted: the parser is linear in the input length, never
/// recurses, and reports failure as a null result.
/// </summary>
internal static class UrlParser
{
    /// <summary>The URL parser: basic URL parse with no state override. Returns null on failure.</summary>
    internal static UrlRecord? Parse(string input, UrlRecord? baseUrl) => BasicParse(input, baseUrl, null, UrlParserState.None);

    /// <summary>HTML "encoding-parse a URL": the query of a special URL, ws and wss apart, is encoded in the document's legacy encoding.</summary>
    internal static UrlRecord? Parse(string input, UrlRecord? baseUrl, WebEncoding? encoding) =>
        BasicParse(input, baseUrl, null, UrlParserState.None, encoding);

    /// <summary>The basic URL parser (§4.4). With a state override it modifies <paramref name="url"/> in place.</summary>
    /// <returns>The URL, or null on failure. With an override the return is <paramref name="url"/> unless the algorithm failed.</returns>
    internal static UrlRecord? BasicParse(string input, UrlRecord? baseUrl, UrlRecord? url, UrlParserState stateOverride, WebEncoding? encoding = null)
    {
        bool hasOverride = stateOverride != UrlParserState.None;
        if (url is null)
        {
            url = new UrlRecord();
            // Step 2: strip leading and trailing C0 control or space.
            int start = 0;
            int end = input.Length;
            while (start < end && input[start] <= ' ')
            {
                start++;
            }

            while (end > start && input[end - 1] <= ' ')
            {
                end--;
            }

            input = input[start..end];
        }

        // Step 3: remove all ASCII tab or newline.
        if (input.AsSpan().IndexOfAny('\t', '\n', '\r') >= 0)
        {
            StringBuilder cleaned = new(input.Length);
            foreach (char ch in input)
            {
                if (ch is not ('\t' or '\n' or '\r'))
                {
                    cleaned.Append(ch);
                }
            }

            input = cleaned.ToString();
        }

        input = PercentEncoding.ScrubSurrogates(input);
        int[] cps = ToCodePoints(input);
        UrlParserState state = hasOverride ? stateOverride : UrlParserState.SchemeStart;
        StringBuilder buffer = new();
        bool atSignSeen = false;
        bool insideBrackets = false;
        bool passwordTokenSeen = false;
        StringBuilder user = new();
        StringBuilder pass = new();
        int pointer = 0;

        while (true)
        {
            int c = pointer < cps.Length ? cps[pointer] : -1;
            switch (state)
            {
                case UrlParserState.SchemeStart:
                    if (IsAsciiAlpha(c))
                    {
                        buffer.Append((char)(c | 0x20));
                        state = UrlParserState.Scheme;
                    }
                    else if (!hasOverride)
                    {
                        state = UrlParserState.NoScheme;
                        pointer--;
                    }
                    else
                    {
                        return null;
                    }

                    break;

                case UrlParserState.Scheme:
                    if (IsAsciiAlpha(c) || c is (>= '0' and <= '9') or '+' or '-' or '.')
                    {
                        buffer.Append((char)(IsAsciiAlpha(c) ? c | 0x20 : c));
                    }
                    else if (c == ':')
                    {
                        string scheme = buffer.ToString();
                        if (hasOverride)
                        {
                            if (UrlSchemes.IsSpecial(url.Scheme) != UrlSchemes.IsSpecial(scheme))
                            {
                                return url;
                            }

                            if ((url.IncludesCredentials || url.Port is not null) && scheme == "file")
                            {
                                return url;
                            }

                            if (url.Scheme == "file" && url.Host is "")
                            {
                                return url;
                            }
                        }

                        url.Scheme = scheme;
                        if (hasOverride)
                        {
                            if (url.Port == UrlSchemes.DefaultPort(url.Scheme))
                            {
                                url.Port = null;
                            }

                            return url;
                        }

                        buffer.Clear();
                        if (url.Scheme == "file")
                        {
                            state = UrlParserState.File;
                        }
                        else if (url.IsSpecial && baseUrl is not null && baseUrl.Scheme == url.Scheme)
                        {
                            state = UrlParserState.SpecialRelativeOrAuthority;
                        }
                        else if (url.IsSpecial)
                        {
                            state = UrlParserState.SpecialAuthoritySlashes;
                        }
                        else if (pointer + 1 < cps.Length && cps[pointer + 1] == '/')
                        {
                            state = UrlParserState.PathOrAuthority;
                            pointer++;
                        }
                        else
                        {
                            url.OpaquePath = "";
                            state = UrlParserState.OpaquePath;
                        }
                    }
                    else if (!hasOverride)
                    {
                        buffer.Clear();
                        state = UrlParserState.NoScheme;
                        pointer = -1;
                    }
                    else
                    {
                        return null;
                    }

                    break;

                case UrlParserState.NoScheme:
                    if (baseUrl is null || (baseUrl.HasOpaquePath && c != '#'))
                    {
                        return null;
                    }

                    if (baseUrl.HasOpaquePath && c == '#')
                    {
                        url.Scheme = baseUrl.Scheme;
                        url.Path = [.. baseUrl.Path];
                        url.OpaquePath = baseUrl.OpaquePath;
                        url.Query = baseUrl.Query;
                        url.Fragment = "";
                        state = UrlParserState.Fragment;
                    }
                    else if (baseUrl.Scheme != "file")
                    {
                        state = UrlParserState.Relative;
                        pointer--;
                    }
                    else
                    {
                        state = UrlParserState.File;
                        pointer--;
                    }

                    break;

                case UrlParserState.SpecialRelativeOrAuthority:
                    if (c == '/' && pointer + 1 < cps.Length && cps[pointer + 1] == '/')
                    {
                        state = UrlParserState.SpecialAuthorityIgnoreSlashes;
                        pointer++;
                    }
                    else
                    {
                        state = UrlParserState.Relative;
                        pointer--;
                    }

                    break;

                case UrlParserState.PathOrAuthority:
                    if (c == '/')
                    {
                        state = UrlParserState.Authority;
                    }
                    else
                    {
                        state = UrlParserState.Path;
                        pointer--;
                    }

                    break;

                case UrlParserState.Relative:
                    url.Scheme = baseUrl!.Scheme;
                    if (c == '/')
                    {
                        state = UrlParserState.RelativeSlash;
                    }
                    else if (url.IsSpecial && c == '\\')
                    {
                        state = UrlParserState.RelativeSlash;
                    }
                    else
                    {
                        url.Username = baseUrl.Username;
                        url.Password = baseUrl.Password;
                        url.Host = baseUrl.Host;
                        url.Port = baseUrl.Port;
                        url.Path = [.. baseUrl.Path];
                        url.Query = baseUrl.Query;
                        if (c == '?')
                        {
                            url.Query = "";
                            state = UrlParserState.Query;
                        }
                        else if (c == '#')
                        {
                            url.Fragment = "";
                            state = UrlParserState.Fragment;
                        }
                        else if (c != -1)
                        {
                            url.Query = null;
                            ShortenPath(url);
                            state = UrlParserState.Path;
                            pointer--;
                        }
                    }

                    break;

                case UrlParserState.RelativeSlash:
                    if (url.IsSpecial && (c == '/' || c == '\\'))
                    {
                        state = UrlParserState.SpecialAuthorityIgnoreSlashes;
                    }
                    else if (c == '/')
                    {
                        state = UrlParserState.Authority;
                    }
                    else
                    {
                        url.Username = baseUrl!.Username;
                        url.Password = baseUrl.Password;
                        url.Host = baseUrl.Host;
                        url.Port = baseUrl.Port;
                        state = UrlParserState.Path;
                        pointer--;
                    }

                    break;

                case UrlParserState.SpecialAuthoritySlashes:
                    if (c == '/' && pointer + 1 < cps.Length && cps[pointer + 1] == '/')
                    {
                        state = UrlParserState.SpecialAuthorityIgnoreSlashes;
                        pointer++;
                    }
                    else
                    {
                        state = UrlParserState.SpecialAuthorityIgnoreSlashes;
                        pointer--;
                    }

                    break;

                case UrlParserState.SpecialAuthorityIgnoreSlashes:
                    if (c != '/' && c != '\\')
                    {
                        state = UrlParserState.Authority;
                        pointer--;
                    }

                    break;

                case UrlParserState.Authority:
                    if (c == '@')
                    {
                        if (atSignSeen)
                        {
                            buffer.Insert(0, "%40");
                        }

                        atSignSeen = true;
                        string b = buffer.ToString();
                        for (int i = 0; i < b.Length; i++)
                        {
                            int cp = b[i];
                            if (char.IsHighSurrogate(b[i]) && i + 1 < b.Length)
                            {
                                cp = char.ConvertToUtf32(b[i], b[i + 1]);
                                i++;
                            }

                            if (cp == ':' && !passwordTokenSeen)
                            {
                                passwordTokenSeen = true;
                                continue;
                            }

                            PercentEncoding.EncodeCodePoint(passwordTokenSeen ? pass : user, cp, PercentEncodeSet.UserInfo);
                        }

                        buffer.Clear();
                    }
                    else if (c is -1 or '/' or '?' or '#' || (url.IsSpecial && c == '\\'))
                    {
                        if (atSignSeen && buffer.Length == 0)
                        {
                            return null;
                        }

                        // Stored once: an authority can hold any number of @.
                        url.Username = user.ToString();
                        url.Password = pass.ToString();

                        pointer -= CodePointCount(buffer) + 1;
                        buffer.Clear();
                        state = UrlParserState.Host;
                    }
                    else
                    {
                        AppendCodePoint(buffer, c);
                    }

                    break;

                case UrlParserState.Host:
                case UrlParserState.Hostname:
                    if (hasOverride && url.Scheme == "file")
                    {
                        pointer--;
                        state = UrlParserState.FileHost;
                    }
                    else if (c == ':' && !insideBrackets)
                    {
                        if (buffer.Length == 0)
                        {
                            return null;
                        }

                        if (stateOverride == UrlParserState.Hostname)
                        {
                            return url;
                        }

                        string? host = HostParser.Parse(buffer.ToString(), !url.IsSpecial);
                        if (host is null)
                        {
                            return null;
                        }

                        url.Host = host;
                        buffer.Clear();
                        state = UrlParserState.Port;
                    }
                    else if (c is -1 or '/' or '?' or '#' || (url.IsSpecial && c == '\\'))
                    {
                        pointer--;
                        if (url.IsSpecial && buffer.Length == 0)
                        {
                            return null;
                        }

                        if (hasOverride && buffer.Length == 0 && (url.IncludesCredentials || url.Port is not null))
                        {
                            return url;
                        }

                        string? host = HostParser.Parse(buffer.ToString(), !url.IsSpecial);
                        if (host is null)
                        {
                            return null;
                        }

                        url.Host = host;
                        buffer.Clear();
                        state = UrlParserState.PathStart;
                        if (hasOverride)
                        {
                            return url;
                        }
                    }
                    else
                    {
                        if (c == '[')
                        {
                            insideBrackets = true;
                        }

                        if (c == ']')
                        {
                            insideBrackets = false;
                        }

                        AppendCodePoint(buffer, c);
                    }

                    break;

                case UrlParserState.Port:
                    if (c is >= '0' and <= '9')
                    {
                        buffer.Append((char)c);
                    }
                    else if (c is -1 or '/' or '?' or '#' || (url.IsSpecial && c == '\\') || hasOverride)
                    {
                        if (buffer.Length != 0)
                        {
                            long port = 0;
                            foreach (char d in buffer.ToString())
                            {
                                port = (port * 10) + (d - '0');
                                if (port > 65535)
                                {
                                    return null;
                                }
                            }

                            url.Port = port == UrlSchemes.DefaultPort(url.Scheme) ? null : (int)port;
                            buffer.Clear();
                            if (hasOverride)
                            {
                                return url;
                            }
                        }

                        if (hasOverride)
                        {
                            return url;
                        }

                        state = UrlParserState.PathStart;
                        pointer--;
                    }
                    else
                    {
                        return null;
                    }

                    break;

                case UrlParserState.File:
                    url.Scheme = "file";
                    url.Host = "";
                    if (c == '/' || c == '\\')
                    {
                        state = UrlParserState.FileSlash;
                    }
                    else if (baseUrl is not null && baseUrl.Scheme == "file")
                    {
                        url.Host = baseUrl.Host;
                        url.Path = [.. baseUrl.Path];
                        url.Query = baseUrl.Query;
                        if (c == '?')
                        {
                            url.Query = "";
                            state = UrlParserState.Query;
                        }
                        else if (c == '#')
                        {
                            url.Fragment = "";
                            state = UrlParserState.Fragment;
                        }
                        else if (c != -1)
                        {
                            url.Query = null;
                            if (!StartsWithWindowsDriveLetter(cps, pointer))
                            {
                                ShortenPath(url);
                            }
                            else
                            {
                                url.Path = [];
                            }

                            state = UrlParserState.Path;
                            pointer--;
                        }
                    }
                    else
                    {
                        state = UrlParserState.Path;
                        pointer--;
                    }

                    break;

                case UrlParserState.FileSlash:
                    if (c == '/' || c == '\\')
                    {
                        state = UrlParserState.FileHost;
                    }
                    else
                    {
                        if (baseUrl is not null && baseUrl.Scheme == "file")
                        {
                            url.Host = baseUrl.Host;
                            if (!StartsWithWindowsDriveLetter(cps, pointer) && baseUrl.Path.Count > 0 && IsNormalizedWindowsDriveLetter(baseUrl.Path[0]))
                            {
                                url.Path.Add(baseUrl.Path[0]);
                            }
                        }

                        state = UrlParserState.Path;
                        pointer--;
                    }

                    break;

                case UrlParserState.FileHost:
                    if (c is -1 or '/' or '\\' or '?' or '#')
                    {
                        pointer--;
                        if (!hasOverride && IsWindowsDriveLetter(buffer.ToString()))
                        {
                            state = UrlParserState.Path;
                        }
                        else if (buffer.Length == 0)
                        {
                            url.Host = "";
                            if (hasOverride)
                            {
                                return url;
                            }

                            state = UrlParserState.PathStart;
                        }
                        else
                        {
                            string? host = HostParser.Parse(buffer.ToString(), !url.IsSpecial);
                            if (host is null)
                            {
                                return null;
                            }

                            if (host == "localhost")
                            {
                                host = "";
                            }

                            url.Host = host;
                            if (hasOverride)
                            {
                                return url;
                            }

                            buffer.Clear();
                            state = UrlParserState.PathStart;
                        }
                    }
                    else
                    {
                        AppendCodePoint(buffer, c);
                    }

                    break;

                case UrlParserState.PathStart:
                    if (url.IsSpecial)
                    {
                        state = UrlParserState.Path;
                        if (c != '/' && c != '\\')
                        {
                            pointer--;
                        }
                    }
                    else if (!hasOverride && c == '?')
                    {
                        url.Query = "";
                        state = UrlParserState.Query;
                    }
                    else if (!hasOverride && c == '#')
                    {
                        url.Fragment = "";
                        state = UrlParserState.Fragment;
                    }
                    else if (c != -1)
                    {
                        state = UrlParserState.Path;
                        if (c != '/')
                        {
                            pointer--;
                        }
                    }
                    else if (hasOverride && url.Host is null)
                    {
                        url.Path.Add("");
                    }

                    break;

                case UrlParserState.Path:
                    if (c == -1 || c == '/' || (url.IsSpecial && c == '\\') || (!hasOverride && (c == '?' || c == '#')))
                    {
                        string seg = buffer.ToString();
                        bool slashLike = c == '/' || (url.IsSpecial && c == '\\');
                        if (IsDoubleDot(seg))
                        {
                            ShortenPath(url);
                            if (!slashLike)
                            {
                                url.Path.Add("");
                            }
                        }
                        else if (IsSingleDot(seg) && !slashLike)
                        {
                            url.Path.Add("");
                        }
                        else if (!IsSingleDot(seg))
                        {
                            if (url.Scheme == "file" && url.Path.Count == 0 && IsWindowsDriveLetter(seg))
                            {
                                seg = seg[0] + ":";
                            }

                            url.Path.Add(seg);
                        }

                        buffer.Clear();
                        if (c == '?')
                        {
                            url.Query = "";
                            state = UrlParserState.Query;
                        }

                        if (c == '#')
                        {
                            url.Fragment = "";
                            state = UrlParserState.Fragment;
                        }
                    }
                    else
                    {
                        PercentEncoding.EncodeCodePoint(buffer, c, PercentEncodeSet.Path);
                    }

                    break;

                case UrlParserState.OpaquePath:
                    // Gathered in the buffer and stored once: a data: URL can be megabytes long.
                    if (c is '?' or '#' or -1)
                    {
                        url.OpaquePath += buffer.ToString();
                        buffer.Clear();
                        if (c == '?')
                        {
                            url.Query = "";
                            state = UrlParserState.Query;
                        }
                        else if (c == '#')
                        {
                            url.Fragment = "";
                            state = UrlParserState.Fragment;
                        }
                    }
                    else if (c == ' ')
                    {
                        // A space before a query or fragment is encoded so that it survives trimming on reparse.
                        int next = pointer + 1 < cps.Length ? cps[pointer + 1] : -1;
                        buffer.Append(next is '?' or '#' ? "%20" : " ");
                    }
                    else
                    {
                        PercentEncoding.EncodeCodePoint(buffer, c, PercentEncodeSet.C0Control);
                    }

                    break;

                case UrlParserState.Query:
                    if ((!hasOverride && c == '#') || c == -1)
                    {
                        PercentEncodeSet set = url.IsSpecial ? PercentEncodeSet.SpecialQuery : PercentEncodeSet.Query;
                        url.Query += encoding is not null && url.IsSpecial && url.Scheme is not ("ws" or "wss")
                            ? PercentEncoding.EncodeString(buffer.ToString(), set, encoding)
                            : PercentEncoding.EncodeString(buffer.ToString(), set);
                        buffer.Clear();
                        if (c == '#')
                        {
                            url.Fragment = "";
                            state = UrlParserState.Fragment;
                        }
                    }
                    else if (c != -1)
                    {
                        AppendCodePoint(buffer, c);
                    }

                    break;

                case UrlParserState.Fragment:
                    if (c != -1)
                    {
                        PercentEncoding.EncodeCodePoint(buffer, c, PercentEncodeSet.Fragment);
                    }
                    else
                    {
                        url.Fragment += buffer.ToString();
                        buffer.Clear();
                    }

                    break;

                default:
                    throw new InvalidOperationException("Unknown URL parser state.");
            }

            if (pointer >= cps.Length)
            {
                break;
            }

            pointer++;
        }

        return url;
    }

    private static int[] ToCodePoints(string s)
    {
        List<int> list = new(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length)
            {
                list.Add(char.ConvertToUtf32(s[i], s[i + 1]));
                i++;
            }
            else
            {
                list.Add(s[i]);
            }
        }

        return [.. list];
    }

    private static void AppendCodePoint(StringBuilder sb, int cp)
    {
        if (cp >= 0x10000)
        {
            sb.Append(char.ConvertFromUtf32(cp));
        }
        else
        {
            sb.Append((char)cp);
        }
    }

    private static int CodePointCount(StringBuilder sb)
    {
        int n = 0;
        for (int i = 0; i < sb.Length; i++)
        {
            if (!char.IsLowSurrogate(sb[i]))
            {
                n++;
            }
        }

        return n;
    }

    private static bool IsAsciiAlpha(int c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

    private static bool IsSingleDot(string s) => s == "." || s.Equals("%2e", StringComparison.OrdinalIgnoreCase);

    private static bool IsDoubleDot(string s) =>
        s == ".." || s.Equals(".%2e", StringComparison.OrdinalIgnoreCase) || s.Equals("%2e.", StringComparison.OrdinalIgnoreCase)
        || s.Equals("%2e%2e", StringComparison.OrdinalIgnoreCase);

    internal static bool IsWindowsDriveLetter(string s) => s.Length == 2 && IsAsciiAlpha(s[0]) && (s[1] == ':' || s[1] == '|');

    internal static bool IsNormalizedWindowsDriveLetter(string s) => s.Length == 2 && IsAsciiAlpha(s[0]) && s[1] == ':';

    private static bool StartsWithWindowsDriveLetter(int[] cps, int pointer)
    {
        if (cps.Length - pointer < 2 || !IsAsciiAlpha(cps[pointer]) || (cps[pointer + 1] != ':' && cps[pointer + 1] != '|'))
        {
            return false;
        }

        return cps.Length - pointer == 2 || cps[pointer + 2] is '/' or '\\' or '?' or '#';
    }

    /// <summary>Shorten a URL's path (§4.4).</summary>
    internal static void ShortenPath(UrlRecord url)
    {
        List<string> path = url.Path;
        if (url.Scheme == "file" && path.Count == 1 && IsNormalizedWindowsDriveLetter(path[0]))
        {
            return;
        }

        if (path.Count > 0)
        {
            path.RemoveAt(path.Count - 1);
        }
    }
}
