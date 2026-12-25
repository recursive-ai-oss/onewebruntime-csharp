using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Navigation;

// Child navigables (HTML §7.3.1.3, §4.8.5): the frames of a document, their origins, their load events and their release.
public sealed partial class Navigable
{
    // Bounds on what one page can make the browser hold: nesting, frames alive at once, and documents one script engine has held.
    private const int MaxDepth = 10;
    private const int MaxFrames = 1000;

    private static long s_frameIds;
    private readonly List<Navigable> _children = [];
    private readonly Dictionary<ScriptAgent, (JsRealm Realm, JsObject Proxy, bool Foreign)> _proxies = [];
    private MutableNode _element;
    private int _liveFrames;
    private bool _delaysParent;
    private Action? _framesLoaded;

    internal MutableNode FrameElement => _element;

    /// <summary>The navigable this frame is nested in; null for a top-level traversable.</summary>
    public Navigable? Parent { get; private set; }

    /// <summary>The top-level traversable; itself when it has no parent.</summary>
    public Navigable Top => Parent?.Top ?? this;

    /// <summary>The frames of the active document, in the order their elements were connected.</summary>
    public IReadOnlyList<Navigable> Children => _children;

    /// <summary>A number that identifies this navigable for its whole life, unique in the process.</summary>
    public long Id { get; } = System.Threading.Interlocked.Increment(ref s_frameIds);

    /// <summary>The <c>iframe</c> element that shows the frame, in <see cref="Parent"/>'s document; null at the top level.</summary>
    public Dom.Element? ContainerElement => _removedElement
        // Not an element of a document that was left and kept: the parent shows another by now, whose objects would keep the old one.
        ?? (Parent?._active.Dom is { } dom && ReferenceEquals(_element.Document, dom.Document) ? (Dom.Element?)dom.Wrap(_element) : null);

    // Held once the frame is gone: its documents can still be asked about it, when the element is no longer anywhere else.
    private Dom.Element? _removedElement;

    /// <summary>True once the frame's element has left its document: the navigable shows nothing any more.</summary>
    public bool IsDetached { get; private set; }

    /// <summary>Raised on the top-level navigable when a frame is made anywhere below it, before its first document: subscribe to its events here.</summary>
    public event Action<Navigable>? FrameAttached;

    /// <summary>Raised on the top-level navigable for each frame that is removed, or replaced with its document.</summary>
    public event Action<Navigable>? FrameDetached;

    internal SandboxFlags Sandbox { get; private set; }

    // The embedding document paints this frame: it looks again after the frame shows another document or finished loading one.
    private void NotifyEmbedder()
    {
        if (Parent?._active?.Dom?.CreatedLayout is IEmbeddingLayout layout && !IsDetached)
        {
            layout.FrameChanged(_element);
        }
    }

    internal Navigable? ChildFor(MutableNode element)
    {
        foreach (Navigable child in _children)
        {
            if (child._element == element)
            {
                return child;
            }
        }

        return null;
    }

    // HTML "create a new child navigable": an about:blank document that takes its creator's origin, unless the frame is sandboxed.
    internal Navigable? CreateChild(MutableNode element)
    {
        Navigable top = Top;
        int depth = 0;
        for (Navigable? n = this; n is not null; n = n.Parent)
        {
            depth++;
        }

        ScriptingContext parent = _active;
        SandboxFlags sandbox = parent.Sandbox | Sandboxing.Parse(element.GetAttribute("sandbox"));
        ScriptAgent? agent = (sandbox & SandboxFlags.Origin) != 0 ? null : parent.Agent;
        string? limit = depth > MaxDepth ? "frames nest " + MaxDepth + " deep at most"
            : top._liveFrames >= MaxFrames ? "a page holds " + MaxFrames + " frames at most"
            : null;
        if (limit is not null)
        {
            // The element stays as one in a document that shows no frames: no window, nothing thrown into the page's script.
            parent.Console.Warn("A frame was left empty: " + limit + ".");
            return null;
        }

        var child = new Navigable(this, element, sandbox);
        _children.Add(child);
        top._liveFrames++;
        try
        {
            using (parent.Loop.MicrotaskQueue.HoldCheckpoints())
            {
                top.FrameAttached?.Invoke(child);
            }

            // The host may have closed the window, or removed the element, when it heard of the frame.
            if (!child.IsDetached)
            {
                child.ShowInitialDocument(parent, agent);
            }
        }
        catch when (child._active is null)
        {
            // A frame that could not be given its first document (the engine was stopped meanwhile) is no frame.
            child.Destroy();
            throw;
        }

        return child.IsDetached ? null : child;
    }

    private Navigable(Navigable parent, MutableNode element, SandboxFlags sandbox)
    {
        Parent = parent;
        _element = element;
        Sandbox = sandbox;
        _host = parent._host.ForFrame(ContentSize, () => element.GetAttribute("scrolling")?.Trim().ToLowerInvariant() is "no" or "noscroll" or "off");
        _proxy = new WindowProxy(this);
        History = parent.History;
        Name = element.GetAttribute("name") ?? string.Empty;
        _initialBlank = true;
        _active = null!;
    }

    // The content box of the frame element, which is the frame's viewport (HTML §15.4.1); 300 by 150 where the parent has no layout.
    // Asked at every update of the frame's layout, so only the box is measured, not where it is.
    private (double Width, double Height) ContentSize() =>
        Parent?._active.Dom?.Layout is { } layout && layout.TryGetBoxMetrics(_element, out BoxMetrics box) ? (box.ContentWidth, box.ContentHeight) : (300, 150);

    // In the parent's viewport.
    private bool TryGetContentBox(out double x, out double y, out double width, out double height)
    {
        x = y = width = height = 0;
        if (Parent?._active.Dom?.Layout is not { } layout || !layout.TryGetBoxMetrics(_element, out BoxMetrics box))
        {
            return false;
        }

        Host.LayoutRect border = layout.GetBoundingClientRect(_element);
        x = border.X + box.BorderLeft + box.PaddingLeft;
        y = border.Y + box.BorderTop + box.PaddingTop;
        width = box.ContentWidth;
        height = box.ContentHeight;
        return true;
    }

    /// <summary>
    /// Where the frame's content box is in the top-level viewport, in CSS pixels, not clipped by what is around it. The top-level navigable
    /// has no element and gives false, as does a frame that is not rendered.
    /// </summary>
    public bool TryGetContentRect(out double x, out double y, out double width, out double height)
    {
        if (!TryGetContentBox(out x, out y, out width, out height))
        {
            return false;
        }

        if (Parent!.Parent is null)
        {
            return true;
        }

        if (!Parent.TryGetContentRect(out double left, out double top, out _, out _))
        {
            return false;
        }

        x += left;
        y += top;
        return true;
    }

    private void ShowInitialDocument(ScriptingContext parent, ScriptAgent? agent)
    {
        var document = MutableDocument.Parse("<html><head></head><body></body></html>");
        var about = new Uri("about:blank");
        var context = new ScriptingContext(_host, about, document, (Sandbox & SandboxFlags.Origin) != 0 ? null : parent, agent, this);
        if ((Sandbox & SandboxFlags.Origin) != 0)
        {
            context.InheritPolicy(parent);
        }

        context.FallbackBaseUrl = parent.DocumentObject!.BaseUrl;
        _active = context;
        FullscreenPolicy.ApplyContainer(context, this);
        _proxies[context.Agent] = (context.Realm.Js, context.WindowProxyObject!, false);
        History.SetInitial(this, new SessionHistoryEntry(UrlParser.Parse("about:blank", null)!, null, ScrollRestoration.Auto, context.DocumentId) { Origin = context.OriginString });
        using IDisposable scope = context.MakeCurrent();
        // Script the host or an init script runs here is inside the insertion of the frame.
        using var hold = context.Loop.MicrotaskQueue.HoldCheckpoints();
        DocumentCreated?.Invoke(context);
        DocumentActivated?.Invoke(context);
        RunInitScripts(context);
    }

    private void RunInitScripts(ScriptingContext context)
    {
        IList<string> scripts = Top.InitScripts;
        for (int i = 0; i < scripts.Count; i++)
        {
            context.RunClassicScript(scripts[i], "init-" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".js");
        }
    }

    // The flags a document of this frame gets: the element's as they are when the navigation starts, with the embedder's.
    private SandboxFlags CurrentSandbox() => Parent is null ? _openedSandbox : Parent._active.Sandbox | Sandboxing.Parse(_element.GetAttribute("sandbox"));

    // HTML "process the iframe attributes": srcdoc wins over src; neither leaves the initial about:blank, which only fires load.
    internal void ProcessAttributes(bool initial)
    {
        ScriptingContext parent = Parent!._active;
        if (_element.GetAttribute("srcdoc") is { } srcdoc)
        {
            NavigateFrame(parent, new NavigationRequest(new Uri("about:srcdoc"), NavigationKind.Replace) { SourceDocument = srcdoc, FromElement = true });
            return;
        }

        Uri? url = null;
        if (_element.GetAttribute("src") is { Length: > 0 } src
            && UrlParser.Parse(src, UrlParser.Parse(parent.DocumentObject!.BaseUrl, null), parent.DocumentObject.UrlEncoding) is { } record)
        {
            _ = Uri.TryCreate(record.Serialize(), UriKind.Absolute, out url);
        }

        if (url is null || (initial && url.AbsoluteUri == "about:blank"))
        {
            if (initial)
            {
                FireElementLoad();
            }
            else
            {
                NavigateFrame(parent, new NavigationRequest(new Uri("about:blank"), NavigationKind.Replace) { FromElement = true });
            }

            return;
        }

        // A page that frames itself would nest without end.
        int same = 0;
        for (Navigable? n = Parent; n is not null; n = n.Parent)
        {
            if (url.Scheme != "about" && url.Scheme != "javascript" && WithoutFragment(n._active.DocumentUrl) == WithoutFragment(url))
            {
                same++;
            }
        }

        if (same < 2)
        {
            NavigateFrame(parent, new NavigationRequest(url, NavigationKind.Replace) { Referrer = parent.DocumentUrl, FromElement = true });
        }
    }

    private static string WithoutFragment(Uri url) => url.GetLeftPart(UriPartial.Query);

    private void NavigateFrame(ScriptingContext parent, NavigationRequest request)
    {
        // HTML "navigate an iframe or frame": a new history entry, unless the frame's document has not completely loaded (or, by "navigate"
        // itself, the address is the one it has).
        if (_active.DocumentObject!.ReadyState == DocumentReadyState.Complete && request.Url.AbsoluteUri != _active.DocumentUrl.AbsoluteUri)
        {
            request = request with { Kind = NavigationKind.Push };
        }

        using IDisposable scope = parent.MakeCurrent();
        Navigate(_active, request);
    }

    // Whether the response lets itself be framed here: its policies' frame-ancestors, and where no enforced policy has that directive,
    // X-Frame-Options.
    private string? FramingRefusal(ResourceResponse response, Uri url, Uri? referrer)
    {
        IReadOnlyList<KeyValuePair<string, string>> headers = response.Headers;
        var origins = new List<string>();
        for (Navigable? n = Parent; n is not null; n = n.Parent)
        {
            origins.Add(n._active.OriginString);
        }

        Csp.CspList policies = PoliciesOf(headers, url);
        // The document these policies came with may never exist, so its reports go from here.
        ScriptingContext parent = _active;
        var source = new Csp.CspReportSource(
            url, WebContext.OriginOf(url), referrer is null ? string.Empty : Csp.CspReports.Strip(referrer), response.Status, Csp.CspReports.Endpoints(headers, url));
        var resolver = new CookieResolver(_host.Resolver, _host.Cookies, _host.CookieHandling, _host.Clock, () => Parent?._active.CookieSiteUrl(url) ?? url);
        policies.Violated = violation =>
        {
            parent.Console.Warn((violation.Policy.ReportOnly ? "Report only: " : string.Empty) + "Content Security Policy does not let " + violation.Blocked + " be framed here.");
            Csp.CspReports.Send(resolver, violation, source, secure: url.Scheme == "https", upgrade: policies.Enforces("upgrade-insecure-requests"));
        };
        if (!policies.AllowsAncestors(origins, url))
        {
            return "Content Security Policy";
        }

        return policies.Enforces("frame-ancestors") || FrameOptionsAllow(headers, url) ? null : "X-Frame-Options";
    }

    // HTML "check a navigation response's adherence to X-Frame-Options": DENY, and SAMEORIGIN unless every page around the frame has
    // the response's origin. Values that contradict each other refuse; unknown ones alone say nothing.
    private bool FrameOptionsAllow(IReadOnlyList<KeyValuePair<string, string>> headers, Uri url)
    {
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> header in headers)
        {
            if (string.Equals(header.Key, "X-Frame-Options", StringComparison.OrdinalIgnoreCase))
            {
                values.UnionWith(header.Value.Split(',', StringSplitOptions.TrimEntries));
            }
        }

        bool deny = values.Contains("deny"), same = values.Contains("sameorigin");
        if (values.Count > 1 && (deny || same || values.Contains("allowall")))
        {
            return false;
        }

        if (deny || !same)
        {
            return !deny;
        }

        string origin = WebContext.OriginOf(url);
        for (Navigable? n = Parent; n is not null; n = n.Parent)
        {
            if (origin == "null" || n._active.OriginString != origin)
            {
                return false;
            }
        }

        return true;
    }

    // HTML "iframe load event steps".
    private void FireElementLoad()
    {
        if (Parent is not { } parent || IsDetached)
        {
            return;
        }

        NotifyEmbedder();
        ScriptingContext context = parent._active;
        using IDisposable scope = context.MakeCurrent();
        var load = new Dom.Event("load").Trust();
        ContainerElement!.DispatchEventReportingErrors(load, context.Loop);
    }

    // The frame no longer holds back its parent's load event.
    private void StopDelaying()
    {
        if (!_delaysParent || Parent is not { } parent)
        {
            return;
        }

        _delaysParent = false;
        if (!parent.HasLoadingFrames && parent._framesLoaded is { } loaded)
        {
            parent._framesLoaded = null;
            loaded();
        }
    }

    internal bool HasLoadingFrames
    {
        get
        {
            foreach (Navigable child in _children)
            {
                if (child._delaysParent)
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal void WhenFramesLoaded(Action action) => _framesLoaded = action;

    // HTML "destroy a child navigable", and what it nested.
    internal void Destroy()
    {
        if (IsDetached || Parent is not { } parent)
        {
            return;
        }

        Navigable top = Top;
        // A frame that goes while it is being made has no document yet.
        if (_active is not null)
        {
            Stop();
            _active.NavigationApi?.Destroyed();
        }

        _loading = null;
        if (!_element.IsStale)
        {
            _removedElement = ContainerElement;
        }

        IsDetached = true;
        _unloading = true;
        if (_active is not null)
        {
            UnloadDocument(_active);
            History.Remove(this);
        }

        // A removed frame is nobody's opener.
        foreach (Navigable member in top._group)
        {
            if (member._opener is { } opener && ReferenceEquals(opener, this))
            {
                member._opener = null;
            }
        }

        parent._children.Remove(this);
        top._liveFrames--;
        StopDelaying();
        parent.FramesChanged();
        // Inside the removal of the element, as above.
        using (parent._active.Loop.MicrotaskQueue.HoldCheckpoints())
        {
            top.FrameDetached?.Invoke(this);
        }
    }

    private void DestroyChildren()
    {
        while (_children.Count > 0)
        {
            _children[^1].Destroy();
        }

        _framesLoaded = null;
    }

    // window[0] and window.name-of-a-frame on the parent's global.
    internal void FramesChanged()
    {
        ScriptingContext context = _active;
        // A stopped engine takes no new property, and its documents are going.
        if (context is null || context.IsDiscarded || context.Engine.IsTerminated)
        {
            return;
        }

        context.DefineFrameAccessors(_children);
    }

    /// <summary>
    /// The object that stands for this navigable's window in <paramref name="asker"/>'s engine: the window itself when the active document
    /// is one of that engine's, else an object that has only what HTML allows across origins. It is the same object however often the
    /// navigable navigates.
    /// </summary>
    internal JsObject WindowProxyFor(ScriptingContext asker)
    {
        ScriptAgent agent = asker.Agent;
        if (_proxies.TryGetValue(agent, out (JsRealm Realm, JsObject Proxy, bool Foreign) known))
        {
            return known.Proxy;
        }

        JsRealm realm = asker.Realm.Js;
        // Made in the engine's first realm, which stays: the asking document may go while others still hold the object.
        JsObject proxy = agent.Engine.MainRealm.NewWindowProxy(CrossOriginWindow.Create(asker, this));
        if (!realm.IsReleased)
        {
            _proxies[agent] = (realm, proxy, true);
            agent.Proxied.AddOrUpdate(this, null);
        }

        return proxy;
    }

    // After a document is committed, every holder of the window of this navigable reaches what it may of the new one.
    // sameWindow: HTML keeps the Window itself for this document, so whatever holds it goes on doing so.
    private void Retarget(ScriptingContext context, ScriptingContext old, bool sameWindow = false)
    {
        NotifyEmbedder();
        ScriptAgent previous = old.Agent;
        if (sameWindow)
        {
            context.ShareWindowWith(old);
        }

        context.LeftBehind = false;
        // What a script keys on the WindowProxy (a WeakMap entry, say) stays as long as the object does, and may hold its whole document.
        // So it is carried to the new document only when something outside the old one can hold it: a frame's embedder, or another window.
        if (!sameWindow && Parent is null && !_related)
        {
            // The old document keeps its own, and nothing done through it reaches this window any more.
            old.LeftBehind = true;
            _proxies.Remove(previous);
            _proxies[context.Agent] = (context.Realm.Js, context.WindowProxyObject!, false);
        }
        else if (_proxies.TryGetValue(context.Agent, out (JsRealm Realm, JsObject Proxy, bool Foreign) own))
        {
            context.AdoptWindowProxy(own.Proxy);
            _proxies[context.Agent] = (context.Realm.Js, own.Proxy, false);
        }
        else if (previous.LiveDocuments == 0 && _proxies.Remove(previous, out (JsRealm Realm, JsObject Proxy, bool Foreign) left))
        {
            // Nothing runs in the engine left behind, so a host that kept the object finds the new document through it.
            context.AdoptWindowProxy(left.Proxy);
            _proxies[context.Agent] = (context.Realm.Js, left.Proxy, false);
        }
        else
        {
            _proxies[context.Agent] = (context.Realm.Js, context.WindowProxyObject!, false);
        }

        List<ScriptAgent>? dead = null;
        List<(ScriptAgent Agent, ScriptingContext Asker, JsObject Proxy)>? crossed = null;
        foreach ((ScriptAgent agent, (JsRealm realm, JsObject proxy, _)) in _proxies)
        {
            if (ReferenceEquals(agent, context.Agent))
            {
                continue;
            }

            if (agent.LiveDocuments == 0)
            {
                (dead ??= []).Add(agent);
            }
            else if ((agent.DocumentOf(realm) is { IsDiscarded: false } own0 ? own0 : agent.AnyLiveDocument()) is { } asker)
            {
                (crossed ??= []).Add((agent, asker, proxy));
            }
        }

        dead?.ForEach(a => _proxies.Remove(a));
        foreach ((ScriptAgent agent, ScriptingContext asker, JsObject proxy) in crossed ?? [])
        {
            JsRealm.SetWindowProxyTarget(proxy, CrossOriginWindow.Create(asker, this));
            _proxies[agent] = (asker.Realm.Js, proxy, true);
            agent.Proxied.AddOrUpdate(this, null);
        }
    }

    private const int MaxFrameLoads = 200;
    private const double FrameLoadWindow = 10_000;

    private double _loadWindowStart;
    private int _loadsInWindow;

    // Whether this frame may show another document now: at most MaxFrameLoads in FrameLoadWindow milliseconds of the host's clock.
    private bool CountFrameLoad()
    {
        double now = _host.Clock.MonotonicMilliseconds;
        if (now - _loadWindowStart >= FrameLoadWindow)
        {
            _loadWindowStart = now;
            _loadsInWindow = 0;
        }

        if (++_loadsInWindow == MaxFrameLoads + 1)
        {
            Top._active.Console.Warn("A frame was not loaded: it loaded " + MaxFrameLoads + " documents within ten seconds.");
        }

        return _loadsInWindow <= MaxFrameLoads;
    }

    // A document is going: the navigables that kept a window proxy made for it let go of its realm.
    internal static void ForgetProxies(ScriptingContext gone)
    {
        ScriptAgent agent = gone.Agent;
        foreach ((Navigable navigable, _) in agent.Proxied)
        {
            if (!navigable._proxies.TryGetValue(agent, out (JsRealm Realm, JsObject Proxy, bool Foreign) entry)
                || !entry.Foreign || !ReferenceEquals(entry.Realm, gone.Realm.Js))
            {
                continue;
            }

            if (agent.AnyLiveDocument() is { } other && !navigable.IsDetached)
            {
                // The same object, now answering another document of the engine.
                JsRealm.SetWindowProxyTarget(entry.Proxy, CrossOriginWindow.Create(other, navigable));
                navigable._proxies[agent] = (other.Realm.Js, entry.Proxy, true);
            }
            else
            {
                navigable._proxies.Remove(agent);
            }
        }
    }

    // HTML "obtain a similar-origin window agent", among the documents of this page that stay when the navigation commits.
    private ScriptAgent? AgentFor(string origin)
    {
        if (origin == "null")
        {
            return null;
        }

        ScriptAgent? Find(Navigable n)
        {
            if (ReferenceEquals(n, this))
            {
                return null;
            }

            if (n._active.OriginString == origin)
            {
                return n._active.Agent;
            }

            foreach (Navigable child in n._children)
            {
                if (Find(child) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        foreach (Navigable member in Top._group)
        {
            if (Find(member) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // A sandboxed frame cannot send the pages around it back through history.
    internal bool MayBeTraversedBy(ScriptingContext initiator) =>
        (initiator.Sandbox & SandboxFlags.Navigation) == 0 || initiator.Navigable is not { } source || IsInclusiveDescendantOf(source);

    private bool IsInclusiveDescendantOf(Navigable ancestor)
    {
        for (Navigable? n = this; n is not null; n = n.Parent)
        {
            if (ReferenceEquals(n, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    // HTML "allowed by sandboxing to navigate" and "familiar with": who may navigate this navigable.
    internal bool MayBeNavigatedBy(ScriptingContext initiator)
    {
        if (initiator.Navigable is not { } source || ReferenceEquals(source, this))
        {
            return true;
        }

        for (Navigable? n = Parent; n is not null; n = n.Parent)
        {
            if (ReferenceEquals(n, source))
            {
                return true;
            }
        }

        if (Parent is null && !ReferenceEquals(source.Top, this))
        {
            // Another window (an opener or a popup): who holds it may navigate it, unless a sandbox keeps the asker to its own tree.
            return (initiator.Sandbox & SandboxFlags.Navigation) == 0 || ReferenceEquals(_opener, source);
        }

        if (Parent is null)
        {
            // The top: a frame needs the sandbox's leave, and one of another origin the user's gesture as well.
            if ((initiator.Sandbox & SandboxFlags.TopNavigation) != 0
                && !((initiator.Sandbox & SandboxFlags.TopNavigationByUser) == 0 && initiator.HasUserActivation))
            {
                return false;
            }

            return OriginAccess.SameOrigin(initiator, _active) || initiator.HasUserActivation;
        }

        if ((initiator.Sandbox & SandboxFlags.Navigation) != 0)
        {
            return false;
        }

        // Otherwise the frame, or one of its ancestors, is of the initiator's origin.
        for (Navigable? n = this; n is not null; n = n.Parent)
        {
            if (OriginAccess.SameOrigin(initiator, n._active))
            {
                return true;
            }
        }

        return false;
    }
}
