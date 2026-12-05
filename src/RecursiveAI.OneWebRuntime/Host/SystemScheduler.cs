using System;
using System.Collections.Concurrent;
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

    // A pending System.Threading.Timer that nothing references is finalized, which cancels it: a caller that drops the returned handle
    // (the frame request does) would then never get its callback. Each timer is rooted here from creation until it fires or is disposed.
    private static readonly ConcurrentDictionary<Timer, byte> s_pending = new();

    private readonly IClock _clock;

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
        Timer? timer = null;
        timer = new Timer(_ => { Release(timer!); callback(); }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        return Start(timer, delay < TimeSpan.Zero ? TimeSpan.Zero : delay);
    }

    /// <inheritdoc />
    public IScheduledCallback RequestFrame(Action<double> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        IClock clock = _clock;
        Timer? timer = null;
        timer = new Timer(_ => { Release(timer!); callback(clock.MonotonicMilliseconds); }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        return Start(timer, FrameInterval);
    }

    private static Handle Start(Timer timer, TimeSpan due)
    {
        s_pending[timer] = 0;
        timer.Change(due, Timeout.InfiniteTimeSpan);
        return new Handle(timer);
    }

    private static void Release(Timer timer) => s_pending.TryRemove(timer, out _);

    private sealed class Handle(Timer timer) : IScheduledCallback
    {
        public void Dispose()
        {
            Release(timer);
            timer.Dispose();
        }
    }
}
