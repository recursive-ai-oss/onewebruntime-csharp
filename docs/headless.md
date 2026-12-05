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
| `HeadlessPage.Load(url, options, ct)` | Fetches the document, parses it, runs its scripts and returns after `load` was dispatched. |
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
- **Nothing else leaves the process.** The only real-time reads in the host are that guard and the pool threads a resolver may use.

## Why a run stops (`StopReason`)

| Reason | Meaning |
|---|---|
| `Idle` | No task, timer, frame callback, running animation or pending change. |
| `Condition` | The `RunUntil` condition held. |
| `TimeLimit` | The virtual time limit passed with work still waiting (an interval, an endless animation). |
| `StepBudget` | `StepBudget` steps (loop tasks, timer advances, frames) ran: a page that keeps queueing work ends here and is left as it was. A script that never returns (a microtask that re-queues itself forever) does not end by budget: it never gives the host a step. |

## Loading (HTML §8.4)

Order observed and tested: scripts in tree order (a parser-blocking `src` script is fetched and run before the next); `readyState`
`interactive` and `readystatechange`; deferred and module scripts; `DOMContentLoaded` at the document; `readyState` `complete` and
`readystatechange`; `load` at the window. `load` waits for every request the page made (async scripts, stylesheets) but not for timers.

Deviations: the document is parsed completely before its first script runs, so an inline script sees the elements after it and
`document.write` into the parser is not supported (it needs OneHtml's incremental parser; switch the load to it when it is on the
feed). The document is decoded as UTF-8 (a byte order mark is removed); legacy encodings and `<meta charset>` are not sniffed.

## Rendering updates (HTML §8.1.7.3)

Per update, in order: resize steps and `resize`, scroll steps, media queries, update animations (OneRender's `Advance(nowMs)` for CSS
animations and transitions, on the host clock), animation frame callbacks, style and layout then the Resize Observer steps, the
Intersection Observer steps, then the end of the update. The layout seam (`docs/layout.md`) registers the observer steps; the host
adds animations and the font-set step. One commit to the document happens per task and before style and layout.

## `document.fonts`

`HeadlessPage.Fonts` is a minimal `FontFaceSet`: `Ready`, `Status`, `Check`. The renderer reports no per-face loading state yet, so
`Ready` completes after the first rendering update that follows `load` and `Check` is false before that and true after. This is a
stand-in until the renderer's per-page font status exists. Exposing it to script as `document.fonts` waits on the script bindings.

## Completion and the testharness hook

- **Idle / reftest-wait:** `RunUntilIdle`, `RunUntilReftestReady`.
- **testharness.js:** the runner (`oracle wpt run --engine owr`) serves `testharness.js` unmodified from the checkout and, in place of
  `testharnessreport.js`, a short script that registers `add_completion_callback` and stores the harness status and every subtest
  (name, status, message) in `globalThis.__owrWpt`. The page runs on virtual time until that global is set (`IVirtualTimePage.RunUntilGlobal`):
  the harness's own timeout (10 s, 60 s for `timeout=long`, scaled by `timeout_multiplier`) is a timer on the manual clock, so a test that
  hangs times out in no real time. A page that goes idle without reporting is `TIMEOUT` with the reason.
- **testdriver.js:** the host supplies the action implementation. `BeforeScripts`/`InitScripts` is where an adapter defines
  `test_driver`'s transport; the default mapping for click, pointer and key actions is `HeadlessPage.View` (`HandlePointer`, `HandleKey`).
  Not wired yet.

## Result format and runner

`oracle wpt run --wpt <checkout> --dir <area> [--dir …] --engine owr --out report.json` writes `onewebruntime-wpt-report/1` (see
`wpt-runner.md`): counts per directory and root, every test with harness status and subtests, every failure with its message, and the
skipped files by reason (`needs-server` for `.sub.`/`.py`/`.headers` style files, `worker-only`, `reftest`, `manual`). Only static files
are served; no Python handler runs. `oracle wpt floors check|raise` applies the floors.

`oracle capture --engine headless|chrome --root <dir> --page </path> --viewport WxH --out <prefix>` writes a PNG through the host (it
waits for `reftest-wait`) or through Chrome for Testing; `oracle pixeldiff` compares two.

## Wiring a runner from another repository

Implement `IResourceResolver` over your checkout, load with `HeadlessPage.Load`, run `RunUntilReftestReady()` (reftests) or run until
your completion global is set with `RunUntil`, and read results with `RunOnLoop` over `Script.Realm.Js`. Pass `Fonts`, `Width`,
`Height` and `DevicePixelRatio` per test; use a fresh page per test.
