using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// One cancellation seen from both languages: a <see cref="CancellationToken"/> for C# and the state an <c>AbortSignal</c> reports
/// (DOM §3.1 "signal abort"). The generated <c>AbortSignal</c> wraps one of these; C# code that starts an operation for a script passes
/// <see cref="Token"/> on.
/// </summary>
/// <remarks>Any thread may call <see cref="Abort"/>; the token's callbacks run on the aborting thread, as .NET does.</remarks>
public sealed class AbortSignalSource : IAbortSignalSource, IDisposable
{
    private readonly CancellationTokenSource _source = new();
    private CancellationTokenRegistration _link;
    private object? _reason;

    /// <summary>Creates a signal that has not aborted.</summary>
    public AbortSignalSource()
    {
    }

    /// <summary>Creates a signal that aborts when <paramref name="token"/> cancels (the signal follows the token).</summary>
    /// <param name="token">The token to follow; one that cannot cancel gives a signal that never aborts on its own.</param>
    public AbortSignalSource(CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            Abort(null);
        }
        else if (token.CanBeCanceled)
        {
            _link = token.Register(static s => ((AbortSignalSource)s!).Abort(null), this);
        }
    }

    /// <inheritdoc />
    public bool Aborted => _source.IsCancellationRequested;

    /// <inheritdoc />
    public object? Reason => Volatile.Read(ref _reason);

    /// <inheritdoc />
    public CancellationToken Token => _source.Token;

    /// <summary>Aborts the signal once; later calls do nothing.</summary>
    /// <param name="reason">The abort reason (a script value or a C# object), or null for the default <c>AbortError</c>.</param>
    public void Abort(object? reason)
    {
        if (_source.IsCancellationRequested)
        {
            return;
        }
        Interlocked.CompareExchange(ref _reason, reason, null);
        _source.Cancel();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _link.Dispose();
        _source.Dispose();
    }
}

/// <summary>
/// The state object of a <see cref="TaskCompletionSource{TResult}"/> whose task the bridge turns into a promise that settles in the task that
/// completes it (not a loop task later) and is one promise however often the task is converted. For operations the specification defines as
/// returning a promise it resolves or rejects itself, such as <c>customElements.whenDefined</c>.
/// </summary>
public sealed class ImmediatePromiseState
{
    private ImmediatePromiseState()
    {
    }

    /// <summary>The marker; pass it as the state: <c>new TaskCompletionSource&lt;T&gt;(ImmediatePromiseState.Instance)</c>.</summary>
    public static ImmediatePromiseState Instance { get; } = new();
}

/// <summary>
/// The <see cref="IPromiseBridge"/> over an <see cref="HtmlEventLoop"/>. Settling always happens in a loop task, never inside the call
/// that returned the promise, and C# continuations of a script promise resume as loop tasks (see <see cref="HtmlEventLoop.Context"/>).
/// </summary>
public sealed class TaskPromiseBridge : IPromiseBridge
{
    private readonly HtmlEventLoop _loop;

    /// <summary>Creates the bridge for a loop.</summary>
    /// <param name="loop">The loop that settles promises and resumes continuations.</param>
    public TaskPromiseBridge(HtmlEventLoop loop)
    {
        ArgumentNullException.ThrowIfNull(loop);
        _loop = loop;
    }

    /// <inheritdoc />
    public JsValue ToPromise<T>(WebRealm realm, Task<T> task, Func<WebRealm, T, JsValue> convert, TaskSource source, IAbortSignalSource? signal = null)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(convert);
        return Start(realm, task, _ => convert(realm, task.Result), source, signal);
    }

    /// <inheritdoc />
    public JsValue ToPromise(WebRealm realm, Task task, TaskSource source, IAbortSignalSource? signal = null)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(task);
        return Start(realm, task, static _ => JsValue.Undefined, source, signal);
    }

    /// <summary>
    /// How many tasks handed to script are not yet settled and queued back on the loop; the same counter as <see cref="HtmlEventLoop.ExternalOperations"/>,
    /// which also counts other pool work. A host that decides the page is idle uses it to give a task that has just finished on another thread
    /// a moment to post its settlement, instead of stopping with the promise still pending.
    /// </summary>
    public int InFlight => _loop.ExternalOperations;

    private JsValue Start(WebRealm realm, Task task, Func<Task, JsValue> result, TaskSource source, IAbortSignalSource? signal)
    {
        // A member of a removed frame, kept or on an element that left it, called by a live document: the frame runs no more of what a
        // promise of its own would need, so the caller gets one of its own realm.
        if (_loop.IsDiscarded && WebContext.Entered?.Loop is HtmlEventLoop { IsDiscarded: false, Owner: ScriptingContext { Realm: { Promises: TaskPromiseBridge live } callers } })
        {
            return live.Start(callers, task, result, source, signal);
        }

        bool immediate = task.AsyncState is ImmediatePromiseState;
        if (immediate && realm.SharedPromises.TryGetValue(task, out JsPromise? existing))
        {
            return existing.Value;
        }
        bool fromStream = Streams.StreamPromise.TryGetOrigin(task, out Streams.StreamPromise? origin);
        if (fromStream && realm.SharedPromises.TryGetValue(task, out JsPromise? sameStreamPromise))
        {
            // The same stream promise (a reader's closed) is the same script promise each time it is read.
            return sameStreamPromise.Value;
        }

        JsPromise promise = realm.Js.NewPromise();
        // Stack stitching across the await: the script stack at the call is entered again when the promise settles.
        AsyncStackContext stack = realm.Js.Engine.CaptureAsyncContext();
        if (fromStream)
        {
            realm.SharedPromises.Add(task, promise);
            // The task stands for a Streams Standard promise: the script promise settles in the reaction job that settles it, in the
            // standard's order, instead of a loop task later (which would let timers and other tasks run in between).
            origin!.React(
                _ => Settle(realm, promise, task, result, stack, signal),
                _ => Settle(realm, promise, task, result, stack, signal));
            return promise.Value;
        }

        if (immediate)
        {
            // The operation settles its promise inside the call or the task that completes it (HTML 4.13.4 whenDefined): reactions
            // then run in the next microtask checkpoint, not a loop task later. One promise stands for the task.
            realm.SharedPromises.Add(task, promise);
            _ = task.ContinueWith(
                static (t, state) =>
                {
                    var (r, p, res, st, sig) = ((WebRealm, JsPromise, Func<Task, JsValue>, AsyncStackContext, IAbortSignalSource?))state!;
                    Settle(r, p, t, res, st, sig);
                },
                (realm, promise, result, stack, signal),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return promise.Value;
        }
        // Every task handed to script is counted on the loop until its settlement is queued, so a host clock does not move on while a result
        // that has just finished on another thread is on its way back (the one in-flight counter hosts consult).
        _loop.BeginExternal();
        _ = task.ContinueWith(
            (t, _) =>
            {
                try
                {
                    _loop.QueueTask(source, () => Settle(realm, promise, t, result, stack, signal));
                }
                finally
                {
                    _loop.EndExternal();
                }
            },
            null,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return promise.Value;
    }

    private static void Settle(WebRealm realm, JsPromise promise, Task task, Func<Task, JsValue> result, AsyncStackContext stack, IAbortSignalSource? signal)
    {
        using (AsyncStackContext.Enter(stack))
        {
            if (task.IsCompletedSuccessfully)
            {
                try
                {
                    promise.Resolve(result(task));
                    return;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    promise.Reject(RejectionValue(realm, e, signal));
                    return;
                }
            }
            Exception failure = task.IsCanceled ? new OperationCanceledException() : task.Exception!;
            promise.Reject(RejectionValue(realm, failure, signal));
        }
    }

    // A DOMException thrown by an operation rejects with its DOMException object (Web IDL 3.3.7), as a synchronous throw would; the rest is the table below.
    private static JsValue RejectionValue(WebRealm realm, Exception exception, IAbortSignalSource? signal)
    {
        Exception inner = exception;
        while (inner is AggregateException { InnerExceptions.Count: 1 } agg)
        {
            inner = agg.InnerExceptions[0];
        }
        if (inner is Streams.StreamRejectedException stream)
        {
            // A stream rejected with a value that is not an error (Streams §5: any reason): script sees that value.
            return Bindings.Out.Any(realm, stream.Reason);
        }

        return inner is Dom.DomException or ArgumentException && Bindings.ErrorMap.Map(realm, inner) is { } mapped
            ? mapped.Value
            : ToScriptError(realm.Js, exception, signal);
    }

    /// <summary>
    /// The script value a rejection carries for an exception (the table in <see cref="IPromiseBridge"/>). A .NET exception becomes the
    /// <c>Error</c> the engine makes for an exception thrown in a host function, so its message names the type and its stack lists the
    /// .NET frames.
    /// </summary>
    /// <param name="realm">The realm to make the error in.</param>
    /// <param name="exception">The exception; an <see cref="AggregateException"/> with one inner exception is unwrapped.</param>
    /// <param name="signal">The abort signal, for a cancellation.</param>
    public static JsValue ToScriptError(JsRealm realm, Exception exception, IAbortSignalSource? signal = null)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(exception);
        while (exception is AggregateException { InnerExceptions.Count: 1 } agg)
        {
            exception = agg.InnerExceptions[0];
        }
        switch (exception)
        {
            case JsException js:
                return js.Value;
            case JsRejectedException rejected:
                return rejected.Reason;
            case OperationCanceledException:
                if (signal is { Aborted: true, Reason: JsValue reason })
                {
                    return reason;
                }
                return AbortError(realm);
            default:
                return FromDotNet(realm, exception);
        }
    }

    private static JsValue AbortError(JsRealm realm)
    {
        JsValue error = realm.NewError("Error", "The operation was aborted.");
        if (error.AsObject is { } o)
        {
            realm.DefineData(o, "name", JsValue.FromString("AbortError"), JsAttributes.Method);
        }
        return error;
    }

    // The engine already knows how to turn a .NET exception thrown in a host function into an Error with the .NET stack; use that.
    private static JsValue FromDotNet(JsRealm realm, Exception exception)
    {
        JsObject thrower = realm.NewFunction("rethrow", 0, (_, _) =>
        {
            ExceptionDispatchInfo.Capture(exception).Throw();
            return JsValue.Undefined;
        });
        try
        {
            realm.Call(JsValue.FromObject(thrower), JsValue.Undefined);
        }
        catch (JsException e)
        {
            return e.Value;
        }
        return realm.NewError("Error", exception.Message);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The task completes inside the promise reaction job, so a C# <c>await</c> that captured <see cref="HtmlEventLoop.Context"/> (any
    /// <c>await</c> inside a loop task does) resumes at that job's place in the microtask queue, exactly where script's own
    /// <c>await</c> of the same promise would resume. A continuation that did not capture the loop's context runs on the engine thread
    /// at the same place.
    /// </remarks>
    public Task<JsValue> ToTask(WebRealm realm, JsValue promiseOrValue, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(realm);
        var tcs = new TaskCompletionSource<JsValue>(TaskCreationOptions.None);
        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(static s => ((TaskCompletionSource<JsValue>)s!).TrySetCanceled(), tcs);
        }
        JsValue value = promiseOrValue;
        if (value.IsObject && realm.Js.AsPromise(value) is null && JsRealm.IsCallable(realm.Js.Get(value.AsObject!, "then")))
        {
            // A thenable: let Promise.resolve adopt it (ECMA-262 27.2.4.7), so its then runs as a job.
            JsObject promiseCtor = realm.Js.Get(realm.Js.Global, "Promise").AsObject!;
            value = realm.Js.Call(realm.Js.Get(promiseCtor, "resolve"), JsValue.FromObject(promiseCtor), value);
        }
        JsPromise? p = realm.Js.AsPromise(value);
        if (p is null)
        {
            // Awaiting a plain value still takes one microtask turn, as `await` does.
            _loop.QueueMicrotask(() => tcs.TrySetResult(promiseOrValue));
            return tcs.Task;
        }
        p.OnSettled((state, v) =>
        {
            if (state == JsPromiseState.Fulfilled)
            {
                tcs.TrySetResult(v);
            }
            else
            {
                tcs.TrySetException(ToDotNetException(realm.Js, v));
            }
        });
        return tcs.Task;
    }

    /// <summary>
    /// The .NET exception a script rejection reason becomes: a <see cref="JsException"/> for an <c>Error</c> (its frames and, in
    /// <see cref="Exception.Data"/> under <c>JsStack</c>, its <c>stack</c> text), a <see cref="JsRejectedException"/> for any other value.
    /// </summary>
    /// <param name="realm">The realm the reason belongs to.</param>
    /// <param name="reason">The rejection reason.</param>
    public static Exception ToDotNetException(JsRealm realm, JsValue reason)
    {
        ArgumentNullException.ThrowIfNull(realm);
        try
        {
            if (reason.IsObject)
            {
                JsValue stack = realm.Get(reason.AsObject!, "stack");
                if (stack.IsString)
                {
                    var e = new JsException(reason);
                    e.Data["JsStack"] = stack.AsString;
                    return e;
                }
            }
            return new JsRejectedException(reason, "Promise rejected with " + realm.Describe(reason));
        }
        catch (Exception e) when (e is JsException or JsLimitException)
        {
            // Reading the stack or describing the value ran script of the value's, which threw: the reason is still the one rejected with.
            return new JsRejectedException(reason, "Promise rejected with a value that cannot be described");
        }
    }
}
