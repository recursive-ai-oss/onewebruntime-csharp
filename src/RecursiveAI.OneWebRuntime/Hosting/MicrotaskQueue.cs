using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// The loop's one microtask queue (HTML §8.1.7.3). Promise jobs, <c>queueMicrotask</c> callbacks and the mutation observer notification
/// share one first-in-first-out order. With a script realm attached, host microtasks ride the engine's own job queue as reactions to an
/// already resolved promise, so they interleave with promise reactions exactly in the order queued; without one the queue is a plain list.
/// </summary>
/// <remarks>Event-loop thread only.</remarks>
internal sealed class MicrotaskQueue : IMicrotasks
{
    private readonly HtmlEventLoop _loop;
    private readonly Queue<Action> _own = new();
    private JsRealm? _realm;
    private bool _performing;

    public MicrotaskQueue(HtmlEventLoop loop) => _loop = loop;

    public bool IsEmpty => _own.Count == 0 && !_loop.EngineJobsPending;

    public bool IsPerformingCheckpoint => _performing;

    /// <summary>Routes microtasks through <paramref name="realm"/>'s engine from now on. Anything already queued runs first, in order.</summary>
    public void Attach(JsRealm realm)
    {
        _realm = realm;
        while (_own.TryDequeue(out Action? steps))
        {
            EnqueueOnEngine(steps);
        }
    }

    public void Enqueue(Action steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        _loop.NoteWork();
        if (_realm is null)
        {
            _own.Enqueue(steps);
        }
        else
        {
            EnqueueOnEngine(steps);
        }
        _loop.RequestCheckpoint();
    }

    private void EnqueueOnEngine(Action steps)
    {
        // A promise that is already resolved runs its reaction as a job in queue order: the same FIFO the engine uses for promise jobs.
        JsPromise p = _realm!.NewPromise();
        p.Resolve(JsValue.Undefined);
        p.OnSettled((_, _) => Run(steps));
    }

    // HTML "run a microtask": an exception is reported and the checkpoint goes on.
    private void Run(Action steps)
    {
        try
        {
            steps();
        }
        catch (Exception e)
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
        // Continuations of C# awaits that captured the loop's context run inline in the job that completed them.
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_loop.Context);
        try
        {
            while (true)
            {
                while (_own.TryDequeue(out Action? steps))
                {
                    Run(steps);
                }
                _realm?.Engine.RunJobs();
                if (_own.Count == 0)
                {
                    break;
                }
            }
        }
        finally
        {
            _performing = false;
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        // HTML §8.1.7.3 "perform a microtask checkpoint": clear kept objects, then notify about rejected promises.
        _loop.AfterMicrotaskCheckpoint();
    }
}
