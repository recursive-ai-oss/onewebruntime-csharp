using System;
using System.Collections.Generic;
using System.Threading;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// A synchronization context that runs what is posted to it only when asked: the headless host of tests, tools and apps that have no UI
/// thread. Callbacks run in the order posted, on the thread that calls <see cref="RunNext"/> or <see cref="RunUntilEmpty"/>.
/// </summary>
/// <remarks><see cref="SynchronizationContext.Post"/> may be called from any thread. <see cref="Send"/> runs the callback at once on the calling thread.</remarks>
public sealed class ManualSynchronizationContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly object _gate = new();

    /// <summary>The number of callbacks waiting.</summary>
    public int Pending
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count;
            }
        }
    }

    /// <inheritdoc />
    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        lock (_gate)
        {
            _queue.Enqueue((d, state));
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

    /// <summary>Runs the oldest waiting callback, with this context current. Returns false when none was waiting.</summary>
    public bool RunNext()
    {
        (SendOrPostCallback Callback, object? State) item;
        lock (_gate)
        {
            if (!_queue.TryDequeue(out item))
            {
                return false;
            }
        }
        SynchronizationContext? previous = Current;
        SetSynchronizationContext(this);
        try
        {
            item.Callback(item.State);
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
        return true;
    }

    /// <summary>Runs callbacks, including ones they post, until none is waiting or <paramref name="limit"/> have run.</summary>
    /// <param name="limit">The most callbacks to run; guards against a loop that posts forever.</param>
    /// <returns>The number that ran.</returns>
    public int RunUntilEmpty(int limit = 1_000_000)
    {
        int n = 0;
        while (n < limit && RunNext())
        {
            n++;
        }
        return n;
    }
}
