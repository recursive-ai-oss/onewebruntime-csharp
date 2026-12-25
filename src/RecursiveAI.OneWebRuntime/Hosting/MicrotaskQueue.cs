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
    private readonly Queue<Action> _queue = new();
    private ScriptEngine? _engine;
    private bool _performing;

    // How many callers on this thread are inside work that no script frame shows, such as the insertion of a frame by the parser.
    [ThreadStatic]
    private static int s_held;

    // The loops that run this queue, the oldest first; its own reports and settings are those of the oldest still there.
    private readonly List<HtmlEventLoop> _loops = [];

    private HtmlEventLoop _loop => _loops[0];

    public void Join(HtmlEventLoop loop) => _loops.Add(loop);

    /// <summary>A discarded loop leaves; the queue's jobs are dropped with the last one.</summary>
    public void Leave(HtmlEventLoop loop)
    {
        if (_loops.Count > 1)
        {
            _loops.Remove(loop);
        }
        else
        {
            _queue.Clear();
        }
    }

    public bool IsEmpty => _queue.Count == 0;

    public bool IsPerformingCheckpoint => _performing;

    /// <summary>Attaches the engine whose kept objects are cleared when a checkpoint ends.</summary>
    public void Attach(ScriptEngine engine) => _engine = engine;

    /// <summary>Drops every queued microtask (after the watchdog stopped a runaway chain).</summary>
    public void Clear() => _queue.Clear();

    /// <summary>
    /// Holds back every checkpoint on this thread until the result is disposed. The host is told of a frame while its element is being
    /// inserted, inside the parser's or a script's own work: the JavaScript execution context stack is not empty there (HTML "clean up
    /// after running script"), though the engine shows no script when the parser inserts. What is queued runs at that work's own checkpoint.
    /// </summary>
    public CheckpointHold HoldCheckpoints()
    {
        s_held++;
        return new CheckpointHold(this);
    }

    internal readonly struct CheckpointHold(MicrotaskQueue queue) : IDisposable
    {
        public void Dispose()
        {
            // Outside a task nothing else may come to run what was held: ask for a checkpoint of its own.
            if (--s_held == 0 && queue._loops.Count > 0 && !queue.IsEmpty)
            {
                queue._loop.RequestCheckpoint();
            }
        }
    }

    public void Enqueue(Action steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        Add(steps);
    }

    /// <summary>Appends an engine job; it runs as an entry call of the engine.</summary>
    /// <param name="job">The job.</param>
    /// <param name="document">The document whose job it is; null for one of no document.</param>
    public void EnqueueJob(HostJob job, ScriptingContext? document = null) =>
        Add(document is null ? () => job.Run() : () => document.RunJob(job));

    private void Add(Action steps)
    {
        _loop.NoteWork();
        _queue.Enqueue(steps);
        _loop.RequestCheckpoint();
    }

    // Frames marked async are only the stitched history of the code that queued this task.
    internal bool IsScriptRunning()
    {
        if (_engine is null || _engine.IsTerminated)
        {
            return false;
        }

        try
        {
            foreach (StackFrameInfo frame in _engine.CaptureStack(4, applySourceMaps: false).Frames)
            {
                if (!frame.IsAsync)
                {
                    return true;
                }
            }

            return false;
        }
        catch (JsLimitException e)
        {
            // With nothing running, the call is an entry into the engine and takes a pending stop: end the chain of jobs as the stop asks.
            _loop.ReportException(ErrorReport.FromException(e));
            return true;
        }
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
        // HTML "clean up after running script": only when the script stack is empty. Script also runs where no entry is counted (a string timer, an
        // idle callback, a host evaluating on the engine), and the platform can call a listener from there; whoever is outermost checkpoints.
        if (_performing || s_held > 0 || IsScriptRunning())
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
