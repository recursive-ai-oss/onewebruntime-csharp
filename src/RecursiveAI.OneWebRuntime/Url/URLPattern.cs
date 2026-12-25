using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;
using Syntax = RecursiveAI.OneWebRuntime.Url.UrlPatternSyntax;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>
/// <c>URLPattern</c> (URL Pattern Standard). Each component is matched by a regular expression of the script engine, so that the
/// groups a page writes mean what they mean in its own script. It needs a script environment.
/// </summary>
public partial class URLPattern
{
    private const string DummyUrl = "https://dummy.invalid/";
    private static readonly string[] SpecialSchemes = ["ftp", "file", "http", "https", "ws", "wss"];

    private sealed record Component(string Pattern, JsValue Regexp, List<string> Names, bool HasRegExpGroups);

    private ScriptingContext _context = null!;
    private Component _protocol = null!;
    private Component _username = null!;
    private Component _password = null!;
    private Component _hostname = null!;
    private Component _port = null!;
    private Component _pathname = null!;
    private Component _search = null!;
    private Component _hash = null!;

    private partial void Construct(Union<string, URLPatternInit> input, string baseURL, URLPatternOptions? options)
    {
        ArgumentNullException.ThrowIfNull(baseURL);
        Create(input, baseURL, options);
    }

    private partial void Construct(Union<string, URLPatternInit>? input, URLPatternOptions? options) =>
        Create(input ?? new URLPatternInit(), null, options);

    private void Create(Union<string, URLPatternInit> input, string? baseUrl, URLPatternOptions? options)
    {
        _context = ScriptingContext.Current ?? throw new InvalidOperationException("No script environment is active on this thread. A URLPattern is made inside one.");
        URLPatternInit init;
        if (input.Is1)
        {
            init = ParseConstructorString(input.As1());
            if (baseUrl is null && init.Protocol is null)
            {
                throw WebErrors.TypeError("A URLPattern without a protocol needs a base URL.");
            }

            init = With(init, baseUrl);
        }
        else
        {
            if (baseUrl is not null)
            {
                throw WebErrors.TypeError("A base URL cannot be given with a URLPatternInit; use its baseURL member.");
            }

            init = input.As2();
        }

        URLPatternInit processed = Process(init, forUrl: false);
        string protocol = processed.Protocol ?? "*";
        string port = processed.Port ?? "*";
        if (UrlSchemes.IsSpecial(protocol) && UrlSchemes.DefaultPort(protocol) is { } fallback && port == fallback.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            port = "";
        }

        var plain = new Syntax.Options(null, null);
        bool ignoreCase = options?.IgnoreCase ?? false;
        var cased = new Syntax.Options(null, null, ignoreCase);
        _protocol = Compile(protocol, CanonicalProtocol, plain);
        _username = Compile(processed.Username ?? "*", CanonicalUsername, plain);
        _password = Compile(processed.Password ?? "*", CanonicalUsername, plain);
        string hostname = processed.Hostname ?? "*";
        bool ipv6 = hostname.Length >= 2 && (hostname[0] == '[' || (hostname[0] is '{' or '\\' && hostname[1] == '['));
        _hostname = Compile(hostname, ipv6 ? CanonicalIpv6 : CanonicalHostname, new Syntax.Options('.', null));
        _port = Compile(port, p => CanonicalPort(p, null), plain);
        _pathname = MatchesSpecialScheme(_protocol)
            ? Compile(processed.Pathname ?? "*", CanonicalPathname, new Syntax.Options('/', '/', ignoreCase))
            : Compile(processed.Pathname ?? "*", CanonicalOpaquePathname, cased);
        _search = Compile(processed.Search ?? "*", CanonicalSearch, cased);
        _hash = Compile(processed.Hash ?? "*", CanonicalHash, cased);
    }

    private static URLPatternInit With(URLPatternInit init, string? baseUrl) => new()
    {
        Protocol = init.Protocol,
        Username = init.Username,
        Password = init.Password,
        Hostname = init.Hostname,
        Port = init.Port,
        Pathname = init.Pathname,
        Search = init.Search,
        Hash = init.Hash,
        BaseURL = baseUrl,
    };

    private Component Compile(string input, Func<string, string> encode, Syntax.Options options)
    {
        List<Syntax.Part> parts = Syntax.Parse(input, options, encode);
        (string source, List<string> names) = Syntax.ToRegexp(parts, options);
        JsRealm js = _context.Realm.Js;
        JsValue regexp;
        try
        {
            regexp = js.Construct(_context.RegExpConstructor, [JsValue.FromString(source), JsValue.FromString(options.IgnoreCase ? "vi" : "v")]);
        }
        catch (JsException)
        {
            throw WebErrors.TypeError("Invalid regular expression in the URL pattern '" + input + "'.");
        }

        return new Component(Syntax.ToPattern(parts, options), regexp, names, parts.Exists(static p => p.Type == Syntax.PartType.Regexp));
    }

    private JsValue Run(Component component, string input)
    {
        JsRealm js = _context.Realm.Js;
        return js.Call(_context.RegExpExec, component.Regexp, JsValue.FromString(input));
    }

    private bool MatchesSpecialScheme(Component protocol)
    {
        foreach (string scheme in SpecialSchemes)
        {
            if (!Run(protocol, scheme).IsNull)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary><c>protocol</c>: the normalized pattern.</summary>
    public virtual partial string Protocol => _protocol.Pattern;

    /// <summary><c>username</c>.</summary>
    public virtual partial string Username => _username.Pattern;

    /// <summary><c>password</c>.</summary>
    public virtual partial string Password => _password.Pattern;

    /// <summary><c>hostname</c>.</summary>
    public virtual partial string Hostname => _hostname.Pattern;

    /// <summary><c>port</c>.</summary>
    public virtual partial string Port => _port.Pattern;

    /// <summary><c>pathname</c>.</summary>
    public virtual partial string Pathname => _pathname.Pattern;

    /// <summary><c>search</c>.</summary>
    public virtual partial string Search => _search.Pattern;

    /// <summary><c>hash</c>.</summary>
    public virtual partial string Hash => _hash.Pattern;

    /// <summary><c>hasRegExpGroups</c>: whether a component has a regular expression written by the page.</summary>
    public virtual partial bool HasRegExpGroups =>
        _protocol.HasRegExpGroups || _username.HasRegExpGroups || _password.HasRegExpGroups || _hostname.HasRegExpGroups
        || _port.HasRegExpGroups || _pathname.HasRegExpGroups || _search.HasRegExpGroups || _hash.HasRegExpGroups;

    /// <summary><c>test(input, baseURL)</c>.</summary>
    public virtual partial bool Test(Union<string, URLPatternInit>? input, string? baseURL) => Exec(input, baseURL) is not null;

    /// <summary><c>exec(input, baseURL)</c>: the groups of every component, or null when one does not match.</summary>
    public virtual partial URLPatternResult? Exec(Union<string, URLPatternInit>? input, string? baseURL)
    {
        Union<string, URLPatternInit> given = input ?? new URLPatternInit();
        var inputs = new List<Union<string, URLPatternInit>> { given };
        URLPatternInit url;
        if (given.Is2)
        {
            if (baseURL is not null)
            {
                throw WebErrors.TypeError("A base URL cannot be given with a URLPatternInit; use its baseURL member.");
            }

            try
            {
                url = Process(given.As2(), forUrl: true);
            }
            catch (Exception e) when (e is ArgumentException or JsException)
            {
                return null;
            }
        }
        else
        {
            UrlRecord? against = null;
            if (baseURL is not null)
            {
                against = UrlParser.Parse(baseURL, null);
                if (against is null)
                {
                    return null;
                }

                inputs.Add(baseURL);
            }

            if (UrlParser.Parse(given.As1(), against) is not { } record)
            {
                return null;
            }

            url = new URLPatternInit
            {
                Protocol = record.Scheme,
                Username = record.Username,
                Password = record.Password,
                Hostname = record.Host ?? "",
                Port = record.Port?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                Pathname = record.SerializePath(),
                Search = record.Query ?? "",
                Hash = record.Fragment ?? "",
            };
        }

        URLPatternComponentResult? Match(Component component, string value)
        {
            JsValue found = Run(component, value);
            if (found.AsObject is not { } array)
            {
                return null;
            }

            JsRealm js = _context.Realm.Js;
            var groups = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (int i = 0; i < component.Names.Count; i++)
            {
                JsValue group = js.Get(array, (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                groups[component.Names[i]] = group.IsString ? group.AsString : null;
            }

            return new URLPatternComponentResult { Input = value, Groups = groups };
        }

        if (Match(_protocol, url.Protocol ?? "") is not { } protocol
            || Match(_username, url.Username ?? "") is not { } username
            || Match(_password, url.Password ?? "") is not { } password
            || Match(_hostname, url.Hostname ?? "") is not { } hostname
            || Match(_port, url.Port ?? "") is not { } port
            || Match(_pathname, url.Pathname ?? "") is not { } pathname
            || Match(_search, url.Search ?? "") is not { } search
            || Match(_hash, url.Hash ?? "") is not { } hash)
        {
            return null;
        }

        return new URLPatternResult
        {
            Inputs = inputs,
            Protocol = protocol,
            Username = username,
            Password = password,
            Hostname = hostname,
            Port = port,
            Pathname = pathname,
            Search = search,
            Hash = hash,
        };
    }

    // ---- "process a URLPatternInit" ----

    private static URLPatternInit Process(URLPatternInit init, bool forUrl)
    {
        // For a URL every component starts empty; for a pattern it stays unset, which later means "*".
        string? empty = forUrl ? "" : null;
        string? protocol = empty, username = empty, password = empty, hostname = empty, port = empty, pathname = empty, search = empty, hash = empty;
        UrlRecord? against = null;
        if (init.BaseURL is not null)
        {
            against = UrlParser.Parse(init.BaseURL, null) ?? throw WebErrors.TypeError("Invalid base URL '" + init.BaseURL + "'.");
            string Inherit(string value) => forUrl ? value : Syntax.EscapePattern(value);
            if (init.Protocol is null)
            {
                protocol = Inherit(against.Scheme);
                if (init.Hostname is null)
                {
                    hostname = Inherit(against.Host ?? "");
                    if (init.Port is null)
                    {
                        port = against.Port?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
                        if (init.Pathname is null)
                        {
                            pathname = Inherit(against.SerializePath());
                            if (init.Search is null)
                            {
                                search = Inherit(against.Query ?? "");
                                if (init.Hash is null)
                                {
                                    hash = Inherit(against.Fragment ?? "");
                                }
                            }
                        }
                    }
                }

                // A pattern never takes the credentials of its base.
                if (forUrl && init.Hostname is null && init.Port is null && init.Username is null)
                {
                    username = against.Username;
                    if (init.Password is null)
                    {
                        password = against.Password;
                    }
                }
            }
        }

        if (init.Protocol is { } givenProtocol)
        {
            string value = givenProtocol.EndsWith(':') ? givenProtocol[..^1] : givenProtocol;
            protocol = forUrl ? CanonicalProtocol(value) : value;
        }

        if (init.Username is { } givenUser)
        {
            username = forUrl ? CanonicalUsername(givenUser) : givenUser;
        }

        if (init.Password is { } givenPassword)
        {
            password = forUrl ? CanonicalUsername(givenPassword) : givenPassword;
        }

        if (init.Hostname is { } givenHost)
        {
            hostname = forUrl ? CanonicalHostname(givenHost) : givenHost;
        }

        if (init.Port is { } givenPort)
        {
            port = forUrl ? CanonicalPort(givenPort, protocol) : givenPort;
        }

        if (init.Pathname is { } path)
        {
            bool absolute = path.Length > 0 && (path[0] == '/' || (!forUrl && path.Length > 1 && path[0] is '\\' or '{' && path[1] == '/'));
            if (against is { HasOpaquePath: false } && !absolute)
            {
                string basePath = against.SerializePath();
                if (!forUrl)
                {
                    basePath = Syntax.EscapePattern(basePath);
                }

                int slash = basePath.LastIndexOf('/');
                if (slash >= 0)
                {
                    path = basePath[..(slash + 1)] + path;
                }
            }

            pathname = !forUrl ? path
                : string.IsNullOrEmpty(protocol) || UrlSchemes.IsSpecial(protocol) ? CanonicalPathname(path)
                : CanonicalOpaquePathname(path);
        }

        if (init.Search is { } givenSearch)
        {
            string value = givenSearch.StartsWith('?') ? givenSearch[1..] : givenSearch;
            search = forUrl ? CanonicalSearch(value) : value;
        }

        if (init.Hash is { } givenHash)
        {
            string value = givenHash.StartsWith('#') ? givenHash[1..] : givenHash;
            hash = forUrl ? CanonicalHash(value) : value;
        }

        return new URLPatternInit
        {
            Protocol = protocol,
            Username = username,
            Password = password,
            Hostname = hostname,
            Port = port,
            Pathname = pathname,
            Search = search,
            Hash = hash,
        };
    }

    // ---- canonicalization: the URL parser with a state override over a dummy URL ----

    private static string CanonicalProtocol(string value) =>
        value.Length == 0 ? value
        : UrlParser.Parse(value + "://dummy.invalid/", null)?.Scheme ?? throw WebErrors.TypeError("Invalid protocol '" + value + "'.");

    private static string CanonicalUsername(string value) => PercentEncoding.EncodeString(value, PercentEncodeSet.UserInfo);

    private static UrlRecord Override(string value, UrlRecord url, UrlParserState state) =>
        UrlParser.BasicParse(value, null, url, state) ?? throw WebErrors.TypeError("Invalid URL component '" + value + "'.");

    private static UrlRecord Dummy() => UrlParser.Parse(DummyUrl, null)!;

    private static string CanonicalHostname(string value)
    {
        if (value.Length == 0)
        {
            return value;
        }

        // A port in a hostname is an error; the parser with an override only stops there.
        int depth = 0;
        foreach (char c in value)
        {
            if (c is '/' or '?' or '#' or '\\')
            {
                break;
            }

            depth += c == '[' ? 1 : c == ']' ? -1 : 0;
            if (c == ':' && depth == 0)
            {
                throw WebErrors.TypeError("Invalid hostname '" + value + "'.");
            }
        }

        return Override(value, Dummy(), UrlParserState.Hostname).Host ?? "";
    }

    private static string CanonicalIpv6(string value)
    {
        foreach (char c in value)
        {
            if (!char.IsAsciiHexDigit(c) && c is not ('[' or ']' or ':'))
            {
                throw WebErrors.TypeError("Invalid IPv6 hostname '" + value + "'.");
            }
        }

        return AsciiLower(value);
    }

    private static string AsciiLower(string value) =>
        string.Create(value.Length, value, static (span, source) => System.Text.Ascii.ToLower(source, span, out _));

    private static string CanonicalPort(string value, string? protocol)
    {
        if (value.Length == 0)
        {
            return value;
        }

        // A port that does not start with a digit is no port; the parser with an override leaves the URL as it was.
        string digits = value.Replace("\t", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal);
        if (digits.Length > 0 && !char.IsAsciiDigit(digits[0]))
        {
            throw WebErrors.TypeError("Invalid port '" + value + "'.");
        }

        // Without a protocol no port is a default one.
        UrlRecord url = Dummy();
        url.Scheme = string.IsNullOrEmpty(protocol) ? "dummy" : protocol;

        return Override(value, url, UrlParserState.Port).Port?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private static string CanonicalPathname(string value)
    {
        if (value.Length == 0)
        {
            return value;
        }

        // "/-" keeps a relative path from gaining a slash and its first segment from being read as "." or "..".
        bool rooted = value[0] == '/';
        UrlRecord url = Dummy();
        url.Path.Clear();
        string result = Override(rooted ? value : "/-" + value, url, UrlParserState.PathStart).SerializePath();
        return rooted ? result : result[2..];
    }

    private static string CanonicalOpaquePathname(string value)
    {
        if (value.Length == 0)
        {
            return value;
        }

        UrlRecord url = Dummy();
        url.Path.Clear();
        url.OpaquePath = "";
        return Override(value, url, UrlParserState.OpaquePath).SerializePath();
    }

    private static string CanonicalSearch(string value)
    {
        if (value.Length == 0)
        {
            return value;
        }

        UrlRecord url = Dummy();
        url.Query = "";
        return Override(value, url, UrlParserState.Query).Query ?? "";
    }

    private static string CanonicalHash(string value)
    {
        if (value.Length == 0)
        {
            return value;
        }

        UrlRecord url = Dummy();
        url.Fragment = "";
        return Override(value, url, UrlParserState.Fragment).Fragment ?? "";
    }

    // ---- "parse a constructor string" ----

    private enum State
    {
        Init,
        Protocol,
        Authority,
        Username,
        Password,
        Hostname,
        Port,
        Pathname,
        Search,
        Hash,
        Done,
    }

    private URLPatternInit ParseConstructorString(string input)
    {
        List<Syntax.Token> tokens = Syntax.Tokenize(input, lenient: true);
        var result = new string?[(int)State.Done];
        State state = State.Init;
        int index = 0, componentStart = 0, increment = 1, groupDepth = 0, ipv6Depth = 0;
        bool special = false;

        Syntax.Token Safe(int i) => tokens[Math.Min(i, tokens.Count - 1)];
        bool Is(int i, string value) =>
            Safe(i) is { Kind: Syntax.Kind.Char or Syntax.Kind.EscapedChar or Syntax.Kind.InvalidChar } t && t.Value == value;
        bool SearchPrefix()
        {
            if (Is(index, "?"))
            {
                return true;
            }

            // A "?" not used as a modifier of a name, group or wildcard starts the search.
            return tokens[index].Value == "?"
                && (index == 0 || tokens[index - 1].Kind is not (Syntax.Kind.Name or Syntax.Kind.Regexp or Syntax.Kind.Close or Syntax.Kind.Asterisk));
        }

        string Text()
        {
            int start = Safe(componentStart).Index;
            return input[start..tokens[index].Index];
        }

        void Change(State next, int skip)
        {
            if (state is not (State.Init or State.Authority or State.Done))
            {
                result[(int)state] = Text();
            }

            if (state != State.Init && next != State.Done)
            {
                if (state is >= State.Protocol and <= State.Password && next is >= State.Port and <= State.Hash)
                {
                    result[(int)State.Hostname] ??= "";
                }

                if (state is >= State.Protocol and <= State.Port && next is State.Search or State.Hash)
                {
                    result[(int)State.Pathname] ??= special ? "/" : "";
                }

                if (state is >= State.Protocol and <= State.Pathname && next == State.Hash)
                {
                    result[(int)State.Search] ??= "";
                }
            }

            state = next;
            index += skip;
            componentStart = index;
            increment = 0;
        }

        void Rewind()
        {
            index = componentStart;
            increment = 0;
        }

        void RewindTo(State next)
        {
            Rewind();
            state = next;
        }

        while (index < tokens.Count)
        {
            increment = 1;
            if (tokens[index].Kind == Syntax.Kind.End)
            {
                if (state == State.Init)
                {
                    // No protocol: the string is relative to the base.
                    Rewind();
                    if (Is(index, "#"))
                    {
                        Change(State.Hash, 1);
                    }
                    else if (SearchPrefix())
                    {
                        Change(State.Search, 1);
                    }
                    else
                    {
                        Change(State.Pathname, 0);
                    }

                    index += increment;
                    continue;
                }

                if (state == State.Authority)
                {
                    RewindTo(State.Hostname);
                    index += increment;
                    continue;
                }

                Change(State.Done, 0);
                break;
            }

            if (tokens[index].Kind == Syntax.Kind.Open)
            {
                groupDepth++;
                index += increment;
                continue;
            }

            if (groupDepth > 0)
            {
                if (tokens[index].Kind == Syntax.Kind.Close)
                {
                    groupDepth--;
                }
                else
                {
                    index += increment;
                    continue;
                }
            }

            switch (state)
            {
                case State.Init:
                    if (Is(index, ":"))
                    {
                        RewindTo(State.Protocol);
                    }

                    break;
                case State.Protocol:
                    if (Is(index, ":"))
                    {
                        special = MatchesSpecialScheme(Compile(Text(), CanonicalProtocol, new Syntax.Options(null, null)));
                        if (Is(index + 1, "/") && Is(index + 2, "/"))
                        {
                            Change(State.Authority, 3);
                        }
                        else
                        {
                            Change(special ? State.Authority : State.Pathname, 1);
                        }
                    }

                    break;
                case State.Authority:
                    if (Is(index, "@"))
                    {
                        RewindTo(State.Username);
                    }
                    else if (Is(index, "/") || SearchPrefix() || Is(index, "#"))
                    {
                        RewindTo(State.Hostname);
                    }

                    break;
                case State.Username:
                    if (Is(index, ":"))
                    {
                        Change(State.Password, 1);
                    }
                    else if (Is(index, "@"))
                    {
                        Change(State.Hostname, 1);
                    }

                    break;
                case State.Password:
                    if (Is(index, "@"))
                    {
                        Change(State.Hostname, 1);
                    }

                    break;
                case State.Hostname:
                    if (Is(index, "["))
                    {
                        ipv6Depth++;
                    }
                    else if (Is(index, "]"))
                    {
                        ipv6Depth--;
                    }
                    else if (Is(index, ":") && ipv6Depth == 0)
                    {
                        Change(State.Port, 1);
                    }
                    else if (Is(index, "/"))
                    {
                        Change(State.Pathname, 0);
                    }
                    else if (SearchPrefix())
                    {
                        Change(State.Search, 1);
                    }
                    else if (Is(index, "#"))
                    {
                        Change(State.Hash, 1);
                    }

                    break;
                case State.Port:
                    if (Is(index, "/"))
                    {
                        Change(State.Pathname, 0);
                    }
                    else if (SearchPrefix())
                    {
                        Change(State.Search, 1);
                    }
                    else if (Is(index, "#"))
                    {
                        Change(State.Hash, 1);
                    }

                    break;
                case State.Pathname:
                    if (SearchPrefix())
                    {
                        Change(State.Search, 1);
                    }
                    else if (Is(index, "#"))
                    {
                        Change(State.Hash, 1);
                    }

                    break;
                case State.Search:
                    if (Is(index, "#"))
                    {
                        Change(State.Hash, 1);
                    }

                    break;
            }

            index += increment;
        }

        if (result[(int)State.Hostname] is not null)
        {
            result[(int)State.Port] ??= "";
        }

        return new URLPatternInit
        {
            Protocol = result[(int)State.Protocol],
            Username = result[(int)State.Username],
            Password = result[(int)State.Password],
            Hostname = result[(int)State.Hostname],
            Port = result[(int)State.Port],
            Pathname = result[(int)State.Pathname],
            Search = result[(int)State.Search],
            Hash = result[(int)State.Hash],
        };
    }
}
