# The headless host

`RecursiveAI.OneWebRuntime.Headless` loads a document through a resolver into a live page and runs it on a clock the caller drives.
It is what the web-platform-tests runner, the Chrome comparison tool and tests use, and what a runner in another repository can build
against: nothing in it needs a window, a network, a disk or the wall clock.

It is its own package (over `RecursiveAI.OneWebRuntime.Layout`, which brings OneRender) so that a C#-only app, or one that lays out
some other way, neither restores nor ships a renderer.

```csharp
var files = new MyResolver();                                   // an IResourceResolver; the only way anything is read
using HeadlessPage page = HeadlessPage.Load(
    new Uri("https://test.example/index.html"),
    new HeadlessOptions { Resolver = files, Width = 800, Height = 600 });
RunResult r = page.RunUntilIdle();                              // timers, frames, animations, requests
RgbaImage pixels = page.Capture();                              // OneRender.Image
```

## API

| Member | What |
|---|---|
| `HeadlessPage.Load(url, options, ct)` | Fetches the document, parses it, runs its scripts and returns after `load` was dispatched. If something that delays `load` never arrives, it returns without it, after a short real-time wait. |
| `RunUntilIdle(maxVirtualMs)` | Runs until nothing is left to do. Returns `RunResult(Reason, Steps, ElapsedMilliseconds)`. |
| `RunUntil(condition, maxVirtualMs)` | The same, returning as soon as the condition holds (checked after every step). |
| `RunUntilReftestReady(maxVirtualMs)` | Runs until the root element has no `reftest-wait` class, then one more rendering update. |
| `AdvanceTime(ms)` | Moves the clock exactly `ms` forward, running what comes due, and stops. |
| `RenderingUpdate()` | One "update the rendering" at the current time. |
| `Resize(w, h)` | Changes the viewport; the next update fires `resize` and runs the observers. |
| `RunOnLoop(...)` | Runs C# as a task on the page's loop (the way to touch the document or realm). |
| `Input`, `Interact(steps)` | The `PageInput` driver (pointer, wheel, keys, text, composition) on the page clock, and a helper that runs it as a user-interaction task on the loop and then to quiet. See `input-events.md`. |
| `Paint()`, `Capture()` | A display list, or pixels at the viewport and device pixel ratio. |
| `Document`, `DomDocument`, `Script`, `Layout`, `View` | The mutable tree, the C# `Document`, the script environment (loop, realm, window), the layout provider and the live OneRender `InteractivePage` (input, hit testing). |
| `Fonts`, `Console`, `UncaughtErrors`, `Clock` | `document.fonts` (see below), recorded console, errors that reached the global scope, the manual clock. |

`HeadlessOptions`: `Resolver` (required), `Clock`, `Width`, `Height`, `DevicePixelRatio`, `Console`, `Fonts`, `StepBudget`,
`ResolverWaitMilliseconds`, `InitScripts`, `BeforeScripts` (called on the loop before any script of the document: attach listeners,
define host objects, set up a test driver), `FrameIntervalMilliseconds`.

Threading: a page belongs to the thread that loaded it. Tasks, timers, frames and C# continuations run only inside a `Run…`,
`AdvanceTime`, `RenderingUpdate`, `RunOnLoop` or `Load` call, never between calls.

## Determinism

- **Time is virtual.** `ManualClock` is both clock and scheduler. Nothing moves it except the run methods. A run jumps to the next
  due event: the next timer or the next rendering opportunity, whichever is first. A timer due at the same instant as a frame runs first
  (its task is queued ahead of the rendering task).
- **Frames** come every `FrameIntervalMilliseconds` (1000/60) of virtual time, but only while a frame callback waits
  (`requestAnimationFrame`), an animation runs (`InteractivePage.IsAnimating`), the document changed since the last frame, or the
  viewport changed. The first frame after load is at the first boundary after the load, so `requestAnimationFrame` timestamps are
  16.7, 33.3, …
- **Requests are answered before the page's next step.** Each request to the resolver is waited for on the page's thread (with no
  synchronization context current, so a resolver that awaits cannot wait for the page) and its answer is delivered at once. Responses
  therefore arrive in request order and zero virtual time. A resolver that never answers fails the request after
  `ResolverWaitMilliseconds` of real time, a guard and not a clock. Stylesheets and images the renderer asks for while it builds and
  paints are read the same way.
- **Work finished elsewhere is waited for.** Before the clock moves on, the page waits in real time until `HtmlEventLoop.ExternalOperations`
  is zero and the thread pool is idle, so a settlement that is on its way to the queue (a blob read, a promise made from a task, a
  resolver continuation) is run before any timer. The wait is bounded: 250 ms per run and per load in all, so a promise that never settles
  costs a fixed amount, not a hang. The counter is the one the promise bridge reports to (`TaskPromiseBridge.InFlight` reads it).
- **Nothing else leaves the process.** The only real-time reads in the host are that guard and the pool threads a resolver may use.

## Why a run stops (`StopReason`)

| Reason | Meaning |
|---|---|
| `Idle` | No task, timer, frame callback, running animation or pending change. |
| `Condition` | The `RunUntil` condition held. |
| `TimeLimit` | The virtual time limit passed with work still waiting (an interval, an endless animation). |
| `StepBudget` | `StepBudget` steps (loop tasks, timer advances, frames) ran: a page that keeps queueing work ends here and is left as it was. A script that never returns (a microtask that re-queues itself forever) does not end by budget: it never gives the host a step. |
| `ScriptTimeout` | Script ran past `ScriptTimeout` without returning and was stopped; the page is usable and the next run goes on. |

A run also ends, as `ScriptTimeout`, when script ran longer than `HeadlessOptions.ScriptTimeout` (15 s of real time by default; `TimeSpan.Zero` turns the watchdog off) without a task and its microtask checkpoint returning: `while (true) {}`, or a promise job that queues itself forever. The stopped script is reported to the console ("Script stopped: ..."), what its run had queued as microtasks is dropped, and the page stays usable: the next run carries on with the next task. The limit is wall time because the page's clock does not move while script runs. See the event loop notes.

## Loading (HTML §8.4)

Order observed and tested: scripts in tree order (a parser-blocking `src` script is fetched and run before the next); `readyState`
`interactive` and `readystatechange`; deferred and module scripts; `DOMContentLoaded` at the document; `readyState` `complete` and
`readystatechange`; `load` at the window. `load` waits for every request the page made (async scripts, stylesheets) but not for timers.

Deviations: the document is parsed completely before its first script runs, so an inline script sees the elements after it and
`document.write` into the parser is not supported (it needs OneHtml's incremental parser; switch the load to it when it is on the
feed). The document is decoded as a navigation decodes it (byte order mark, `Content-Type` charset, `<meta charset>`, then windows-1252), so a resolver that serves UTF-8 markup should say `charset=utf-8` or the markup should declare it.

## Rendering updates (HTML §8.1.7.3)

Per update, in order: resize steps and `resize`, scroll steps, media queries, update animations (OneRender's `Advance(nowMs)` for CSS
animations and transitions, on the host clock), animation frame callbacks, style and layout then the Resize Observer steps, the
Intersection Observer steps, then the end of the update. The layout seam (`docs/layout.md`) registers the observer steps; the host
adds animations and the font-set step. One commit to the document happens per task and before style and layout.

## `document.fonts`

`HeadlessPage.Fonts` is a minimal `FontFaceSet`: `Ready`, `Status`, `Check`. The renderer reports no per-face loading state yet, so
`Ready` completes after the first rendering update that follows `load` and `Check` is false before that and true after. This is a
stand-in until the renderer's per-page font status exists. Exposing it to script as `document.fonts` waits on the script bindings.

## Completion, testharness.js and reftests

- **Idle / reftest-wait:** `RunUntilIdle`; `RunUntilReftestReady` runs until the root element has no `reftest-wait` class and
  `document.fonts.ready` has completed, then one more rendering update, after which `Capture()` is what a reftest compares. A page
  without the class gets the font wait and the one update.
- **testharness.js:** `TestHarnessRun` (below). **testdriver.js:** `ITestDriver` (below).

### `TestHarnessRun`

Runs an unmodified testharness.js file on the page's virtual clock and reports it through testharness.js's own callbacks.

```csharp
using TestHarnessRun run = TestHarnessRun.Load(
    new Uri("https://test.example/dom/events/Event-dispatch.html"),
    new HeadlessOptions { Resolver = files },                      // serves /resources/testharness.js etc. unmodified
    new TestHarnessOptions { OnSubtestResult = s => Console.WriteLine($"{s.Status} {s.Name} {s.Message}") });
HarnessResult result = run.Run();                                    // Ok | Error | Timeout | PreconditionFailed, plus every subtest
```

| Member | What |
|---|---|
| `TestHarnessRun.Load(url, headlessOptions, harnessOptions, ct)` | Makes the page with the harness wired in, runs it to `load`. |
| `Run()` | Runs until the file completes or the virtual limit passes; returns `HarnessResult(Status, Message, Stack, Subtests)`. |
| `Page`, `DefaultTimeoutMilliseconds`, `Dispose()` | The `HeadlessPage` (capture it, read its console), the limit used when none is set, release. |
| `TestHarnessOptions.OnSubtestResult` | Called for each subtest as testharness.js completes it (`add_result_callback`), on the page's thread. |
| `TestHarnessOptions.TimeoutMilliseconds` / `TimeoutMultiplier` | The virtual-time limit (default: the file's timeout, 10 s or 60 s for `<meta name=timeout content=long>`, times the multiplier, plus 5 s so the harness's own timeout fires first and reports its subtests). A file with `explicit_timeout` ends at this limit alone. |
| `TestHarnessOptions.Driver` | The `ITestDriver`; default `PageTestDriver`. |
| `TestHarnessOptions.RenderOutput` | Let testharness.js render its result table (default off: results go to the callbacks and the page needs no layout for them). |

How it hooks in without touching the files: before any script runs, the global gets accessors for `add_result_callback`,
`add_completion_callback` and `setup`; the first assignment of each (testharness.js exposing its API) registers the run's callbacks and,
unless `RenderOutput`, calls `setup({output: false})` as a wptrunner report script does. `testharnessreport.js` is served as it is.
The completion callback also reports subtests the harness never delivered through the result callback (not run, timed out), just
before the file completes. A file that never reports ends as `Timeout` with the reason (idle, virtual limit or step budget) and what the
page logged to the console and threw; subtests completed so far are listed. A callback of yours that throws is rethrown from `Run`.

### `ITestDriver` (testdriver.js)

Serve `/resources/testdriver-vendor.js` with the text of `TestDriverScript.Source`; testdriver.js and testdriver-actions.js stay
unmodified. The vendor script marks `test_driver_internal.in_automation` and routes `click`, `send_keys`, `action_sequence`,
`set_permission` and `test_driver.bless` to the run's driver; a call from another browsing context rejects.

| Member | testdriver call |
|---|---|
| `ClickAsync(element, x, y)` | `test_driver.click` (viewport point after the page scrolled the element into view) |
| `SendKeysAsync(element, keys)` | `test_driver.send_keys` |
| `ActionSequenceAsync(sources)` | `test_driver.action_sequence` and `new test_driver.Actions()...send()`: sources of `none`, `key`, `pointer`, `wheel`, one action per tick |
| `SetPermissionAsync(name, state)` | `test_driver.set_permission` |
| `BlessAsync(intent)` | `test_driver.bless` (default: completes at once; there is no user-activation model to set) |

Every member has a default that throws `NotSupportedException`, which the page sees as a rejected promise, so a driver implements
what it supports. `PageTestDriver` implements click, keys and action sequences over `HeadlessPage.Input`: each tick's actions run as one
user-interaction task, a tick with a duration waits that long on the manual clock, a pointer move jumps (no intermediate moves),
buttons and keys still down are released at the end, and `pen`/`touch` pointer sources reject. Arguments from the page are parsed
with limits (64 sources, 20 000 actions, JSON depth 32).

## Result format and runner

`oracle wpt run --wpt <checkout> --dir <area> [--dir …] --engine owr --out report.json` writes `onewebruntime-wpt-report/1` (see
`wpt-runner.md`): counts per directory and root, every test with harness status and subtests, every failure with its message, and the
skipped files by reason (`needs-server` for `.sub.`/`.py`/`.headers` style files, `worker-only`, `reftest`, `manual`). Only static files
are served; no Python handler runs. `oracle wpt floors check|raise` applies the floors.

`oracle capture --engine headless|chrome --root <dir> --page </path> --viewport WxH --out <prefix>` writes a PNG through the host (it
waits for `reftest-wait`) or through Chrome for Testing; `oracle pixeldiff` compares two.

## Wiring a runner from another repository

Implement `IResourceResolver` over your checkout, serving the WPT `resources/` files as they are and `TestDriverScript.Source` at
`/resources/testdriver-vendor.js`. For a testharness.js file call `TestHarnessRun.Load(...).Run()` on a fresh page; for a reftest
load a `HeadlessPage`, call `RunUntilReftestReady()` and `Capture()`. Pass `Width`, `Height` and `DevicePixelRatio` per test. A minimal runner:

```csharp
sealed class Checkout(string root) : IResourceResolver { /* map request.Url.AbsolutePath under root; 404 otherwise */ }

foreach (string test in tests)                                           // e.g. "/dom/events/Event-constructors.html"
{
    using TestHarnessRun run = TestHarnessRun.Load(new Uri("https://web-platform.test" + test),
        new HeadlessOptions { Resolver = new Checkout(wpt), Width = 800, Height = 600 });
    HarnessResult r = run.Run();
    Console.WriteLine($"{r.Status} {test} ({r.Subtests.Count(s => s.Status == SubtestStatus.Pass)}/{r.Subtests.Count})");
}
```

The repository's own runner (`oracle wpt run --engine owr`) is this code: `tools/Oracle` calls `TestHarnessRun` for every file.
