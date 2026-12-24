using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The timers of <c>WindowOrWorkerGlobalScope</c> (HTML §8.6): <c>setTimeout</c>, <c>setInterval</c>, <c>clearTimeout</c> and
/// <c>clearInterval</c>. Waiting is the host scheduler's (<see cref="IScheduler"/>); when the time has passed a timer task is queued on
/// the loop's timer task source, which runs the callback.
/// </summary>
/// <remarks>
/// Timer nesting level (HTML §8.6 "timer initialisation steps"): a timer created inside a timer task nests one level deeper than that
/// task; from the sixth level up a timeout below 4 ms is raised to 4 ms. Handles are positive integers, unique for the life of the
/// service. Event-loop thread only.
/// </remarks>
public sealed class TimerService
{
    /// <summary>The most timers that may be waiting at once; a further <c>setTimeout</c> throws, so a script cannot grow the table without bound.</summary>
    public const int MaxActiveTimers = 1_000_000;

    private readonly HtmlEventLoop _loop;
    private readonly IScheduler _scheduler;
    private readonly Dictionary<int, Entry> _active = [];
    private int _lastId;

    /// <summary>Creates the service.</summary>
    /// <param name="loop">The loop the timer tasks are queued on.</param>
    /// <param name="scheduler">The host scheduler that waits for each timeout.</param>
    public TimerService(HtmlEventLoop loop, IScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(scheduler);
        _loop = loop;
        _scheduler = scheduler;
    }

    /// <summary>The number of timers waiting.</summary>
    public int ActiveCount => _active.Count;

    /// <summary>Starts a one-shot timer (<c>setTimeout</c>).</summary>
    /// <param name="callback">What to run when the timeout has passed.</param>
    /// <param name="timeoutMilliseconds">The delay in milliseconds; negative and NaN count as zero.</param>
    /// <returns>The handle for <see cref="Clear"/>.</returns>
    /// <exception cref="InvalidOperationException"><see cref="MaxActiveTimers"/> timers are already waiting.</exception>
    public int SetTimeout(Action callback, double timeoutMilliseconds) => Initialize(callback, timeoutMilliseconds, repeat: false, id: 0, previousNesting: -1);

    /// <summary>Starts a repeating timer (<c>setInterval</c>); each run schedules the next one after the callback returns.</summary>
    /// <param name="callback">What to run each time.</param>
    /// <param name="timeoutMilliseconds">The delay between runs in milliseconds; negative and NaN count as zero.</param>
    /// <returns>The handle for <see cref="Clear"/>.</returns>
    /// <exception cref="InvalidOperationException"><see cref="MaxActiveTimers"/> timers are already waiting.</exception>
    public int SetInterval(Action callback, double timeoutMilliseconds) => Initialize(callback, timeoutMilliseconds, repeat: true, id: 0, previousNesting: -1);

    /// <summary>Cancels every timer that is waiting: a worker that has stopped keeps none of the host scheduler's waits.</summary>
    public void ClearAll()
    {
        foreach (Entry e in _active.Values)
        {
            e.Wait?.Dispose();
        }

        _active.Clear();
    }

    /// <summary>Cancels a timer (<c>clearTimeout</c>, <c>clearInterval</c>). An unknown handle is ignored.</summary>
    /// <param name="handle">The handle a <c>Set…</c> call returned.</param>
    public void Clear(int handle)
    {
        if (_active.Remove(handle, out Entry? e))
        {
            e.Wait?.Dispose();
        }
    }

    // HTML §8.6 timer initialisation steps 7-11 and "run steps after a timeout".
    private int Initialize(Action callback, double timeout, bool repeat, int id, int previousNesting)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (id == 0)
        {
            if (_active.Count >= MaxActiveTimers)
            {
                throw new InvalidOperationException("Too many active timers.");
            }
            id = ++_lastId;
            if (_lastId == int.MaxValue)
            {
                _lastId = 0;
            }
        }
        int nesting = previousNesting >= 0 ? previousNesting : _loop.CurrentTimerNestingLevel;
        double ms = double.IsNaN(timeout) || timeout < 0 ? 0 : Math.Min(timeout, int.MaxValue);
        if (nesting > 5 && ms < 4)
        {
            ms = 4;
        }
        nesting++;
        var entry = new Entry(callback, repeat, timeout);
        _active[id] = entry;
        int handle = id;
        int level = nesting;
        entry.Wait = _scheduler.Schedule(TimeSpan.FromMilliseconds(ms), () => _loop.QueueTask(TaskSource.Timer, () => Fire(handle, entry, level), level));
        return handle;
    }

    private void Fire(int id, Entry entry, int nesting)
    {
        // The timer may have been cleared (or replaced after a clear and reuse) between the timeout and this task.
        if (!_active.TryGetValue(id, out Entry? current) || !ReferenceEquals(current, entry))
        {
            return;
        }
        if (!entry.Repeat)
        {
            _active.Remove(id);
            entry.Wait?.Dispose();
        }
        try
        {
            entry.Callback();
        }
        finally
        {
            // A repeating timer waits again only after its callback returned, and not when the callback cleared it.
            if (entry.Repeat && _active.TryGetValue(id, out Entry? still) && ReferenceEquals(still, entry))
            {
                entry.Wait?.Dispose();
                Initialize(entry.Callback, entry.Timeout, repeat: true, id, nesting);
            }
        }
    }

    private sealed class Entry(Action callback, bool repeat, double timeout)
    {
        public Action Callback { get; } = callback;

        public bool Repeat { get; } = repeat;

        public double Timeout { get; } = timeout;

        public IScheduledCallback? Wait { get; set; }
    }
}

/// <summary>
/// <c>requestAnimationFrame</c> and <c>cancelAnimationFrame</c> (HTML §8.9 "animation frames"). Callbacks run in the rendering update, in
/// the animation-frame step, in request order, each followed by a microtask checkpoint; a callback requested while they run waits for the
/// next frame.
/// </summary>
/// <remarks>Event-loop thread only.</remarks>
public sealed class AnimationFrameService : IRenderingStep
{
    private readonly HtmlEventLoop _loop;
    private readonly IScheduler _scheduler;
    private readonly List<(int Id, Action<double> Callback)> _callbacks = [];
    private readonly HashSet<int> _cancelled = [];
    private int _lastId;
    private bool _frameRequested;
    private bool _running;

    /// <summary>Creates the service and registers it with the loop's rendering steps.</summary>
    /// <param name="loop">The loop whose rendering update runs the callbacks.</param>
    /// <param name="scheduler">The host scheduler that says when the display wants a frame.</param>
    public AnimationFrameService(HtmlEventLoop loop, IScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(scheduler);
        _loop = loop;
        _scheduler = scheduler;
        loop.AddRenderingStep(this);
    }

    /// <inheritdoc />
    public RenderingStepKind Kind => RenderingStepKind.AnimationFrameCallbacks;

    /// <summary>The number of callbacks waiting for the next frame.</summary>
    public int PendingCount => _callbacks.Count;

    /// <summary>Asks for <paramref name="callback"/> to run before the next repaint.</summary>
    /// <param name="callback">Receives the frame's timestamp in milliseconds (a <c>DOMHighResTimeStamp</c>).</param>
    /// <returns>The handle for <see cref="Cancel"/>, a positive integer.</returns>
    public int Request(Action<double> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        int id = ++_lastId;
        if (_lastId == int.MaxValue)
        {
            _lastId = 0;
        }
        _callbacks.Add((id, callback));
        EnsureFrame();
        return id;
    }

    /// <summary>Cancels a request that has not run. An unknown handle is ignored.</summary>
    /// <param name="handle">The handle <see cref="Request"/> returned.</param>
    public void Cancel(int handle)
    {
        int i = _callbacks.FindIndex(c => c.Id == handle);
        if (i >= 0)
        {
            _callbacks.RemoveAt(i);
        }
        else if (_running)
        {
            _cancelled.Add(handle);
        }
    }

    private void EnsureFrame()
    {
        if (_frameRequested)
        {
            return;
        }
        _frameRequested = true;
        _ = _scheduler.RequestFrame(timestamp =>
        {
            // Only the frame that was asked for ends the request: an update someone else asked for runs the callbacks too, and asking again
            // for each would add a pending frame at every such update.
            _frameRequested = false;
            _loop.RenderingOpportunity(timestamp);
        });
    }

    /// <inheritdoc />
    public void Run(double timestamp)
    {
        // HTML "run the animation frame callbacks": the list as it was at the start; a callback cancelled meanwhile is skipped.
        var batch = _callbacks.ToArray();
        _callbacks.Clear();
        _cancelled.Clear();
        _running = true;
        // HTML "run the animation frame callbacks": the callback gets the frame time as a DOMHighResTimeStamp, relative to the time origin like performance.now().
        double frameTime = _loop.Environment?.RelativeToOrigin(timestamp) ?? timestamp;
        try
        {
            foreach (var (id, callback) in batch)
            {
                if (_cancelled.Contains(id))
                {
                    continue;
                }
                try
                {
                    callback(frameTime);
                }
                catch (Exception e)
                {
                    _loop.ReportException(ErrorReport.FromException(e));
                }
                _loop.Microtasks.PerformCheckpoint();
            }
        }
        finally
        {
            _running = false;
            _cancelled.Clear();
        }
        if (_callbacks.Count > 0)
        {
            EnsureFrame();
        }
    }
}

/// <summary>What <c>requestIdleCallback</c> hands its callback (HTML-adjacent: W3C Cooperative Scheduling of Background Tasks).</summary>
public partial class IdleDeadline
{
    private readonly IClock _clock = SystemClock.Instance;
    private readonly double _end;
    private readonly bool _didTimeout;

    internal IdleDeadline(IClock clock, double end, bool didTimeout)
        : this()
    {
        _clock = clock;
        _end = end;
        _didTimeout = didTimeout;
    }

    /// <summary>True when the callback runs because its timeout passed, not because the loop was idle.</summary>
    public virtual partial bool DidTimeout => _didTimeout;

    /// <summary>The milliseconds left in the idle period; zero when it is over, never more than 50.</summary>
    public virtual partial double TimeRemaining() => Math.Max(0, _end - _clock.MonotonicMilliseconds);
}

/// <summary>
/// <c>requestIdleCallback</c> and <c>cancelIdleCallback</c>, minimal as the Background Tasks specification asks: callbacks run in
/// idle-source tasks, which the loop runs only when it has no other task; an idle period lasts at most 50 ms; a callback with a
/// timeout runs as a timer task when the timeout passes first.
/// </summary>
/// <remarks>Event-loop thread only.</remarks>
public sealed class IdleCallbackService
{
    private const double MaxIdlePeriod = 50;

    private readonly HtmlEventLoop _loop;
    private readonly IClock _clock;
    private readonly IScheduler _scheduler;
    private readonly List<Pending> _pending = [];
    private int _lastId;
    private bool _idleQueued;

    /// <summary>Creates the service.</summary>
    /// <param name="loop">The loop.</param>
    /// <param name="clock">The host clock that measures the idle period.</param>
    /// <param name="scheduler">The host scheduler for callback timeouts.</param>
    public IdleCallbackService(HtmlEventLoop loop, IClock clock, IScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(scheduler);
        _loop = loop;
        _clock = clock;
        _scheduler = scheduler;
    }

    /// <summary>Asks for <paramref name="callback"/> to run when the loop is idle.</summary>
    /// <param name="callback">Receives the idle deadline.</param>
    /// <param name="timeoutMilliseconds">When positive, the callback runs by then even if the loop is busy.</param>
    /// <returns>The handle for <see cref="Cancel"/>.</returns>
    public int Request(Action<IdleDeadline> callback, double timeoutMilliseconds = 0)
    {
        ArgumentNullException.ThrowIfNull(callback);
        int id = ++_lastId;
        var p = new Pending(id, callback);
        _pending.Add(p);
        if (timeoutMilliseconds > 0)
        {
            p.Timeout = _scheduler.Schedule(TimeSpan.FromMilliseconds(timeoutMilliseconds), () => _loop.QueueTask(TaskSource.Timer, () => RunOne(p, timedOut: true)));
        }
        QueueIdle();
        return id;
    }

    /// <summary>Cancels a request that has not run. An unknown handle is ignored.</summary>
    /// <param name="handle">The handle <see cref="Request"/> returned.</param>
    public void Cancel(int handle)
    {
        int i = _pending.FindIndex(p => p.Id == handle);
        if (i >= 0)
        {
            _pending[i].Timeout?.Dispose();
            _pending.RemoveAt(i);
        }
    }

    private void QueueIdle()
    {
        if (_idleQueued || _pending.Count == 0)
        {
            return;
        }
        _idleQueued = true;
        _loop.QueueTask(TaskSource.Idle, RunIdlePeriod);
    }

    private void RunIdlePeriod()
    {
        _idleQueued = false;
        double end = _clock.MonotonicMilliseconds + MaxIdlePeriod;
        var batch = _pending.ToArray();
        foreach (Pending p in batch)
        {
            if (_clock.MonotonicMilliseconds >= end)
            {
                break;
            }
            if (_pending.Contains(p))
            {
                RunOne(p, timedOut: false, end);
            }
        }
        QueueIdle();
    }

    private void RunOne(Pending p, bool timedOut, double end = double.NaN)
    {
        if (!_pending.Remove(p))
        {
            return;
        }
        p.Timeout?.Dispose();
        double deadlineEnd = double.IsNaN(end) ? _clock.MonotonicMilliseconds : end;
        try
        {
            p.Callback(new IdleDeadline(_clock, deadlineEnd, timedOut));
        }
        catch (Exception e)
        {
            _loop.ReportException(ErrorReport.FromException(e));
        }
        _loop.Microtasks.PerformCheckpoint();
    }

    private sealed class Pending(int id, Action<IdleDeadline> callback)
    {
        public int Id { get; } = id;

        public Action<IdleDeadline> Callback { get; } = callback;

        public IScheduledCallback? Timeout { get; set; }
    }
}
