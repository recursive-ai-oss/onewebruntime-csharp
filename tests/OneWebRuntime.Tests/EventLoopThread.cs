using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// Runs an async test body on one dedicated thread whose synchronization context runs every continuation there, as a host's event loop
/// does. Stream objects are single-threaded by contract, so a test that has two readers in flight needs this: on the default
/// scheduler the two continuations would run on different pool threads and race on the shared stream state.
/// </summary>
internal static class EventLoopThread
{
    /// <summary>Runs <paramref name="body"/> to completion on a fresh loop thread and returns its result.</summary>
    public static Task<T> Run<T>(Func<Task<T>> body)
    {
        TaskCompletionSource<T> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            using Context context = new();
            SynchronizationContext.SetSynchronizationContext(context);
            Task<T> task = body();
            task.ContinueWith(_ => context.Complete(), TaskScheduler.Default);
            context.Pump();
            task.ContinueWith(
                t =>
                {
                    if (t.IsFaulted) { done.SetException(t.Exception!.InnerExceptions); }
                    else if (t.IsCanceled) { done.SetCanceled(); }
                    else { done.SetResult(t.Result); }
                },
                TaskScheduler.Default);
        })
        {
            IsBackground = true,
        };
        thread.Start();
        return done.Task;
    }

    /// <summary>Runs <paramref name="body"/> on a fresh loop thread.</summary>
    public static Task Run(Func<Task> body) => Run(async () =>
    {
        await body();
        return 0;
    });

    private sealed class Context : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public override void Send(SendOrPostCallback d, object? state) => d(state);

        public void Complete() => _queue.CompleteAdding();

        public void Dispose() => _queue.Dispose();

        public void Pump()
        {
            foreach ((SendOrPostCallback d, object? s) in _queue.GetConsumingEnumerable())
            {
                d(s);
            }
        }
    }
}
