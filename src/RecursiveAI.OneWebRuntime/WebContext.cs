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

    /// <summary>Creates a context over an event loop (or none) for the given serialized origin.</summary>
    internal WebContext(IEventLoop? loop = null, string origin = "null", bool manual = false)
    {
        _manual = manual;
        Origin = origin;
        Loop = loop;
        BlobUrls = new BlobUrlStore(origin);
    }

    /// <summary>The event loop tasks go to, when the host has one.</summary>
    internal IEventLoop? Loop { get; }

    /// <summary>The serialized origin of the settings object (<c>https://example.com</c>, or <c>null</c> for an opaque one).</summary>
    internal string Origin { get; }

    /// <summary>The base URL relative URLs resolve against (the document's URL, HTML "API base URL"); null when the environment has none, in which case only absolute URLs parse.</summary>
    internal Uri? BaseUrl { get; init; }

    /// <summary>Where every network request and WebSocket goes. Default: <see cref="Host.DenyAllResolver"/>.</summary>
    internal Host.IResourceResolver Resolver { get; init; } = Host.DenyAllResolver.Instance;

    /// <summary>The host's timer seam; null when the host has none (XMLHttpRequest timeouts and EventSource reconnection then do not fire).</summary>
    internal Host.IScheduler? Scheduler { get; init; }

    /// <summary>The host seams of the document, or null.</summary>
    internal Host.WebHost? Seams { get; init; }

    /// <summary>The wall clock; the host's, or the system clock.</summary>
    internal Host.IClock Clock { get; init; } = Host.SystemClock.Instance;

    /// <summary>The blob URL store (File API §8.3).</summary>
    internal BlobUrlStore BlobUrls { get; }

    /// <summary>The serialized origin of a URL (HTML "ASCII serialization of an origin"): <c>scheme://host[:port]</c> or <c>null</c> for an opaque origin.</summary>
    internal static string OriginOf(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Url.UrlParser.Parse(url.AbsoluteUri, null)?.SerializeOrigin() ?? "null";
    }

    /// <summary>The current thread's context; a fallback one is created on first use.</summary>
    internal static WebContext Current => s_current ??= new WebContext();

    /// <summary>A context that queues every task until <see cref="Drain"/> runs it, for deterministic tests and hosts that pump by hand.</summary>
    internal static WebContext CreateManual(string origin = "null") => new(null, origin, manual: true);

    /// <summary>Makes <paramref name="context"/> current until the returned scope is disposed.</summary>
    internal static IDisposable Enter(WebContext context)
    {
        WebContext? previous = s_current;
        s_current = context;
        return new Scope(previous);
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

        SynchronizationContext? sync = SynchronizationContext.Current;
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

    /// <summary>The awaitable returned by <see cref="SwitchToLoopAsync"/>.</summary>
    internal readonly struct LoopSwitch(WebContext context, TaskSource source) : System.Runtime.CompilerServices.ICriticalNotifyCompletion
    {
        /// <summary>Awaiter protocol: always false, the continuation is a queued task.</summary>
        public bool IsCompleted => false;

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
            c.QueueTask(source, () =>
            {
                using (Enter(c))
                {
                    continuation();
                }
            });
        }

        /// <inheritdoc />
        public void UnsafeOnCompleted(Action continuation) => OnCompleted(continuation);
    }

    /// <summary>
    /// Reads one chunk and continues on the event loop. Stream state is touched only on the loop thread, so a loop that reads a body chunk by
    /// chunk must come back to the loop after every read: the awaited read can complete on another thread.
    /// </summary>
    internal async System.Threading.Tasks.Task<Streams.ReadableStreamReadResult> ReadOnLoopAsync(Streams.ReadableStreamDefaultReader reader)
    {
        System.Threading.Tasks.Task<Streams.ReadableStreamReadResult> read = reader.Read();
        try
        {
            await read.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The caller sees the failure when the finished task is awaited below, on the loop.
        }

        await SwitchToLoopAsync().ConfigureAwait(false);
        return await read.ConfigureAwait(false);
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
        public void Dispose() => s_current = previous;
    }
}
