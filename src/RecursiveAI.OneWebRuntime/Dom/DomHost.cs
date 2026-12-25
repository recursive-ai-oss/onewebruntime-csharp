using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Dom;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using OneHtmlDomException = RecursiveAI.OneHtml.Mutation.DomException;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The DOM behaviour of one document: the mutable tree, the table that gives every node its one platform object, the hooks that keep
/// that table's strong and weak entries in step with the tree, and the sweep that returns unreachable detached trees to the tree.
/// </summary>
/// <remarks>
/// <para><b>Identity.</b> <see cref="Wrap(MutableNode)"/> returns the same <see cref="Node"/> for a node for as long as the object
/// is reachable. A connected node's object is held by the table; a detached node's object is held only by whoever references it.</para>
/// <para><b>Detached trees as a unit.</b> Objects of one detached tree reference each other (each its tree parent and the children
/// that have objects), so holding any one of them keeps every object of the tree, and with them their script-side expandos. The links
/// are made by the removing and insertion steps and removed when a node leaves the tree; they are cycles, so an unreferenced tree is
/// still collectable as a whole.</para>
/// <para><b>Release.</b> Nodes made by the parser or by <c>innerHTML</c> have no object. <see cref="Sweep"/> frees the slots of every
/// detached tree in which no object is alive any more (<c>MutableDocument.Release</c>), so a page that churns nodes does not grow the
/// tree. Call it from the event loop after a task or microtask checkpoint; it does nothing when no tree was detached since the last call.</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
internal sealed partial class DomHost : IDisposable
{
    private readonly NodeTable<Node> _table;
    private readonly IDisposable _hookRegistration;
    private readonly IDisposable _htmlHookRegistration;
    private readonly List<MutableNode> _candidates = [];
    private readonly HashSet<ulong> _candidateKeys = [];
    private readonly DomEventHooks _eventHooks;

    /// <summary>Creates the behaviour for <paramref name="document"/>, installing its mutation hooks and event hooks.</summary>
    /// <param name="document">The mutable document; the caller owns it and the behaviour must be the only user of its hooks slot for events.</param>
    /// <param name="host">The host seams (clock, scheduler, console); null uses the defaults and no scheduler, so <c>AbortSignal.timeout</c> throws.</param>
    public DomHost(MutableDocument document, WebHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        s_hosts.AddOrUpdate(document, this);
        Seams = host ?? new WebHost();
        _table = new NodeTable<Node>(document);
        _hookRegistration = document.AddMutationHooks(new TableHooks(this));
        _htmlHookRegistration = document.AddMutationHooks(new Html.HtmlHooks(this));
        document.AddMutationHooks(new Html.PolicyHooks(this));
        document.AddMutationHooks(new ScriptHooks(this), "script");
        document.AddMutationHooks(new TemplateHooks(this), "template");
        _eventHooks = new DomEventHooks(this);
        document.EventHooks = _eventHooks;
        Invokers = new Html.InvokerActivation(this);
        Hyperlinks = new Html.HyperlinkActivation(this);
        for (var n = document.Root; !n.IsNull; n = NextInTree(n, document.Root))
        {
            Invokers.Register(n);
            Hyperlinks.Register(n);
        }
    }

    /// <summary>
    /// Activates the event handler content attributes of every element already in the tree (HTML §8.1.8.1), for a document that was parsed
    /// before it had a script environment. Later attributes arrive through the mutation hooks.
    /// </summary>
    internal void ActivateHandlerAttributes()
    {
        // Before any listener of the page: the renderer reuses its event objects, and the bridge gives each dispatch its own platform object. It
        // cannot wait for the first layout query, since a host may drive the renderer's page itself.
        if (Seams.Layout is not null)
        {
            InputBridge ??= new Events.InputBridge(this);
        }

        for (var n = Document.Root; !n.IsNull; n = NextInTree(n, Document.Root))
        {
            ActivateHandlerAttributes(n);
        }
    }

    /// <summary>
    /// Activates the event handler content attributes of one element that arrived without attribute changes (a node of a parsed fragment, a
    /// clone): the handler its attribute describes, unless the element already has one. Does nothing for a document without a window.
    /// </summary>
    internal void ActivateHandlerAttributes(MutableNode n)
    {
        if (!MakesHandlers || _dormant?.Contains(n.Key) == true || n.Kind != NodeKind.Element || n.Namespace is not (ElementNamespace.Html or ElementNamespace.Svg))
        {
            return;
        }
        foreach (MutableAttr a in n.Attributes)
        {
            if (a.Namespace == AttributeNamespace.None && a.LocalName.Length > 2 && a.LocalName.StartsWith("on", StringComparison.Ordinal)
                && EventHandlerNames.IsContentAttribute(a.LocalName, n.LocalName) && Wrap(n) is Element element)
            {
                EventHandlerAdapter.ContentAttributeChanged(element, a.LocalName[2..], a.Value, keepExisting: true);
            }
        }
    }

    // Whether event handler content attributes become handlers here. Not in a document without a window, and not in a frame's document that
    // can no longer or may never run script: sandboxed, unloaded, or its frame removed.
    internal bool MakesHandlers =>
        DefaultView is not null && Scripting is not { ScriptingDisabled: true } && Scripting is not { IsDiscarded: true }
        && Scripting is not { Navigable.IsDetached: true };

    // Elements adopted from a frame's document that made no handlers. As observed in Chrome, moving them gives their attributes none either;
    // setting an attribute again does, and so does a copy (import, clone).
    private HashSet<ulong>? _dormant;

    internal void CarryDormantHandlers(DomHost from, MutableNode oldNode, MutableNode newNode)
    {
        if (from._dormant?.Remove(oldNode.Key) == true || (from.DefaultView is not null && !from.MakesHandlers))
        {
            (_dormant ??= []).Add(newNode.Key);
        }
    }

    /// <summary>The activation behaviour shared by every invoker button of the document.</summary>
    internal Html.InvokerActivation Invokers { get; }

    /// <summary>The activation behaviour shared by every <c>a</c> and <c>area</c> element of the document.</summary>
    internal Html.HyperlinkActivation Hyperlinks { get; }

    /// <summary>The window of the document, the <c>view</c> of the UI events the platform raises; null for a document without one.</summary>
    internal Html.Window? DefaultView { get; set; }

    /// <summary>The script environment of the document, for steps that queue tasks on its event loop; null for a document without one.</summary>
    internal Hosting.ScriptingContext? Scripting { get; set; }

    /// <summary>The current time as a <c>DOMHighResTimeStamp</c> relative to the document's time origin, for events the platform stamps itself.</summary>
    internal double HighResNow => Scripting?.Environment.HighResNow() ?? Seams.Clock.MonotonicMilliseconds;

    private Html.UserActivationState? _activation;
    private Html.DragDropController? _dragDrop;

    /// <summary>The window's user activation (HTML §6.4.3), set by activation triggering input and read by the APIs that need a user gesture.</summary>
    // HTML "activation notification": the user acted on this document.
    internal void ActivationNotification()
    {
        if (Scripting is { } scripting)
        {
            scripting.NotifyUserActivation();
        }
        else
        {
            Activation.Activate();
        }
    }

    internal Html.UserActivationState Activation => _activation ??= new Html.UserActivationState(() => Seams.Clock.MonotonicMilliseconds);

    /// <summary>The drag-and-drop processing model of the document (HTML §6.11), driven by trusted mouse events and by the host's file drops.</summary>
    internal Html.DragDropController DragDrop => _dragDrop ??= new Html.DragDropController(this);

    /// <summary>Listens for trusted input at the window once a renderer exists; null before.</summary>
    internal Events.InputBridge? InputBridge { get; set; }

    private Cssom.StyleHost? _styles;

    /// <summary>Called for a connected <c>link</c> whose <c>rel</c> has <c>modulepreload</c>; set by the script environment, which owns the module map.</summary>
    internal Action<MutableNode>? ModulePreload { get; set; }

    /// <summary>The document's address: the base of relative style sheet URLs. Null until the host that owns the document sets it.</summary>
    internal Uri? DocumentUrl { get; set; }

    /// <summary>The dialog that is taking focus for itself because it has nothing focusable inside (HTML §4.11.4 "dialog focusing steps"): focusable for that one call.</summary>
    internal MutableNode SelfFocusTarget { get; set; }

    /// <summary>The style sheet and cascade behaviour of the document, created on first use.</summary>
    internal Cssom.StyleHost Styles => _styles ??= new Cssom.StyleHost(this);

    internal Cssom.StyleHost? CreatedStyles => _styles;

    internal void StartPendingLinks() => _styles?.StartPendingLinks();

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MutableDocument, DomHost> s_hosts = new();

    /// <summary>The behaviour of a mutable document, or null when the document has none (a document nothing here made).</summary>
    internal static DomHost? For(MutableDocument document) => s_hosts.TryGetValue(document, out var host) ? host : null;

    [ThreadStatic]
    private static DomHost? s_current;

    /// <summary>The document context ambient on this thread, set by whoever runs script or a task for the document; null outside.</summary>
    internal static DomHost? Current => s_current;

    /// <summary>The ambient document, or the one of the environment a C# caller made current with <see cref="Hosting.ScriptingContext.MakeCurrent"/>.</summary>
    internal static DomHost? Ambient => s_current ?? Hosting.ScriptingContext.Current?.Dom;

    /// <summary>Makes this document the ambient context on the current thread until the result is disposed.</summary>
    internal IDisposable MakeCurrent()
    {
        var previous = s_current;
        s_current = this;
        // Already current (a member call made from script or a listener of this document): there is nothing to restore, so no scope object is made.
        if (ReferenceEquals(previous, this))
        {
            return NoScope.Instance;
        }
        // Script called from the host with no document current (a window's own input, a bare engine call) is the common way in: that scope has
        // nothing to restore but "none", so one object per document serves every call.
        return previous is null ? _restoreNone ??= new Restore(null) : new Restore(previous);
    }

    private IDisposable? _restoreNone;

    private sealed class NoScope : IDisposable
    {
        internal static readonly NoScope Instance = new();

        public void Dispose()
        {
        }
    }

    private sealed class Restore(DomHost? previous) : IDisposable
    {
        public void Dispose() => s_current = previous;
    }

    /// <summary>The mutable document.</summary>
    public MutableDocument Document { get; }

    /// <summary>The host seams.</summary>
    public WebHost Seams { get; }

    /// <summary>The event hooks passed to every dispatch: listener exceptions go to the host console.</summary>
    public EventHostHooks EventHooks => _eventHooks;

    /// <summary>Number of node objects currently reachable through the table (connected ones and live detached ones).</summary>
    public int LiveObjectCount
    {
        get
        {
            int count = 0;
            for (var n = Document.Root; !n.IsNull; n = NextInTree(n, Document.Root))
            {
                if (_table.TryGet(n, out _))
                {
                    count++;
                }
            }
            return count;
        }
    }

    /// <summary>The object of a node, created on first use; null for the null node.</summary>
    public Node? Wrap(MutableNode node)
    {
        if (node.IsNull)
        {
            return null;
        }
        if (_table.TryGet(node, out var existing))
        {
            return existing;
        }
        var created = Create(node);
        Register(created, node);
        return created;
    }

    /// <summary>Makes <paramref name="created"/> the one object of <paramref name="node"/>.</summary>
    private void Register(Node created, MutableNode node)
    {
        created.Attach(this, node);
        _table.Add(node, created);
        if (!node.IsConnected)
        {
            // A detached node's object must keep its tree's other objects alive and be kept by them (see the class remarks).
            var parent = node.Parent;
            if (!parent.IsNull)
            {
                Link(Wrap(parent)!, created);
            }
            else
            {
                Candidate(node);
            }
        }
    }

    /// <summary>
    /// The latest committed snapshot, committing pending edits first. Selector matching needs it today because the mutable layer has
    /// no matcher of its own; the commit is an early end of the current transaction, which the event loop would otherwise make later.
    /// </summary>
    public WorkingSnapshot Snapshot()
    {
        if (Document.HasPendingChanges)
        {
            Document.Commit();
        }
        return Document.Snapshot();
    }

    private static Node Create(MutableNode node) => node.Kind switch
    {
        NodeKind.Element => ElementFactory.Create(node),
        NodeKind.Text => node.IsCDataSection ? CDATASection.NewCDATASection() : Text.NewText(),
        NodeKind.Comment => Comment.NewComment(),
        NodeKind.ProcessingInstruction => ProcessingInstruction.NewProcessingInstruction(),
        NodeKind.DocumentType => DocumentType.NewDocumentType(),
        NodeKind.Document => node.Document!.IsXmlDocument ? XMLDocument.NewXMLDocument() : RecursiveAI.OneWebRuntime.Dom.Document.NewDocument(),
        NodeKind.ShadowRoot => ShadowRoot.NewShadowRoot(),
        _ => DocumentFragment.NewDocumentFragment(),
    };

    /// <summary>Runs the release sweep (see the class remarks). Returns the number of trees released.</summary>
    public int Sweep()
    {
        SweepAttrs();
        if (_candidates.Count == 0)
        {
            return 0;
        }
        // A range or iterator inside a detached tree keeps the tree: make sure the objects it names are alive before looking for dead trees.
        SweepLive(keep: true);
        int released = 0;
        var pending = _candidates.ToArray();
        _candidates.Clear();
        _candidateKeys.Clear();
        foreach (var root in pending)
        {
            if (root.IsStale || !root.Parent.IsNull || root.IsConnected || root == Document.Root)
            {
                continue;
            }
            if (AnyLiveObject(root))
            {
                Candidate(root);
                continue;
            }
            try
            {
                _table.Release(root);
                released++;
            }
            catch (OneHtmlDomException)
            {
                // A tree with an owner (template content) is released with its owner; nothing to do for it here.
            }
        }
        return released;
    }

    /// <summary>Stops the hooks. The document stays usable and its objects stay valid.</summary>
    public void Dispose()
    {
        Media?.Dispose();
        _styles?.Dispose();
        _hookRegistration.Dispose();
        _htmlHookRegistration.Dispose();
    }

    /// <summary>
    /// True for a document without a browsing context, and once <see cref="Release"/> ran. Script can still ask such a document for
    /// styles or boxes, and nothing made then may subscribe to a host-wide object, which would keep the document for as long as the host.
    /// </summary>
    internal bool IsUnshown { get; private set; }

    /// <summary>Drops what host-wide objects (the media environment, the layout host) hold of a document that was unloaded.</summary>
    internal void Release()
    {
        IsUnshown = true;
        Dispose();
        Images?.Release();
        _services?.StopFollowingPrint();
        (_services?.CreatedProvider as IDiscardableLayout)?.Discard();
    }

    // Whether the markup of this node may fetch. It may not in a document without a browsing context, and template contents belong to one
    // (HTML §4.12.3) although their nodes are kept with the page's. A node that has moved to another document since its load was queued
    // does not fetch here either.
    internal bool Loads(MutableNode node) => !IsUnshown && _copyingOutside == 0 && ReferenceEquals(node.Document, Document) && ReferenceEquals(Document.NodeDocumentOf(node), Document)
        && !IsOutsidePage(node);

    /// <summary>The document's object.</summary>
    // The maker of the document's requests (ResourceRequest.InitiatorOrigin), with or without a script environment.
    internal string? InitiatorOrigin =>
        Scripting is { } scripting ? scripting.Environment.InitiatorOrigin
        : DocumentUrl is { } url && WebContext.OriginOf(url) is var origin && origin != "null" ? origin : null;

    internal Document DocumentObject => (Document)Wrap(Document.Root)!;

    internal void Candidate(MutableNode detachedRoot)
    {
        if (_candidateKeys.Add(detachedRoot.Key))
        {
            _candidates.Add(detachedRoot);
        }
    }

    internal bool TryGetObject(MutableNode node, out Node? value) => _table.TryGet(node, out value);

    private static void Link(Node parent, Node child)
    {
        if (ReferenceEquals(child.KeptParent, parent))
        {
            return;
        }
        Unlink(child);
        child.KeptParent = parent;
        (parent.KeptChildren ??= []).Add(child);
    }

    private static void Unlink(Node child)
    {
        var parent = child.KeptParent;
        if (parent is null)
        {
            return;
        }
        parent.KeptChildren?.Remove(child);
        child.KeptParent = null;
    }

    private bool AnyLiveObject(MutableNode root)
    {
        // Walks the whole detached tree, including shadow trees of its elements, because an object anywhere in it keeps the tree.
        var stack = new Stack<MutableNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (_table.TryGet(n, out _))
            {
                return true;
            }
            for (var c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
            if (n.Kind == NodeKind.Element)
            {
                var shadow = n.ShadowRoot;
                if (!shadow.IsNull)
                {
                    stack.Push(shadow);
                }
                var content = n.TemplateContent;
                if (!content.IsNull)
                {
                    stack.Push(content);
                }
            }
        }
        return false;
    }

    internal static MutableNode NextInTree(MutableNode n, MutableNode scope)
    {
        if (!n.FirstChild.IsNull)
        {
            return n.FirstChild;
        }
        while (!n.IsNull && n != scope)
        {
            if (!n.NextSibling.IsNull)
            {
                return n.NextSibling;
            }
            n = n.Parent;
        }
        return default;
    }

    private sealed class TableHooks(DomHost owner) : MutationHooks
    {
        public override void InsertionSteps(MutableNode inserted)
        {
            // Insertion adopts (DOM §4.2.3): the tree is in its new parent's document now.
            if (owner._outside is { Count: > 0 } && owner._outside.ContainsKey(inserted.Key) && !owner.IsOutsidePage(inserted.Parent))
            {
                owner._outside.Remove(inserted.Key);
            }

            if (!owner._table.TryGet(inserted, out var obj) || obj is null)
            {
                return;
            }
            if (inserted.IsConnected)
            {
                owner._table.NodeConnected(inserted);
                // Connected objects are held by the table; the detached-tree links are no longer needed.
                Unlink(obj);
                return;
            }
            var parent = inserted.Parent;
            if (!parent.IsNull)
            {
                Link(owner.Wrap(parent)!, obj);
            }
        }

        public override void ChildrenChangedSteps(MutableNode parent)
        {
        }

        // DOM §4.5 "adopt": the mutable layer copies the subtree into this document, so the object of every node moves to the copy's
        // handle (one object per node, now in this document's table). Nodes arrive in shadow-including tree order, parents first.
        public override void NodeAdopted(MutableNode oldNode, MutableNode newNode)
        {
            if (oldNode.Document is not { } oldDocument || DomHost.For(oldDocument) is not { } oldHost || ReferenceEquals(oldHost, owner))
            {
                return;
            }
            owner.MoveObjectFrom(oldHost, oldNode, newNode);
        }

        public override void AttributeAdopted(MutableAttrNode oldNode, MutableAttrNode newNode, MutableDocument oldDocument)
        {
            if (DomHost.For(oldDocument) is { } oldHost && !ReferenceEquals(oldHost, owner) && oldHost.TakeAttrObject(oldNode) is { } attr)
            {
                attr.Rebind(owner, newNode);
                owner.PutAttrObject(newNode, attr);
            }
        }

        public override void RemovingSteps(MutableNode removed, MutableNode oldParent)
        {
            // A removed node stays in its document.
            if (!oldParent.IsNull && !oldParent.IsConnected && owner.IsOutsidePage(oldParent))
            {
                owner.MarkOutside(removed);
            }

            if (!owner._table.TryGet(removed, out var obj) || obj is null)
            {
                if (!oldParent.IsNull)
                {
                    owner.Candidate(removed);
                }
                return;
            }
            owner._table.NodeDisconnected(removed);
            if (!oldParent.IsNull)
            {
                Unlink(obj);
                owner.Candidate(removed);
            }
            else if (!removed.Parent.IsNull)
            {
                // A descendant with an object: make sure the chain up to the removed root has objects so the tree is held as a unit.
                Link(owner.Wrap(removed.Parent)!, obj);
            }
        }
    }

    private sealed class DomEventHooks(DomHost owner) : EventHostHooks
    {
        // HTML §6.6.2 focusable areas also need rendering and the top layer's say; §6.6.3 inert subtrees stop focus.
        public override bool IsFocusable(MutableNode element) => (Focus.IsFocusableByMarkup(element) || element == owner.SelfFocusTarget) && owner.DocumentObject.IsFocusableForHost(element);

        public override bool IsInert(MutableNode element) => owner.DocumentObject.IsInertNode(element);

        // HTML §4.10.21.3 "submit" is all the form's: it validates, fires submit and submits, so the mutable layer is told to do neither.
        public override bool BeforeSubmit(MutableNode form, MutableNode submitter)
        {
            (owner.Wrap(form) as Html.HTMLFormElement)?.SubmitFromButton(owner.Wrap(submitter) as Html.HTMLElement);
            return false;
        }

        // The reset event was not canceled: run every control's reset algorithm (HTML §4.10.21.? ).
        public override void ResetForm(MutableNode form) => (owner.Wrap(form) as Html.HTMLFormElement)?.ResetControls();

        public override void ReportException(Exception exception, DomEvent e, EventTargetRef currentTarget)
        {
            // A script the watchdog stopped is not an error script can see: the loop clears what the stopped run queued and reports it once.
            if (owner.Loop is { } loop && exception is RecursiveAI.OneEcma.JsLimitException)
            {
                loop.ReportException(ErrorReport.FromException(exception));
                return;
            }
            // HTML "report the exception": the host console is the sink; a script runtime adds the script location.
            owner.Seams.Console.Write(new ConsoleMessage(
                ConsoleLevel.Error,
                "Uncaught " + exception.GetType().Name + ": " + exception.Message + " (in a listener for '" + e.Type + "')",
                [exception],
                Stack: exception.StackTrace));
        }
    }
}
