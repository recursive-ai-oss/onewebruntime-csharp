# Oracle traces and pixels

A **trace** is a declarative script that drives a page and records what it observes. The same trace runs on Chrome for
Testing (the oracle) and on our engine; a comparator then names every step where the two logs differ. The tool is
`tools/Oracle` (test tooling; nothing under `src/` depends on it).

## Pins and setup

| What | Value |
|---|---|
| Chrome for Testing + chromedriver | 156.0.8078.47, linux-x64; archive sha256 values are in `tools/Oracle/fetch/fetch-chrome.sh` |
| Fonts | Liberation 2.1.5, Carlito, Caladea, Noto Sans Symbols 2; URLs and sha256 in `tools/Oracle/fetch/fonts.tsv` |
| web-platform-tests | revision `ffc4686d117de150daf1287809302e3edea82dc6` (3-clause BSD, `LICENSE.md` inside the checkout) |

Everything is fetched by `tools/Oracle/fetch/*.sh` into `$ONEWEBRUNTIME_HOME` (default `~/onewebruntime`): `pins/`, `fonts/`, `wpt/`.
Nothing is committed or synced. `fontconfig.sh <fonts-dir> <out.conf>` writes a fontconfig file that exposes only those fonts and
maps the generic families to them; pass it as `--fontconfig` so Chrome lays text out with the pinned fonts.

Chrome runs `--headless=new` with a fixed flag set (offline: a dead proxy and a host-resolver rule that resolves nothing but
the loopback fixture server; sRGB colour profile, no hinting, no LCD text, no scrollbars, no background throttling) and a fresh
profile directory per run. The host's display and session variables are removed from chromedriver's environment.

## Trace file

```json
{
  "name": "shadow-click",
  "root": ".",                      // directory served to the page, relative to the trace file (default: the file's directory)
  "page": "index.html",
  "viewport": { "width": 480, "height": 240, "dpr": 1 },
  "clock": "real",                  // or "virtual"
  "steps": [ ... ]
}
```

A target is a CSS selector; `a >>> b` finds `b` inside the open shadow root of the first match of `a` (repeatable). Pointer
steps aim at the centre of the target's border box, or at `x`/`y` in viewport CSS pixels.

| op | fields | does |
|---|---|---|
| `click` | `target` or `x`,`y`; `button` (left, middle, right); `count`; `modifiers` | move, press, release, as trusted input |
| `move`, `down`, `up` | as `click` | one pointer event |
| `type` | `text`; `modifiers` | a key down (with its character) and key up per character, into the focused element |
| `key` | `key` (`Enter`, `Tab`, `Escape`, `Backspace`, `Delete`, arrows, `Home`, `End`, `PageUp`, `PageDown`, or one character); `modifiers` | key down and up |
| `wheel` | `target` or `x`,`y`; `dx`, `dy` | a wheel input |
| `focus` | `target` | `element.focus()` |
| `wait` | `until` (expression); `timeoutMs` (2000) | polls every 16 ms (virtual clock: advances it 16 ms per poll); the entry records `satisfied` |
| `advance` | `ms` | moves the virtual clock, running due timers and frames in order, yielding to the event loop between them |
| `eval` | `expr`; `label` | records the expression's JSON value |
| `snapshot` | `label`; `observe`; `pixels` | records observations (below); `pixels: true` also writes `<trace>.<index>-<label>.png` |

After each input step the runner waits one event-loop task so handlers and their microtasks finish before the next step.
Modifiers are `alt`, `control`, `meta`, `shift`.

`observe` (default `{dom, events}`):

- `dom: true`: the document element serialized one node per line, indented; open shadow roots as `#shadow-root (open)`; template
  contents; whitespace-only text dropped, other text collapsed; script text left out. Closed shadow roots are invisible to page
  script and so to this serialization.
- `events: true`: the entries the page recorded since the last snapshot, then cleared. The page records with the helpers the
  runner injects before any page script: `owrRecord(target, [types], {capture, label})` logs each event with its target,
  current target, phase, composed path, `defaultPrevented`, `isTrusted`, `composed`, `bubbles`, and pointer/key/wheel data;
  `owrLog(kind, detail)` logs a free-form entry. Timestamps are never logged.
- `styles: [{target, props:[...]}]`: computed values.
- `rects: [target, ...]`: `getBoundingClientRect`, rounded to 1/1000 px.
- `errors`: uncaught errors, unhandled rejections and `console.error` calls since the last snapshot (default on).

### Clock

`"clock": "real"` uses the engine's own timers. `"virtual"` replaces `setTimeout`, `setInterval`, `requestAnimationFrame`,
`Date.now` and `performance.now` with script versions that move only on `advance`; frames fall on multiples of 16 ms. This makes
timer-driven pages repeatable but the replaced timers are not the engine's own, so event-loop ordering traces use the real clock.

### Log

`<name>.log.json`, format `onewebruntime-trace-log/1`: `{trace, engine, entries[]}`, one entry per step (`step`, `op`, the
resolved `point` for pointer steps, snapshot fields, `value` for `eval`, `error` when the step's script threw). Written with
stable ordering, so two runs of a deterministic page are byte-identical.

## Comparing

`oracle trace compare <expected> <actual>` prints one line per divergence (`step 4 (snapshot) events[1].target: expected "b", got "i"`)
and exits 1 if there are any. Entry counts, fields and values are compared exactly, except numbers under `rects` and `point`,
which may differ by `--tolerance` CSS pixels (default 0.5). DOM lines are diffed as a sequence, so one inserted node is one
divergence. The engine label and capture file names are ignored.

## Pixels

Chrome's capture is `Page.captureScreenshot` at the trace's viewport and device pixel ratio (device pixels = CSS pixels × dpr).
Our side captures through the engine adapter (onerender's image backend). `oracle pixeldiff <expected.png> <actual.png> [--out diff.png] [--threshold n]`
reports the differing-pixel count (a pixel differs when any channel, alpha included, differs by more than the threshold, default 0),
the largest channel delta, and writes a diff image: red where pixels differ (brighter for larger deltas), the expected capture faded
where they match. If the sizes differ the larger area is compared and everything outside the smaller capture counts as different.

## The engine adapter

Traces and the WPT runner drive any `IEngineAdapter` (`tools/Oracle/Adapter.cs`). It is deliberately small:

- `OpenPageAsync(PageSpec)`: a fresh document at a path served by an `IResourceResolver`, at a viewport and DPR, with init scripts run
  before page scripts; returns after `load`.
- On the page: `EvaluateAsync(expression)` (JSON value; promises awaited, with the event loop running), three `DispatchAsync` overloads for
  pointer, key and wheel input (trusted, as the user agent would deliver them), and `CaptureAsync()` for the viewport as RGBA.

An adapter for our engine therefore needs: a headless document that loads from a resolver, classic scripts, script evaluation with
promise awaiting, input dispatch through onerender's interactive page, and a pixel capture from `OneRender.Image`. `FakeEngineAdapter`
is a scriptable stand-in used by the runners' own tests.
