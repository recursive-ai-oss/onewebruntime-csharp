using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Bindings;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Scheduling
{
    /// <summary>
    /// <c>Scheduler</c> (Prioritized Task Scheduling): tasks posted here run one per task of the event loop, the highest priority first,
    /// a continuation before a new task of its priority, and in the order posted within that. They take turns with the loop's other tasks.
    /// </summary>
    /// <remarks>
    /// <c>yield</c> takes the priority and signal of the <c>postTask</c> callback that is running when it is called. After that callback
    /// has awaited something, a <c>yield</c> has the default priority.
    /// </remarks>
    public partial class Scheduler
    {
        private sealed class Posted : IComparable<Posted>
        {
            public required long Order;
            public required bool Continuation;
            public TaskPriority Fixed;

            // The signal whose priority the task follows, when it was not posted with one of its own.
            public TaskSignal? Follows;
            public AbortSignal? Signal;
            public required Action Run;
            public required Action<Exception> Fail;
            public int Rank;

            public void Rerank() => Rank = ((Follows?.Priority ?? Fixed) switch { TaskPriority.UserBlocking => 2, TaskPriority.UserVisible => 1, _ => 0 } * 2) + (Continuation ? 1 : 0);

            // Least first is next to run.
            public int CompareTo(Posted? other) => other!.Rank != Rank ? other.Rank.CompareTo(Rank) : Order.CompareTo(other.Order);
        }

        private readonly ScriptingContext? _context;
        private readonly SortedSet<Posted> _ready = [];
        private long _posted;
        private Posted? _running;

        internal Scheduler(ScriptingContext context)
            : this() => _context = context;

        private ScriptingContext Context => _context ?? throw new InvalidOperationException("This Scheduler has no environment.");

        /// <summary><c>postTask(callback, options)</c>: what the callback returns, once it has run.</summary>
        public virtual partial Task<object?> PostTask(SchedulerPostTaskCallback callback, SchedulerPostTaskOptions? options)
        {
            ArgumentNullException.ThrowIfNull(callback);
            var done = new TaskCompletionSource<object?>(ImmediatePromiseState.Instance);
            AbortSignal? signal = options?.Signal;
            if (signal is { Aborted: true })
            {
                done.SetException(Reason(signal));
                return done.Task;
            }

            var task = new Posted
            {
                Order = ++_posted,
                Continuation = false,
                Fixed = options?.Priority ?? TaskPriority.UserVisible,
                Follows = options?.Priority is null ? signal as TaskSignal : null,
                Signal = signal,
                Run = () =>
                {
                    try
                    {
                        done.TrySetResult(callback());
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        done.TrySetException(e);
                    }
                },
                Fail = e => done.TrySetException(e),
            };
            WatchAbort(task);
            ulong delay = options?.Delay ?? 0;
            if (delay == 0)
            {
                Ready(task);
            }
            else
            {
                var clock = Context.Environment.Scheduler ?? Context.Host.Scheduler ?? throw new InvalidOperationException("The host has no scheduler; a delayed task needs one.");
                clock.Schedule(TimeSpan.FromMilliseconds(Math.Min(delay, int.MaxValue)), () =>
                {
                    if (!done.Task.IsCompleted)
                    {
                        Ready(task);
                    }
                });
            }

            return done.Task;
        }

        /// <summary><c>yield()</c>: resolves in a task of its own, ahead of new tasks of the same priority.</summary>
        public virtual partial Task Yield()
        {
            var done = new TaskCompletionSource(ImmediatePromiseState.Instance);
            Posted? from = _running;
            if (from?.Signal is { Aborted: true } aborted)
            {
                done.SetException(Reason(aborted));
                return done.Task;
            }

            var task = new Posted
            {
                Order = ++_posted,
                Continuation = true,
                Fixed = from?.Fixed ?? TaskPriority.UserVisible,
                Follows = from?.Follows,
                Signal = from?.Signal,
                Run = () => done.TrySetResult(),
                Fail = e => done.TrySetException(e),
            };
            WatchAbort(task);
            Ready(task);
            return done.Task;
        }

        private Exception Reason(AbortSignal signal) =>
            signal.Reason switch
            {
                Exception e => e,
                OneEcma.JsValue v => new JsRejectedException(v, "The task was aborted."),
                var other => new JsRejectedException(Out.Any(Context.Realm, other), "The task was aborted."),
            };

        private void WatchAbort(Posted task)
        {
            if (task.Signal is not { } signal)
            {
                return;
            }

            signal.AddAlgorithm(() =>
            {
                _ready.Remove(task);
                task.Fail(Reason(signal));
            });
        }

        private void Ready(Posted task)
        {
            task.Follows?.FollowedBy(this);
            task.Rerank();
            _ready.Add(task);
            Context.Loop.QueueTask(TaskSource.Miscellaneous, RunNext);
        }

        private void RunNext()
        {
            if (_ready.Min is not { } next)
            {
                return;
            }

            _ready.Remove(next);
            Posted? outer = _running;
            _running = next;
            try
            {
                next.Run();
            }
            finally
            {
                _running = outer;
            }
        }

        // A followed signal changed its priority: the tasks waiting are put in their new places.
        internal void Reorder()
        {
            var all = new List<Posted>(_ready);
            _ready.Clear();
            foreach (Posted task in all)
            {
                task.Rerank();
                _ready.Add(task);
            }
        }
    }

    /// <summary><c>TaskSignal</c> (Prioritized Task Scheduling): an abort signal that also carries a priority.</summary>
    public partial class TaskSignal
    {
        private TaskPriority _priority = TaskPriority.UserVisible;
        private List<Scheduler>? _schedulers;
        private List<WeakReference<TaskSignal>>? _followers;
        private bool _changing;
        private TaskSignal? _root;

        internal static TaskSignal Make(DomHost? context, TaskPriority priority)
        {
            var signal = new TaskSignal { _priority = priority };
            signal.Attach(context);
            return signal;
        }

        /// <summary><c>priority</c>.</summary>
        public virtual partial TaskPriority Priority => _priority;

        /// <summary><c>TaskSignal.any(signals)</c>: without it, the call would reach <see cref="AbortSignal.Any"/>.</summary>
        public static new TaskSignal Any(IReadOnlyList<AbortSignal> signals) => Any(signals, null);

        /// <summary><c>TaskSignal.any(signals, init)</c>: aborts with any of the signals; its priority is the one given, or follows a signal's.</summary>
        public static partial TaskSignal Any(IReadOnlyList<AbortSignal> signals, TaskSignalAnyInit? init)
        {
            ArgumentNullException.ThrowIfNull(signals);
            var priority = init?.Priority ?? TaskPriority.UserVisible;
            var result = Make(DomHost.Current, priority.Is1 ? priority.As1() : priority.As2()._priority);
            MakeDependent(result, signals);
            if (priority.Is2)
            {
                TaskSignal root = priority.As2()._root ?? priority.As2();
                result._root = root;
                (root._followers ??= []).Add(new WeakReference<TaskSignal>(result));
            }

            return result;
        }

        internal void FollowedBy(Scheduler scheduler)
        {
            _schedulers ??= [];
            if (!_schedulers.Contains(scheduler))
            {
                _schedulers.Add(scheduler);
            }
        }

        internal void ChangePriority(TaskPriority priority)
        {
            if (_changing)
            {
                throw new DomException("The priority is already changing.", "NotAllowedError");
            }

            if (priority == _priority)
            {
                return;
            }

            _changing = true;
            try
            {
                TaskPriority previous = _priority;
                _priority = priority;
                _schedulers?.ForEach(static s => s.Reorder());
                var change = new TaskPriorityChangeEvent("prioritychange", new TaskPriorityChangeEventInit { PreviousPriority = previous });
                DispatchEvent(change);
                foreach (var follower in _followers?.ToArray() ?? [])
                {
                    if (follower.TryGetTarget(out TaskSignal? signal))
                    {
                        signal.ChangePriority(priority);
                    }
                }
            }
            finally
            {
                _changing = false;
            }
        }
    }

    /// <summary><c>TaskController</c> (Prioritized Task Scheduling).</summary>
    public partial class TaskController
    {
        private partial void Construct(TaskControllerInit? init) => UseSignal(TaskSignal.Make(DomHost.Current, init?.Priority ?? TaskPriority.UserVisible));

        /// <summary><c>setPriority(priority)</c>.</summary>
        public virtual partial void SetPriority(TaskPriority priority) => ((TaskSignal)Signal).ChangePriority(priority);
    }

    /// <summary><c>TaskPriorityChangeEvent</c> (Prioritized Task Scheduling).</summary>
    public partial class TaskPriorityChangeEvent
    {
        private TaskPriority _previous;

        private partial void Construct(string type, TaskPriorityChangeEventInit priorityChangeEventInitDict)
        {
            ArgumentNullException.ThrowIfNull(type);
            ArgumentNullException.ThrowIfNull(priorityChangeEventInitDict);
            Inner = new OneHtml.Events.DomEvent(type, priorityChangeEventInitDict.Bubbles, priorityChangeEventInitDict.Cancelable, priorityChangeEventInitDict.Composed);
            Inner.HostData = this;
            _previous = priorityChangeEventInitDict.PreviousPriority;
        }

        /// <summary><c>previousPriority</c>.</summary>
        public virtual partial TaskPriority PreviousPriority => _previous;
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Window
    {
        private Scheduling.Scheduler? _scheduler;

        /// <summary><c>scheduler</c>.</summary>
        public virtual partial Scheduling.Scheduler Scheduler => _scheduler ??= new Scheduling.Scheduler(Scripting);
    }

    public partial class WorkerGlobalScope
    {
        private Scheduling.Scheduler? _scheduler;

        /// <summary><c>scheduler</c>.</summary>
        public virtual partial Scheduling.Scheduler Scheduler => _scheduler ??= new Scheduling.Scheduler(Scripting);
    }
}
