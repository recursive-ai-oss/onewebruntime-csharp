using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Host;
using OneHtmlDomException = RecursiveAI.OneHtml.Mutation.DomException;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>An event listener callback. The script binding wraps a function or a <c>handleEvent</c> object in one.</summary>
internal delegate void EventListenerCallback(EventObject e);

/// <summary>The options of <c>addEventListener</c> (DOM §2.7, the dictionary and the boolean form).</summary>
/// <param name="Capture">Listen in the capture phase.</param>
/// <param name="Once">Remove the listener before its first call.</param>
/// <param name="Passive">Null for the default; true makes <c>preventDefault</c> do nothing in the listener.</param>
/// <param name="Signal">Removes the listener when it aborts; a signal that is already aborted adds nothing.</param>
internal readonly record struct AddListenerOptions(bool Capture = false, bool Once = false, bool? Passive = null, AbortSignalObject? Signal = null);

/// <summary>
/// An <c>Event</c> (DOM §2.2): the wrapper of one <see cref="DomEvent"/>. Events made here carry the wrapper in
/// <see cref="DomEvent.HostData"/>, and events the mutable layer makes (<c>slotchange</c>, UI events) get one the first time a listener
/// receives them, so a listener always sees the same object for the whole dispatch.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal class EventObject : PlatformObject
{
    private DomHost? _host;

    /// <summary><c>new Event(type, eventInitDict)</c>. A script-made event is untrusted.</summary>
    /// <param name="type">The event type.</param>
    /// <param name="bubbles">The <c>bubbles</c> member of the init dictionary.</param>
    /// <param name="cancelable">The <c>cancelable</c> member.</param>
    /// <param name="composed">The <c>composed</c> member.</param>
    /// <param name="timeStamp">The relevant global's current high resolution time, in milliseconds.</param>
    public EventObject(string type, bool bubbles = false, bool cancelable = false, bool composed = false, double timeStamp = 0)
        : this(new DomEvent(type ?? throw new ArgumentNullException(nameof(type)), bubbles, cancelable, composed) { TimeStamp = timeStamp })
    {
    }

    internal EventObject(DomEvent inner)
    {
        Inner = inner;
        inner.HostData = this;
    }

    /// <summary>The mutable layer's event.</summary>
    internal DomEvent Inner { get; }

    internal static EventObject For(DomEvent e, DomHost? host)
    {
        var wrapper = e.HostData as EventObject ?? new EventObject(e);
        wrapper._host ??= host;
        return wrapper;
    }

    /// <summary><c>Event.NONE</c>, <c>CAPTURING_PHASE</c>, <c>AT_TARGET</c>, <c>BUBBLING_PHASE</c>.</summary>
    public const int None = 0, CapturingPhase = 1, AtTarget = 2, BubblingPhase = 3;

    /// <summary><c>Event.type</c>.</summary>
    public string Type => Inner.Type;

    /// <summary><c>Event.target</c>: null before dispatch and after it when the last listener saw a hidden shadow-tree target.</summary>
    public object? Target => Resolve(Inner.Target);

    /// <summary><c>Event.srcElement</c>.</summary>
    public object? SrcElement => Target;

    /// <summary><c>Event.currentTarget</c>.</summary>
    public object? CurrentTarget => Resolve(Inner.CurrentTarget);

    /// <summary><c>Event.eventPhase</c>.</summary>
    public int EventPhase => (int)Inner.EventPhase;

    /// <summary><c>Event.composedPath()</c>: the targets that are visible to the current listener (closed shadow trees stay hidden).</summary>
    public IReadOnlyList<object> ComposedPath()
    {
        var path = Inner.ComposedPath();
        var list = new List<object>(path.Length);
        foreach (var r in path)
        {
            if (Resolve(r) is { } o)
            {
                list.Add(o);
            }
        }
        return list;
    }

    /// <summary><c>Event.stopPropagation()</c>.</summary>
    public void StopPropagation() => Inner.StopPropagation();

    /// <summary><c>Event.stopImmediatePropagation()</c>.</summary>
    public void StopImmediatePropagation() => Inner.StopImmediatePropagation();

    /// <summary><c>Event.cancelBubble</c>: reads the stop propagation flag; setting it to true stops propagation.</summary>
    public bool CancelBubble
    {
        get => Inner.CancelBubble;
        set => Inner.CancelBubble = value;
    }

    /// <summary><c>Event.bubbles</c>.</summary>
    public bool Bubbles => Inner.Bubbles;

    /// <summary><c>Event.cancelable</c>.</summary>
    public bool Cancelable => Inner.Cancelable;

    /// <summary><c>Event.returnValue</c>: the inverse of the canceled flag; setting it to false cancels.</summary>
    public bool ReturnValue
    {
        get => Inner.ReturnValue;
        set => Inner.ReturnValue = value;
    }

    /// <summary><c>Event.preventDefault()</c>.</summary>
    public void PreventDefault() => Inner.PreventDefault();

    /// <summary><c>Event.defaultPrevented</c>.</summary>
    public bool DefaultPrevented => Inner.DefaultPrevented;

    /// <summary><c>Event.composed</c>.</summary>
    public bool Composed => Inner.Composed;

    /// <summary><c>Event.isTrusted</c>: false for events made here.</summary>
    public bool IsTrusted => Inner.IsTrusted;

    /// <summary><c>Event.timeStamp</c>.</summary>
    public double TimeStamp => Inner.TimeStamp;

    /// <summary><c>Event.initEvent(type, bubbles, cancelable)</c>: does nothing while the event is dispatching.</summary>
    public void InitEvent(string type, bool bubbles = false, bool cancelable = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner.InitEvent(type, bubbles, cancelable);
    }

    internal object? Resolve(EventTargetRef r)
    {
        if (r.IsHost)
        {
            return r.Host!.HostData;
        }
        if (r.IsNode)
        {
            return (_host ?? DomHostOf(r.Node)).Wrap(r.Node);
        }
        return null;
    }

    private DomHost DomHostOf(RecursiveAI.OneHtml.Mutation.MutableNode node) =>
        _host ?? throw new InvalidOperationException("The event has not been dispatched through a document yet.");

    internal void BindHost(DomHost host) => _host ??= host;
}

/// <summary><c>CustomEvent</c> (DOM §2.3): an event with a <c>detail</c> value.</summary>
internal sealed class CustomEventObject : EventObject
{
    /// <summary><c>new CustomEvent(type, init)</c>.</summary>
    public CustomEventObject(string type, bool bubbles = false, bool cancelable = false, bool composed = false, object? detail = null, double timeStamp = 0)
        : base(type, bubbles, cancelable, composed, timeStamp)
    {
        Detail = detail;
    }

    /// <summary><c>CustomEvent.detail</c>: null unless given.</summary>
    public object? Detail { get; private set; }

    /// <summary><c>CustomEvent.initCustomEvent</c>: does nothing while the event is dispatching.</summary>
    public void InitCustomEvent(string type, bool bubbles = false, bool cancelable = false, object? detail = null)
    {
        if (Inner.IsDispatching)
        {
            return;
        }
        InitEvent(type, bubbles, cancelable);
        Detail = detail;
    }
}

/// <summary>
/// An <c>EventTarget</c> that is not a node (DOM §2.7): the object behind <c>new EventTarget()</c>, a window, an abort signal or a
/// message port. Its listener list lives in the mutable layer's host target, which also gives it its place in event paths.
/// </summary>
internal class EventTargetObject : PlatformObject
{
    internal EventTargetObject(DomHost? host = null, HostEventTarget? target = null)
    {
        Target = target ?? new HostEventTarget();
        Target.HostData = this;
        DocumentHost = host;
    }

    /// <summary>The target as the mutable layer's dispatcher sees it.</summary>
    internal HostEventTarget Target { get; }

    /// <summary>The document behaviour used to resolve node targets and to report listener exceptions; null for a free-standing target.</summary>
    internal DomHost? DocumentHost { get; }

    /// <summary><c>EventTarget.addEventListener(type, callback, options)</c>. A null callback adds nothing.</summary>
    /// <param name="type">The event type.</param>
    /// <param name="callback">The listener.</param>
    /// <param name="options">Capture, once, passive and signal.</param>
    /// <param name="key">What identifies the listener for the duplicate check and for removal; the callback when null. A script binding passes the script function.</param>
    public ListenerToken AddEventListener(string type, EventListenerCallback? callback, AddListenerOptions options = default, object? key = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (callback is null)
        {
            return default;
        }
        return Target.AddEventListener(type, Adapt(callback, DocumentHost), EventTargetOps.Convert(options), key ?? callback);
    }

    /// <summary><c>EventTarget.removeEventListener(type, callback, options)</c>; <paramref name="key"/> as in <see cref="AddEventListener"/>.</summary>
    public bool RemoveEventListener(string type, object? key, bool capture = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        return key is not null && Target.RemoveEventListener(type, key, capture);
    }

    /// <summary>Sets the event handler IDL attribute for <paramref name="type"/> (HTML §8.1.8.1); null clears it.</summary>
    public void SetEventHandler(string type, EventListenerCallback? handler) =>
        Target.SetEventHandler(type, handler is null ? null : Adapt(handler, DocumentHost));

    /// <summary><c>EventTarget.dispatchEvent(event)</c>.</summary>
    /// <returns>False when a listener canceled the event.</returns>
    /// <exception cref="WebDomException"><c>InvalidStateError</c> when the event is being dispatched or was never initialized.</exception>
    public bool DispatchEvent(EventObject e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (DocumentHost is { } h)
        {
            e.BindHost(h);
        }
        try
        {
            return Target.DispatchEvent(e.Inner, DocumentHost?.EventHooks);
        }
        catch (OneHtmlDomException ex)
        {
            throw WebDomException.Translate(ex);
        }
    }

    internal static EventCallback Adapt(EventListenerCallback callback, DomHost? host) =>
        de => callback(EventObject.For(de, host));
}

internal static class EventTargetOps
{
    internal static ListenerOptions Convert(AddListenerOptions o) => new()
    {
        Capture = o.Capture,
        Once = o.Once,
        Passive = o.Passive,
        Signal = o.Signal?.Token ?? default,
    };
}

/// <summary>
/// An <c>AbortSignal</c> (DOM §3.2). It is an event target; <see cref="Token"/> is the same state as a
/// <see cref="CancellationToken"/>, canceled at the moment the signal aborts and before the <c>abort</c> event fires.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class AbortSignalObject : EventTargetObject, IDisposable
{
    private readonly List<Action> _algorithms = [];
    private List<WeakReference<AbortSignalObject>>? _dependents;
    private List<AbortSignalObject>? _sources;
    private CancellationTokenSource? _cts;

    internal AbortSignalObject(DomHost? host = null)
        : base(host)
    {
    }

    /// <summary><c>AbortSignal.aborted</c>.</summary>
    public bool Aborted { get; private set; }

    /// <summary><c>AbortSignal.reason</c>: undefined (null here) until aborted.</summary>
    public object? Reason { get; private set; }

    /// <summary>Whether the signal is dependent (made by <see cref="Any"/>).</summary>
    internal bool IsDependent { get; private init; }

    /// <summary>The token that cancels when the signal aborts. Created on first use; canceled already for an aborted signal.</summary>
    public CancellationToken Token
    {
        get
        {
            if (_cts is null)
            {
                _cts = new CancellationTokenSource();
                if (Aborted)
                {
                    _cts.Cancel();
                }
            }
            return _cts.Token;
        }
    }

    /// <summary>Releases the cancellation source behind <see cref="Token"/>; tokens already handed out stay valid.</summary>
    public void Dispose() => _cts?.Dispose();

    /// <summary><c>AbortSignal.onabort</c>.</summary>
    public void SetOnAbort(EventListenerCallback? handler) => SetEventHandler("abort", handler);

    /// <summary><c>AbortSignal.throwIfAborted()</c>: throws the reason (<see cref="AbortReasonException"/> for a reason that is not an exception).</summary>
    public void ThrowIfAborted()
    {
        if (Aborted)
        {
            throw Reason as Exception ?? new AbortReasonException(Reason);
        }
    }

    /// <summary>Adds an abort algorithm (DOM §3.2): runs when the signal aborts, before the event fires. Runs at once when already aborted? No: callers check <see cref="Aborted"/> first, as the spec does.</summary>
    internal void AddAlgorithm(Action algorithm) => _algorithms.Add(algorithm);

    /// <summary><c>AbortSignal.abort(reason)</c>: a signal that is already aborted. Without a reason the reason is an <c>AbortError</c>.</summary>
    public static AbortSignalObject AbortedSignal(DomHost? host = null, object? reason = null, bool hasReason = false)
    {
        var signal = new AbortSignalObject(host)
        {
            Aborted = true,
            Reason = hasReason ? reason : new WebDomException("signal is aborted without reason", "AbortError"),
        };
        return signal;
    }

    /// <summary>
    /// <c>AbortSignal.timeout(milliseconds)</c>: aborts with a <c>TimeoutError</c> after the host scheduler's delay, as a task of the
    /// host's synchronization context. The scheduler keeps the signal alive until then.
    /// </summary>
    /// <exception cref="InvalidOperationException">The host has no scheduler.</exception>
    public static AbortSignalObject Timeout(WebHost seams, long milliseconds, DomHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(seams);
        var scheduler = seams.Scheduler ?? throw new InvalidOperationException("The host has no scheduler; AbortSignal.timeout needs one.");
        var signal = new AbortSignalObject(host);
        scheduler.Schedule(TimeSpan.FromMilliseconds(milliseconds), () => signal.SignalAbort(new WebDomException("signal timed out", "TimeoutError")));
        return signal;
    }

    /// <summary>
    /// <c>AbortSignal.any(signals)</c> (DOM §3.2): a signal that aborts when any of the given signals does, with that signal's reason.
    /// One that is already aborted aborts the result at once. Sources hold their dependents weakly.
    /// </summary>
    public static AbortSignalObject Any(IEnumerable<AbortSignalObject> signals, DomHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(signals);
        var result = new AbortSignalObject(host) { IsDependent = true };
        var list = new List<AbortSignalObject>(signals);
        foreach (var s in list)
        {
            if (s.Aborted)
            {
                result.Aborted = true;
                result.Reason = s.Reason;
                return result;
            }
        }
        result._sources = [];
        foreach (var s in list)
        {
            if (!s.IsDependent)
            {
                result.AddSource(s);
            }
            else
            {
                foreach (var inner in s._sources!)
                {
                    result.AddSource(inner);
                }
            }
        }
        return result;
    }

    private void AddSource(AbortSignalObject source)
    {
        if (_sources!.Contains(source))
        {
            return;
        }
        _sources.Add(source);
        (source._dependents ??= []).Add(new WeakReference<AbortSignalObject>(this));
    }

    /// <summary>"Signal abort" (DOM §3.2): the algorithms run, then <c>abort</c> fires at the signal and then at each dependent, in order.</summary>
    internal void SignalAbort(object? reason)
    {
        if (Aborted)
        {
            return;
        }
        Aborted = true;
        Reason = reason;
        List<AbortSignalObject>? dependents = null;
        if (_dependents is not null)
        {
            foreach (var w in _dependents)
            {
                if (w.TryGetTarget(out var d) && !d.Aborted)
                {
                    d.Aborted = true;
                    d.Reason = reason;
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
        DispatchEvent(new EventObject("abort"));
    }
}

/// <summary>Thrown by <see cref="AbortSignalObject.ThrowIfAborted"/> when the abort reason is not itself an exception.</summary>
internal sealed class AbortReasonException : OperationCanceledException
{
    internal AbortReasonException(object? reason)
        : base("The operation was aborted.")
    {
        Reason = reason;
    }

    /// <summary>The abort reason.</summary>
    public object? Reason { get; }
}

/// <summary><c>AbortController</c> (DOM §3.1).</summary>
internal sealed class AbortControllerObject : PlatformObject
{
    /// <summary><c>new AbortController()</c>.</summary>
    public AbortControllerObject(DomHost? host = null) => Signal = new AbortSignalObject(host);

    /// <summary><c>AbortController.signal</c>.</summary>
    public AbortSignalObject Signal { get; }

    /// <summary><c>abort()</c> with no reason: the reason becomes an <c>AbortError</c>.</summary>
    public void Abort() => Signal.SignalAbort(new WebDomException("signal is aborted without reason", "AbortError"));

    /// <summary><c>abort(reason)</c>; the reason is used as given, including null.</summary>
    public void Abort(object? reason) => Signal.SignalAbort(reason);
}

internal sealed partial class NodeObject
{
    // ---- EventTarget (DOM §2.7) ----

    /// <summary><c>EventTarget.addEventListener(type, callback, options)</c>; see <see cref="EventTargetObject.AddEventListener"/>.</summary>
    public ListenerToken AddEventListener(string type, EventListenerCallback? callback, AddListenerOptions options = default, object? key = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (callback is null)
        {
            return default;
        }
        return Node.AddEventListener(type, EventTargetObject.Adapt(callback, Host), EventTargetOps.Convert(options), key ?? callback);
    }

    /// <summary><c>EventTarget.removeEventListener(type, callback, options)</c>.</summary>
    public bool RemoveEventListener(string type, object? key, bool capture = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        return key is not null && Node.RemoveEventListener(type, key, capture);
    }

    /// <summary>Sets an event handler IDL attribute such as <c>onclick</c> (HTML §8.1.8.1): the first non-null value registers a listener at the end, later values replace the callback where it stands, null removes it.</summary>
    public void SetEventHandler(string type, EventListenerCallback? handler) =>
        Node.SetEventHandler(type, handler is null ? null : EventTargetObject.Adapt(handler, Host));

    /// <summary><c>EventTarget.dispatchEvent(event)</c>.</summary>
    /// <exception cref="WebDomException"><c>InvalidStateError</c> when the event is being dispatched or was never initialized.</exception>
    public bool DispatchEvent(EventObject e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.BindHost(Host);
        try
        {
            return Node.DispatchEvent(e.Inner, Host.EventHooks);
        }
        catch (OneHtmlDomException ex)
        {
            throw WebDomException.Translate(ex);
        }
    }
}
