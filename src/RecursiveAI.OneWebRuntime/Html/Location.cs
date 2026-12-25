using System;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>Location</c> (HTML §7.2.4): the document's URL, readable by component and settable. A change that touches only the fragment is a
/// same-document navigation the engine performs itself (history entry, <c>popstate</c>, <c>hashchange</c>); any other change is handed to
/// <see cref="Host.INavigationHost"/> and the document stays as it is until the host acts.
/// </summary>
/// <remarks>Threading: event-loop thread only. Setters throw <c>SyntaxError</c> when the new value is not a URL.</remarks>
public partial class Location
{
    private ScriptingContext? _scripting;

    internal Location(ScriptingContext scripting)
        : this()
    {
        _scripting = scripting;
    }

    // HTML §7.2.4 CrossOriginProperties: every member asks the access rules first (see OriginAccess).
    private ScriptingContext Checked(string member, bool write)
    {
        ScriptingContext scripting = Relevant;
        OriginAccess.CheckLocationAccess(scripting, member, write);
        return scripting;
    }

    // The "relevant Document" (HTML §7.2.4) is what the window shows now: a Location kept across a navigation is the new document's, with
    // the access rules of its origin, so that a page cannot read where another origin's document went through an object it held.
    private ScriptingContext Relevant
    {
        get
        {
            ScriptingContext scripting = _scripting ?? throw new InvalidOperationException("This Location has no document.");
            return !scripting.LeftBehind && scripting.Navigable is { IsClosed: false } navigable ? navigable.ActiveContext : scripting;
        }
    }

    private SessionHistory History => Relevant.SessionHistory;

    // The history of a window that was left has moved on to other documents: such a document answers with its own address.
    private UrlRecord Current => Relevant is { LeftBehind: true } left ? UrlParser.Parse(left.DocumentUrl.AbsoluteUri, null)! : History.Url;

    private UrlRecord Read(string member)
    {
        Checked(member, false);
        return Current;
    }

    // A copy of the URL as a URL object, so the component setters follow the URL Standard's setter algorithms.
    private UrlObject Copy(string member) => UrlObject.Create(Read(member).Serialize());

    // HTML "Location-object navigate": a document that is not completely loaded is replaced, so a redirecting script leaves no entry behind.
    private void NavigateTo(UrlRecord url, bool replace = false) =>
        History.Navigate(url, replace || Relevant.DocumentObject?.ReadyState is { } state && state != DocumentReadyState.Complete);

    private static Exception SyntaxError(string value) => WebErrors.Dom("Failed to parse URL from '" + value + "'", "SyntaxError");

    private void SetComponent(string member, Action<UrlObject> apply, string value)
    {
        Checked(member, true);
        UrlObject copy = Copy(member);
        try
        {
            apply(copy);
        }
        catch (ArgumentException)
        {
            throw SyntaxError(value);
        }

        NavigateTo(copy.Record);
    }

    /// <summary><c>location.href</c>: the URL serialized. Setting navigates (relative values resolve against the document's URL).</summary>
    public virtual partial string Href
    {
        get => Read("href").Serialize();
        set
        {
            Checked("href", true);
            NavigateTo(Parse(value));
        }
    }

    private UrlRecord Parse(string value) => UrlParser.Parse(value, Current, _scripting?.DocumentObject?.UrlEncoding) ?? throw SyntaxError(value);

    /// <summary><c>location.origin</c>: the origin serialized, <c>null</c> for an opaque origin.</summary>
    public virtual partial string Origin => Checked("origin", false).OriginString;

    /// <summary><c>location.protocol</c>: the scheme and a colon. Setting navigates.</summary>
    public virtual partial string Protocol
    {
        get => Read("protocol").Scheme + ":";
        set
        {
            Checked("protocol", true);
            // HTML "the protocol setter steps": a value that is not a scheme is a SyntaxError, and a result that is not HTTP(S) goes nowhere.
            UrlRecord copy = Current.Clone();
            if (UrlParser.BasicParse(value + ":", null, copy, UrlParserState.SchemeStart) is null)
            {
                throw SyntaxError(value);
            }

            if (copy.Scheme is "http" or "https")
            {
                NavigateTo(copy);
            }
        }
    }

    /// <summary><c>location.host</c>: hostname, and port when it is not the scheme's default. Setting navigates.</summary>
    public virtual partial string Host
    {
        get => Copy("host").Host;
        set => SetComponent("host", u => u.Host = value, value);
    }

    /// <summary><c>location.hostname</c>. Setting navigates.</summary>
    public virtual partial string Hostname
    {
        get => Copy("hostname").Hostname;
        set => SetComponent("hostname", u => u.Hostname = value, value);
    }

    /// <summary><c>location.port</c>: empty for the default port. Setting navigates.</summary>
    public virtual partial string Port
    {
        get => Copy("port").Port;
        set => SetComponent("port", u => u.Port = value, value);
    }

    /// <summary><c>location.pathname</c>. Setting navigates.</summary>
    public virtual partial string Pathname
    {
        get => Read("pathname").SerializePath();
        set => SetComponent("pathname", u => u.Pathname = value, value);
    }

    /// <summary><c>location.search</c>: the query with its <c>?</c>, empty when there is none. Setting navigates.</summary>
    public virtual partial string Search
    {
        get => Copy("search").Search;
        set => SetComponent("search", u => u.Search = value, value);
    }

    /// <summary><c>location.hash</c>: the fragment with its <c>#</c>, empty when there is none. Setting a different fragment is a fragment navigation.</summary>
    public virtual partial string Hash
    {
        get => Copy("hash").Hash;
        set
        {
            Checked("hash", true);
            // §7.2.4 hash setter: an unchanged fragment does nothing; the fragment is set to "" and then parsed with the fragment state override.
            UrlRecord copy = Current.Clone();
            string previous = copy.Fragment ?? "";
            string input = value.StartsWith('#') ? value[1..] : value;
            copy.Fragment = "";
            UrlParser.BasicParse(input, null, copy, UrlParserState.Fragment);
            if ((copy.Fragment ?? "") == previous)
            {
                return;
            }

            NavigateTo(copy);
        }
    }

    /// <summary><c>location.ancestorOrigins</c>: always empty; a document here has no ancestors.</summary>
    public virtual partial DOMStringList AncestorOrigins
    {
        get
        {
            Checked("ancestorOrigins", false);
            return DOMStringList.Of([]);
        }
    }

    /// <summary><c>location.assign(url)</c>: navigates to <paramref name="url"/>, adding a history entry.</summary>
    /// <param name="url">A URL, relative to the document's.</param>
    public virtual partial void Assign(string url)
    {
        Checked("assign", true);
        NavigateTo(Parse(url));
    }

    /// <summary><c>location.replace(url)</c>: navigates, replacing the current history entry.</summary>
    /// <param name="url">A URL, relative to the document's.</param>
    public virtual partial void Replace(string url)
    {
        Checked("replace", true);
        NavigateTo(Parse(url), replace: true);
    }

    /// <summary><c>location.reload()</c>: loads the document again, through the navigable that shows it or else the host.</summary>
    public virtual partial void Reload() =>
        Checked("reload", true).RequestNavigation(new RecursiveAI.OneWebRuntime.Host.NavigationRequest(SessionHistory.AsUri(Current), RecursiveAI.OneWebRuntime.Host.NavigationKind.Reload));
}

/// <summary><c>History</c> (HTML §7.2.2): the same-document session history of the window.</summary>
/// <remarks>Threading: event-loop thread only.</remarks>
public partial class History
{
    private ScriptingContext? _scripting;

    internal History(ScriptingContext scripting)
        : this()
    {
        _scripting = scripting;
    }

    // HTML §7.2.5: only the history of a fully active document answers. A History kept across a navigation must not show the state or
    // address the next document, perhaps another origin's, gave its entry.
    private SessionHistory Session
    {
        get
        {
            ScriptingContext scripting = _scripting ?? throw new InvalidOperationException("This History has no document.");
            if (scripting.Navigable is { } navigable && (navigable.IsDetached || !ReferenceEquals(navigable.ActiveContext, scripting)))
            {
                throw WebErrors.Dom("The document of this History is not fully active.", "SecurityError");
            }

            return scripting.SessionHistory;
        }
    }

    /// <summary><c>history.length</c>: the number of entries of this document's session history, at least 1.</summary>
    public virtual partial uint Length => (uint)Session.Length;

    /// <summary><c>history.scrollRestoration</c>: whether the engine restores scroll positions on traversal (<c>Auto</c>) or leaves them to the page.</summary>
    public virtual partial ScrollRestoration ScrollRestoration
    {
        get => Session.Active.ScrollRestoration;
        set => Session.Active.ScrollRestoration = value;
    }

    /// <summary><c>history.state</c>: a structured clone of the value passed to <c>pushState</c> or <c>replaceState</c> for the active entry, null when none. The same object on every read.</summary>
    public virtual partial object? State => Session.State;

    /// <summary><c>history.go(delta)</c>: queues a traversal by <paramref name="delta"/> entries; 0 reloads. A target outside the entries goes to <see cref="Host.INavigationHost.Traverse"/>.</summary>
    /// <param name="delta">Entries to move; negative is back.</param>
    public virtual partial void Go(int delta) => Session.Go(delta);

    /// <summary><c>history.back()</c>: <c>go(-1)</c>.</summary>
    public virtual partial void Back() => Session.Go(-1);

    /// <summary><c>history.forward()</c>: <c>go(1)</c>.</summary>
    public virtual partial void Forward() => Session.Go(1);

    /// <summary><c>history.pushState(data, unused, url)</c>: adds an entry that holds a clone of <paramref name="data"/> and, when given, a new URL of the same origin. Fires no event.</summary>
    /// <param name="data">Any structured-cloneable value.</param>
    /// <param name="unused">Ignored; kept for compatibility.</param>
    /// <param name="url">The new URL, relative to the document's; null or empty keeps the current URL.</param>
    /// <exception cref="DomException"><c>DataCloneError</c> when <paramref name="data"/> cannot be cloned; <c>SecurityError</c> when the URL does not parse or differs in more than the allowed components.</exception>
    public virtual partial void PushState(object? data, string unused, string? url) => Session.PushOrReplaceState(data, url, replace: false);

    /// <summary><c>history.replaceState(data, unused, url)</c>: like <see cref="PushState(object?, string, string?)"/> but replaces the active entry.</summary>
    /// <param name="data">Any structured-cloneable value.</param>
    /// <param name="unused">Ignored; kept for compatibility.</param>
    /// <param name="url">The new URL, relative to the document's; null or empty keeps the current URL.</param>
    public virtual partial void ReplaceState(object? data, string unused, string? url) => Session.PushOrReplaceState(data, url, replace: true);
}

/// <summary><c>PopStateEvent</c> (HTML §7.2.3, §7.4.6): fired at the window when the active entry changes by traversal or fragment navigation.</summary>
public partial class PopStateEvent
{
    private object? _state;
    private bool _hasUAVisualTransition;

    private partial void Construct(string type, PopStateEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _state = eventInitDict?.State;
        _hasUAVisualTransition = eventInitDict?.HasUAVisualTransition ?? false;
    }

    /// <summary>The <c>history.state</c> of the entry that became active.</summary>
    public virtual partial object? State => _state;

    /// <summary>Whether the engine already showed a cached rendering of the entry. Always false here unless set by the constructor.</summary>
    public virtual partial bool HasUAVisualTransition => _hasUAVisualTransition;
}

/// <summary><c>HashChangeEvent</c>: fired at the window, in a DOM manipulation task, after the URL's fragment changed.</summary>
public partial class HashChangeEvent
{
    private string _oldUrl = "";
    private string _newUrl = "";

    private partial void Construct(string type, HashChangeEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _oldUrl = eventInitDict?.OldURL ?? "";
        _newUrl = eventInitDict?.NewURL ?? "";
    }

    /// <summary>The document's URL before the change.</summary>
    public virtual partial string OldURL => _oldUrl;

    /// <summary>The document's URL after the change.</summary>
    public virtual partial string NewURL => _newUrl;
}
