using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// The HTML event loop (HTML §8.1.7) on a host <see cref="SynchronizationContext"/>. See <see cref="IEventLoop"/> for the model.
/// </summary>
/// <remarks>
/// <para><b>Picking a task.</b> Each task source has its own first-in-first-out queue. The loop takes the user-interaction queue first;
/// otherwise the task that was queued earliest across all other queues (so no source starves another and tasks of different sources keep
/// their queuing order); idle-source tasks run only when nothing else waits.</para>
/// <para><b>One turn.</b> The host context is asked to run one turn at a time: a turn runs one task, performs a microtask checkpoint and
/// commits once. Between turns the host runs whatever else it has, so a C# continuation interleaves with the loop's tasks.</para>
/// <para><b>Commits.</b> Every task commits exactly once, after its steps and its microtask checkpoint. A checkpoint outside a task (a
/// promise settled from C# on the host thread) commits once, and only when it had work. Rendering updates commit once before style and
/// layout when animation frame callbacks changed the tree, and once at the end of the task.</para>
/// <para><b>Threading.</b> <see cref="QueueTask(TaskSource, Action)"/> is safe from any thread. Everything else runs on the loop thread.</para>
/// </remarks>
public sealed class HtmlEventLoop : IEventLoop
{
    private const int SourceCount = (int)TaskSource.Rendering + 1;

    // One queue after those of the task sources, for work a browser gives a low priority.
    private const int LowPriority = SourceCount;

    // The queue of network answers that wait for the document to load (QueueBehindLoadTask), and the tasks taken past it.
    private const int BehindLoad = SourceCount + 1;
    private int _behindPassedOver;

    // A page that always has a task waiting must not hold low priority work back for long. Startup chains (a few messages, database
    // reads) are short; a scheduler that posts itself a message until a script has run (a suspended render retrying) is not, and
    // each of its turns costs a whole pass.
    private const int LowPriorityPatience = 64;
    private int _passedOver;
    private long _lowSince;

    private readonly SynchronizationContext _host;
    private readonly LoopContext _context;
    private readonly MicrotaskQueue _microtasks;
    private readonly object _gate = new();
    private readonly Queue<(long Sequence, Action Steps, int Nesting)>[] _queues = new Queue<(long, Action, int)>[SourceCount + 2];
    private readonly List<ICommitParticipant> _participants = [];
    private readonly List<IRenderingStep> _steps = [];
    private readonly List<RejectionRecord> _aboutToNotify = [];
    private readonly ConditionalWeakTable<JsObject, RejectionRecord> _outstanding = new();
    private long _sequence;
    private bool _pumpPosted;
    private bool _checkpointPosted;
    private bool _commitDue;
    private bool _reporting;
    private int _commits;

    /// <summary>Creates a loop that runs on <paramref name="host"/>.</summary>
    /// <param name="host">The host's context: where the loop's turns are posted. Its thread is the loop thread.</param>
    /// <param name="console">Where reported errors are written; null discards them.</param>
    public HtmlEventLoop(SynchronizationContext host, IConsoleSink? console = null)
        : this(host, console, null)
    {
    }

    // Loops of documents that share an engine share its microtask queue.
    internal HtmlEventLoop(SynchronizationContext host, IConsoleSink? console, MicrotaskQueue? microtasks)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        Console = console ?? DiscardConsole.Instance;
        _context = new LoopContext(this);
        _microtasks = microtasks ?? new MicrotaskQueue();
        _microtasks.Join(this);
        for (int i = 0; i < _queues.Length; i++)
        {
            _queues[i] = new Queue<(long, Action, int)>();
        }
    }

    /// <summary>Where reported errors and unhandled rejections are written.</summary>
    public IConsoleSink Console { get; set; }

    /// <summary>
    /// The global object's event target: <c>error</c>, <c>unhandledrejection</c> and <c>rejectionhandled</c> events are fired at it. Null
    /// until a window exists; reports then go straight to the console.
    /// </summary>
    public HostEventTarget? GlobalTarget { get; set; }

    /// <summary>
    /// Called when a task, microtask or callback ends with an exception that nothing else handles, after the <c>error</c> event and
    /// console. For tests and hosts that want to fail fast; null by default.
    /// </summary>
    public Action<ErrorReport>? ExceptionObserver { get; set; }

    /// <summary>
    /// Called, after the console write, with an exception report that no <c>error</c> listener cancelled. A worker's loop uses it to pass the
    /// error on to the <c>Worker</c> object that owns it (HTML §10.2.5 "report an error" for workers, step 4).
    /// </summary>
    internal Action<ErrorReport>? UnhandledErrorHook { get; set; }

    /// <summary>
    /// The context that C# <c>await</c> continuations should resume on: posting to it queues a task of source
    /// <see cref="TaskSource.Miscellaneous"/>, so the continuation runs with a microtask checkpoint and a commit after it. It is current
    /// while a task runs, so an <c>await</c> inside a task captures it.
    /// </summary>
    public SynchronizationContext Context => _context;

    /// <summary>The host context the loop's turns are posted to.</summary>
    public SynchronizationContext HostContext => _host;

    /// <inheritdoc />
    public IMicrotasks Microtasks => _microtasks;

    internal MicrotaskQueue MicrotaskQueue => _microtasks;

    /// <inheritdoc />
    public bool IsRunningTask { get; private set; }

    /// <summary>The timer nesting level of the task that is running (zero when it is not a timer task or nothing runs).</summary>
    public int CurrentTimerNestingLevel { get; private set; }

    /// <summary>The number of times the commit participants have been called: once per task, once per checkpoint that had work.</summary>
    public int CommitCount => _commits;

    /// <summary>The number of tasks that have started running; a task and the checkpoint after it share one value.</summary>
    public long TasksRun { get; private set; }

    /// <summary>
    /// How long, in real time, one task with its microtask checkpoint and commit may run before the loop stops the script, as a browser does
    /// with an unresponsive page (HTML §8.1.7.3 says nothing about it). A timer thread then interrupts the script engine: the running script
    /// ends with a stop script cannot catch, the loop drops the microtasks still queued, reports the stop to the console and the
    /// <see cref="ExceptionObserver"/> without firing an <c>error</c> event (a handler could run away again), and carries on with the next task.
    /// <see cref="TimeSpan.Zero"/> (the default) turns the watchdog off. Real time, not the host clock: a manual clock does not move while script runs.
    /// Set it before the page runs; reading and writing it is for the loop thread.
    /// </summary>
    public TimeSpan ScriptTimeout { get; set; }

    /// <summary>How many times the watchdog (or the engine's termination) has stopped script since the loop was made.</summary>
    public long ScriptStops { get; private set; }

    /// <summary>The number of tasks waiting in all queues.</summary>
    public int PendingTasks
    {
        get
        {
            lock (_gate)
            {
                int n = 0;
                foreach (Queue<(long, Action, int)> q in _queues)
                {
                    n += q.Count;
                }
                return n;
            }
        }
    }

    /// <summary>
    /// Gives the loop the script engine whose jobs share the microtask queue: the engine hands its promise jobs to the loop (the engine's
    /// host-owned job queue), and the loop clears the engine's kept objects when each checkpoint ends. Called once, when the document gets
    /// script.
    /// </summary>
    /// <param name="engine">The engine.</param>
    public void AttachEngine(ScriptEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _microtasks.Attach(engine);
        _engine = engine;
    }

    private ScriptEngine? _engine;

    /// <summary>Event hooks that report a listener's exception through <see cref="ReportException"/> (HTML "report the exception"): for event targets that have no document to take hooks from.</summary>
    internal EventHostHooks ReportingHooks => _reportingHooks ??= new ReportingEventHooks(this);

    private EventHostHooks? _reportingHooks;

    private sealed class ReportingEventHooks(HtmlEventLoop loop) : EventHostHooks
    {
        public override void ReportException(Exception exception, DomEvent e, EventTargetRef currentTarget) =>
            loop.ReportException(ErrorReport.FromException(exception));
    }

    // The watchdog. The timer thread and the loop thread meet only under _watchLock, so a late tick can neither interrupt the next task nor
    // leave an interrupt pending after the run finished.
    private readonly object _watchLock = new();
    private Timer? _watchdog;
    private bool _armed;
    private bool _fired;
    private bool _suspended;

    private bool ArmWatchdog()
    {
        if (ScriptTimeout <= TimeSpan.Zero || _engine is null)
        {
            return false;
        }
        lock (_watchLock)
        {
            if (_armed)
            {
                return false;
            }
            _armed = true;
            _fired = false;
            _watchdog ??= new Timer(static s => ((HtmlEventLoop)s!).OnWatchdogTick(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _watchdog.Change(ScriptTimeout, Timeout.InfiniteTimeSpan);
        }
        return true;
    }

    private void OnWatchdogTick()
    {
        lock (_watchLock)
        {
            if (_armed && !_fired && !_suspended)
            {
                _fired = true;
                _engine!.Interrupt();
            }
        }
    }

    private void DisarmWatchdog()
    {
        lock (_watchLock)
        {
            _armed = false;
            _watchdog?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (_fired)
            {
                // The run ended before the stop check that would have consumed the request: withdraw it so it does not end an unrelated task.
                _fired = false;
                _engine!.ClearInterrupt();
            }
        }
    }

    // Time the host holds script, in a dialog, is not the script's: the task's budget starts again afterwards.
    internal void SuspendWatchdog(bool suspended)
    {
        lock (_watchLock)
        {
            _suspended = suspended;
            if (_armed && !_fired)
            {
                _watchdog!.Change(suspended ? Timeout.InfiniteTimeSpan : ScriptTimeout, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private static bool IsScriptStop(Exception? e)
    {
        for (int depth = 0; e is not null && depth < 16; depth++, e = e.InnerException)
        {
            if (e is JsLimitException { Kind: LimitKind.Terminated })
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>HostEnqueuePromiseJob: appends an engine job to the microtask queue, behind everything queued before it.</summary>
    /// <param name="job">The job; run exactly once, on the loop thread.</param>
    /// <param name="document">The document whose job it is; null in a worker.</param>
    internal void EnqueueJob(HostJob job, ScriptingContext? document)
    {
        _microtasks.EnqueueJob(job, document);
    }

    /// <inheritdoc />
    public void QueueTask(TaskSource source, Action steps) => QueueTask(source, steps, 0);

    /// <summary>
    /// Queues a task that carries a timer nesting level (HTML §8.6 timer initialization steps): while the task runs,
    /// <see cref="CurrentTimerNestingLevel"/> is that level, so a timer set from it nests one deeper.
    /// </summary>
    /// <param name="source">The task source.</param>
    /// <param name="steps">The steps.</param>
    /// <param name="timerNestingLevel">The task's timer nesting level; zero for tasks that are not timer tasks.</param>
    public void QueueTask(TaskSource source, Action steps, int timerNestingLevel)
    {
        ArgumentNullException.ThrowIfNull(steps);
        if ((uint)source >= SourceCount)
        {
            throw new ArgumentOutOfRangeException(nameof(source));
        }
        lock (_gate)
        {
            if (_discarded)
            {
                return;
            }

            _queues[(int)source].Enqueue((_sequence++, steps, timerNestingLevel));
        }
        PostTurn();
    }

    /// <summary>
    /// Queues a task that waits for the other tasks but the idle ones: the run of a fetched <c>async</c> script. A browser asks for such a script
    /// with a low priority, so work the page had already started is done when it runs. HTML §8.1.7.3 leaves the choice of the next queue to us.
    /// </summary>
    internal void QueueLowPriorityTask(Action steps)
    {
        lock (_gate)
        {
            if (_discarded)
            {
                return;
            }

            if (_queues[LowPriority].Count == 0)
            {
                _lowSince = System.Environment.TickCount64;
            }

            _queues[LowPriority].Enqueue((_sequence++, steps, 0));
        }
        PostTurn();
    }

    /// <summary>
    /// Queues the delivery of a network answer to a document that is still loading: it waits for the tasks queued before and after it,
    /// DOMContentLoaded and load among them. Unlike a low-priority task it is let through by a count of tasks only, never by elapsed time, so
    /// that how fast the host loads a page does not decide which comes first.
    /// </summary>
    internal void QueueBehindLoadTask(Action steps)
    {
        lock (_gate)
        {
            if (_discarded)
            {
                return;
            }

            _queues[BehindLoad].Enqueue((_sequence++, steps, 0));
        }
        PostTurn();
    }

    private bool _discarded;

    // Queued tasks that must still run if the loop is discarded or held before their turn: the network steps of a keepalive request.
    private readonly List<Survivor> _survivors = [];

    private sealed class Survivor(HtmlEventLoop loop, Action steps)
    {
        private Action? _steps = steps;

        internal void Run()
        {
            if (Interlocked.Exchange(ref _steps, null) is { } due)
            {
                lock (loop._gate)
                {
                    loop._survivors.Remove(this);
                }

                due();
            }
        }
    }

    // A task that the host's thread runs instead when this loop runs no more, or not for now. Any thread.
    internal void QueueSurvivingTask(TaskSource source, Action steps)
    {
        Survivor survivor = new(this, steps);
        bool now;
        lock (_gate)
        {
            now = _discarded || _held;
            if (!now)
            {
                _survivors.Add(survivor);
            }
        }

        if (now)
        {
            PostToHost(steps);
        }
        else
        {
            QueueTask(source, survivor.Run);
        }
    }

    private void HandSurvivorsToHost()
    {
        Survivor[] due;
        lock (_gate)
        {
            due = [.. _survivors];
        }

        foreach (Survivor survivor in due)
        {
            PostToHost(survivor.Run);
        }
    }

    /// <summary>True once <see cref="Discard"/> ran: the document this loop belonged to was unloaded.</summary>
    internal bool IsDiscarded
    {
        get
        {
            lock (_gate)
            {
                return _discarded;
            }
        }
    }

    /// <summary>
    /// Ends the loop of a document that was unloaded (HTML §7.4.? "destroy a document"): the tasks it still has are dropped and none is accepted
    /// afterwards, so timers, fetches and messages aimed at the old document do nothing.
    /// </summary>
    internal void Discard()
    {
        lock (_watchLock)
        {
            _watchdog?.Dispose();
            _watchdog = null;
            _armed = false;
        }

        lock (_gate)
        {
            _discarded = true;
            foreach (Queue<(long, Action, int)> q in _queues)
            {
                q.Clear();
            }
        }

        _swept.Clear();

        // The queue the agent's loops share outlives this one.
        _microtasks.Leave(this);
        HandSurvivorsToHost();
    }

    /// <inheritdoc />
    public void QueueMicrotask(Action steps) => _microtasks.Enqueue(steps);

    /// <inheritdoc />
    public void AddCommitParticipant(ICommitParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        _participants.Add(participant);
    }

    /// <inheritdoc />
    public void AddRenderingStep(IRenderingStep renderingStep)
    {
        ArgumentNullException.ThrowIfNull(renderingStep);
        // Stable insertion by kind keeps registration order within a kind.
        int i = _steps.Count;
        while (i > 0 && _steps[i - 1].Kind > renderingStep.Kind)
        {
            i--;
        }
        _steps.Insert(i, renderingStep);
    }

    /// <inheritdoc />
    /// <remarks>
    /// At most one update of the rendering waits in the queue (HTML §8.1.7.3): opportunities reported while it waits replace its time with
    /// the latest one, so an update that takes longer than a frame does not put a backlog ahead of timers and other tasks. The time an
    /// update runs with is never earlier than that of the update before it. Safe from any thread.
    /// </remarks>
    public void RenderingOpportunity(double timestamp)
    {
        lock (_gate)
        {
            if (_renderingQueued)
            {
                _renderingTime = Math.Max(_renderingTime, timestamp);
                return;
            }

            _renderingQueued = true;
            // Hosts may report from several timers, out of order: animation frame callbacks never see time go back.
            _renderingTime = Math.Max(_renderingTime, timestamp);
        }

        QueueTask(TaskSource.Rendering, () =>
        {
            double time;
            lock (_gate)
            {
                _renderingQueued = false;
                time = _renderingTime;
            }

            UpdateTheRendering(time);
        });
    }

    /// <inheritdoc />
    public async Task RunUntilIdleAsync(CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (PendingTasks == 0 && !_commitDue)
            {
                if (FirstAwaitedParse(modulesOnly: false) is not { } parse)
                {
                    break;
                }

                await parse.Queued.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                continue;
            }

            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _host.Post(static s => ((TaskCompletionSource)s!).TrySetResult(), done);
            await done.Task.ConfigureAwait(false);
        }
    }

    // Whether the task of the rendering source waits in the queue, and the latest opportunity's time: that task's, or else the last one's.
    private bool _renderingQueued;
    private double _renderingTime = double.NegativeInfinity;

    private int _external;

    /// <summary>
    /// The number of operations that were started on the loop and will queue a task here when a host operation (a read, a thread-pool
    /// continuation) finishes. A host whose clock moves on whenever nothing is queued, such as a headless test host, waits for this to reach
    /// zero first; otherwise a finished operation that has not yet queued its task could be overtaken by every timer.
    /// </summary>
    public int ExternalOperations => System.Threading.Volatile.Read(ref _external);

    private readonly List<Func<bool>> _probes = [];
    // The list as an array, made again after a change: it is asked after between tasks.
    private Func<bool>[]? _probed;

    /// <summary>
    /// The number of workers that are starting, running a task or holding queued tasks, and so may post a message to this loop at any moment,
    /// and one more while a fetched script waits for its parse before it can run.
    /// Kept apart from <see cref="ExternalOperations"/> because a worker computes in real time on its own thread, so a host that waits for it
    /// wants a longer bound than for a finished read. Safe from any thread.
    /// </summary>
    public int WorkerOperations => BusyProbes() + (FirstAwaitedParse(modulesOnly: false) is null ? 0 : 1);

    // Scripts fetched for this loop whose parse it waits for, in the order it began to: work in real time on another thread, as a worker's
    // is. Queued ends once the task that goes on with the script is queued. Guarded by the list.
    private readonly List<(PreparedScriptCache.Parsing Parse, Task Queued)> _awaited = [];

    // Queues the task that goes on with a fetched script once its parse is done, at once when there is nothing to wait for. Until the task
    // is queued the parse counts as an operation in flight.
    internal void QueueTaskAfterParse(PreparedScriptCache.Parsing? parsing, TaskSource source, Action steps)
    {
        if (parsing?.Pending is not { } parsed)
        {
            QueueTask(source, steps);
            return;
        }

        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (PreparedScriptCache.Parsing, Task) entry = (parsing, queued.Task);
        BeginExternal();
        lock (_awaited)
        {
            _awaited.Add(entry);
        }

        _ = parsed.ContinueWith(
            _ =>
            {
                try
                {
                    QueueTask(source, steps);
                }
                finally
                {
                    lock (_awaited)
                    {
                        _awaited.Remove(entry);
                    }

                    EndExternal();
                    queued.SetResult();
                }
            },
            System.Threading.CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private (PreparedScriptCache.Parsing Parse, Task Queued)? FirstAwaitedParse(bool modulesOnly)
    {
        lock (_awaited)
        {
            foreach ((PreparedScriptCache.Parsing Parse, Task Queued) entry in _awaited)
            {
                if (!modulesOnly || entry.Parse.IsModule)
                {
                    return entry;
                }
            }

            return null;
        }
    }

    // For a caller on the loop's thread that runs tasks itself and cannot return to the host: a parse under way stands for a task that is
    // not queued yet. Has the first one waited for go ahead of other parses and blocks until its task is queued. False when none is waited
    // for, or when the document goes meanwhile.
    internal bool AwaitParse(System.Threading.CancellationToken gone, bool modulesOnly = false)
    {
        if (FirstAwaitedParse(modulesOnly) is not { } next)
        {
            return false;
        }

        next.Parse.Hurry();
        while (!gone.IsCancellationRequested && !IsDiscarded)
        {
            if (next.Queued.Wait(TimeSpan.FromMilliseconds(10)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Registers a check that says whether work is on its way to this loop that nothing counts with <see cref="BeginExternal"/>: a worker that
    /// is running or has tasks queued may post a message here at any moment. While any check returns true, <see cref="WorkerOperations"/> is above zero.
    /// </summary>
    /// <param name="busy">The check; called from any thread, so it must be safe for that and quick.</param>
    internal void AddExternalProbe(Func<bool> busy)
    {
        lock (_probes)
        {
            _probes.Add(busy);
            _probed = null;
        }
    }

    /// <summary>Removes a check added with <see cref="AddExternalProbe"/>.</summary>
    internal void RemoveExternalProbe(Func<bool> busy)
    {
        lock (_probes)
        {
            _probes.Remove(busy);
            _probed = null;
        }
    }

    private int BusyProbes()
    {
        Func<bool>[] probes;
        lock (_probes)
        {
            if (_probes.Count == 0)
            {
                return 0;
            }

            probes = _probed ??= [.. _probes];
        }

        int busy = 0;
        foreach (Func<bool> probe in probes)
        {
            if (probe())
            {
                busy++;
            }
        }

        return busy;
    }

    internal void BeginExternal() => System.Threading.Interlocked.Increment(ref _external);

    internal void EndExternal() => System.Threading.Interlocked.Decrement(ref _external);

    /// <summary>Runs the next task, if any, on the calling thread, with its checkpoint and commit. For hosts that drive turns themselves.</summary>
    /// <returns>False when no task was waiting.</returns>
    public bool RunNextTask()
    {
        if (TakeNext() is not { } next)
        {
            return false;
        }
        RunTask(next.Steps, next.Nesting);
        return true;
    }

    // Script URLs whose errors the page is told nothing about.
    internal HashSet<string> MutedSources { get; } = new(StringComparer.Ordinal);

    // Set when the document has isolated worlds: true for a value (an error, a rejected promise) of one, which fires no event the page could see.
    internal Func<JsValue, bool>? HiddenFromPage { get; set; }

    // Turns a position inside an inline script into one in its document.
    internal Func<ErrorReport, ErrorReport>? Locate { get; set; }

    /// <inheritdoc />
    public void ReportException(ErrorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        report = Locate?.Invoke(report) ?? report;
        if (IsScriptStop(report.Exception))
        {
            // An unresponsive-script stop: the engine ended the run and script cannot see it, so no error event; the jobs the stopped run
            // queued would carry on the same runaway chain, so they go (the engine's contract for a host that owns the queue).
            ScriptStops++;
            _microtasks.Leave(this);
            Console.Write(new ConsoleMessage(ConsoleLevel.Error, "Script stopped: " + report.Message, [report.Message], report.Source, report.Line, report.Column, report.Stack));
            ExceptionObserver?.Invoke(report);
            return;
        }
        // HTML §8.1.4.6 step 3: an error while reporting an error is not fired again ("in error reporting mode").
        bool handled = false;
        if (!_reporting && GlobalTarget is { } target && !(report.Value is { } thrown && HiddenFromPage?.Invoke(thrown) == true))
        {
            _reporting = true;
            try
            {
                handled = !target.DispatchEvent(Html.ErrorEvent.FromReport(MutedSources.Contains(report.Source) ? new ErrorReport("Script error.") : report).Inner);
            }
            catch (Exception)
            {
                // A throwing listener is reported by the dispatcher's own hook; the original report still reaches the console below.
            }
            finally
            {
                _reporting = false;
            }
        }
        if (!handled)
        {
            string text = "Uncaught " + report.Message;
            Console.Write(new ConsoleMessage(ConsoleLevel.Error, text, [report.Message], report.Source, report.Line, report.Column, report.Stack ?? report.Exception?.StackTrace));
            UnhandledErrorHook?.Invoke(report);
        }
        ExceptionObserver?.Invoke(report);
    }

    // ---- turns, tasks, checkpoints ----

    // A document kept for going back to: its tasks wait until it is shown again.
    private bool _held;

    internal bool IsHeld
    {
        get
        {
            lock (_gate)
            {
                return _held;
            }
        }
    }

    internal void Hold()
    {
        lock (_gate)
        {
            _held = true;
        }

        HandSurvivorsToHost();
    }

    internal void Release()
    {
        lock (_gate)
        {
            _held = false;
        }
        PostTurn();
    }

    // To the host's thread, also while the loop is held.
    internal void PostToHost(Action steps) => _host.Post(static s => ((Action)s!)(), steps);

    // Runs the next task of the database access task source, ahead of the rest and also from inside a task, for a document that is
    // about to be discarded. False when none waits.
    internal bool RunDatabaseTask()
    {
        (long, Action Steps, int Nesting) next;
        lock (_gate)
        {
            if (!_queues[(int)TaskSource.DatabaseAccess].TryDequeue(out next))
            {
                return false;
            }
        }

        bool running = IsRunningTask;
        int nesting = CurrentTimerNestingLevel;
        RunTask(next.Steps, next.Nesting);
        IsRunningTask = running;
        CurrentTimerNestingLevel = nesting;
        return true;
    }

    private void PostTurn()
    {
        lock (_gate)
        {
            if (_pumpPosted || _held)
            {
                return;
            }
            _pumpPosted = true;
        }
        _host.Post(static s => ((HtmlEventLoop)s!).Turn(), this);
    }

    private void Turn()
    {
        // A host's Post may carry the setting over from the request that posted this turn.
        WebContext.SetOutlivesDocument(false);
        lock (_gate)
        {
            _pumpPosted = false;
            if (_held)
            {
                return;
            }
        }
        if (TakeNext() is { } next)
        {
            RunTask(next.Steps, next.Nesting);
        }
        bool more;
        lock (_gate)
        {
            more = false;
            foreach (Queue<(long, Action, int)> q in _queues)
            {
                more |= q.Count > 0;
            }
        }
        if (more)
        {
            PostTurn();
        }
    }

    // The documented order: user interaction, then the earliest queued task of the other sources, then idle.
    private (Action Steps, int Nesting)? TakeNext()
    {
        lock (_gate)
        {
            Queue<(long, Action, int)> ui = _queues[(int)TaskSource.UserInteraction];
            if (ui.Count > 0)
            {
                (long _, Action uiSteps, int uiNesting) = ui.Dequeue();
                return (uiSteps, uiNesting);
            }
            int best = -1;
            long bestSeq = long.MaxValue;
            for (int i = 0; i < _queues.Length; i++)
            {
                if (i == (int)TaskSource.Idle || i == LowPriority || i == BehindLoad || _queues[i].Count == 0)
                {
                    continue;
                }
                long seq = _queues[i].Peek().Item1;
                if (seq < bestSeq)
                {
                    bestSeq = seq;
                    best = i;
                }
            }
            if (_queues[LowPriority].Count > 0 && (best < 0 || ++_passedOver >= LowPriorityPatience || System.Environment.TickCount64 - _lowSince >= 250))
            {
                best = LowPriority;
                _passedOver = 0;
                _lowSince = System.Environment.TickCount64;
            }
            if (_queues[BehindLoad].Count > 0 && (best < 0 || ++_behindPassedOver >= LowPriorityPatience))
            {
                best = BehindLoad;
                _behindPassedOver = 0;
            }
            if (best < 0 && _queues[(int)TaskSource.Idle].Count > 0)
            {
                best = (int)TaskSource.Idle;
            }
            if (best < 0)
            {
                return null;
            }
            (long _, Action steps, int nesting) = _queues[best].Dequeue();
            return (steps, nesting);
        }
    }

    [ThreadStatic]
    private static HtmlEventLoop? s_running;

    /// <summary>The loop whose task or microtask checkpoint is running on this thread, or null. Platform constructors such as <c>new MessageChannel()</c> use it to find their environment.</summary>
    internal static HtmlEventLoop? Running => s_running;

    /// <summary>The script environment this loop belongs to; set by <see cref="ScriptingContext"/>.</summary>
    internal object? Owner { get; set; }

    private void RunTask(Action steps, int nesting)
    {
        HtmlEventLoop? outer = s_running;
        s_running = this;
        if (!IsRunningTask)
        {
            // The host's synchronization context may resume the loop on another thread between tasks; the engine follows while it is idle.
            _engine?.Rebind();
        }
        CurrentTimerNestingLevel = nesting;
        TasksRun++;
        // Long Tasks: the outermost task of a document is timed on the host's clock.
        ScriptingContext? timed = outer is null ? Owner as ScriptingContext : null;
        double startedAt = timed is null ? 0 : timed.Environment.Clock.MonotonicMilliseconds;
        bool watched = ArmWatchdog();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_context);
        IsRunningTask = true;
        using IDisposable? scope = Environment is null ? null : WebContext.Enter(Environment);
        try
        {
            try
            {
                steps();
            }
            catch (Exception e)
            {
                ReportException(ErrorReport.FromException(e));
            }
            _microtasks.PerformCheckpoint();
            Commit();
        }
        finally
        {
            if (watched)
            {
                DisarmWatchdog();
            }
            IsRunningTask = false;
            CurrentTimerNestingLevel = 0;
            s_running = outer;
            SynchronizationContext.SetSynchronizationContext(previous);
            if (timed is not null && timed.Environment.Clock.MonotonicMilliseconds - startedAt is > 50 and double took)
            {
                timed.LongTask(startedAt, took);
            }
        }

        if (outer is null)
        {
            SweepWhenIdle();
        }
    }

    // The documents whose dropped nodes this loop gives back: its page's and those made by it.
    private readonly List<WeakReference<Dom.DomHost>> _swept = [];
    private bool _sweepPosted;

    internal void SweepFor(Dom.DomHost document) => _swept.Add(new WeakReference<Dom.DomHost>(document));

    // One slice per document, only while no task waits: a waiting task may name a node by its handle, and it has the better claim on the
    // time. What is left over gets a turn of its own.
    private void SweepWhenIdle()
    {
        if (PendingTasks > 0)
        {
            return;
        }

        bool more = false;
        for (int i = _swept.Count - 1; i >= 0; i--)
        {
            if (!_swept[i].TryGetTarget(out Dom.DomHost? document))
            {
                _swept.RemoveAt(i);
                continue;
            }

            try
            {
                more |= document.SweepSlice();
            }
            catch (Exception e)
            {
                ReportException(ErrorReport.FromException(e));
            }
        }

        if (more && !_sweepPosted)
        {
            _sweepPosted = true;
            _host.Post(static s =>
            {
                var loop = (HtmlEventLoop)s!;
                loop._sweepPosted = false;
                if (!loop.IsRunningTask && !loop._discarded)
                {
                    loop.SweepWhenIdle();
                }
            }, this);
        }
    }

    /// <summary>Records that something happened that a commit should cover.</summary>
    internal void NoteWork() => _commitDue = true;

    /// <summary>The settings object the loop's tasks run in: made current around every task and standalone checkpoint so platform objects find the resolver, base URL and clock of their document.</summary>
    internal WebContext? Environment { get; set; }

    /// <summary>Schedules a standalone microtask checkpoint when work was queued outside a task (HTML "queue a microtask" with an empty stack).</summary>
    internal void RequestCheckpoint()
    {
        if (IsRunningTask || _microtasks.IsPerformingCheckpoint)
        {
            return;
        }
        lock (_gate)
        {
            if (_checkpointPosted)
            {
                return;
            }
            _checkpointPosted = true;
        }
        _host.Post(static s => ((HtmlEventLoop)s!).StandaloneCheckpoint(), this);
    }

    private void StandaloneCheckpoint()
    {
        lock (_gate)
        {
            _checkpointPosted = false;
        }
        if (IsRunningTask)
        {
            return;
        }
        bool had = _commitDue;
        using IDisposable? scope = Environment is null ? null : WebContext.Enter(Environment);
        bool watched = ArmWatchdog();
        try
        {
            _microtasks.PerformCheckpoint();
            if (had || _commitDue)
            {
                Commit();
            }
        }
        finally
        {
            if (watched)
            {
                DisarmWatchdog();
            }
        }
    }

    private void Commit()
    {
        _commitDue = false;
        _commits++;
        _participants.RemoveAll(static p => p is Dom.DomHost.CommitParticipant { Gone: true });
        foreach (ICommitParticipant p in _participants)
        {
            try
            {
                p.Commit();
            }
            catch (Exception e)
            {
                ReportException(ErrorReport.FromException(e));
            }
        }
    }

    private void UpdateTheRendering(double timestamp)
    {
        bool committedBeforeLayout = false;
        foreach (IRenderingStep step in _steps.ToArray())
        {
            if (step.Kind >= RenderingStepKind.StyleAndLayout && !committedBeforeLayout)
            {
                committedBeforeLayout = true;
                if (_commitDue)
                {
                    Commit();
                }
            }
            try
            {
                step.Run(timestamp);
            }
            catch (Exception e)
            {
                ReportException(ErrorReport.FromException(e));
            }
            _commitDue = true;
        }
    }

    // ---- unhandled rejections (HTML §8.1.7.3) ----

    private sealed class RejectionRecord(JsObject promise, JsValue reason, Func<string> describe, ScriptingContext? document)
    {
        /// <summary>The document the promise belongs to, when it is not the one this loop was made for.</summary>
        public ScriptingContext? Document { get; } = document;

        public JsObject Promise { get; } = promise;

        public JsValue Reason { get; } = reason;

        public Func<string> Describe { get; } = describe;
    }

    /// <summary>
    /// The engine's promise rejection tracker (HostPromiseRejectionTracker). A rejection nobody handles by the end of the microtask
    /// checkpoint becomes an <c>unhandledrejection</c> event; a handler added after that fires <c>rejectionhandled</c>.
    /// </summary>
    /// <param name="promise">The promise.</param>
    /// <param name="handled">False when it was rejected with no handler, true when a handler was added later.</param>
    /// <param name="reason">The rejection reason; only read when <paramref name="handled"/> is false.</param>
    /// <param name="describe">Text for the console, evaluated only when the rejection is reported.</param>
    public void TrackRejection(JsObject promise, bool handled, JsValue reason, Func<string> describe) => TrackRejection(promise, handled, reason, describe, null);

    // The documents of one engine share a microtask queue, and so this loop's list; each rejection is told to its own document.
    internal void TrackRejection(JsObject promise, bool handled, JsValue reason, Func<string> describe, ScriptingContext? document)
    {
        ArgumentNullException.ThrowIfNull(promise);
        ArgumentNullException.ThrowIfNull(describe);
        if (!handled)
        {
            _aboutToNotify.Add(new RejectionRecord(promise, reason, describe, document));
            return;
        }
        for (int i = 0; i < _aboutToNotify.Count; i++)
        {
            if (ReferenceEquals(_aboutToNotify[i].Promise, promise))
            {
                _aboutToNotify.RemoveAt(i);
                return;
            }
        }
        if (_outstanding.TryGetValue(promise, out RejectionRecord? record))
        {
            _outstanding.Remove(promise);
            QueueTask(TaskSource.DomManipulation, () =>
            {
                if (record.Document is not { IsDiscarded: true })
                {
                    using IDisposable? scope = record.Document?.MakeCurrent();
                    (record.Document?.Loop ?? this).GlobalTarget?.DispatchEvent(new PromiseRejectionEvent("rejectionhandled", record.Promise, record.Reason));
                }
            });
        }
    }

    internal void AfterMicrotaskCheckpoint()
    {
        if (_aboutToNotify.Count == 0)
        {
            return;
        }
        RejectionRecord[] list = _aboutToNotify.ToArray();
        _aboutToNotify.Clear();
        QueueTask(TaskSource.DomManipulation, () =>
        {
            foreach (RejectionRecord r in list)
            {
                // HTML "notify about rejected promises" queues a task on the document's loop, which a removed frame no longer runs.
                if (r.Document is { IsDiscarded: true })
                {
                    continue;
                }

                HtmlEventLoop loop = r.Document?.Loop ?? this;
                using IDisposable? scope = r.Document?.MakeCurrent();
                bool notHandled = true;
                if (HiddenFromPage?.Invoke(JsValue.FromObject(r.Promise)) != true)
                {
                    notHandled = loop.GlobalTarget?.DispatchEvent(new PromiseRejectionEvent("unhandledrejection", r.Promise, r.Reason)) ?? true;
                    _outstanding.AddOrUpdate(r.Promise, r);
                }

                if (notHandled)
                {
                    string text = "Uncaught (in promise) " + r.Describe();
                    // The console's location.
                    StackFrameInfo? site = ErrorReport.PositionOfRejection(r.Reason, (loop.Owner as ScriptingContext)?.Realm.Js.AsPromise(JsValue.FromObject(r.Promise))?.ThrowSite);
                    var at = new ErrorReport(text) { Source = site?.Source.Name ?? "", Line = site?.Position.Line ?? 0, Column = site?.Position.Column ?? 0 };
                    at = loop.Locate?.Invoke(at) ?? at;
                    loop.Console.Write(new ConsoleMessage(ConsoleLevel.Error, text, [text], at.Source, at.Line, at.Column));
                }
            }
        });
    }

    private sealed class LoopContext(HtmlEventLoop loop) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            ArgumentNullException.ThrowIfNull(d);
            loop.QueueTask(TaskSource.Miscellaneous, () => d(state));
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            ArgumentNullException.ThrowIfNull(d);
            d(state);
        }

        public override SynchronizationContext CreateCopy() => this;
    }
}
