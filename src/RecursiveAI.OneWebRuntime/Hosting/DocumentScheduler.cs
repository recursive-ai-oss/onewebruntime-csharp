using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Hosting;

// The host scheduler as one document uses it. A wait that is still pending holds its callback, and through it the document, so everything the
// document asked for is withdrawn when it is unloaded (HTML "unloading document cleanup steps": timers and the like are cleared).
internal sealed class DocumentScheduler(IScheduler host) : IBackgroundScheduler
{
    private readonly HashSet<Wait> _waits = [];
    private bool _closed;

    public IScheduledCallback Schedule(TimeSpan delay, Action callback) => Schedule(delay, callback, background: false);

    public IScheduledCallback ScheduleInBackground(TimeSpan delay, Action callback) => Schedule(delay, callback, background: true);

    private Wait Schedule(TimeSpan delay, Action callback, bool background)
    {
        var wait = new Wait(this);
        Action run = () =>
        {
            wait.Finished();
            callback();
        };
        return Start(wait, () => background && host is IBackgroundScheduler idle ? idle.ScheduleInBackground(delay, run) : host.Schedule(delay, run));
    }

    public IScheduledCallback RequestFrame(Action<double> callback)
    {
        var wait = new Wait(this);
        return Start(wait, () => host.RequestFrame(timestamp =>
        {
            wait.Finished();
            callback(timestamp);
        }));
    }

    internal void Close()
    {
        Wait[] waits;
        lock (_waits)
        {
            _closed = true;
            waits = [.. _waits];
            _waits.Clear();
        }

        foreach (Wait wait in waits)
        {
            wait.Inner?.Dispose();
        }
    }

    private Wait Start(Wait wait, Func<IScheduledCallback> start)
    {
        lock (_waits)
        {
            if (_closed)
            {
                return wait;
            }

            _waits.Add(wait);
        }

        // Outside the lock: a host may run the callback before this returns.
        wait.Inner = start();
        return wait;
    }

    private sealed class Wait(DocumentScheduler owner) : IScheduledCallback
    {
        internal IScheduledCallback? Inner { get; set; }

        internal void Finished()
        {
            lock (owner._waits)
            {
                owner._waits.Remove(this);
            }
        }

        public void Dispose()
        {
            Finished();
            Inner?.Dispose();
        }
    }
}
