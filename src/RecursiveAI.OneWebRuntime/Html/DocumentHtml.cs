using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using OneFocus = RecursiveAI.OneHtml.Events.Focus;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>The HTML Standard's additions to <c>Document</c>: collections, focus, readiness, visibility and the top layer.</summary>
public partial class Document
{
    private IEventLoop? _loop;
    internal double DomInteractiveTime;
    internal double DomCompleteTime;
    private DocumentReadyState _readyState = DocumentReadyState.Complete;
    private DocumentVisibilityState? _lastVisibility;
    private string _designMode = "off";
    private bool _autofocusProcessed;
    private long _autofocusScanVersion = -1;

    /// <summary>Elements in the top layer, bottom first (HTML §6.12.1 and §4.11.4.1): open modal dialogs and showing popovers.</summary>
    internal bool LastFocusVisible;

    /// <summary>The default target (the <c>target</c> of the first <c>base</c> that has one), empty when none.</summary>
    internal string BaseTarget
    {
        get
        {
            var doc = Ctx.Document;
            for (var n = doc.Root; !n.IsNull; n = DomHost.NextInTree(n, doc.Root))
            {
                if (n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName == "base" && n.GetAttribute("target") is { } t)
                {
                    return t;
                }
            }
            return string.Empty;
        }
    }

    internal readonly List<Element> TopLayer = [];

    /// <summary>Showing popovers whose state is <c>auto</c> or <c>hint</c>, oldest first (the "auto popover list").</summary>
    internal readonly List<HTMLElement> ShowingAutoPopovers = [];

    /// <summary>Dialogs whose <c>open</c> attribute is present, in the order they opened.</summary>
    internal readonly List<HTMLDialogElement> OpenDialogs = [];

    private long _showCounter;

    /// <summary>The next position in the order in which dialogs open and popovers show.</summary>
    internal long NextShowOrder() => ++_showCounter;

    /// <summary>
    /// Connects the document to the event loop that runs its tasks and rendering steps: popover and dialog <c>toggle</c> events are queued
    /// as tasks on it and "flush autofocus candidates" runs at the start of each rendering update. Without a loop those tasks run at once.
    /// </summary>
    /// <param name="loop">The loop; call once per document, on the event-loop thread.</param>
    public void AttachEventLoop(IEventLoop loop)
    {
        ArgumentNullException.ThrowIfNull(loop);
        if (_loop is not null)
        {
            throw new InvalidOperationException("The document already has an event loop.");
        }
        _loop = loop;
        loop.AddRenderingStep(new AutofocusStep(this));
    }

    /// <summary>Queues an element task on the DOM manipulation task source (HTML "queue an element task"); runs it at once without a loop.</summary>
    internal void QueueElementTask(Action steps)
    {
        if (_loop is null)
        {
            steps();
        }
        else
        {
            _loop.QueueTask(TaskSource.DomManipulation, steps);
        }
    }

    /// <summary>
    /// Sets <c>readyState</c> and fires <c>readystatechange</c> (HTML §7.4.1 "update the current document readiness"). The host or the
    /// parser driver calls it as loading progresses; nothing happens when the state does not change.
    /// </summary>
    /// <param name="state">The new state.</param>
    public void UpdateReadiness(DocumentReadyState state)
    {
        if (_readyState == state)
        {
            return;
        }
        _readyState = state;
        // Navigation Timing's domInteractive and domComplete are the moments the readiness changes.
        if (state == DocumentReadyState.Interactive)
        {
            DomInteractiveTime = Ctx.HighResNow;
        }
        else if (state == DocumentReadyState.Complete)
        {
            DomCompleteTime = Ctx.HighResNow;
        }
        // Paint Timing: a loaded document is painted, whether or not its script asked for a frame.
        if (state == DocumentReadyState.Complete && Body is { MNode.FirstChild.IsNull: false } && Ctx.Services.HasLayout)
        {
            Ctx.Services.RequestFrame();
        }

        Fire.Simple(this, "readystatechange");
    }

    /// <summary>A document that a parser is about to build starts in <c>loading</c> without an event (HTML §7.4.1: the document is created with that readiness).</summary>
    internal void BeginLoading() => _readyState = DocumentReadyState.Loading;

    /// <summary>Implements <c>readyState</c>: <c>complete</c> unless the host reports loading through <see cref="UpdateReadiness"/>.</summary>
    public virtual partial DocumentReadyState ReadyState => _readyState;

    /// <summary>
    /// Tells the document the page's visibility may have changed; fires <c>visibilitychange</c> (at the document, bubbling) when
    /// <see cref="VisibilityState"/> differs from the last observed value (HTML §6.? "update the visibility state"). The host calls it.
    /// </summary>
    public void NotifyVisibilityChanged()
    {
        var now = VisibilityState;
        if (_lastVisibility is { } last && last != now)
        {
            Fire.Simple(this, "visibilitychange", bubbles: true);
        }
        _lastVisibility = now;
    }

    /// <summary>Implements <c>visibilityState</c>: the page host's answer.</summary>
    public virtual partial DocumentVisibilityState VisibilityState => _unloaded ? DocumentVisibilityState.Hidden : Ctx.Seams.Page.Visibility;

    private bool _unloaded;

    internal void Hide()
    {
        DocumentVisibilityState before = VisibilityState;
        _unloaded = true;
        _lastVisibility = DocumentVisibilityState.Hidden;
        if (before != DocumentVisibilityState.Hidden)
        {
            Fire.Simple(this, "visibilitychange", bubbles: true);
        }
    }

    // A document that was left and is shown again (HTML "reactivate a document").
    internal void Unhide()
    {
        _unloaded = false;
        NotifyVisibilityChanged();
    }

    /// <summary>Implements <c>hidden</c>.</summary>
    public virtual partial bool Hidden => VisibilityState == DocumentVisibilityState.Hidden;

    /// <summary>Implements <c>referrer</c>: the page host's answer.</summary>
    public virtual partial string Referrer => ReferrerOverride ?? Ctx.Seams.Page.Referrer;

    // What a navigable's request sent; null for a document the host built.
    internal string? ReferrerOverride { get; set; }

    /// <summary>
    /// Implements <c>cookie</c> (HTML §3.1.5): the cookies of the document's URL that script may see, as <c>name=value</c> pairs, and the setter that stores one
    /// <c>Set-Cookie</c>-style string. <c>HttpOnly</c> cookies are hidden and cannot be set. A cookie-averse document (no browsing context, or a URL that is not
    /// <c>http</c> or <c>https</c>) reads as the empty string and ignores writes; a document with an opaque origin throws.
    /// </summary>
    /// <exception cref="DomException"><c>SecurityError</c> when the document's origin is opaque.</exception>
    public virtual partial string Cookie
    {
        get
        {
            if (!TryCookieUrl(out Uri? url))
            {
                return string.Empty;
            }

            global::RecursiveAI.OneWebRuntime.Cookies.CookieJar jar = Ctx.Seams.Cookies;
            return jar.GetCookieHeader(url!, ScriptCookieContext(url!, Ctx.Scripting), Ctx.Seams.Clock.UtcNow);
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (TryCookieUrl(out Uri? url))
            {
                Ctx.Seams.Cookies.SetFromHeader(value, url!, ScriptCookieContext(url!, Ctx.Scripting), Ctx.Seams.Clock.UtcNow);
            }
        }
    }

    // In a frame the site for cookies is the page's, so a third-party frame's script sees no SameSite cookies of its own site.
    private static global::RecursiveAI.OneWebRuntime.Cookies.CookieContext ScriptCookieContext(Uri url, Hosting.ScriptingContext? document) =>
        new() { TopLevelUrl = document?.CookieSiteUrl(url) ?? url, IsHttpApi = false };

    // HTML "cookie-averse Document" then the opaque origin check, in the order the getter and setter steps give.
    private bool TryCookieUrl(out Uri? url)
    {
        url = null;
        if (DefaultView is null || !Uri.TryCreate(_url, UriKind.Absolute, out Uri? parsed) || parsed.Scheme is not ("http" or "https"))
        {
            return false;
        }

        if (Ctx.Scripting?.Environment.Origin == "null")
        {
            throw new DomException("The document is sandboxed or has an opaque origin, so its cookies cannot be accessed.", "SecurityError");
        }

        url = parsed;
        return true;
    }

    /// <summary>Implements <c>lastModified</c>: the document has no header, so the current time is not available to it; the epoch string in the specification's format.</summary>
    public virtual partial string LastModified => "01/01/1970 00:00:00";

    /// <summary>Implements <c>designMode</c> (HTML §6.8.? "making entire documents editable"): <c>on</c> or <c>off</c>.</summary>
    protected virtual partial string DesignModeCore
    {
        get => _designMode;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Reflect.AsciiEqualsIgnoreCase(value, "on"))
            {
                _designMode = "on";
            }
            else if (Reflect.AsciiEqualsIgnoreCase(value, "off"))
            {
                _designMode = "off";
            }
        }
    }

    /// <summary>Implements <c>dir</c>: the <c>dir</c> attribute of the root element, limited to <c>ltr</c> and <c>rtl</c>.</summary>
    protected virtual partial string DirCore
    {
        get
        {
            var root = DocumentElement as HTMLElement;
            var v = root?.GetAttribute("dir");
            return v is not null && Reflect.AsciiEqualsIgnoreCase(v, "ltr") ? "ltr" : v is not null && Reflect.AsciiEqualsIgnoreCase(v, "rtl") ? "rtl" : string.Empty;
        }
        set
        {
            if (DocumentElement is { } root && root.LocalName == "html")
            {
                root.SetAttribute("dir", value);
            }
        }
    }

    private static bool IsHtml(MutableNode n, string local) => n.Namespace == ElementNamespace.Html && n.LocalName == local;

    private HTMLCollection? _images, _links, _forms, _scripts, _embeds, _anchors, _applets;

    private HTMLAllCollection? _all;

    /// <summary>Implements <c>all</c>. Script sees an object that is falsy and whose <c>typeof</c> is <c>"undefined"</c>.</summary>
    public virtual partial HTMLAllCollection All => _all ??= new HTMLAllCollection(this);

    /// <summary>Implements <c>images</c>.</summary>
    public virtual partial HTMLCollection Images => _images ??= LiveHtmlCollection.ForFilter(this, static n => IsHtml(n, "img"));

    /// <summary>Implements <c>embeds</c>.</summary>
    public virtual partial HTMLCollection Embeds => _embeds ??= LiveHtmlCollection.ForFilter(this, static n => IsHtml(n, "embed"));

    /// <summary>Implements <c>plugins</c>: the same collection as <see cref="Embeds"/>.</summary>
    public virtual partial HTMLCollection Plugins => Embeds;

    /// <summary>Implements <c>links</c>: <c>a</c> and <c>area</c> elements with an <c>href</c>.</summary>
    public virtual partial HTMLCollection Links => _links ??= LiveHtmlCollection.ForFilter(this, static n => (IsHtml(n, "a") || IsHtml(n, "area")) && n.HasAttribute("href"), "href");

    /// <summary>Implements <c>forms</c>.</summary>
    public virtual partial HTMLCollection Forms => _forms ??= LiveHtmlCollection.ForFilter(this, static n => IsHtml(n, "form"));

    /// <summary>Implements <c>scripts</c>.</summary>
    public virtual partial HTMLCollection Scripts => _scripts ??= LiveHtmlCollection.ForFilter(this, static n => IsHtml(n, "script"));

    /// <summary>Implements <c>anchors</c>: <c>a</c> elements with a <c>name</c>.</summary>
    public virtual partial HTMLCollection Anchors => _anchors ??= LiveHtmlCollection.ForFilter(this, static n => IsHtml(n, "a") && n.HasAttribute("name"), "name");

    /// <summary>Implements <c>applets</c>: always empty.</summary>
    public virtual partial HTMLCollection Applets => _applets ??= LiveHtmlCollection.ForFilter(this, static _ => false);

    // ---- focus (HTML §6.6) ----

    /// <summary>Implements <c>activeElement</c> (HTML §6.6.6): the focused element retargeted against the document, else the body, else the root element.</summary>
    public virtual partial Element? ActiveElement
    {
        get
        {
            var focused = OneFocus.ActiveElement(MNode);
            if (!focused.IsNull)
            {
                return (Element?)Ctx.Wrap(focused);
            }
            // Focus inside a frame's document makes the frame element the focused area of this one (HTML §6.6.3).
            if (Ctx.CreatedLayout is Host.IEmbeddingLayout layout && layout.FocusedFrame is { IsNull: false } frame)
            {
                return (Element?)Ctx.Wrap(frame);
            }
            return Body ?? DocumentElement;
        }
    }

    /// <summary>Implements <c>hasFocus()</c>: whether the page host says the document has system focus.</summary>
    public virtual partial bool HasFocus() => Ctx.Seams.Page.HasSystemFocus;

    internal bool IsFocusableForHost(MutableNode element)
    {
        var page = Ctx.Seams.Page;
        return ReferenceEquals(page, RecursiveAI.OneWebRuntime.Host.DefaultPageHost.Instance) || page.IsBeingRendered((Element)Ctx.Wrap(element)!);
    }

    /// <summary>Whether a node is inert (HTML §6.6.3): under an element with <c>inert</c>, or outside the topmost open modal dialog.</summary>
    internal bool IsInertNode(MutableNode node)
    {
        PruneTopLayer();
        HTMLElement? modal = null;
        for (int i = TopLayer.Count - 1; i >= 0; i--)
        {
            if (TopLayer[i] is HTMLDialogElement { IsModal: true } d)
            {
                modal = d;
                break;
            }
        }
        bool insideModal = modal is null;
        int guard = 0;
        for (var n = node; !n.IsNull && guard++ < 100_000; n = FlatParent(n))
        {
            if (n.Kind == NodeKind.Element && n.HasAttribute("inert"))
            {
                return true;
            }
            if (modal is not null && n == modal.MNode)
            {
                insideModal = true;
            }
        }
        return !insideModal;
    }

    // The parent in the flat tree (DOM §4.2.2.1 / HTML §6.6.3): a node assigned to a slot is rendered inside that slot, not under its DOM parent.
    internal static MutableNode FlatParent(MutableNode n)
    {
        if (n.Kind is NodeKind.Element or NodeKind.Text && n.AssignedSlot is { IsNull: false } slot)
        {
            return slot;
        }
        var p = n.Parent;
        if (p.IsNull)
        {
            return default;
        }
        if (p.Kind == NodeKind.ShadowRoot)
        {
            return p.Host;
        }
        return p;
    }

    /// <summary>Removes top-layer entries that are no longer valid: disconnected, or a dialog that is not open.</summary>
    internal void PruneTopLayer()
    {
        for (int i = TopLayer.Count - 1; i >= 0; i--)
        {
            var e = TopLayer[i];
            // A fullscreen element leaves by the removing steps.
            bool valid = FullscreenElements.Contains(e) || (e.IsConnected && (e is not HTMLDialogElement d || d.IsModal));
            if (!valid)
            {
                TopLayer.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// HTML §6.6.? "flush autofocus candidates": when no element has been autofocused yet, focuses the first element with the <c>autofocus</c>
    /// attribute (tree order) that can take focus. Called at the start of each rendering update; callable by a host too.
    /// </summary>
    public void FlushAutofocusCandidates()
    {
        if (_autofocusProcessed)
        {
            return;
        }
        if (!OneFocus.FocusedElement(Ctx.Document).IsNull)
        {
            // HTML §6.6.? "flush autofocus candidates": something already has focus, so autofocus does not take it away, now or later.
            _autofocusProcessed = true;
            return;
        }
        long version = Ctx.Document.TreeVersion;
        if (version == _autofocusScanVersion)
        {
            return;
        }
        _autofocusScanVersion = version;
        for (var n = Ctx.Document.Root; !n.IsNull; n = DomHost.NextInTree(n, Ctx.Document.Root))
        {
            if (n.Kind != NodeKind.Element || !n.HasAttribute("autofocus") || n.Namespace != ElementNamespace.Html)
            {
                continue;
            }
            if (Ctx.Wrap(n) is HTMLElement el && el.FocusingSteps(preventScroll: false, focusVisible: null, autofocus: true))
            {
                _autofocusProcessed = true;
                return;
            }
        }
    }

    /// <summary>HTML "dialog focusing steps" and "popover focusing steps" end by emptying the autofocus candidates: autofocus is spent.</summary>
    internal void MarkAutofocusProcessed() => _autofocusProcessed = true;

    private sealed class AutofocusStep(Document document) : IRenderingStep
    {
        public RenderingStepKind Kind => RenderingStepKind.Resize;

        public void Run(double timestamp) => document.FlushAutofocusCandidates();
    }
}

public partial class ShadowRoot
{
    /// <summary>Implements <c>activeElement</c> (HTML §6.6.6): the focused element retargeted against this root, null when focus is elsewhere.</summary>
    public virtual partial Element? ActiveElement => (Element?)Ctx.Wrap(OneFocus.ActiveElement(MNode));
}
