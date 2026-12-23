using System;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Cssom;

public partial class MediaQueryList
{
    private StyleHost? _host;
    private string _media = string.Empty;
    private MediaOneHtml? _parsed;
    private bool _matches;

    // The OneHtml parse, under a name that does not clash with this class.
    private sealed class MediaOneHtml(OneHtml.Css.MediaQueryList list)
    {
        public OneHtml.Css.MediaQueryList List { get; } = list;
    }

    internal static MediaQueryList Create(StyleHost host, string query)
    {
        var list = new MediaQueryList { _host = host };
        var parsed = OneHtml.Css.MediaQueryList.Parse(query);
        list._parsed = new MediaOneHtml(parsed);
        list._media = parsed.ToCss();
        list._matches = parsed.Matches(host.Features);
        return list;
    }

    internal override DomHost? Context => _host?.DomHost;

    /// <summary>Re-evaluates the query against the current media environment; true when the result differs from the last one reported.</summary>
    internal bool Update()
    {
        bool now = _parsed!.List.Matches(_host!.Features);
        if (now == _matches)
        {
            return false;
        }

        _matches = now;
        return true;
    }

    /// <summary>Fires <c>change</c> (CSSOM View §4.2) as a <c>MediaQueryListEvent</c>.</summary>
    internal void FireChange() =>
        DispatchEvent(new MediaQueryListEvent("change", new MediaQueryListEventInit { Media = _media, Matches = _matches }));

    /// <summary>Implements <c>media</c> (CSSOM View §4.2): the serialized query list.</summary>
    public virtual partial string Media => _media;

    /// <summary>Implements <c>matches</c>: whether the query matches the media environment as of the last evaluation (the list is evaluated again on read, so it never lags the environment).</summary>
    public virtual partial bool Matches => _parsed!.List.Matches(_host!.Features);

    // A list somebody listens to lives as long as its document, held by script or not.
    internal override ListenerToken AddCore(string type, EventCallback callback, ListenerOptions options, object key)
    {
        _host!.Keep(this);
        return base.AddCore(type, callback, options, key);
    }

    internal override void SetHandlerCore(string type, EventCallback? handler)
    {
        if (handler is not null)
        {
            _host!.Keep(this);
        }

        base.SetHandlerCore(type, handler);
    }

    /// <summary>Implements <c>addListener</c>: the legacy form of <c>addEventListener("change", callback)</c>.</summary>
    /// <param name="callback">The listener, or null.</param>
    public virtual partial void AddListener(EventListener? callback) => AddEventListener("change", callback);

    /// <summary>Implements <c>removeListener</c>: the legacy form of <c>removeEventListener("change", callback)</c>.</summary>
    /// <param name="callback">The listener, or null.</param>
    public virtual partial void RemoveListener(EventListener? callback) => RemoveEventListener("change", callback);
}

public partial class MediaQueryListEvent
{
    private string _media = string.Empty;
    private bool _matches;

    private partial void Construct(string type, MediaQueryListEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _media = eventInitDict?.Media ?? string.Empty;
        _matches = eventInitDict?.Matches ?? false;
    }

    /// <summary>Implements <c>media</c>.</summary>
    public virtual partial string Media => _media;

    /// <summary>Implements <c>matches</c>.</summary>
    public virtual partial bool Matches => _matches;
}
