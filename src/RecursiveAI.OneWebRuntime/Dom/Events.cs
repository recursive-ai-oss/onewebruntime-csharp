using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using H = RecursiveAI.OneHtml.Events;
using OneHtmlDomException = RecursiveAI.OneHtml.Mutation.DomException;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The behaviour of <c>EventTarget</c> (DOM §2.7). Listener lists live in the mutable layer: a node's listeners on its
/// <see cref="MutableNode"/>, any other target's on a <see cref="HostEventTarget"/>, so one dispatcher serves both and a C# handler
/// and a script listener share one list and one order.
/// </summary>
public partial class EventTarget
{
    private HostEventTarget? _hostTarget;

    /// <summary>The target as the mutable layer's dispatcher sees it, for targets that are not nodes (created on first use).</summary>
    internal HostEventTarget HostTarget
    {
        get
        {
            if (_hostTarget is null)
            {
                _hostTarget = CreateHostTarget();
                _hostTarget.HostData = this;
            }
            return _hostTarget;
        }
    }

    /// <summary>Uses <paramref name="target"/> as the dispatcher-side target: for a window, the one the document's event path ends at.</summary>
    internal void AdoptHostTarget(HostEventTarget target)
    {
        _hostTarget = target;
        target.HostData = this;
    }

    /// <summary>Makes the dispatcher-side target; a subclass whose "get the parent" is not a node's returns its own kind.</summary>
    internal virtual HostEventTarget CreateHostTarget() => new();

    /// <summary>Dispatches an event the platform itself fires, with the caller's host hooks (they see listener exceptions).</summary>
    internal bool DispatchWithHooks(Event e, EventHostHooks hooks) => DispatchCore(e.Inner, hooks);

    /// <summary>The document behaviour used to resolve node targets and to report listener exceptions; null for a free-standing target.</summary>
    internal virtual DomHost? Context => null;

    internal virtual ListenerToken AddCore(string type, EventCallback callback, ListenerOptions options, object key) =>
        HostTarget.AddEventListener(type, callback, options, key);

    internal virtual bool RemoveCore(string type, object key, bool capture) => HostTarget.RemoveEventListener(type, key, capture);

    internal virtual bool DispatchCore(DomEvent e, EventHostHooks? hooks) => HostTarget.DispatchEvent(e, hooks);

    internal virtual void SetHandlerCore(string type, EventCallback? handler) => HostTarget.SetEventHandler(type, handler);

    /// <summary>Called after script sets an event handler IDL attribute (<c>onmessage</c>) to a function; the steps some interfaces attach to that (HTML §9.5.2: <c>onmessage</c> starts a port).</summary>
    internal virtual void HandlerAttributeSet(string type)
    {
    }

    private partial void Construct() => _ = HostTarget;

    /// <summary>Implements <c>addEventListener(type, callback, options)</c>. A null callback adds nothing; the callback object is the listener's identity.</summary>
    public virtual partial void AddEventListener(string type, EventListener? callback, Union<AddEventListenerOptions, bool>? options)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (callback is null)
        {
            return;
        }
        var ctx = Context;
        ListenerOptions listener = ToOptions(options);
        if (listener.Capture)
        {
            ctx?.Media?.GuardBefore(this, type);
        }

        AddCore(type, de => callback.HandleEvent(Event.For(de, ctx)), listener, callback);
    }

    /// <summary>Implements <c>removeEventListener(type, callback, options)</c>.</summary>
    public virtual partial void RemoveEventListener(string type, EventListener? callback, Union<EventListenerOptions, bool>? options)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (callback is null)
        {
            return;
        }
        bool capture = options is { } o && (o.Is1 ? o.As1().Capture : o.As2());
        RemoveCore(type, callback, capture);
    }

    /// <summary>Implements <c>dispatchEvent(event)</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when the event is being dispatched or was never initialized.</exception>
    public virtual partial bool DispatchEvent(Event @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var ctx = Context;
        if (ctx is not null)
        {
            @event.BindHost(ctx);
        }
        try
        {
            return DispatchCore(@event.Inner, ctx?.EventHooks ?? Hosting.HtmlEventLoop.Running?.ReportingHooks);
        }
        catch (OneHtmlDomException ex)
        {
            throw DomException.Translate(ex);
        }
        finally
        {
            @event.HoldTargets();
        }
    }

    /// <summary>
    /// Sets an event handler IDL attribute such as <c>onclick</c> (HTML §8.1.8.1): the first non-null value registers a listener at
    /// the end of the list, later values replace the callback where it stands, null removes it.
    /// </summary>
    public void SetEventHandler(string type, EventListener? handler)
    {
        ArgumentNullException.ThrowIfNull(type);
        var ctx = Context;
        SetHandlerCore(type, handler is null ? null : de => handler.HandleEvent(Event.For(de, ctx)));
    }

    private static ListenerOptions ToOptions(Union<AddEventListenerOptions, bool>? options)
    {
        if (options is not { } u)
        {
            return default;
        }
        if (u.Is2)
        {
            return new ListenerOptions { Capture = u.As2() };
        }
        var o = u.As1();
        return new ListenerOptions { Capture = o.Capture, Once = o.Once, Passive = o.Passive, Signal = o.Signal?.Token ?? default };
    }
}

public partial class Node
{
    internal override DomHost? Context => Ctx;

    internal override ListenerToken AddCore(string type, EventCallback callback, ListenerOptions options, object key) =>
        MNode.AddEventListener(type, callback, options, key);

    internal override bool RemoveCore(string type, object key, bool capture) => MNode.RemoveEventListener(type, key, capture);

    internal override bool DispatchCore(DomEvent e, EventHostHooks? hooks) => MNode.DispatchEvent(e, hooks);

    internal override void SetHandlerCore(string type, EventCallback? handler) => MNode.SetEventHandler(type, handler);
}

/// <summary>The behaviour of <c>Event</c> (DOM §2.2): the wrapper of one <see cref="DomEvent"/> of the mutable layer.</summary>
/// <remarks>
/// Events made here carry the wrapper in <see cref="DomEvent.HostData"/>, and events the mutable layer makes (<c>slotchange</c>, UI
/// events) get one the first time a listener receives them, so a listener always sees the same object for the whole dispatch.
/// </remarks>
public partial class Event
{
    private DomHost? _host;

    internal DomEvent Inner
    {
        get => _inner;
        set
        {
            // DOM §2.2 "initialize" step: timeStamp is the current high resolution time at creation; an event the host already stamped keeps its value.
            if (value is { TimeStamp: 0 } && WebContext.Entered is { } environment)
            {
                value.TimeStamp = environment.HighResNow();
            }
            _inner = value;
        }
    }

    private DomEvent _inner = null!;

    // Fired by the platform's own steps at a media element, as opposed to the renderer's built-in controls.
    internal bool FromPlatform { get; set; }

    /// <summary>
    /// A copy of the payload of a trusted event the renderer raised, taken when the first listener sees it. The renderer reuses one event
    /// object per kind of input, so a listener that keeps an event and reads it later would see the next one; the fields that describe
    /// what happened are read from the copy instead. What belongs to the dispatch itself (target, phase, canceled flag, related target
    /// as retargeted for the running listener) is read from the live event.
    /// </summary>
    internal DomEvent? Snapshot { get; set; }

    /// <summary>Where the payload is read from: the copy when there is one, else the event.</summary>
    internal DomEvent Payload => Snapshot ?? Inner;

    internal static Event For(DomEvent e, DomHost? host)
    {
        if (e.HostData is not Event wrapper)
        {
            // An event the renderer or the mutable layer made: the typed UI Events payloads get their typed platform object.
            wrapper = e is Hosting.PromiseRejectionEvent rejection
                ? Html.PromiseRejectionEvent.From(rejection)
                : Events.UiEventFactory.Wrap(e) ?? Cssom.MotionEvents.Wrap(e, host) ?? new Event();
            wrapper.Inner = e;
            e.HostData = wrapper;
            // Made by the platform, so its view is the window: the first listener is about to see it.
            if (wrapper is Events.MouseEvent mouse)
            {
                mouse.TakeScrollOffset(host);
            }

            if (e.IsTrusted)
            {
                wrapper.Snapshot = Events.UiEventFactory.Snapshot(e);
            }
        }
        wrapper._host ??= host;
        wrapper.HoldTargets();
        return wrapper;
    }

    internal void BindHost(DomHost host) => _host ??= host;

    // The dispatcher names nodes by handle. A script may keep the event, so the event holds the nodes it names.
    private EventTarget? _heldTarget;
    private EventTarget? _heldRelated;

    internal void HoldTargets()
    {
        EventTargetRef target = Inner.Target;
        if (target.IsNode)
        {
            _heldTarget = Resolve(target, _host);
        }

        EventTargetRef related = Inner switch
        {
            H.MouseEvent mouse => mouse.RelatedTarget,
            H.FocusEvent focus => focus.RelatedTarget,
            _ => default,
        };
        if (related.IsNode)
        {
            _heldRelated = Resolve(related, _host);
        }
    }

    /// <summary>The document behaviour the event was dispatched through, null until it was.</summary>
    internal DomHost? Host => _host;

    /// <summary>The platform object of a target reference of the dispatcher: a node's object or the host object (window, signal, port).</summary>
    internal static EventTarget? Resolve(EventTargetRef r, DomHost? host)
    {
        if (r.IsHost)
        {
            return r.Host!.HostData as EventTarget;
        }
        // A node's object belongs to the node's own document, which need not be the one that dispatched.
        return r.IsNode && !r.Node.IsStale ? (DomHost.For(r.Node.Document!) ?? host)?.Wrap(r.Node) : null;
    }

    /// <summary>The dispatcher's reference to a platform object.</summary>
    internal static EventTargetRef RefOf(EventTarget? target) => target switch
    {
        null => default,
        Node n => new EventTargetRef(n.MNode),
        _ => new EventTargetRef(target.HostTarget),
    };

    /// <summary>An event with no type yet, as <c>document.createEvent</c> makes it: it must be initialized (<c>initEvent</c>) before it is dispatched.</summary>
    internal static Event NewUninitialized()
    {
        var e = new Event();
        e.Inner = new DomEvent();
        e.Inner.HostData = e;
        return e;
    }

    /// <summary>Makes an event the platform fires itself (not constructed by script or C# callers).</summary>
    internal static Event CreatePlain(string type, bool bubbles, bool cancelable)
    {
        var e = new Event();
        e.Inner = new DomEvent(type, bubbles, cancelable, false);
        e.Inner.HostData = e;
        return e;
    }

    private partial void Construct(string type, EventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
    }

    /// <summary>Implements <c>type</c>.</summary>
    public virtual partial string Type => Payload.Type;

    /// <summary>Implements <c>target</c>: null before dispatch and after it when the last listener saw a hidden shadow-tree target.</summary>
    public virtual partial EventTarget? Target => Resolve(Inner.Target);

    /// <summary>Implements <c>srcElement</c>.</summary>
    public virtual partial EventTarget? SrcElement => Resolve(Inner.Target);

    /// <summary>Implements <c>currentTarget</c>.</summary>
    public virtual partial EventTarget? CurrentTarget => Resolve(Inner.CurrentTarget);

    /// <summary>Implements <c>eventPhase</c>.</summary>
    public virtual partial ushort EventPhase => (ushort)Inner.EventPhase;

    /// <summary>Implements <c>cancelBubble</c>: reads the stop propagation flag; setting it to true stops propagation.</summary>
    public virtual partial bool CancelBubble
    {
        get => Inner.CancelBubble;
        set => Inner.CancelBubble = value;
    }

    /// <summary>Implements <c>bubbles</c>.</summary>
    public virtual partial bool Bubbles => Payload.Bubbles;

    /// <summary>Implements <c>cancelable</c>.</summary>
    public virtual partial bool Cancelable => Payload.Cancelable;

    /// <summary>Implements <c>returnValue</c>: the inverse of the canceled flag; setting it to false cancels.</summary>
    public virtual partial bool ReturnValue
    {
        get => Inner.ReturnValue;
        set => Inner.ReturnValue = value;
    }

    /// <summary>Implements <c>defaultPrevented</c>.</summary>
    public virtual partial bool DefaultPrevented => Inner.DefaultPrevented;

    /// <summary>Implements <c>composed</c>.</summary>
    public virtual partial bool Composed => Payload.Composed;

    /// <summary>Implements <c>isTrusted</c>: false for events made here.</summary>
    public virtual partial bool IsTrusted => Payload.IsTrusted;

    /// <summary>Implements <c>timeStamp</c>: the time the host stamped the event with, 0 for an event made without a host clock.</summary>
    public virtual partial double TimeStamp => Payload.TimeStamp;

    /// <summary>Implements <c>composedPath()</c>: the targets that are visible to the current listener (closed shadow trees stay hidden).</summary>
    public virtual partial IReadOnlyList<EventTarget> ComposedPath()
    {
        var path = Inner.ComposedPath();
        var list = new List<EventTarget>(path.Length);
        foreach (var r in path)
        {
            if (Resolve(r) is { } o)
            {
                list.Add(o);
            }
        }
        return list;
    }

    /// <summary>Implements <c>stopPropagation()</c>.</summary>
    public virtual partial void StopPropagation() => Inner.StopPropagation();

    /// <summary>Implements <c>stopImmediatePropagation()</c>.</summary>
    public virtual partial void StopImmediatePropagation() => Inner.StopImmediatePropagation();

    /// <summary>Implements <c>preventDefault()</c>.</summary>
    public virtual partial void PreventDefault() => Inner.PreventDefault();

    /// <summary>Implements <c>initEvent(type, bubbles, cancelable)</c>: does nothing while the event is dispatching.</summary>
    public virtual partial void InitEvent(string type, bool bubbles, bool cancelable)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner.InitEvent(type, bubbles, cancelable);
    }

    private EventTarget? Resolve(EventTargetRef r)
    {
        if (r.IsHost)
        {
            return r.Host!.HostData as EventTarget;
        }
        if (r.IsNode)
        {
            return r.Node.IsStale ? null : (DomHost.For(r.Node.Document!) ?? _host ?? throw new InvalidOperationException("The event has not been dispatched through a document yet.")).Wrap(r.Node);
        }
        return null;
    }
}

/// <summary>Marks events the user agent itself creates and dispatches (a message from a port, a socket or a stream).</summary>
internal static class TrustedEvents
{
    /// <summary>Sets <c>isTrusted</c> (DOM §2.2): only events the user agent dispatches carry it.</summary>
    internal static T Trust<T>(this T e) where T : Event
    {
        e.Inner.IsTrusted = true;
        return e;
    }
}

/// <summary>The behaviour of <c>CustomEvent</c> (DOM §2.3).</summary>
public partial class CustomEvent
{
    private object? _detail;

    internal static CustomEvent NewCustom()
    {
        var e = new CustomEvent();
        e.Inner = new DomEvent();
        e.Inner.HostData = e;
        return e;
    }

    private partial void Construct(string type, CustomEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _detail = eventInitDict?.Detail;
    }

    /// <summary>Implements <c>detail</c>: null unless given.</summary>
    public virtual partial object? Detail => _detail;

    /// <summary>Implements <c>initCustomEvent(...)</c>: does nothing while the event is dispatching.</summary>
    public virtual partial void InitCustomEvent(string type, bool bubbles, bool cancelable, object? detail)
    {
        if (Inner.IsDispatching)
        {
            return;
        }
        InitEvent(type, bubbles, cancelable);
        _detail = detail;
    }
}

/// <summary>
/// The behaviour of <c>AbortSignal</c> (DOM §3.2). It is an event target; <see cref="Token"/> is the same state as a
/// <see cref="CancellationToken"/>, canceled at the moment the signal aborts and before the <c>abort</c> event fires.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
public partial class AbortSignal : IDisposable
{
    private readonly List<Action> _algorithms = [];
    private List<WeakReference<AbortSignal>>? _dependents;
    private List<AbortSignal>? _sources;
    private CancellationTokenSource? _cts;
    private bool _aborted;
    private object? _reason;
    private DomHost? _context;
    private bool _dependent;

    internal override DomHost? Context => _context;

    internal static AbortSignal New(DomHost? context = null) => new() { _context = context };

    /// <summary>Implements <c>aborted</c>.</summary>
    public virtual partial bool Aborted => _aborted;

    /// <summary>Implements <c>reason</c>: undefined (null here) until aborted.</summary>
    public virtual partial object? Reason => _reason;

    /// <summary>The token that cancels when the signal aborts. Created on first use; canceled already for an aborted signal.</summary>
    public CancellationToken Token
    {
        get
        {
            if (_cts is null)
            {
                _cts = new CancellationTokenSource();
                if (_aborted)
                {
                    _cts.Cancel();
                }
            }
            return _cts.Token;
        }
    }

    /// <summary>Releases the cancellation source behind <see cref="Token"/>; tokens already handed out stay valid.</summary>
    public void Dispose()
    {
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Implements <c>throwIfAborted()</c>: throws the reason (<see cref="AbortReasonException"/> for a reason that is not an exception).</summary>
    public virtual partial void ThrowIfAborted()
    {
        if (_aborted)
        {
            throw _reason as Exception ?? new AbortReasonException(_reason);
        }
    }

    /// <summary>Adds an abort algorithm (DOM §3.2): runs when the signal aborts, before the event fires. Callers check <see cref="Aborted"/> first, as the spec does.</summary>
    internal void AddAlgorithm(Action algorithm) => _algorithms.Add(algorithm);

    /// <summary>Implements <c>AbortSignal.abort(reason)</c>: a signal that is already aborted, with the reason as given.</summary>
    public static partial AbortSignal Abort(object? reason) => AbortedWith(AbortReason(reason), DomHost.Current);

    // DOM §3.2: no reason given means an AbortError; script's null (NullKey) is a reason like any other.
    internal static object? AbortReason(object? reason) =>
        reason is Html.NullKey ? null : reason ?? new DomException("signal is aborted without reason", "AbortError");

    /// <summary>The already aborted signal with the default <c>AbortError</c> reason.</summary>
    internal static AbortSignal AbortedByDefault(DomHost? context = null) =>
        AbortedWith(new DomException("signal is aborted without reason", "AbortError"), context);

    private static AbortSignal AbortedWith(object? reason, DomHost? context) =>
        new() { _aborted = true, _reason = reason, _context = context };

    /// <summary>Implements <c>AbortSignal.timeout(milliseconds)</c> on the ambient host (see <see cref="DomHost.MakeCurrent"/>).</summary>
    /// <exception cref="InvalidOperationException">No ambient host, or the host has no scheduler.</exception>
    public static partial AbortSignal Timeout(ulong milliseconds)
    {
        var host = DomHost.Current ?? throw new InvalidOperationException("AbortSignal.timeout needs a document context.");
        return TimeoutOn(host.Seams, milliseconds, host);
    }

    /// <summary>
    /// Aborts with a <c>TimeoutError</c> after the host scheduler's delay, as a task of the host's synchronization context. The
    /// scheduler keeps the signal alive until then.
    /// </summary>
    /// <exception cref="InvalidOperationException">The host has no scheduler.</exception>
    internal static AbortSignal TimeoutOn(WebHost seams, ulong milliseconds, DomHost? context = null)
    {
        ArgumentNullException.ThrowIfNull(seams);
        var scheduler = (context?.Scripting?.Environment.Scheduler ?? seams.Scheduler) ?? throw new InvalidOperationException("The host has no scheduler; AbortSignal.timeout needs one.");
        var signal = New(context);
        scheduler.Schedule(TimeSpan.FromMilliseconds(milliseconds), () => signal.SignalAbort(new DomException("signal timed out", "TimeoutError")));
        return signal;
    }

    /// <summary>
    /// Implements <c>AbortSignal.any(signals)</c> (DOM §3.2): a signal that aborts when any of the given signals does, with that
    /// signal's reason. One that is already aborted aborts the result at once. Sources hold their dependents weakly.
    /// </summary>
    public static partial AbortSignal Any(IReadOnlyList<AbortSignal> signals)
    {
        ArgumentNullException.ThrowIfNull(signals);
        var result = New(DomHost.Current);
        MakeDependent(result, signals);
        return result;
    }

    private protected static void MakeDependent(AbortSignal result, IReadOnlyList<AbortSignal> signals)
    {
        result._dependent = true;
        foreach (var s in signals)
        {
            if (s._aborted)
            {
                result._aborted = true;
                result._reason = s._reason;
                return;
            }
        }
        result._sources = [];
        foreach (var s in signals)
        {
            if (!s._dependent)
            {
                result.AddSource(s);
            }
            else
            {
                // A source that was already aborted when it was combined has no sources of its own.
                foreach (var inner in s._sources ?? [])
                {
                    result.AddSource(inner);
                }
            }
        }
    }

    private protected void Attach(DomHost? context) => _context = context;

    private void AddSource(AbortSignal source)
    {
        if (_sources!.Contains(source))
        {
            return;
        }
        _sources.Add(source);
        (source._dependents ??= []).Add(new WeakReference<AbortSignal>(this));
    }

    /// <summary>"Signal abort" (DOM §3.2): the algorithms run, then <c>abort</c> fires at the signal and then at each dependent, in order.</summary>
    internal void SignalAbort(object? reason)
    {
        if (_aborted)
        {
            return;
        }
        _aborted = true;
        _reason = reason;
        List<AbortSignal>? dependents = null;
        if (_dependents is not null)
        {
            foreach (var w in _dependents)
            {
                if (w.TryGetTarget(out var d) && !d._aborted)
                {
                    d._aborted = true;
                    d._reason = reason;
                    (dependents ??= []).Add(d);
                }
            }
        }
        RunAbortSteps();
        if (dependents is not null)
        {
            foreach (var d in dependents)
            {
                d.RunAbortSteps();
            }
        }
    }

    private void RunAbortSteps()
    {
        foreach (var algorithm in _algorithms.ToArray())
        {
            algorithm();
        }
        _algorithms.Clear();
        _cts?.Cancel();
        DispatchEvent(new Event("abort"));
    }
}

/// <summary>Thrown by <see cref="AbortSignal.ThrowIfAborted"/> when the abort reason is not itself an exception.</summary>
public sealed class AbortReasonException : OperationCanceledException
{
    internal AbortReasonException(object? reason)
        : base("The operation was aborted.")
    {
        Reason = reason;
    }

    /// <summary>The abort reason.</summary>
    public object? Reason { get; }
}

/// <summary>The behaviour of <c>AbortController</c> (DOM §3.1).</summary>
public partial class AbortController
{
    private AbortSignal _signal = null!;

    private partial void Construct() => _signal = AbortSignal.New(DomHost.Current);

    /// <summary>Implements <c>signal</c>.</summary>
    public virtual partial AbortSignal Signal => _signal;

    private protected void UseSignal(AbortSignal signal) => _signal = signal;

    /// <summary>Implements <c>abort(reason)</c>; without a reason, or with null, the reason is an <c>AbortError</c>. (A script binding passes a JS undefined as null.)</summary>
    public virtual partial void Abort(object? reason) => _signal.SignalAbort(AbortSignal.AbortReason(reason));
}
