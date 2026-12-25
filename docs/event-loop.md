# The event loop, microtasks, timers and the Task and promise bridge

Implemented by `HtmlEventLoop` (`Hosting/`), `TimerService`, `AnimationFrameService`, `IdleCallbackService` (`Html/`) and `TaskPromiseBridge`. Spec references are to the HTML Standard unless noted.

## Tasks (§8.1.7.1)

One first-in-first-out queue per `TaskSource`. The loop runs on the host's `SynchronizationContext`: queuing a task posts one *turn* to the host context, and a turn runs **one** task, performs a microtask checkpoint, commits, and posts another turn if tasks remain. Between turns the host runs whatever else it has, so C# continuations and the loop interleave.

Which task runs next (the specification leaves the choice to the user agent):

1. the user-interaction queue, if it has a task;
2. otherwise the task that was queued earliest across all other queues (so no source starves another and tasks keep their queuing order across sources);
3. idle-source tasks only when nothing else waits.

`QueueTask` is safe from any thread (timers and fetches complete on any thread and queue their task). Everything else runs on the loop thread. `HtmlEventLoop.Context` is the context a C# `await` should capture: posting to it queues a `Miscellaneous` task. It is current while a task runs and during a checkpoint.

## Microtasks (§8.1.7.3)

One FIFO for promise jobs, `queueMicrotask` callbacks and the mutation observer notification (`MutableDocument.MutationObserverMicrotaskRequested` queues "notify mutation observers"). The script engine's job queue is host-owned (`IJsJobQueueHost` on `WebScriptHost`): the engine hands each promise job to the loop, which runs it with `HostJob.Run()` in queue order. A checkpoint:

1. runs microtasks until the queue is empty, including ones queued while running; an exception in one is reported and the checkpoint goes on;
2. clears the engine's kept objects (`ClearKeptObjects`);
3. queues the "notify about rejected promises" task (below).

A checkpoint runs after every task, and when the outermost entry into script returns (`ScriptingContext.Enter`, HTML "clean up after running script": nested entries, such as a script inserted by a script, leave it to the outer one). A promise settled or a microtask queued from C# outside any task schedules a standalone checkpoint on the host context.

The documents of one origin in a page share the queue, so a checkpoint runs jobs of several of them. A promise job runs as its own document (`ScriptingContext.Current` and the settings its requests use), a member called by script uses the settings of the realm it belongs to, and the host's resolver is always called with the asking document current.

No checkpoint runs while the host is told of a frame (`FrameAttached`, `DocumentCreated`, `DocumentActivated`, init scripts, `FrameDetached`): that is inside the insertion or removal of the frame element, which is the parser's or a script's work. What such script queues runs at that work's checkpoint.

## Commits

`ICommitParticipant`s (the document's `MutableDocument.Commit()` is one) are called:

- **once per task**, after its steps and its checkpoint;
- once per standalone checkpoint, when it had work;
- in the rendering task, once before style and layout when the animation frame callbacks changed the tree, and once at the end.

Nothing commits inside a task or its checkpoint. `HtmlEventLoop.CommitCount` counts calls.

## Rendering

`RenderingOpportunity(timestamp)` queues a `Rendering` task, unless one already waits: at most one update of the rendering is queued for a loop, it runs with the latest time reported while it waited, and no update gets an earlier time than the one before it. An update that takes longer than a frame therefore never builds a backlog in front of timers and other tasks. The task runs `IRenderingStep`s in `RenderingStepKind` order: resize, scroll, media queries, animations, fullscreen, animation frame callbacks (`AnimationFrameService`), style and layout (with resize observers), intersection observers, paint. The rendering unit registers the steps it owns. Animation frame callbacks run in request order, each followed by a checkpoint; one requested while they run waits for the next frame; cancelling a later callback from an earlier one skips it. A frame is requested from the host `IScheduler` when the first callback arrives; the host answers with its timestamp.

## Timers (§8.6)

`setTimeout`, `setInterval`, `clear*`: the host `IScheduler` waits, then a `Timer` task runs the callback. A timer created inside a timer task nests one level deeper than that task (`HtmlEventLoop.CurrentTimerNestingLevel`); from nesting level 6 a timeout below 4 ms becomes 4 ms (timers 1–6 of a chain are not clamped, the seventh waits 4 ms: tested). A repeating timer schedules its next run after the callback returns, unless the callback cleared it. At most one million timers wait at once. `requestIdleCallback` runs in idle-source tasks, with an idle period of at most 50 ms and an optional timeout that runs the callback as a timer task.

## Reporting exceptions (§8.1.4.6) and rejections (§8.1.7.3)

`ReportException` fires a cancelable `ErrorEvent` at the global object (`GlobalTarget`, a OneHtml `HostEventTarget`; an error while reporting is not fired again) and, unless a listener cancels it, writes `Uncaught <message>` with source, line, column and stack to the console sink. Callbacks, tasks, microtasks and scripts that throw are reported and the loop goes on.

The engine reports each rejection without a handler (`TracksRejections`). Rejections still unhandled when the checkpoint ends become a `DomManipulation` task that fires a cancelable `unhandledrejection` (`PromiseRejectionEvent`) at the global object and, if not cancelled, writes `Uncaught (in promise) <reason>`; a handler added later fires `rejectionhandled`.

## Stopping runaway script (`ScriptTimeout`)

The HTML standard is silent on script that never returns; browsers stop it. `WebHost.ScriptTimeout` (`HtmlEventLoop.ScriptTimeout`; off by default in the core, 15 s in the headless host) bounds, in real time, one task with its microtask checkpoint and commit, and one standalone checkpoint. A timer thread calls the script engine's `Interrupt()` when the bound passes. The running script then ends with a stop script cannot catch (also not through a C# member called from script or a listener) and the loop:

- drops every microtask still queued, so a chain that re-queues itself does not resume;
- writes `Script stopped: <message>` to the console and calls `ExceptionObserver`, without firing an `error` event (a handler could run away again);
- counts it in `ScriptStops`, and carries on with the next task.

When the run ends in time, the loop withdraws a request the timer made too late (`ClearInterrupt()`), under one lock with the timer callback, so a late tick never ends an unrelated task. A listener that is stopped inside `dispatchEvent` is reported like any listener exception and the other listeners still run.

## Task and promise (`TaskPromiseBridge`)

- **Task to promise.** `ToPromise` returns a promise that settles in a loop task of the API's source, never inside the call. A task faulted with a .NET exception rejects with an `Error` made by the engine for an exception thrown in a host function: the message is `<TypeName>: <message>`, `dotnetType` names the type, and `stack` lists the .NET frames first (the original throw site is kept). A `JsException` or `JsRejectedException` rejects with the script value it carries. A cancellation rejects with the abort signal's reason, or an `Error` named `AbortError`. The script stack at the call is captured and entered again while the promise settles.
- **Settling in the call.** A task made with `new TaskCompletionSource<T>(ImmediatePromiseState.Instance)` is for operations the specification defines as resolving or rejecting their own promise (`customElements.whenDefined`): the bridge settles the promise in the call or the task that completes the source (no loop task later, so reactions run in the next microtask checkpoint) and returns the same promise each time the task is converted. A `DomException` in a faulted task rejects with the script `DOMException`, for every task, as a synchronous throw would.
- **Promise to task.** `ToTask` completes when the promise settles, **inside the promise reaction job**, so a C# `await` that captured the loop's context resumes at the place script's own `await` of that promise would: `m1`, then the C# continuation, then `m2` for reactions queued in that order. A rejected `Error` faults the task with a `JsException` (script frames, and the `stack` text in `Data["JsStack"]`); any other value faults it with `JsRejectedException`. The expected order is tested against the script equivalent (`async function watch(p) { await p; … }`); to be compared with Chrome's trace through the harness.
- **Cancellation.** `AbortSignalSource` is one cancellation seen as `Token` and as `Aborted`/`Reason`; `new AbortSignalSource(token)` follows a `CancellationToken`, `Abort(reason)` cancels the token. `ToPromise(…, signal)` rejects with the signal's reason when the operation was cancelled by it. `ToTask(…, token)` cancels the wait, not the promise.

## Host seams used

Clock and scheduler (`ManualClock` in tests, `SystemScheduler` by default; the clock also names the time zone local time is read in, `IClock.TimeZoneId`, default `UTC`), console sink, resolver, and `ManualSynchronizationContext` for a headless host.

## The rule for engine async code: resume on the loop

Platform-object state, stream state, `WebContext.Current` and the stream microtask queue belong to the loop thread. A task that completes
while a loop task is running (any `async` engine method, a `TaskCompletionSource`, a read from a host stream) does **not** run its
awaiters inline: because the loop task has a `SynchronizationContext`, the awaiters go to the thread pool, and `ConfigureAwait(false)`
does not change that. Code after such an `await` then runs off the loop and races the loop (lost stream pulls, state seen before its
event, concurrent list mutation).

One rule: **every `await` in engine code that is followed by code touching platform objects, streams or events goes through
`WebContext.OnLoop(task)` (or `ReadOnLoop(reader)` for a stream read, or `SwitchToLoopAsync()` after a host operation).** They resume
the continuation inside a queued networking task, with the context entered. The alternative, equally correct, is to not await at all and
queue a task from a `ContinueWith` (as the script, style and module fetchers, the task-promise bridge and `Blob` reads do: the callback
only calls `QueueTask` and the work happens in the queued task). A synchronous wait that deliberately blocks the loop thread (sync XHR,
the headless synchronous resolver) clears the synchronization context first; `OnLoop` then awaits plainly.

Tests follow the same rule: pump the loop until the observable event has happened (a log entry, a settled task) and never wait on the
wall clock or on a state that is set before its event is dispatched.
