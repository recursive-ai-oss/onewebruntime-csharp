using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Navigation;

namespace RecursiveAI.OneWebRuntime.Html
{
    /// <summary>The Fullscreen API standard's algorithms over the documents of one window. Everything here runs on the event loop.</summary>
    internal static class Fullscreen
    {
        // The element is put in the top layer with the renderer's popover state, or its modal state when it has a popover attribute.
        // Its modal state is not used otherwise: an element removed while it has it leaves the renderer blocking the whole page.
        private const string Shown = ":is(:popover-open:not([popover]), [popover]:modal:not(dialog))";

        // The rendering rules of the standard (§5), on those states because selectors have no :fullscreen. In a cascade layer, so that the
        // important declarations win over a page's and the others give way to it, as a user agent sheet's do.
        internal static readonly ConstructedStyleSheet Sheet = ConstructedStyleSheet.Create(
            "@layer -owr-fullscreen { " + Shown + " { position: fixed !important; inset: 0 !important; margin: 0 !important;"
            + " box-sizing: border-box !important; min-width: 0 !important; max-width: none !important; min-height: 0 !important;"
            + " max-height: none !important; width: 100% !important; height: 100% !important; transform: none !important; object-fit: contain; }"
            + " iframe" + Shown + " { border: none !important; padding: 0 !important; }"
            + " [popover]:modal:not(dialog) { display: block; }"
            + " " + Shown + "::backdrop { background: black; } }");

        // While an element is shown, the document behind it has no scrollbars; the page's own style attribute is left alone. Not for the root
        // element, which is the page itself.
        internal static readonly ConstructedStyleSheet NoScrollbars = ConstructedStyleSheet.Create(
            "@layer -owr-fullscreen { :root { overflow: hidden !important; } }");

        // The sheets the engine adopts are not among those the page adopted.
        internal static bool IsEngineSheet(ConstructedStyleSheet sheet) => ReferenceEquals(sheet, Sheet) || ReferenceEquals(sheet, NoScrollbars);

        // Settled when the engine settles it, not a task later: a document that has gone meanwhile would never be told.
        internal static TaskCompletionSource Promise() => new(ImmediatePromiseState.Instance);

        internal static Task Rejected(string message)
        {
            TaskCompletionSource failed = Promise();
            failed.SetException(WebErrors.TypeError(message));
            return failed.Task;
        }

        internal static bool Supported(ScriptingContext context) => context.Host.Fullscreen is not null && context.Navigable is not null;

        // HTML "fully active": the document its navigable shows, and every one around it shows its frame.
        internal static bool IsFullyActive(Dom.Document document)
        {
            if (document.Ctx.Scripting is not { Navigable: { IsDetached: false } navigable } context || !ReferenceEquals(navigable.ActiveContext, context)
                || !ReferenceEquals(context.DocumentObject, document))
            {
                return false;
            }

            return navigable.Parent is null || !navigable.Parent.IsDetached;
        }

        // The element that holds the document's frame, while the document is the one the frame shows.
        private static Dom.Element? ContainerOf(Dom.Document document) =>
            document.Ctx.Scripting is { Navigable: { IsDetached: false } navigable } context && ReferenceEquals(navigable.ActiveContext, context)
                ? navigable.ContainerElement
                : null;

        private static IEnumerable<Dom.Document> DocumentsOf(Navigable navigable)
        {
            if (navigable.ActiveContext?.DocumentObject is { } document)
            {
                yield return document;
            }

            foreach (Navigable child in navigable.Children)
            {
                foreach (Dom.Document nested in DocumentsOf(child))
                {
                    yield return nested;
                }
            }
        }

        // HTML "consume user activation": in every document of the window.
        internal static void ConsumeActivation(Navigable top)
        {
            foreach (Dom.Document document in DocumentsOf(top))
            {
                document.Ctx.Activation.TryConsume();
            }
        }

        private static bool ReadyCheck(Dom.Element element, Dom.Document document) =>
            element.IsConnected && ReferenceEquals(element.NodeDocument, document) && document.Ctx.Scripting is { FullscreenAllowed: true }
            && element is not HTMLElement { IsPopoverShowing: true };

        private static bool IsNamespaceAllowed(Dom.Element element) =>
            element.NamespaceURI == "http://www.w3.org/1999/xhtml"
            || (element.NamespaceURI == "http://www.w3.org/2000/svg" && element.LocalName == "svg")
            || (element.NamespaceURI == "http://www.w3.org/1998/Math/MathML" && element.LocalName == "math");

        // requestFullscreen(). A press of the built-in full-screen button is itself the person's act and needs no activation.
        internal static Task Request(Dom.Element element, FullscreenNavigationUI navigationUI, bool fromControl)
        {
            Dom.Document document = element.NodeDocument;
            if (!IsFullyActive(document))
            {
                return Rejected("The document is not fully active.");
            }

            ScriptingContext context = document.Ctx.Scripting!;
            Navigable window = context.Navigable!.Top;
            bool error = !(IsNamespaceAllowed(element) && element is not HTMLDialogElement && ReadyCheck(element, document) && Supported(context)
                && !window.FullscreenExitPending && (fromControl || document.Ctx.Activation.HasTransient));
            if (!error)
            {
                ConsumeActivation(window);
            }

            int exits = window.FullscreenExitsAsked;
            TaskCompletionSource done = Promise();
            // On the window's own queue: a frame removed meanwhile still has its promise rejected.
            QueueFor(document).QueueElementTask(() => Enter(element, document, navigationUI, error, exits, done));
            return done.Task;
        }

        // The built-in control's full-screen button: it enters, or leaves when its video is the one shown.
        internal static void ControlPressed(Dom.Element video)
        {
            if (ReferenceEquals(video.NodeDocument.TopFullscreenElement, video))
            {
                Exit(video.NodeDocument);
                return;
            }

            // A refusal is told by fullscreenerror.
            _ = Request(video, FullscreenNavigationUI.Auto, fromControl: true).ContinueWith(
                static t => _ = t.Exception, System.Threading.CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        internal static Dom.Document QueueFor(Dom.Document document) =>
            document.Ctx.Scripting?.Navigable?.Top.ActiveContext.DocumentObject ?? document;

        private static void Enter(Dom.Element element, Dom.Document pending, FullscreenNavigationUI navigationUI, bool error, int exits, TaskCompletionSource done)
        {
            if (!IsFullyActive(pending))
            {
                done.TrySetException(WebErrors.TypeError("The document is not fully active."));
                return;
            }

            ScriptingContext context = pending.Ctx.Scripting!;
            Navigable window = context.Navigable!.Top;
            error = error || !ReadyCheck(element, pending) || window.FullscreenExitsAsked != exits;
            if (!error)
            {
                var request = new FullscreenRequest(window, element, context.OriginString, navigationUI);
                if (!context.Host.Fullscreen!.Enter(request))
                {
                    error = true;
                }
                else if (window.FullscreenExitsAsked != exits || !ReadyCheck(element, pending) || !IsFullyActive(pending))
                {
                    // Taken back, or the element gone, while the host was answering.
                    error = true;
                    if (!window.FullscreenShown && window.FullscreenExitsAsked == exits)
                    {
                        context.Host.Fullscreen.Exit(window);
                    }
                }
            }

            if (error)
            {
                pending.AppendFullscreenEvent("fullscreenerror", element);
                done.TrySetException(WebErrors.TypeError(
                    "Full screen was refused: it needs a click or a key press, a document that is allowed to use it, and a host that gives the screen."));
                return;
            }

            var chain = new List<Dom.Element> { element };
            while (ContainerOf(chain[^1].NodeDocument) is { } container)
            {
                chain.Add(container);
            }

            window.FullscreenShown = true;
            // Outermost first: documents hear of it in that order.
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                Dom.Element next = chain[i];
                Dom.Document document = next.NodeDocument;
                if (ReferenceEquals(document.TopFullscreenElement, next))
                {
                    continue;
                }

                if (i == 0 && next is HTMLIFrameElement)
                {
                    document.IframeFullscreen.Add(next);
                }

                document.FullscreenElementAdd(next);
                document.AppendFullscreenEvent("fullscreenchange", next);
            }

            done.TrySetResult();
        }

        private static List<Dom.Document> DocumentsToUnfullscreen(Dom.Document document)
        {
            var documents = new List<Dom.Document> { document };
            while (true)
            {
                Dom.Document last = documents[^1];
                if (last.FullscreenElements.Count != 1 || ContainerOf(last) is not { } container || container.NodeDocument.IframeFullscreen.Contains(container)
                    || !container.NodeDocument.FullscreenElements.Contains(container))
                {
                    return documents;
                }

                documents.Add(container.NodeDocument);
            }
        }

        // "Exit fullscreen", for a document that has a fullscreen element: the steps that run at once.
        internal static (Dom.Document Document, bool Resize) BeginExit(Dom.Document document)
        {
            List<Dom.Document> documents = DocumentsToUnfullscreen(document);
            Navigable? window = document.Ctx.Scripting?.Navigable?.Top;
            bool resize = false;
            if (window?.ActiveContext.DocumentObject is { } top && documents.Contains(top) && top.FullscreenElements.Count == 1)
            {
                document = top;
                resize = true;
            }

            if (document.TopFullscreenElement is { IsConnected: false } gone)
            {
                document.AppendFullscreenEvent("fullscreenchange", gone);
                document.Unfullscreen(gone);
            }

            return (document, resize);
        }

        internal static void Exit(Dom.Document document)
        {
            (Dom.Document from, bool resize) = BeginExit(document);
            FinishExit(from, resize);
        }

        // The steps that run after: whatever is still shown of the documents that leave.
        internal static void FinishExit(Dom.Document document, bool resize)
        {
            Navigable? window = document.Ctx.Scripting?.Navigable?.Top;
            if (document.TopFullscreenElement is not null)
            {
                List<Dom.Document> exiting = DocumentsToUnfullscreen(document);
                var nested = new List<Dom.Document>();
                if (document.Ctx.Scripting?.Navigable is { } navigable)
                {
                    foreach (Navigable child in navigable.Children)
                    {
                        nested.AddRange(DocumentsOf(child));
                    }
                }

                foreach (Dom.Document exit in exiting)
                {
                    Dom.Element element = exit.TopFullscreenElement!;
                    exit.AppendFullscreenEvent("fullscreenchange", element);
                    if (resize)
                    {
                        exit.UnfullscreenAll();
                    }
                    else
                    {
                        exit.Unfullscreen(element);
                    }
                }

                foreach (Dom.Document inner in nested)
                {
                    if (inner.TopFullscreenElement is { } element)
                    {
                        inner.AppendFullscreenEvent("fullscreenchange", element);
                        inner.UnfullscreenAll();
                    }
                }
            }

            if (window is not null)
            {
                TellHost(window);
            }
        }

        // The host is told once the window's document shows nothing full screen any more.
        private static void TellHost(Navigable window)
        {
            if (window.FullscreenShown && window.ActiveContext.DocumentObject?.TopFullscreenElement is null)
            {
                window.FullscreenShown = false;
                window.ActiveContext.Host.Fullscreen?.Exit(window);
            }
        }

        // The host took the screen back: every document of the window leaves, and what the person did before asks for nothing more.
        internal static void TakenByHost(Navigable window)
        {
            int asked = window.FullscreenExitsAsked;
            foreach (Dom.Document document in new List<Dom.Document>(DocumentsOf(window)))
            {
                if (document.TopFullscreenElement is { } element)
                {
                    document.AppendFullscreenEvent("fullscreenchange", element);
                    document.UnfullscreenAll();
                }
            }

            ConsumeActivation(window);
            window.FullscreenShown = false;
            window.FullscreenExitsCarriedOut(asked);
        }

        // The unloading document cleanup steps: "fully exit fullscreen". Called while the document is still the one its navigable shows.
        internal static void Unloading(ScriptingContext context)
        {
            if (context.DocumentObject is { TopFullscreenElement: { } element } document)
            {
                foreach (Dom.Element other in document.FullscreenElements.ToArray())
                {
                    if (!ReferenceEquals(other, element))
                    {
                        document.Unfullscreen(other);
                    }
                }

                Exit(document);
            }

            if (context.Navigable is { Parent: null } window)
            {
                // The next document has no activation: an exit still on its way to this one is done.
                window.FullscreenExitsCarriedOut(window.FullscreenExitsAsked);
                if (window.FullscreenShown)
                {
                    window.FullscreenShown = false;
                    context.Host.Fullscreen?.Exit(window);
                }
            }
        }

        // The removing steps, for a document with fullscreen elements.
        internal static void Removed(Dom.Document document, MutableNode removed)
        {
            foreach (Dom.Element element in document.FullscreenElements.ToArray())
            {
                if (!document.FullscreenElements.Contains(element) || !element.IsShadowIncludingInclusiveDescendantOf(removed))
                {
                    continue;
                }

                if (ReferenceEquals(document.TopFullscreenElement, element))
                {
                    // Told although an element that only moved is connected again by now.
                    if (element.IsConnected)
                    {
                        document.AppendFullscreenEvent("fullscreenchange", element);
                    }

                    (Dom.Document from, bool resize) = BeginExit(document);
                    document.Unfullscreen(element);
                    QueueFor(from).QueueElementTask(() => FinishExit(from, resize));
                }

                document.Unfullscreen(element);
            }

            if (document.Ctx.Scripting?.Navigable is { } navigable)
            {
                TellHost(navigable.Top);
            }
        }
    }
}

namespace RecursiveAI.OneWebRuntime.Dom
{
    public partial class Element
    {
        /// <summary>
        /// Implements <c>requestFullscreen()</c>. It needs transient user activation, a document that may use the <c>fullscreen</c> feature and
        /// a host that gives the screen (<see cref="Host.IFullscreenHost"/>).
        /// </summary>
        public virtual partial Task RequestFullscreen(FullscreenOptions? options) =>
            Html.Fullscreen.Request(this, options?.NavigationUI ?? FullscreenNavigationUI.Auto, fromControl: false);

        internal bool IsShadowIncludingInclusiveDescendantOf(MutableNode ancestor)
        {
            for (MutableNode n = MNode; !n.IsNull;)
            {
                if (n == ancestor)
                {
                    return true;
                }

                n = n.Kind == NodeKind.ShadowRoot ? n.Host : n.Parent;
            }

            return false;
        }
    }

    public partial class Document
    {
        // The elements whose fullscreen flag is set, in the order they entered the top layer.
        internal List<Element> FullscreenElements { get; } = [];

        // The iframe elements whose iframe fullscreen flag is set.
        internal HashSet<Element> IframeFullscreen { get; } = [];

        private readonly List<(string Type, Element Element)> _fullscreenEvents = [];
        private bool _fullscreenStep;

        internal Element? TopFullscreenElement => FullscreenElements.Count == 0 ? null : FullscreenElements[^1];

        /// <summary>Implements <c>fullscreenEnabled</c>.</summary>
        public virtual partial bool FullscreenEnabled =>
            Ctx.Scripting is { FullscreenAllowed: true } context && Html.Fullscreen.Supported(context) && Html.Fullscreen.IsFullyActive(this);

        /// <summary>Implements <c>fullscreen</c>.</summary>
        public virtual partial bool Fullscreen => TopFullscreenElement is not null;

        /// <summary>Implements <c>fullscreenElement</c>.</summary>
        public virtual partial Element? FullscreenElement => RetargetFullscreen(MNode);

        /// <summary>Implements <c>exitFullscreen()</c>.</summary>
        public virtual partial Task ExitFullscreen()
        {
            if (!Html.Fullscreen.IsFullyActive(this) || TopFullscreenElement is null)
            {
                return Html.Fullscreen.Rejected("Nothing of this document is shown full screen.");
            }

            TaskCompletionSource done = Html.Fullscreen.Promise();
            (Document from, bool resize) = Html.Fullscreen.BeginExit(this);
            Html.Fullscreen.QueueFor(this).QueueElementTask(() =>
            {
                Html.Fullscreen.FinishExit(from, resize);

                done.TrySetResult();
            });
            return done.Task;
        }

        // "Retarget" the fullscreen element against a tree's root: null when what it becomes is not in that tree.
        internal Element? RetargetFullscreen(MutableNode tree)
        {
            if (TopFullscreenElement is not { } element || !element.IsConnected)
            {
                return null;
            }

            Element? candidate = PointQueries.Retarget(Ctx, element.MNode, tree);
            if (candidate is null)
            {
                return null;
            }

            MutableNode shadow = candidate.MNode.ContainingShadowRoot;
            return (shadow.IsNull ? Doc.Root : shadow) == tree ? candidate : null;
        }

        // "Fullscreen an element".
        internal void FullscreenElementAdd(Element element)
        {
            var popover = element as HTMLElement;
            HTMLElement.HideAllPopoversUntil(this, popover?.TopmostPopoverAncestor(null), onlyHints: false, focusPrevious: false, fireEvents: true);
            bool again = FullscreenElements.Remove(element);
            FullscreenElements.Add(element);
            TopLayer.Remove(element);
            TopLayer.Add(element);
            MutableNode node = element.MNode;
            if (node != Doc.DocumentElement)
            {
                Adopt(RootOf(node), true);
                if (again)
                {
                    // The renderer puts an element on top when it first hears of it.
                    Doc.SetFormState(node, StateOf(element), false);
                    Ctx.TopLayerChanged();
                }

                Doc.SetFormState(node, StateOf(element), true);
            }

            UpdateScrollbars();

            Ctx.TopLayerChanged();
        }

        private static FormStateKind StateOf(Element element) => element.HasAttribute("popover") ? FormStateKind.Modal : FormStateKind.PopoverOpen;

        internal void Unfullscreen(Element element)
        {
            if (!FullscreenElements.Remove(element))
            {
                return;
            }

            IframeFullscreen.Remove(element);
            TopLayer.Remove(element);
            MutableNode node = element.MNode;
            if (node != Doc.DocumentElement)
            {
                Doc.SetFormState(node, FormStateKind.PopoverOpen, false);
                Doc.SetFormState(node, FormStateKind.Modal, false);
            }

            // Sheets go from the roots that have no fullscreen element left.
            var wanted = new HashSet<MutableNode>();
            foreach (Element other in FullscreenElements)
            {
                wanted.Add(RootOf(other.MNode));
            }

            foreach (MutableNode root in new List<MutableNode>(_fullscreenRoots))
            {
                if (!wanted.Contains(root))
                {
                    Adopt(root, false);
                }
            }

            UpdateScrollbars();

            Ctx.TopLayerChanged();
        }

        internal void UnfullscreenAll()
        {
            foreach (Element element in FullscreenElements.ToArray())
            {
                Unfullscreen(element);
            }
        }

        private readonly HashSet<MutableNode> _fullscreenRoots = [];

        private MutableNode RootOf(MutableNode node)
        {
            MutableNode shadow = node.ContainingShadowRoot;
            return shadow.IsNull ? Doc.Root : shadow;
        }

        private void UpdateScrollbars() =>
            SetEngineSheet(Doc.Root, Html.Fullscreen.NoScrollbars, TopFullscreenElement is { } shown && shown.MNode != Doc.DocumentElement);

        private void SetEngineSheet(MutableNode root, ConstructedStyleSheet sheet, bool on)
        {
            if (root.IsStale)
            {
                return;
            }

            var sheets = new List<ConstructedStyleSheet>(root.AdoptedStyleSheets);
            if (sheets.Remove(sheet) || on)
            {
                if (on)
                {
                    sheets.Add(sheet);
                }

                root.AdoptedStyleSheets = sheets;
                Ctx.Loop?.NoteWork();
            }
        }

        // Puts the rendering rules after the root's own sheets, or takes them away. The page's adoptedStyleSheets does not list them.
        private void Adopt(MutableNode root, bool adopt)
        {
            if (adopt)
            {
                _fullscreenRoots.Add(root);
            }
            else
            {
                _fullscreenRoots.Remove(root);
            }

            SetEngineSheet(root, Html.Fullscreen.Sheet, adopt);
        }

        internal void AppendFullscreenEvent(string type, Element element)
        {
            if (!_fullscreenEvents.Contains((type, element)))
            {
                _fullscreenEvents.Add((type, element));
            }

            if (Ctx.Loop is not { } loop)
            {
                RunFullscreenSteps();
                return;
            }

            if (!_fullscreenStep)
            {
                _fullscreenStep = true;
                loop.AddRenderingStep(new FullscreenStep(this));
            }

            Ctx.Services.RequestFrame();
        }

        private void RunFullscreenSteps()
        {
            (string Type, Element Element)[] events = [.. _fullscreenEvents];
            _fullscreenEvents.Clear();
            foreach ((string type, Element element) in events)
            {
                EventTarget target = element.IsConnected && ReferenceEquals(element.NodeDocument, this) ? element : this;
                var e = new Event(type, new EventInit { Bubbles = true, Composed = true }).Trust();
                if (Ctx.Loop is { } loop)
                {
                    target.DispatchEventReportingErrors(e, loop);
                }
                else
                {
                    target.DispatchEvent(e);
                }
            }
        }

        private sealed class FullscreenStep(Document document) : IRenderingStep
        {
            public RenderingStepKind Kind => RenderingStepKind.Fullscreen;

            public void Run(double timestamp)
            {
                if (document._fullscreenEvents.Count > 0)
                {
                    document.RunFullscreenSteps();
                }
            }
        }
    }

    public partial class ShadowRoot
    {
        /// <summary>Implements <c>fullscreenElement</c>.</summary>
        public virtual partial Element? FullscreenElement => Host is { IsConnected: true, NodeDocument: { } document } ? document.RetargetFullscreen(MNode) : null;
    }
}
