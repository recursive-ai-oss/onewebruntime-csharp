using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>The time source of a page: wall-clock time for <c>Date</c> and a monotonic clock for <c>performance.now()</c> and timers.</summary>
public interface IClock
{
    /// <summary>The current wall-clock time in UTC.</summary>
    DateTimeOffset UtcNow { get; }

    /// <summary>A monotonic reading in milliseconds with sub-millisecond resolution. Only differences are meaningful (HR Time "current high resolution time").</summary>
    double MonotonicMilliseconds { get; }

    /// <summary>
    /// The IANA time zone that <c>Date</c>'s local-time methods, <c>getTimezoneOffset()</c> and <c>Intl.DateTimeFormat</c> use when no zone is named
    /// (ECMA-262 "LocalTime", ECMA-402 "DefaultTimeZone"). The offsets come from the engine's embedded time zone database, so the answer for one
    /// zone is the same on every machine. Default <c>UTC</c>.
    /// </summary>
    string TimeZoneId => "UTC";
}

/// <summary>A one-shot or repeating timer registration. Disposing cancels it; disposing twice is harmless.</summary>
public interface IScheduledCallback : IDisposable
{
}

/// <summary>
/// Runs callbacks after a delay on the host's terms. The engine's timers (<c>setTimeout</c>, <c>setInterval</c>) and its frame source
/// sit on it, so a test host can control time exactly. A callback must run on the host's synchronization context.
/// </summary>
public interface IScheduler
{
    /// <summary>Calls <paramref name="callback"/> once after <paramref name="delay"/> (zero or negative runs it as soon as the host can).</summary>
    IScheduledCallback Schedule(TimeSpan delay, Action callback);

    /// <summary>
    /// Calls <paramref name="callback"/> at the next rendering opportunity with the opportunity's monotonic time in milliseconds
    /// (HTML "rendering opportunity"; the source of <c>requestAnimationFrame</c>).
    /// </summary>
    IScheduledCallback RequestFrame(Action<double> callback);
}

// A scheduler that can tell a wait that keeps an eye on something which may never happen from one the page is waiting on: a host that runs
// a page until nothing is left to do does not count the first.
internal interface IBackgroundScheduler : IScheduler
{
    IScheduledCallback ScheduleInBackground(TimeSpan delay, Action callback);
}

/// <summary>The system clock. The only place in the engine that reads real time.</summary>
public sealed class SystemClock : IClock
{
    /// <summary>The shared instance.</summary>
    public static SystemClock Instance { get; } = new();

    /// <inheritdoc />
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    /// <inheritdoc />
    public double MonotonicMilliseconds => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// <summary>
    /// The same clock reading local time in the machine's zone (as an IANA id; <c>UTC</c> when the operating system's zone has no IANA name), the way a
    /// browser does. <see cref="Instance"/> keeps <c>UTC</c> so a page behaves the same on every machine.
    /// </summary>
    public static SystemClock Local { get; } = new(LocalZone());

    /// <summary>Creates a system clock whose local time is read in <paramref name="timeZoneId"/>.</summary>
    /// <param name="timeZoneId">An IANA time zone id. Default <c>UTC</c>.</param>
    public SystemClock(string timeZoneId = "UTC") => TimeZoneId = timeZoneId;

    /// <inheritdoc />
    public string TimeZoneId { get; }

    private static string LocalZone()
    {
        TimeZoneInfo local = TimeZoneInfo.Local;
        if (local.HasIanaId)
        {
            return local.Id;
        }

        return TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id, out string? iana) ? iana : "UTC";
    }
}

/// <summary>
/// A clock and scheduler that only move when told to: <see cref="Advance"/> runs every callback that has come due, in due-time order and,
/// for equal times, in the order they were scheduled. Frame callbacks run on <see cref="RunFrame"/>. Deterministic; used by tests and
/// by hosts that render offscreen.
/// </summary>
public sealed class ManualClock : IClock, IScheduler, IBackgroundScheduler
{
    // Workers wait on this clock from their own threads while the page advances it, so every list and the reading are guarded; callbacks run outside the lock.
    private readonly object _gate = new();
    private readonly List<Entry> _timers = [];
    private readonly List<FrameEntry> _frames = [];
    private long _sequence;
    private double _now;

    /// <summary>Creates a clock at <paramref name="start"/> UTC with the monotonic reading at zero.</summary>
    public ManualClock(DateTimeOffset start) => Start = start;

    /// <inheritdoc />
    public DateTimeOffset UtcNow => Start.AddMilliseconds(MonotonicMilliseconds);

    /// <summary>The wall-clock time the clock started at.</summary>
    public DateTimeOffset Start { get; }

    /// <summary>The IANA time zone local time is read in. Default <c>UTC</c>.</summary>
    public string TimeZoneId { get; init; } = "UTC";

    /// <inheritdoc />
    public double MonotonicMilliseconds
    {
        get
        {
            lock (_gate)
            {
                return _now;
            }
        }
    }

    /// <inheritdoc />
    public IScheduledCallback Schedule(TimeSpan delay, Action callback) => Add(delay, callback, background: false);

    IScheduledCallback IBackgroundScheduler.ScheduleInBackground(TimeSpan delay, Action callback) => Add(delay, callback, background: true);

    private Handle Add(TimeSpan delay, Action callback, bool background)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (_gate)
        {
            var entry = new Entry(_now + Math.Max(0, delay.TotalMilliseconds), _sequence++, callback, background);
            _timers.Add(entry);
            return new Handle(() =>
            {
                lock (_gate)
                {
                    _timers.Remove(entry);
                }
            });
        }
    }

    /// <inheritdoc />
    public IScheduledCallback RequestFrame(Action<double> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (_gate)
        {
            var entry = new FrameEntry(callback);
            _frames.Add(entry);
            return new Handle(() =>
            {
                lock (_gate)
                {
                    _frames.Remove(entry);
                }
            });
        }
    }

    /// <summary>The due time, in monotonic milliseconds, of the earliest timer that has not run, or null when none waits. A poll of something that may never happen, such as a stalled media player, runs as time passes but is not counted. Lets a host that drives the clock jump to the next event.</summary>
    public double? NextTimerDue
    {
        get
        {
            lock (_gate)
            {
                double? due = null;
                foreach (var e in _timers)
                {
                    if (!e.Background && (due is null || e.Due < due))
                    {
                        due = e.Due;
                    }
                }

                return due;
            }
        }
    }

    /// <summary>True when a frame callback waits for <see cref="RunFrame"/>.</summary>
    public bool HasPendingFrames
    {
        get
        {
            lock (_gate)
            {
                return _frames.Count > 0;
            }
        }
    }

    /// <summary>Moves time forward and runs every timer that comes due, each at its own due time. Timers a callback schedules inside the window run too.</summary>
    public void Advance(TimeSpan by)
    {
        double target;
        lock (_gate)
        {
            target = _now + by.TotalMilliseconds;
        }

        while (true)
        {
            Entry? next = null;
            lock (_gate)
            {
                foreach (var e in _timers)
                {
                    if (e.Due <= target && (next is null || e.Due < next.Due || (e.Due == next.Due && e.Sequence < next.Sequence)))
                    {
                        next = e;
                    }
                }

                if (next is null)
                {
                    break;
                }

                _timers.Remove(next);
                _now = Math.Max(_now, next.Due);
            }

            next.Callback();
        }

        lock (_gate)
        {
            _now = target;
        }
    }

    /// <summary>Runs the frame callbacks registered so far with the current monotonic time. Callbacks registered while it runs wait for the next frame.</summary>
    public void RunFrame()
    {
        FrameEntry[] batch;
        double now;
        lock (_gate)
        {
            batch = [.. _frames];
            _frames.Clear();
            now = _now;
        }

        foreach (var f in batch)
        {
            f.Callback(now);
        }
    }

    private sealed record Entry(double Due, long Sequence, Action Callback, bool Background);

    private sealed record FrameEntry(Action<double> Callback);

    private sealed class Handle(Action cancel) : IScheduledCallback
    {
        public void Dispose() => cancel();
    }
}
