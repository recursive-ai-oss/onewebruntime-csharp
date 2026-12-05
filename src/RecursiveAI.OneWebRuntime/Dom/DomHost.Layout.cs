using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Observers;

namespace RecursiveAI.OneWebRuntime.Dom;

internal sealed partial class DomHost
{
    private LayoutServices? _services;

    /// <summary>Layout, scrolling and observers of this document, made on first use.</summary>
    internal LayoutServices Services => _services ??= new LayoutServices(this);

    /// <summary>The document's layout provider, or null when the host supplied none (the document then answers as one that is not rendered).</summary>
    internal ILayoutProvider? Layout => Services.Provider;

    /// <summary>The layout provider as the owner of focus and text editing, made when needed; null when the host has none or it does not edit.</summary>
    internal IInputLayout? InputLayout => Services.Provider as IInputLayout;

    /// <summary>As <see cref="InputLayout"/>, but only when the provider exists already: a change script makes to a value does not start layout for it.</summary>
    private global::RecursiveAI.OneWebRuntime.Animations.AnimationHost? _animations;
    private global::RecursiveAI.OneWebRuntime.Fonts.FontHost? _fonts;

    /// <summary>The number of rendering updates this document has run.</summary>
    internal int FramesRendered { get; set; }

    /// <summary>The Web Animations side of this document, made when script or C# first asks for an animation.</summary>
    internal global::RecursiveAI.OneWebRuntime.Animations.AnimationHost Animations => _animations ??= new(this);

    /// <summary>The animations side if it was made already; never makes it.</summary>
    internal global::RecursiveAI.OneWebRuntime.Animations.AnimationHost? AnimationsIfCreated => _animations;

    /// <summary>The CSS Font Loading side of this document (<c>document.fonts</c>), made on first use.</summary>
    internal global::RecursiveAI.OneWebRuntime.Fonts.FontHost Fonts => _fonts ??= new(this);

    /// <summary>The font set if it was made already; never makes it.</summary>
    internal global::RecursiveAI.OneWebRuntime.Fonts.FontHost? FontsIfCreated => _fonts;

    /// <summary>The realm of the document's window, set by the host that runs its script; null when the document has none. Lets platform code read script arguments (keyframes, font data).</summary>
    internal global::RecursiveAI.OneWebRuntime.Hosting.WebRealm? ScriptRealm { get; set; }

    /// <summary>As <see cref="InputLayout"/>, but only when the provider exists already: a change script makes to a value does not start layout for it.</summary>
    internal IInputLayout? CreatedInputLayout => _services?.CreatedProvider as IInputLayout;
}

/// <summary>
/// The layout side of one document: the layout provider, the scroll steps, the resize and intersection observers, and their places in
/// "update the rendering" (HTML §8.1.7.3). Nothing here runs until a script or C# caller asks for a layout answer, a scroll or an
/// observer; a document that never does pays nothing, and a host without a layout provider gets zeros.
/// </summary>
internal sealed partial class LayoutServices
{
    private readonly DomHost _host;
    private ILayoutProvider? _provider;
    private bool _providerMade;
    private bool _stepsAdded;
    private bool _frameRequested;
    private IScheduler? _scheduler;
    private long _lastVersion = long.MinValue;
    private double _lastWidth = -1;
    private double _lastHeight = -1;
    private readonly List<MutableNode> _pendingScroll = [];
    private readonly Dictionary<MutableNode, (double X, double Y)> _watched = [];
    private (double X, double Y)? _viewportOffset;
    internal readonly List<ResizeObserver> ResizeObservers = [];
    internal readonly List<IntersectionObserver> IntersectionObservers = [];
    private readonly List<IntersectionObserver> _notify = [];

    internal LayoutServices(DomHost host) => _host = host;

    internal DomHost Host => _host;

    internal MutableDocument Doc => _host.Document;

    /// <summary>The provider if it was made already; never makes it.</summary>
    internal ILayoutProvider? CreatedProvider => _provider;

    /// <summary>The provider, made by the host's factory on first use; null when the host has none.</summary>
    internal ILayoutProvider? Provider
    {
        get
        {
            if (!_providerMade)
            {
                _providerMade = true;
                if (_host.Seams.Layout is { } factory && !Doc.DocumentElement.IsNull)
                {
                    _provider = factory.Create(Doc, _host.DocumentUrl ?? new Uri("about:blank"));
                    _provider.Changed += OnProviderChanged;
                    _lastWidth = _provider.ViewportWidth;
                    _lastHeight = _provider.ViewportHeight;
                    EnsureSteps();
                    if (_provider is IInputLayout input)
                    {
                        // What script set on text controls before the renderer existed, and the listener that applies trusted input.
                        Html.TextControlSync.PushAll(_host, input);
                        _host.InputBridge = new Events.InputBridge(_host);
                    }
                }
                else if (_host.Seams.Layout is not null)
                {
                    // The tree has no document element yet: try again on the next ask rather than remembering "none".
                    _providerMade = false;
                }
            }
            return _provider;
        }
    }

    // ---- rendering steps ----

    private sealed class Step(RenderingStepKind kind, Action<double> run) : IRenderingStep
    {
        public RenderingStepKind Kind => kind;

        public void Run(double timestamp) => run(timestamp);
    }

    private sealed class CommitHook(LayoutServices owner) : ICommitParticipant
    {
        public void Commit() => owner.AfterCommit();
    }

    /// <summary>Puts this document's steps into the loop's update the rendering, once. A document with no loop has no rendering updates.</summary>
    internal void EnsureSteps()
    {
        if (_stepsAdded || _host.Loop is not { } loop)
        {
            return;
        }
        _stepsAdded = true;
        loop.AddRenderingStep(new Step(RenderingStepKind.Resize, _ => RunResizeSteps()));
        loop.AddRenderingStep(new Step(RenderingStepKind.Scroll, _ => RunScrollSteps()));
        // HTML 8.1.7.3 "update animations and send events": the model moves to the frame; the script side settles promises and sends events.
        loop.AddRenderingStep(new Step(RenderingStepKind.Animations, t =>
        {
            if (_host.AnimationsIfCreated is { } animations)
            {
                animations.RunStep(t);
            }
            else if (_provider is IAnimationLayout layout)
            {
                layout.Advance(t);
            }
        }));
        loop.AddRenderingStep(new Step(RenderingStepKind.Paint, _ =>
        {
            _host.FramesRendered++;
            _host.FontsIfCreated?.AfterFrame();
        }));
        loop.AddRenderingStep(new Step(RenderingStepKind.StyleAndLayout, _ => RunResizeObserverSteps()));
        loop.AddRenderingStep(new Step(RenderingStepKind.IntersectionObservers, RunIntersectionSteps));
        loop.AddCommitParticipant(new CommitHook(this));
        // The layout engine raises scroll events itself, at once, when a position changes. They are taken as the notice that a target
        // scrolled and swallowed: the event the page sees is the one fired in the scroll steps of the rendering update.
        Doc.EventWindow?.AddEventListener("scroll", OnEngineScroll, new ListenerOptions { Capture = true });
        Doc.EventWindow?.AddEventListener("scrollend", OnEngineScroll, new ListenerOptions { Capture = true });
    }

    /// <summary>Asks the host for a rendering opportunity, once until it comes.</summary>
    internal void RequestFrame()
    {
        if (_frameRequested || _host.Loop is not { } loop)
        {
            return;
        }
        EnsureSteps();
        _scheduler ??= _host.Seams.Scheduler ?? new SystemScheduler(_host.Seams.Clock);
        _frameRequested = true;
        _ = _scheduler.RequestFrame(timestamp =>
        {
            _frameRequested = false;
            loop.RenderingOpportunity(timestamp);
        });
    }

    private void OnProviderChanged() => RequestFrame();

    private bool _firing;

    private void OnEngineScroll(DomEvent e)
    {
        if (_firing)
        {
            return;
        }
        e.StopImmediatePropagation();
        if (e.Type == "scroll" && e.Target.Node is { IsNull: false } target)
        {
            QueueScroll(target);
        }
    }

    // After each task's commit: observers have something to look at when layout can answer differently than it did at the last update.
    private void AfterCommit()
    {
        if ((ResizeObservers.Count > 0 || IntersectionObservers.Count > 0) && _provider is { } p && p.Version != _lastVersion)
        {
            RequestFrame();
        }
    }

    // HTML §8.1.7.3 "run the resize steps": the resize event fires at the window when the viewport's size changed since the last update.
    private void RunResizeSteps()
    {
        if (Provider is not { } p)
        {
            return;
        }
        double w = p.ViewportWidth;
        double h = p.ViewportHeight;
        if (w == _lastWidth && h == _lastHeight)
        {
            return;
        }
        _lastWidth = w;
        _lastHeight = h;
        _host.Loop?.GlobalTarget?.DispatchEvent(new DomEvent("resize"));
    }

    // ---- scrolling ----

    private MutableNode ScrollEventTarget(MutableNode element) => element == Doc.DocumentElement ? Doc.Root : element;

    /// <summary>Scrolls an element to the offsets (null keeps the current one); queues the scroll event when the position changed.</summary>
    internal bool ScrollElement(MutableNode element, double? left, double? top)
    {
        if (Provider is not { } p)
        {
            return false;
        }
        Watch(element, p);
        double x = left ?? p.ScrollLeft(element);
        double y = top ?? p.ScrollTop(element);
        bool changed = p.ScrollTo(element, x, y);
        if (changed)
        {
            QueueScroll(ScrollEventTarget(element));
        }
        return changed;
    }

    /// <summary>Scrolls the viewport; see <see cref="ScrollElement"/>.</summary>
    internal bool ScrollViewport(double? left, double? top)
    {
        if (Provider is not { } p)
        {
            return false;
        }
        _viewportOffset ??= (p.ViewportScrollX, p.ViewportScrollY);
        bool changed = p.ScrollViewportTo(left ?? p.ViewportScrollX, top ?? p.ViewportScrollY);
        if (changed)
        {
            QueueScroll(Doc.Root);
        }
        return changed;
    }

    /// <summary>CSSOM View "scroll an element into view".</summary>
    internal bool ScrollIntoView(MutableNode element, ScrollAlignment block, ScrollAlignment inline)
    {
        if (Provider is not { } p)
        {
            return false;
        }
        _viewportOffset ??= (p.ViewportScrollX, p.ViewportScrollY);
        // Every scroll container above the element may move; remember the offsets they have now, so the steps notice what changed.
        for (MutableNode a = element.Parent; !a.IsNull; a = a.Parent)
        {
            if (a.Kind == NodeKind.Element)
            {
                Watch(a, p);
            }
        }
        bool changed = p.ScrollIntoView(element, block, inline);
        if (changed)
        {
            RequestFrame();
        }
        return changed;
    }

    private void Watch(MutableNode element, ILayoutProvider p)
    {
        if (element == Doc.DocumentElement)
        {
            _viewportOffset ??= (p.ViewportScrollX, p.ViewportScrollY);
        }
        else if (!_watched.ContainsKey(element))
        {
            _watched[element] = (p.ScrollLeft(element), p.ScrollTop(element));
        }
    }

    private void QueueScroll(MutableNode target)
    {
        if (!_pendingScroll.Contains(target))
        {
            _pendingScroll.Add(target);
        }
        RequestFrame();
    }

    // HTML §8.1.7.3 "run the scroll steps" with CSSOM View §13: scroll events for the targets whose position changed, then scrollend.
    // A scroll the host made without going through the web API (a wheel through the page) is noticed by comparing the offsets of the
    // viewport and of the elements script has scrolled or asked about.
    private void RunScrollSteps()
    {
        if (Provider is not { } p)
        {
            return;
        }
        if (_viewportOffset is { } v && (p.ViewportScrollX != v.X || p.ViewportScrollY != v.Y))
        {
            if (!_pendingScroll.Contains(Doc.Root))
            {
                _pendingScroll.Add(Doc.Root);
            }
        }
        _viewportOffset = (p.ViewportScrollX, p.ViewportScrollY);
        List<MutableNode>? gone = null;
        foreach (KeyValuePair<MutableNode, (double X, double Y)> w in _watched)
        {
            if (!w.Key.IsConnected)
            {
                (gone ??= []).Add(w.Key);
                continue;
            }
            (double x, double y) = (p.ScrollLeft(w.Key), p.ScrollTop(w.Key));
            if (x != w.Value.X || y != w.Value.Y)
            {
                if (!_pendingScroll.Contains(w.Key))
                {
                    _pendingScroll.Add(w.Key);
                }
            }
        }
        if (gone is not null)
        {
            foreach (MutableNode g in gone)
            {
                _watched.Remove(g);
            }
        }
        foreach (MutableNode t in _pendingScroll)
        {
            if (_watched.ContainsKey(t))
            {
                _watched[t] = (p.ScrollLeft(t), p.ScrollTop(t));
            }
        }
        if (_pendingScroll.Count == 0)
        {
            return;
        }
        MutableNode[] targets = _pendingScroll.ToArray();
        _pendingScroll.Clear();
        foreach (MutableNode t in targets)
        {
            Fire(t, "scroll", bubbles: t.Kind == NodeKind.Document);
        }
        foreach (MutableNode t in targets)
        {
            Fire(t, "scrollend", bubbles: t.Kind == NodeKind.Document);
        }
    }

    private void Fire(MutableNode target, string type, bool bubbles)
    {
        if (!target.IsConnected && target.Kind != NodeKind.Document)
        {
            return;
        }
        Node? node = _host.Wrap(target);
        _firing = true;
        try
        {
            node?.DispatchWithHooks(Event.CreatePlain(type, bubbles, false), _host.EventHooks);
        }
        finally
        {
            _firing = false;
        }
    }

    // ---- shared by the observers ----

    /// <summary>The number of ancestors of a node, crossing from a shadow root to its host (Resize Observer "calculate depth for node").</summary>
    internal static int Depth(MutableNode node)
    {
        int depth = 0;
        while (true)
        {
            MutableNode parent = node.Parent;
            if (!parent.IsNull)
            {
                depth++;
                node = parent;
            }
            else if (node.IsShadowRoot && !node.Host.IsNull)
            {
                depth++;
                node = node.Host;
            }
            else
            {
                return depth;
            }
        }
    }

    internal void ReportError(string message) => _host.Loop?.ReportException(new ErrorReport(message));

    internal void RecordVersion() => _lastVersion = _provider?.Version ?? long.MinValue;
}
