using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Streams;

/// <summary>
/// A script rejection reason that is not an exception: the stream algorithms store and pass arbitrary values as errors, and a rejected
/// <see cref="Task"/> from the public API carries such a value in this exception.
/// </summary>
public sealed class StreamRejectedException : Exception
{
    /// <summary>Creates the exception for a rejection value.</summary>
    public StreamRejectedException(object? reason)
        : base("The stream was rejected with " + (reason?.ToString() ?? "undefined") + ".")
    {
        Reason = reason;
    }

    /// <summary>The value the promise was rejected with.</summary>
    public object? Reason { get; }
}

/// <summary>
/// The promise the Streams Standard's algorithms are written against: reactions run as microtasks, in order, so "upon fulfillment of"
/// has the ordering the specification (and so a browser) has. At the public API a <see cref="StreamPromise"/> becomes a
/// <see cref="Task"/>. Threading: event-loop thread only.
/// </summary>
internal sealed class StreamPromise
{
    private enum State
    {
        Pending,
        Fulfilled,
        Rejected,
    }

    private State _state;
    private bool _handled;
    private object? _value;
    private List<(Action<object?>? OnFulfilled, Action<object?>? OnRejected)>? _reactions;

    /// <summary>Whether a rejection of this promise has been marked as handled.</summary>
    internal bool IsHandled => _handled;

    /// <summary>Whether the promise is still pending.</summary>
    internal bool IsPending => _state == State.Pending;

    /// <summary>Whether the promise is fulfilled.</summary>
    internal bool IsFulfilled => _state == State.Fulfilled;

    /// <summary>Whether the promise is rejected.</summary>
    internal bool IsRejected => _state == State.Rejected;

    /// <summary>The fulfillment value or rejection reason.</summary>
    internal object? Value => _value;

    /// <summary>A new pending promise.</summary>
    internal static StreamPromise Create() => new();

    /// <summary>A promise fulfilled with <paramref name="value"/>.</summary>
    internal static StreamPromise Resolved(object? value = null)
    {
        StreamPromise p = new() { _state = State.Fulfilled, _value = value };
        return p;
    }

    /// <summary>A promise rejected with <paramref name="reason"/>.</summary>
    internal static StreamPromise Rejected(object? reason) => new() { _state = State.Rejected, _value = reason };

    /// <summary>Fulfills a pending promise; later calls do nothing. A <see cref="Task"/> value is followed instead.</summary>
    internal void Resolve(object? value)
    {
        if (_state != State.Pending)
        {
            return;
        }

        if (value is StreamPromise other)
        {
            other.React(Resolve, Reject);
            return;
        }

        if (value is Task task)
        {
            FollowTask(task, this);
            return;
        }

        _state = State.Fulfilled;
        _value = value;
        Flush();
    }

    /// <summary>Rejects a pending promise; later calls do nothing.</summary>
    internal void Reject(object? reason)
    {
        if (_state != State.Pending)
        {
            return;
        }

        _state = State.Rejected;
        _value = reason;
        Flush();
    }

    /// <summary>Converts the result of a user callback (null, a value or a <see cref="Task"/>) into a promise.</summary>
    internal static StreamPromise FromTask(Task? task)
    {
        StreamPromise p = Create();
        if (task is null)
        {
            p.Resolve(null);
        }
        else
        {
            FollowTask(task, p);
        }

        return p;
    }

    private static void FollowTask(Task task, StreamPromise target)
    {
        if (task.IsCompleted)
        {
            Settle(task, target);
            return;
        }

        WebContext context = WebContext.Current;
        task.ContinueWith(
            t =>
            {
                if (ReferenceEquals(WebContext.Entered, context))
                {
                    // Completed on the loop thread, inside a reaction job (a script promise the callback returned): settle in that job,
                    // so the stream's own reactions follow in the standard's order and no task or timer runs in between.
                    Settle(t, target);
                }
                else
                {
                    context.QueueTask(Hosting.TaskSource.Miscellaneous, () => Settle(t, target));
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void Settle(Task task, StreamPromise target)
    {
        if (task.IsCanceled)
        {
            target.Reject(new OperationCanceledException());
        }
        else if (task.IsFaulted)
        {
            Exception e = task.Exception!.InnerException ?? task.Exception;
            target.Reject(e is StreamRejectedException r ? r.Reason : e);
        }
        else
        {
            target.Resolve(task is Task<object?> typed ? typed.Result : null);
        }
    }

    /// <summary>Registers reactions that run as microtasks once the promise settles. Either may be null.</summary>
    internal void React(Action<object?>? onFulfilled, Action<object?>? onRejected)
    {
        if (_state == State.Pending)
        {
            (_reactions ??= []).Add((onFulfilled, onRejected));
            return;
        }

        Action<object?>? run = _state == State.Fulfilled ? onFulfilled : onRejected;
        if (run is not null)
        {
            object? v = _value;
            Microtasks.Enqueue(() => run(v));
        }
    }

    /// <summary>"Upon fulfillment of promise": runs <paramref name="onFulfilled"/>; the returned promise settles with its outcome.</summary>
    internal StreamPromise Then(Func<object?, object?>? onFulfilled, Func<object?, object?>? onRejected = null)
    {
        StreamPromise result = Create();
        React(
            v => Run(onFulfilled, v, result, true),
            e => Run(onRejected, e, result, false));
        return result;
    }

    private static void Run(Func<object?, object?>? handler, object? arg, StreamPromise result, bool fulfilled)
    {
        if (handler is null)
        {
            if (fulfilled)
            {
                result.Resolve(arg);
            }
            else
            {
                result.Reject(arg);
            }

            return;
        }

        try
        {
            result.Resolve(handler(arg));
        }
        catch (Exception e)
        {
            result.Reject(e);
        }
    }

    /// <summary>"Upon fulfillment": a convenience for actions with no result.</summary>
    internal void UponFulfillment(Action<object?> action) => React(action, null);

    /// <summary>"Upon rejection".</summary>
    internal void UponRejection(Action<object?> action) => React(null, action);

    /// <summary>Marks the promise as handled, so a rejection nobody observes is not an error (<see cref="IsHandled"/>).</summary>
    internal void MarkAsHandled() => _handled = true;

    private void Flush()
    {
        List<(Action<object?>? OnFulfilled, Action<object?>? OnRejected)>? reactions = _reactions;
        _reactions = null;
        if (reactions is null)
        {
            return;
        }

        foreach ((Action<object?>? f, Action<object?>? r) in reactions)
        {
            Action<object?>? run = _state == State.Fulfilled ? f : r;
            if (run is not null)
            {
                object? v = _value;
                Microtasks.Enqueue(() => run(v));
            }
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Task, StreamPromise> s_origins = new();

    /// <summary>The promise a task from <see cref="ToTask()"/> stands for, so the script bridge can follow the promise itself.</summary>
    internal static bool TryGetOrigin(Task task, out StreamPromise? origin) => s_origins.TryGetValue(task, out origin);

    private Task<object?>? _task;

    /// <summary>A task that completes when the promise settles. Completion continuations are never run inline. One task stands for the promise, so a script sees one promise for it.</summary>
    internal Task<object?> ToTask()
    {
        if (_task is { } existing)
        {
            return existing;
        }

        TaskCompletionSource<object?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        React(
            v => tcs.TrySetResult(v),
            e => tcs.TrySetException(e as Exception ?? new StreamRejectedException(e)));
        s_origins.Add(tcs.Task, this);
        return _task = tcs.Task;
    }

    /// <summary>A non-generic task that completes when the promise settles.</summary>
    internal Task ToVoidTask() => ToTask();

    /// <summary>A typed task; the fulfillment value must be a <typeparamref name="T"/>.</summary>
    internal Task<T> ToTask<T>()
    {
        TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        React(
            v => tcs.TrySetResult((T)v!),
            e => tcs.TrySetException(e as Exception ?? new StreamRejectedException(e)));
        s_origins.Add(tcs.Task, this);
        return tcs.Task;
    }
}

/// <summary>
/// The microtask queue of stream algorithms. With an event loop the jobs join the loop's microtask queue, so they interleave with script
/// promise jobs in spec order. Without one, jobs queue here and run when the outermost public call returns, which is the checkpoint a
/// script stack going empty would give.
/// </summary>
internal static class Microtasks
{
    [ThreadStatic]
    private static Queue<Action>? s_queue;

    [ThreadStatic]
    private static int s_depth;

    /// <summary>Queues a job.</summary>
    internal static void Enqueue(Action job)
    {
        WebContext context = WebContext.Current;
        if (context.Loop is not null)
        {
            context.Loop.QueueMicrotask(job);
            return;
        }

        (s_queue ??= new Queue<Action>()).Enqueue(job);
        if (s_depth == 0)
        {
            Drain();
        }
    }

    /// <summary>Runs <paramref name="body"/> as one public API call: jobs queued while it runs execute after it returns (when it is the outermost call).</summary>
    internal static T Call<T>(Func<T> body)
    {
        s_depth++;
        try
        {
            return body();
        }
        finally
        {
            s_depth--;
            if (s_depth == 0)
            {
                Drain();
            }
        }
    }

    /// <summary>A call with no result.</summary>
    internal static void Call(Action body) => Call(() =>
    {
        body();
        return 0;
    });

    private static void Drain()
    {
        Queue<Action>? q = s_queue;
        if (q is null)
        {
            return;
        }

        s_depth++;
        try
        {
            while (q.Count > 0)
            {
                q.Dequeue()();
            }
        }
        finally
        {
            s_depth--;
        }
    }
}
