using System;
using System.Collections.Generic;
using System.Threading;

namespace RecursiveAI.OneWebRuntime.Workers;

/// <summary>
/// The synchronization context of a worker's thread: the host context its event loop posts turns to (HTML §8.1.7 "event loop", one per
/// worker agent). <see cref="Run"/> blocks the thread and runs what is posted, in order, until <see cref="Complete"/>.
/// </summary>
/// <remarks>
/// <see cref="Post"/> and <see cref="Complete"/> may be called from any thread. After <see cref="Complete"/> posted work is dropped, which is
/// how a closed or terminated worker stops running tasks that other threads (timers, fetches, messages) still queue for it.
/// </remarks>
internal sealed class WorkerSynchronizationContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly object _gate = new();
    private bool _completed;

    /// <summary>True once <see cref="Complete"/> was called.</summary>
    internal bool IsCompleted
    {
        get
        {
            lock (_gate)
            {
                return _completed;
            }
        }
    }

    /// <inheritdoc />
    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            _queue.Enqueue((d, state));
            Monitor.Pulse(_gate);
        }
    }

    /// <inheritdoc />
    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        d(state);
    }

    /// <inheritdoc />
    public override SynchronizationContext CreateCopy() => this;

    /// <summary>Stops <see cref="Run"/> after the callback it is running (if any) and drops everything still queued.</summary>
    internal void Complete()
    {
        lock (_gate)
        {
            _completed = true;
            _queue.Clear();
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Runs posted callbacks on the calling thread until <see cref="Complete"/>; blocks while none is waiting.</summary>
    internal void Run()
    {
        while (true)
        {
            (SendOrPostCallback Callback, object? State) item;
            lock (_gate)
            {
                while (!_completed && _queue.Count == 0)
                {
                    Monitor.Wait(_gate);
                }

                if (_completed)
                {
                    return;
                }

                item = _queue.Dequeue();
            }

            item.Callback(item.State);
        }
    }
}
