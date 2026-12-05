using System;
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
        var timer = new Timer(static s => ((Action)s!)(), callback, delay < TimeSpan.Zero ? TimeSpan.Zero : delay, Timeout.InfiniteTimeSpan);
        return new Handle(timer);
    }

    /// <inheritdoc />
    public IScheduledCallback RequestFrame(Action<double> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        IClock clock = _clock;
        var timer = new Timer(_ => callback(clock.MonotonicMilliseconds), null, FrameInterval, Timeout.InfiniteTimeSpan);
        return new Handle(timer);
    }

    private sealed class Handle(Timer timer) : IScheduledCallback
    {
        public void Dispose() => timer.Dispose();
    }
}
