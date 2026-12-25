using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Cssom;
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

    // The provider if something made it already; never makes it.
    internal ILayoutProvider? CreatedLayout => _services?.CreatedProvider;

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

    /// <summary>
    /// Gives a layout that already exists each change of the top layer as it is made. It puts an element on top when it first hears of it, and
    /// several changes heard of together do not keep the order they were made in.
    /// </summary>
    // Workaround: OneHtml TakeFormStateChanges hands out changes in no particular order; ask: the order they were made in.
    internal void TopLayerChanged() => _services?.CreatedProvider?.UpdateStyleAndLayout();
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
    private bool _followsPrint;
    private bool _stepsAdded;
    private bool _frameRequested;
    private bool _awaitsSheets;
    private IScheduler? _scheduler;
    private long _lastVersion = long.MinValue;
    private double _lastWidth = -1;
    private double _lastHeight = -1;
    internal readonly List<ResizeObserver> ResizeObservers = [];
    internal readonly List<IntersectionObserver> IntersectionObservers = [];
    private readonly List<IntersectionObserver> _notify = [];

    internal LayoutServices(DomHost host) => _host = host;

    // Whether a layout exists or can still be made, without making it.
    internal bool HasLayout => _provider is not null || (!_providerMade && _host.Seams.Layout is not null && !Doc.DocumentElement.IsNull);

    // Brings the media environment up to date with the viewport. A layout does that; the host may manage without making one.
    internal void SyncMedia()
    {
        if (_provider is null && HasLayout && !_host.Seams.Layout!.TrySyncMedia(Doc))
        {
            _ = Provider;
        }
    }

    // The provider for a rendering update. HTML holds rendering back while render-blocking style sheets load, and a layout made then
    // would hold the thread, the parser with it, until they arrive: there is none until they have.
    internal ILayoutProvider? RenderingProvider
    {
        get
        {
            if (!_providerMade && _host.Seams.Layout is not null)
            {
                _host.StartPendingLinks();
                if (_host.Styles.HasRenderBlockingStyleSheet)
                {
                    if (!_awaitsSheets)
                    {
                        _awaitsSheets = true;
                        _host.Styles.ScriptBlockingChanged += RequestFrame;
                    }
                    return null;
                }
            }
            return Provider;
        }
    }

    // The renderer takes the media type when it makes a page, so going to print or back makes another. The viewport's scroll position
    // is kept; what a user did to the old page's boxes (hover, inner scroll positions) is not.
    private void OnPrintChanged()
    {
        if (_provider is not IPrintLayout made || made.Printing == (_host.Seams.Media.Features.Type == RecursiveAI.OneHtml.Css.MediaType.Print))
        {
            return;
        }

        ILayoutProvider old = _provider;
        double x = old.ViewportScrollX, y = old.ViewportScrollY;
        double ratio = old.DevicePixelRatio, width = old.ViewportWidth, height = old.ViewportHeight;
        old.Changed -= OnProviderChanged;
        (old as IDiscardableLayout)?.Discard();
        _provider = null;
        _providerMade = false;
        if (Provider is { } next)
        {
            (next as IPrintLayout)?.Resized(width, height, ratio);
            next.ScrollViewportTo(x, y);
            _lastVersion = long.MinValue;
            OnProviderChanged();
        }
    }

    internal void StopFollowingPrint() => _host.Seams.Media.Changed -= OnPrintChanged;

    internal DomHost Host => _host;

    internal MutableDocument Doc => _host.Document;

    // A document that has ended has no layout: nothing is laid out for it again.
    private bool Stopped => _host.Scripting is { } scripting && scripting.LayoutStop.IsCancellationRequested;

    /// <summary>The provider if it was made already and the document has not ended; never makes it.</summary>
    internal ILayoutProvider? CreatedProvider => Stopped ? null : _provider;

    /// <summary>The provider if it was made, ended or not: to let go of it.</summary>
    internal ILayoutProvider? MadeProvider => _provider;

    /// <summary>The provider, made by the host's factory on first use; null when the host has none.</summary>
    internal ILayoutProvider? Provider
    {
        get
        {
            if (Stopped)
            {
                return null;
            }

            _host.StartPendingLinks();
            if (!_providerMade && !_host.IsUnshown)
            {
                _providerMade = true;
                if (_host.Seams.Layout is { } factory && !Doc.DocumentElement.IsNull)
                {
                    try
                    {
                        // The factory learns whose layout this is from ScriptingContext.Current.
                        using (_host.Scripting?.MakeCurrent())
                        {
                            _provider = factory.Create(Doc, LayoutBaseUrl());
                        }
                    }
                    catch (OperationCanceledException) when (Stopped)
                    {
                        return null;
                    }
                    catch
                    {
                        // A host whose layout is not ready (its page is not made yet) says so by throwing: ask again on the next query.
                        _providerMade = false;
                        throw;
                    }

                    if (_provider is ITimeOriginSink sink && _host.Scripting is { } scripting)
                    {
                        // The renderer has one clock for a window and its frames: milliseconds from the top-level document's time origin.
                        ScriptingContext clock = scripting.Navigable?.Top.ActiveContext ?? scripting;
                        sink.TimeOriginMonotonic = clock.Environment.TimeOriginMonotonic;
                    }

                    if (_provider is IStyleLayout styled && _host.CreatedStyles?.Registrations is { Count: > 0 } registered)
                    {
                        styled.SetRegisteredProperties(new System.Collections.Generic.List<RecursiveAI.OneHtml.Css.RegisteredProperty>(registered.Values));
                    }

                    (_provider as IEmbeddingLayout)?.Attach(_host);
                    _provider.Changed += OnProviderChanged;
                    _host.Media?.ShowFrames(all: true);
                    _lastWidth = _provider.ViewportWidth;
                    _lastHeight = _provider.ViewportHeight;
                    EnsureSteps();
                    if (_provider is IPrintLayout && !_followsPrint)
                    {
                        // After the provider's own subscription, so that it has seen the change first.
                        _followsPrint = true;
                        _host.Seams.Media.Changed += OnPrintChanged;
                    }

                    if (_provider is IInputLayout input)
                    {
                        // What script set on text controls before the renderer existed, and the listener that applies trusted input.
                        Html.TextControlSync.PushAll(_host, input);
                        _host.InputBridge ??= new Events.InputBridge(_host);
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

    // A frame showing about:blank or srcdoc resolves what it names against the base it took from its creator.
    private Uri LayoutBaseUrl()
    {
        Uri url = _host.DocumentUrl ?? new Uri("about:blank");
        return url.Scheme == "about" && _host.Scripting is { Navigable.Parent: not null } scripting
            && Uri.TryCreate(scripting.DocumentObject?.BaseUrl, UriKind.Absolute, out Uri? inherited)
            ? inherited
            : url;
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
            _host.Scripting?.Rendering.Rendered();
        }));
        loop.AddRenderingStep(new Step(RenderingStepKind.StyleAndLayout, _ => RunResizeObserverSteps()));
        loop.AddRenderingStep(new Step(RenderingStepKind.IntersectionObservers, RunIntersectionSteps));
        loop.AddCommitParticipant(new CommitHook(this));
    }

    /// <summary>Asks the host for a rendering opportunity, once until it comes.</summary>
    internal void RequestFrame()
    {
        if (_frameRequested || _host.Loop is not { } loop)
        {
            return;
        }
        EnsureSteps();
        _scheduler ??= _host.Scripting?.Environment.Scheduler ?? _host.Seams.Scheduler ?? new SystemScheduler(_host.Seams.Clock);
        _frameRequested = true;
        _ = _scheduler.RequestFrame(timestamp =>
        {
            _frameRequested = false;
            loop.RenderingOpportunity(timestamp);
        });
    }

    private void OnProviderChanged()
    {
        RequestFrame();
    }

    // After each task's commit: observers have something to look at when layout can answer differently than it did at the last update.
    private void AfterCommit()
    {
        // Observers look at the new layout, and frames follow their elements in it.
        if ((ResizeObservers.Count > 0 || IntersectionObservers.Count > 0 || _host.Scripting?.Navigable is { Children.Count: > 0 })
            && _provider is { } p && p.Version != _lastVersion)
        {
            RequestFrame();
        }
    }

    // HTML §8.1.7.3 "run the resize steps": the resize event fires at the window when the viewport's size changed since the last update.
    private void RunResizeSteps()
    {
        if (RenderingProvider is not { } p)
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

    // CSSOM View §13 and HTML "run the scroll steps": scrolling, by script or by the host, queues scroll events in the layout engine; they
    // are fired here, in the rendering update, in the order they were queued (a scroll then its scrollend), once per target.

    /// <summary>Scrolls an element to the offsets (null keeps the current one); the scroll event follows in the next rendering update.</summary>
    internal bool ScrollElement(MutableNode element, double? left, double? top, ScrollBehavior behavior = ScrollBehavior.Auto)
    {
        if (Provider is not { } p)
        {
            return false;
        }
        double x = left ?? p.ScrollLeft(element);
        double y = top ?? p.ScrollTop(element);
        bool changed = p.ScrollTo(element, x, y, behavior);
        if (changed)
        {
            RequestFrame();
        }
        return changed;
    }

    /// <summary>Scrolls the viewport; see <see cref="ScrollElement"/>.</summary>
    internal bool ScrollViewport(double? left, double? top, ScrollBehavior behavior = ScrollBehavior.Auto)
    {
        if (Provider is not { } p)
        {
            return false;
        }
        bool changed = p.ScrollViewportTo(left ?? p.ViewportScrollX, top ?? p.ViewportScrollY, behavior);
        if (changed)
        {
            RequestFrame();
        }
        return changed;
    }

    /// <summary>CSSOM View "scroll an element into view".</summary>
    internal bool ScrollIntoView(MutableNode element, ScrollAlignment block, ScrollAlignment inline, ScrollBehavior behavior = ScrollBehavior.Auto)
    {
        if (Provider is not { } p)
        {
            return false;
        }
        bool changed = p.ScrollIntoView(element, block, inline, behavior);
        if (changed)
        {
            RequestFrame();
        }
        return changed;
    }

    /// <summary>"Scroll an element into view" for only what is out of sight.</summary>
    internal void ScrollIntoViewIfNeeded(MutableNode element, ScrollAlignment alignment)
    {
        if (Provider?.ScrollIntoViewIfNeeded(element, alignment, ScrollBehavior.Auto) == true)
        {
            RequestFrame();
        }
    }

    // HTML §8.1.7.3 "run the scroll steps".
    private void RunScrollSteps()
    {
        if (RenderingProvider is { } p)
        {
            p.UpdateStyleAndLayout();
            p.DispatchPendingScrollEvents();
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
