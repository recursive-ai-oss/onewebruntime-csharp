using System;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// The task sources of the HTML event loop (HTML "task source"). Tasks of one source keep their order; the loop may pick between
/// sources freely, so each source is its own queue.
/// </summary>
public enum TaskSource
{
    /// <summary>The DOM manipulation task source: tasks that react to a DOM change, such as an element being inserted.</summary>
    DomManipulation,
    /// <summary>The user interaction task source: input events. Higher priority than the rest in hosts that care.</summary>
    UserInteraction,
    /// <summary>The networking task source: fetch, XHR, WebSocket and EventSource callbacks.</summary>
    Networking,
    /// <summary>The history traversal task source.</summary>
    HistoryTraversal,
    /// <summary>The timer task source: <c>setTimeout</c> and <c>setInterval</c> callbacks.</summary>
    Timer,
    /// <summary>The posted message task source: <c>postMessage</c>, <c>MessagePort</c> and <c>BroadcastChannel</c>.</summary>
    PostedMessage,
    /// <summary>The database access task source: IndexedDB.</summary>
    DatabaseAccess,
    /// <summary>The file reading task source: <c>FileReader</c> and <c>Blob</c> reads.</summary>
    FileReading,
    /// <summary>The idle task source: <c>requestIdleCallback</c>.</summary>
    Idle,
    /// <summary>Anything an API defines without a source of its own, including continuations of C# <c>await</c>s on the loop's context.</summary>
    Miscellaneous,
    /// <summary>The rendering task source: the update-the-rendering task.</summary>
    Rendering,
}

/// <summary>
/// The microtask queue (HTML "microtask queue"): one first-in-first-out queue for promise jobs, <c>queueMicrotask</c> callbacks and the
/// mutation observer notification microtask, so they run in the order they were queued.
/// </summary>
public interface IMicrotasks
{
    /// <summary>True when no microtask is waiting.</summary>
    bool IsEmpty { get; }

    /// <summary>True while a checkpoint is running (HTML "performing a microtask checkpoint"), so nested requests are ignored.</summary>
    bool IsPerformingCheckpoint { get; }

    /// <summary>Appends a microtask.</summary>
    void Enqueue(Action steps);

    /// <summary>Runs microtasks until the queue is empty, including ones queued while running. A no-op when a checkpoint is already running.</summary>
    void PerformCheckpoint();
}

/// <summary>
/// Takes part in the end of each task and microtask checkpoint, in registration order. The document's mutable tree commits here, once
/// per task or checkpoint, so everything a script did in between becomes one change set.
/// </summary>
public interface ICommitParticipant
{
    /// <summary>Called after a task's steps and after each microtask checkpoint. Must be cheap when nothing changed.</summary>
    void Commit();
}

/// <summary>The steps of "update the rendering" in the order the HTML Standard runs them (HTML §8.1.7.3 "Rendering").</summary>
public enum RenderingStepKind
{
    /// <summary>Run the resize steps and dispatch <c>resize</c>.</summary>
    Resize,
    /// <summary>Run the scroll steps and dispatch <c>scroll</c> and <c>scrollend</c>.</summary>
    Scroll,
    /// <summary>Evaluate media queries and report changes.</summary>
    MediaQueries,
    /// <summary>Update animations and send events.</summary>
    Animations,
    /// <summary>Run the fullscreen steps.</summary>
    Fullscreen,
    /// <summary>Run the animation frame callbacks (<c>requestAnimationFrame</c>).</summary>
    AnimationFrameCallbacks,
    /// <summary>Update style and layout and run the resize observer steps until they settle.</summary>
    StyleAndLayout,
    /// <summary>Run the intersection observer steps.</summary>
    IntersectionObservers,
    /// <summary>Paint and present.</summary>
    Paint,
}

/// <summary>One participant in "update the rendering".</summary>
public interface IRenderingStep
{
    /// <summary>Where in the update this step runs.</summary>
    RenderingStepKind Kind { get; }

    /// <summary>Runs the step. <paramref name="timestamp"/> is the frame's monotonic time in milliseconds.</summary>
    void Run(double timestamp);
}

/// <summary>
/// The HTML event loop (HTML §8.1.7 "Event loops"): task queues by source, one microtask queue, the rendering opportunity and the
/// commit points. All work runs on the host's synchronization context, so C# continuations, tasks and script interleave in the order the
/// specification gives, on one thread.
/// </summary>
/// <remarks>
/// <para>Processing model: the loop takes one task, runs it, performs a microtask checkpoint, calls the commit participants, and, at a
/// rendering opportunity, runs the rendering steps in <see cref="RenderingStepKind"/> order followed by a commit.</para>
/// <para>Threading: every member is called on the event-loop thread, except <see cref="QueueTask"/>, which may be called from any
/// thread and posts to the loop's context.</para>
/// </remarks>
public interface IEventLoop
{
    /// <summary>The context the loop runs on. Posting to it runs a callback on the loop thread, in order with the loop's own work.</summary>
    SynchronizationContext Context { get; }

    /// <summary>The loop's one microtask queue.</summary>
    IMicrotasks Microtasks { get; }

    /// <summary>True while a task's steps are running.</summary>
    bool IsRunningTask { get; }

    /// <summary>Queues a task on a source's queue (HTML "queue a task"). Any thread.</summary>
    void QueueTask(TaskSource source, Action steps);

    /// <summary>Queues a microtask (HTML "queue a microtask"); the same as <c>Microtasks.Enqueue</c>.</summary>
    void QueueMicrotask(Action steps);

    /// <summary>Registers a commit participant. Participants are called in registration order.</summary>
    void AddCommitParticipant(ICommitParticipant participant);

    /// <summary>Registers a rendering step. Steps of one kind run in registration order.</summary>
    void AddRenderingStep(IRenderingStep renderingStep);

    /// <summary>
    /// Reports an exception (HTML §8.1.4.6 "report an exception"): fires <c>error</c> at the global object, and when nothing cancels it
    /// writes the error to the console sink.
    /// </summary>
    void ReportException(ErrorReport report);

    /// <summary>Tells the loop a rendering opportunity exists (the display is ready for a frame); the update runs as its own task.</summary>
    void RenderingOpportunity(double timestamp);

    /// <summary>
    /// Runs tasks and microtasks until no task is queued and no timer or host operation can queue one (or the token is cancelled).
    /// Completes on the loop's context. For tests and for hosts that drive the loop themselves.
    /// </summary>
    Task RunUntilIdleAsync(CancellationToken cancellationToken = default);
}
