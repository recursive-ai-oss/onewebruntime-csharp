using System;
using System.Collections.Generic;
using System.Threading;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// The default <see cref="IScheduler"/>: one-shot timers for timeouts and a 60 Hz timer for frame requests, on the .NET timer queue.
/// Callbacks arrive on a thread-pool thread; the event loop's <c>QueueTask</c> is the thread-safe way back, which is all the timer and
/// animation-frame services do with them. The only place the engine's default host waits on real time.
/// </summary>
public sealed class SystemScheduler : IScheduler
{
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(1000.0 / 60);

    private readonly IClock _clock;

    // A System.Threading.Timer nothing refers to is collected and never fires, and callers drop the handles of frame requests and timeouts they
    // do not cancel. The scheduler holds each pending timer until it has fired or been disposed.
    private readonly HashSet<Timer> _pending = [];

    /// <summary>Creates a scheduler that stamps frames with <paramref name="clock"/>.</summary>
    /// <param name="clock">The clock whose monotonic reading is each frame's timestamp.</param>
    public SystemScheduler(IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <inheritdoc />
    public IScheduledCallback Schedule(TimeSpan delay, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return Start(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, _ => callback());
    }

    /// <inheritdoc />
    public IScheduledCallback RequestFrame(Action<double> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        IClock clock = _clock;
        return Start(FrameInterval, _ => callback(clock.MonotonicMilliseconds));
    }

    private Handle Start(TimeSpan due, Action<Timer> fire)
    {
        Timer? timer = null;
        var gate = new object();
        // The callback can run before the constructor returns on a busy pool; it waits on the gate for the timer variable.
        lock (gate)
        {
            timer = new Timer(_ =>
            {
                Timer self;
                lock (gate)
                {
                    self = timer!;
                }
                lock (_pending)
                {
                    _pending.Remove(self);
                }
                fire(self);
                self.Dispose();
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            lock (_pending)
            {
                _pending.Add(timer);
            }
            timer.Change(due, Timeout.InfiniteTimeSpan);
        }
        return new Handle(this, timer);
    }

    private sealed class Handle(SystemScheduler owner, Timer timer) : IScheduledCallback
    {
        public void Dispose()
        {
            lock (owner._pending)
            {
                owner._pending.Remove(timer);
            }
            timer.Dispose();
        }
    }
}
