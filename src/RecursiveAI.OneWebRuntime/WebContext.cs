using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// What the behaviour code of the web APIs needs from the environment it runs in: a way to queue tasks on the event loop, the blob URL
/// store of the settings object and the clock. The realm host installs one around script and event-loop work with <see cref="Enter"/>.
/// C# callers outside a document get a context that posts to the current <see cref="SynchronizationContext"/> or, when there is none,
/// runs the task at once.
/// </summary>
/// <remarks>Threading: a context belongs to one event-loop thread; <see cref="Current"/> is per thread.</remarks>
internal sealed class WebContext
{
    [ThreadStatic]
    private static WebContext? s_current;

    private readonly Queue<Action> _pending = new();
    private readonly bool _manual;

    // The synchronization context of the thread that created the context: the loop thread of a host that has a context but no
    // event loop object. Tasks queued from a pool thread (a finished read, a timer) must go back to it, not run where they were queued.
    // Only for a context without a loop: with one, keeping the creator's context would keep the document that created this one
    // (a navigation builds the next document inside a task of the previous one).
    private readonly SynchronizationContext? _sync;

    /// <summary>Creates a context over an event loop (or none) for the given serialized origin.</summary>
    internal WebContext(IEventLoop? loop = null, string origin = "null", bool manual = false)
    {
        _manual = manual;
        Origin = origin;
        Loop = loop;
        _sync = loop is null ? SynchronizationContext.Current : null;
        BlobUrls = new BlobUrlStore(origin);
    }

    /// <summary>The event loop tasks go to, when the host has one.</summary>
    internal IEventLoop? Loop { get; }

    /// <summary>The serialized origin of the settings object (<c>https://example.com</c>, or <c>null</c> for an opaque one).</summary>
    internal string Origin { get; set; }

    // ResourceRequest.InitiatorOrigin of the requests this context makes: null for an opaque origin.
    internal string? InitiatorOrigin => Origin == "null" ? null : Origin;

    /// <summary>The base URL relative URLs resolve against (the document's URL, HTML "API base URL"); null when the environment has none, in which case only absolute URLs parse.</summary>
    internal Uri? BaseUrl { get; set; }

    // The referrer policy of the document this context belongs to; empty for the default and outside a document.
    internal string ReferrerPolicy => (Loop as Hosting.HtmlEventLoop)?.Owner is Hosting.ScriptingContext document ? document.ReferrerPolicy : string.Empty;

    /// <summary>Where every network request and WebSocket goes. Default: <see cref="Host.DenyAllResolver"/>.</summary>
    internal Host.IResourceResolver Resolver { get; init; } = Host.DenyAllResolver.Instance;

    /// <summary>The host's timer seam; null when the host has none (XMLHttpRequest timeouts and EventSource reconnection then do not fire).</summary>
    internal Host.IScheduler? Scheduler { get; init; }

    /// <summary>The host seams of the document, or null.</summary>
    internal Host.WebHost? Seams { get; init; }

    internal bool IsWorker { get; init; }

    private Host.ICanvasHost? _canvas;

    // The rasterizer of this environment's canvases: the host's, or for a worker one with a font list of its own.
    internal Host.ICanvasHost? Canvas => _canvas ??= IsWorker ? Seams?.Canvas?.CreateWorkerHost() : Seams?.Canvas;

    /// <summary>The wall clock; the host's, or the system clock.</summary>
    internal Host.IClock Clock
    {
        get => _clock;
        init
        {
            _clock = value;
            // High Resolution Time §4 "time origin": the moment the environment settings object is created, whatever reads it later.
            TimeOriginMonotonic = value.MonotonicMilliseconds;
            TimeOriginEpoch = (value.UtcNow - DateTimeOffset.UnixEpoch).TotalMilliseconds;
        }
    }

    private readonly Host.IClock _clock = Host.SystemClock.Instance;

    /// <summary>The host clock's monotonic reading when this environment was created: the zero of <see cref="HighResNow"/>.</summary>
    internal double TimeOriginMonotonic { get; private set; } = Host.SystemClock.Instance.MonotonicMilliseconds;

    /// <summary>The time origin as milliseconds since the Unix epoch (High Resolution Time §5.1 <c>timeOrigin</c>).</summary>
    internal double TimeOriginEpoch { get; private set; } = (Host.SystemClock.Instance.UtcNow - DateTimeOffset.UnixEpoch).TotalMilliseconds;

    // HTML "time origin" of a navigated document: when its navigation started, not when the answer had arrived and the environment was made.
    internal void StartNavigationAt(double monotonicMilliseconds)
    {
        double earlier = TimeOriginMonotonic - monotonicMilliseconds;
        if (earlier > 0)
        {
            TimeOriginMonotonic = monotonicMilliseconds;
            TimeOriginEpoch -= earlier;
        }
    }

    /// <summary>A monotonic reading as a <c>DOMHighResTimeStamp</c>: milliseconds since the time origin, never negative.</summary>
    internal double RelativeToOrigin(double monotonicMilliseconds) => Math.Max(0, monotonicMilliseconds - TimeOriginMonotonic);

    /// <summary>The current time as a <c>DOMHighResTimeStamp</c> relative to the time origin (High Resolution Time §5.2 "current high resolution time").</summary>
    internal double HighResNow() => RelativeToOrigin(_clock.MonotonicMilliseconds);

    /// <summary>The blob URL store (File API §8.3).</summary>
    internal BlobUrlStore BlobUrls { get; }

    /// <summary>How IndexedDB reads and stores script values in this environment; null when it has no script (plain C# values).</summary>
    internal IndexedDb.Engine.IIdbValueModel? IdbValueModel { get; set; }

    /// <summary>The serialized origin of a URL (HTML "ASCII serialization of an origin"): <c>scheme://host[:port]</c> or <c>null</c> for an opaque origin.</summary>
    internal static string OriginOf(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Url.UrlParser.Parse(url.AbsoluteUri, null)?.SerializeOrigin() ?? "null";
    }

    /// <summary>True when <paramref name="context"/> is the current thread's context (no fallback is created to find out).</summary>
    internal static bool IsCurrent(WebContext context) => ReferenceEquals(s_current, context);

    /// <summary>The current thread's context; a fallback one is created on first use.</summary>
    internal static WebContext Current => s_current ??= new WebContext();

    /// <summary>The context entered on this thread, or null when none is (a pool thread, for one).</summary>
    internal static WebContext? Entered => s_current;

    /// <summary>A context that queues every task until <see cref="Drain"/> runs it, for deterministic tests and hosts that pump by hand.</summary>
    internal static WebContext CreateManual(string origin = "null") => new(null, origin, manual: true);

    private static readonly System.Threading.AsyncLocal<bool> s_blockingLoop = new();

    private static readonly System.Threading.AsyncLocal<bool> s_outlives = new();

    /// <summary>
    /// Says whether the code that follows in this asynchronous method, and what it calls, must go on after its document is left or kept
    /// (a keepalive request): its steps on the loop then run on the host's thread instead. The setting ends with the method.
    /// </summary>
    internal static void SetOutlivesDocument(bool value) => s_outlives.Value = value;

    // Queues a step of a waiting operation.
    private void Resume(TaskSource source, Action steps)
    {
        if (s_outlives.Value && Loop is Hosting.HtmlEventLoop loop)
        {
            loop.QueueSurvivingTask(source, steps);
        }
        else
        {
            QueueTask(source, steps);
        }
    }

    /// <summary>True when this is the environment of a document that was left.</summary>
    internal bool IsLeft => Loop is Hosting.HtmlEventLoop { IsDiscarded: true };

    /// <summary>True while this is the environment of a document kept for going back to.</summary>
    internal bool IsKept => Loop is Hosting.HtmlEventLoop { IsHeld: true };

    // Fetch §4.5 "HTTP-network-or-cache fetch": the bytes of this environment's keepalive requests that have no answer yet.
    private long _keepaliveInFlight;

    /// <summary>The most bytes the bodies of the keepalive requests under way may have together.</summary>
    internal const long KeepaliveLimit = 64 * 1024;

    /// <summary>Whether a keepalive body of this length would be let in now.</summary>
    internal bool FitsKeepalive(long bytes) => System.Threading.Interlocked.Read(ref _keepaliveInFlight) + bytes <= KeepaliveLimit;

    /// <summary>Counts a keepalive body in; false, counting nothing, when it would pass the limit.</summary>
    internal bool TryReserveKeepalive(long bytes)
    {
        if (System.Threading.Interlocked.Add(ref _keepaliveInFlight, bytes) <= KeepaliveLimit)
        {
            return true;
        }

        System.Threading.Interlocked.Add(ref _keepaliveInFlight, -bytes);
        return false;
    }

    /// <summary>Counts a keepalive body out once its request has its answer.</summary>
    internal void ReleaseKeepalive(long bytes) => System.Threading.Interlocked.Add(ref _keepaliveInFlight, -bytes);

    /// <summary>
    /// Marks the code that runs inside the returned scope, and the continuations it starts, as blocking the loop thread while it waits (a
    /// synchronous XMLHttpRequest, <c>importScripts</c>): awaits through <see cref="OnLoop{T}"/> then resume where they complete instead of
    /// queueing a loop task that could not run until the wait ends.
    /// </summary>
    internal static IDisposable EnterBlockingWait()
    {
        bool previous = s_blockingLoop.Value;
        s_blockingLoop.Value = true;
        return new BlockingScope(previous);
    }

    private sealed class BlockingScope(bool previous) : IDisposable
    {
        public void Dispose() => s_blockingLoop.Value = previous;
    }

    /// <summary>Makes <paramref name="context"/> current until the returned scope is disposed.</summary>
    internal static IDisposable Enter(WebContext context)
    {
        WebContext? previous = s_current;
        s_current = context;
        return new Scope(previous);
    }

    /// <summary>Counts an operation whose continuation will queue a task (see <see cref="Hosting.HtmlEventLoop.ExternalOperations"/>); call <see cref="QueueTaskEnding"/> from it.</summary>
    internal void BeginExternal() => (Loop as Hosting.HtmlEventLoop)?.BeginExternal();

    /// <summary>Queues a task for an operation counted by <see cref="BeginExternal"/>, then ends the count (in that order, so the work is never invisible).</summary>
    internal void QueueTaskEnding(TaskSource source, Action steps)
    {
        try
        {
            QueueTask(source, steps);
        }
        finally
        {
            (Loop as Hosting.HtmlEventLoop)?.EndExternal();
        }
    }

    /// <summary>Queues a task on the given task source.</summary>
    internal void QueueTask(TaskSource source, Action steps)
    {
        if (Loop is not null)
        {
            Loop.QueueTask(source, steps);
            return;
        }

        if (_manual)
        {
            _pending.Enqueue(steps);
            return;
        }

        // A thread that has a synchronization context queues to that one: it is the thread's own loop. The context remembered at creation is for
        // pool threads, which have none. A fallback context outlives the test or call that made it (it is per thread), and the context it
        // remembered may belong to work that has ended, so preferring it would post tasks that never run.
        SynchronizationContext? sync = SynchronizationContext.Current ?? _sync;
        if (sync is not null)
        {
            sync.Post(static state => ((Action)state!)(), steps);
            return;
        }

        steps();
    }

    /// <summary>
    /// Continues on the event loop as a task of <paramref name="source"/>: the code after <c>await context.SwitchToLoopAsync()</c> runs inside
    /// that task, on the loop thread with this context current, whatever thread the awaited host operation finished on. The continuation
    /// is run by the task itself, not handed to the thread pool: a task that completes under a synchronization context would otherwise
    /// resume its awaiters on a pool thread.
    /// </summary>
    internal LoopSwitch SwitchToLoopAsync(TaskSource source = TaskSource.Networking) => new(this, source);

    private Hosting.HtmlEventLoop? LoadingLoop =>
        Loop is Hosting.HtmlEventLoop { Owner: Hosting.ScriptingContext { DocumentObject.ReadyState: not Html.DocumentReadyState.Complete } } loop ? loop : null;

    /// <summary>
    /// While the document is loading, continues only once the other tasks already waiting have run, DOMContentLoaded and load among them: an
    /// answer from the network does not overtake those in a browser, however fast the host is. Does not wait in a loaded document.
    /// </summary>
    internal LoopSwitch BehindDocumentLoadAsync() => new(this, TaskSource.Networking, behindLoad: true);

    /// <summary>The awaitable returned by <see cref="SwitchToLoopAsync"/>.</summary>
    internal readonly struct LoopSwitch(WebContext context, TaskSource source, bool behindLoad = false) : System.Runtime.CompilerServices.ICriticalNotifyCompletion
    {
        /// <summary>Awaiter protocol: always false, the continuation is a queued task.</summary>
        public bool IsCompleted => behindLoad && context.LoadingLoop is null;

        /// <summary>Awaiter protocol.</summary>
        public LoopSwitch GetAwaiter() => this;

        /// <summary>Awaiter protocol.</summary>
        public void GetResult()
        {
        }

        /// <summary>Source compatibility with <c>await task.ConfigureAwait(false)</c>: the continuation never captures a context.</summary>
        public LoopSwitch ConfigureAwait(bool continueOnCapturedContext) => this;

        /// <inheritdoc />
        public void OnCompleted(Action continuation)
        {
            WebContext c = context;
            Action steps = () =>
            {
                using (Enter(c))
                {
                    continuation();
                }
            };
            if (behindLoad && c.LoadingLoop is { } loading)
            {
                loading.QueueBehindLoadTask(steps);
            }
            else
            {
                c.Resume(source, steps);
            }
        }

        /// <inheritdoc />
        public void UnsafeOnCompleted(Action continuation) => OnCompleted(continuation);
    }

    /// <summary>
    /// Reads one chunk and continues on the event loop (see <see cref="OnLoop{T}"/>).
    /// </summary>
    internal LoopTask<Streams.ReadableStreamReadResult> ReadOnLoop(Streams.ReadableStreamDefaultReader reader) => new(this, reader.Read());

    /// <summary>
    /// Awaits an engine task and resumes in a loop task. A task that completes on a thread that has a synchronization context (every loop
    /// task does) does not run its awaiters inline: they go to the thread pool, so the code after any <c>await</c> of an async engine method
    /// that finished inside a loop task would run off the loop. Awaiting through here puts that code back on the loop. With no
    /// synchronization context current (a synchronous XHR, which blocks the loop thread) it awaits plainly.
    /// </summary>
    internal LoopTask<T> OnLoop<T>(System.Threading.Tasks.Task<T> task) => new(this, task);

    /// <summary>The non-generic form of <see cref="OnLoop{T}"/>.</summary>
    internal LoopTask<bool> OnLoop(System.Threading.Tasks.Task task) => new(this, WaitAsBool(task));

    // As above: no await, whose continuation may leave the loop thread for the pool.
    private static System.Threading.Tasks.Task<bool> WaitAsBool(System.Threading.Tasks.Task task) => task.ContinueWith(
        static t =>
        {
            t.GetAwaiter().GetResult();
            return true;
        },
        System.Threading.CancellationToken.None,
        System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously,
        System.Threading.Tasks.TaskScheduler.Default);

    /// <summary>Awaits a task and resumes in a loop task; the result or exception is the task's.</summary>
    internal readonly struct LoopTask<T>(WebContext context, System.Threading.Tasks.Task<T> task) : System.Runtime.CompilerServices.ICriticalNotifyCompletion
    {
        /// <summary>Awaiter protocol: always false, the continuation is a queued task.</summary>
        public bool IsCompleted => false;

        /// <summary>Awaiter protocol.</summary>
        public LoopTask<T> GetAwaiter() => this;

        /// <summary>Awaiter protocol: the task's result, or its exception.</summary>
        public T GetResult() => task.GetAwaiter().GetResult();

        /// <summary>Source compatibility with <c>await task.ConfigureAwait(false)</c>.</summary>
        public LoopTask<T> ConfigureAwait(bool continueOnCapturedContext) => this;

        /// <inheritdoc />
        public void OnCompleted(Action continuation)
        {
            WebContext c = context;
            // A caller that blocks the loop thread (a synchronous XHR) declares it, and awaits plainly. Every other caller continues as a loop task,
            // including one with no synchronization context: a continuation left to the thread pool would touch stream and body state off the
            // loop (HTML event loops; Streams §4.2 queues every read-request step on the owning agent).
            if (s_blockingLoop.Value || (SynchronizationContext.Current is null && c.Loop is null))
            {
                task.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(continuation);
                return;
            }

            if (Streams.StreamPromise.TryGetOrigin(task, out Streams.StreamPromise? origin))
            {
                // A stream operation: continue from the reaction job that settles it (on the loop thread), not after a thread-pool hop.
                Action<object?> resume = _ => c.Resume(TaskSource.Networking, () =>
                {
                    using (Enter(c))
                    {
                        continuation();
                    }
                });
                origin!.React(resume, resume);
                return;
            }

            Action queued = () =>
            {
                using (Enter(c))
                {
                    continuation();
                }
            };
            if (task.IsCompleted)
            {
                c.Resume(TaskSource.Networking, queued);
                return;
            }

            // Not an awaiter: with a synchronization context current where the task completes, an awaiter's continuation goes to the thread
            // pool, and a host that runs the loop until it is idle cannot see it there.
            _ = task.ContinueWith(
                _ => c.Resume(TaskSource.Networking, queued),
                System.Threading.CancellationToken.None,
                System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously,
                System.Threading.Tasks.TaskScheduler.Default);
        }

        /// <inheritdoc />
        public void UnsafeOnCompleted(Action continuation) => OnCompleted(continuation);
    }

    /// <summary>Queues a microtask.</summary>
    internal void QueueMicrotask(Action steps)
    {
        if (Loop is not null)
        {
            Loop.QueueMicrotask(steps);
            return;
        }

        QueueTask(TaskSource.Miscellaneous, steps);
    }

    /// <summary>Runs queued tasks of a manual context (and the tasks they queue) until none is left.</summary>
    internal void Drain()
    {
        while (_pending.Count > 0)
        {
            _pending.Dequeue()();
        }
    }

    private sealed class Scope(WebContext? previous) : IDisposable
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;

        // The current context is per thread. A scope disposed on another thread (an async method that entered it and resumed elsewhere) must not
        // overwrite that thread's context with one that was current on this one.
        public void Dispose()
        {
            if (Environment.CurrentManagedThreadId == _thread)
            {
                s_current = previous;
            }
        }
    }
}
