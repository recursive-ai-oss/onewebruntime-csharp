using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// The loop's one microtask queue (HTML §8.1.7.3). The script engine hands its promise jobs to this queue (the engine's host-owned job
/// queue, ECMA-262 HostEnqueuePromiseJob), <c>queueMicrotask</c> callbacks and the mutation observer notification join it, and all of
/// them run first-in-first-out in a checkpoint.
/// </summary>
/// <remarks>Event-loop thread only.</remarks>
internal sealed class MicrotaskQueue : IMicrotasks
{
    private readonly HtmlEventLoop _loop;
    private readonly Queue<Action> _queue = new();
    private ScriptEngine? _engine;
    private bool _performing;

    public MicrotaskQueue(HtmlEventLoop loop) => _loop = loop;

    public bool IsEmpty => _queue.Count == 0;

    public bool IsPerformingCheckpoint => _performing;

    /// <summary>Attaches the engine whose kept objects are cleared when a checkpoint ends.</summary>
    public void Attach(ScriptEngine engine) => _engine = engine;

    /// <summary>Drops every queued microtask (after the watchdog stopped a runaway chain).</summary>
    public void Clear() => _queue.Clear();

    public void Enqueue(Action steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        Add(steps);
    }

    /// <summary>Appends an engine job; it runs as an entry call of the engine.</summary>
    public void EnqueueJob(HostJob job) => Add(() => job.Run());

    private void Add(Action steps)
    {
        _loop.NoteWork();
        _queue.Enqueue(steps);
        _loop.RequestCheckpoint();
    }

    // HTML "run a microtask": an exception is reported and the checkpoint goes on.
    private void Run(Action steps)
    {
        try
        {
            steps();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _loop.ReportException(ErrorReport.FromException(e));
        }
    }

    public void PerformCheckpoint()
    {
        if (_performing)
        {
            return;
        }
        _performing = true;
        // A checkpoint can start where no task is running (the end of a listener the window's input dispatched): the jobs still run in their
        // document's settings object, so a relative URL in a fetch from a promise job resolves against the document.
        using IDisposable? environment = _loop.Environment is { } settings ? WebContext.Enter(settings) : null;
        // Continuations of C# awaits that captured the loop's context run inline in the job that completed them.
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_loop.Context);
        try
        {
            while (_queue.TryDequeue(out Action? steps))
            {
                Run(steps);
            }
            // ECMA-262 9.10.3 ClearKeptObjects, at the end of the checkpoint: a WeakRef target kept alive for the jobs may now be collected.
            _engine?.ClearKeptObjects();
        }
        finally
        {
            _performing = false;
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        // HTML §8.1.7.3 "perform a microtask checkpoint": notify about rejected promises.
        _loop.AfterMicrotaskCheckpoint();
    }
}
