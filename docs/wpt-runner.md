# web-platform-tests runner

`oracle wpt ...` (in `tools/Oracle`) discovers and runs testharness.js tests from a pinned checkout through an engine adapter
(see `oracle-traces.md`), writes a per-directory report, and checks per-area floors.

## Checkout

`tools/Oracle/fetch/fetch-wpt.sh [dir ...]` fetches revision `ffc4686d117de150daf1287809302e3edea82dc6` into `$ONEWEBRUNTIME_HOME/wpt/<revision>/`:
the directories named (default `dom/nodes` and `shadow-dom`) plus `resources/`, `common/` and `interfaces/` and the licence. Nothing is committed.

## Discovery

The manifest is the files themselves; no WPT Python tooling is needed. Under each requested directory (skipping `resources`,
`support`, `support-files`, `tools`, `common`, `helpers`):

- `*.html`, `*.htm`, `*.xhtml` that mention `testharness.js` are tests. `<meta name=variant content="?x">` makes one test per variant;
  `<meta name=timeout content=long>` selects the long timeout.
- `*.any.js` and `*.window.js` are tests run in a window. The runner builds the page WPT builds for them (harness, report hook, the
  `// META: script=` files, then the test file) and serves it as `<name>.any.html` / `<name>.window.html`. `// META: variant=` and
  `timeout=long` are honoured. A `.any.js` whose `global=` list excludes `window` is worker-only.
- Not run, counted by reason: `worker-only` (worker globals), `needs-server` (`.sub.` files, which need the WPT server's substitutions),
  `manual`, `reftest`, `not-testharness`.

- With `--workers`, a `.any.js` also runs in each global its `// META: global=` names: the runner serves the generated page that starts
  the worker (`<name>.any.worker.html`, `.any.sharedworker.html`, `-module` variants) and the generated worker script, and `.worker.js`
  files run as workers too. Files under `workers/` that are plain pages run as pages. `<file>.headers` files set the response
  `Content-Type` of the file they sit beside.

`oracle wpt discover --dir dom/nodes --dir shadow-dom` prints the counts per directory and the skipped counts.

## Running

Each test gets a fresh page. Files are served from the checkout through the adapter's resolver (on our engine the host resolver seam;
on Chrome a loopback server); `/resources/testharnessreport.js` is replaced by a script that stores testharness.js's completion
callback result in `window.__owrWpt`. The runner polls for it with `EvaluateAsync`; no result within 20 s (70 s for long tests) is
recorded as `TIMEOUT`, and an engine failure to load or run the page as `CRASH`.

Chrome is a valid target as well (`oracle wpt run ...`), which checks the runner against a real browser.

Pages may open windows without a user gesture, `common/dispatcher` is answered in process, and
`html/browsers/origin/cross-origin-objects` is served over http, as its tests require.

Pages may open windows without a user gesture, `common/dispatcher` is answered in process, and
`html/browsers/origin/cross-origin-objects` is served over http, as its tests require.

## Report

`onewebruntime-wpt-report/1`: `roots` (counts per requested directory, sub-directories included), `directories` (counts per exact
directory), `skipped`, and `tests[]` with `id`, `file`, harness `status` (`OK`, `ERROR`, `TIMEOUT`, `PRECONDITION_FAILED`, `CRASH`),
subtest count, passed count and `failures[]` (`name`, `status`, `message`). Counts: files, files OK, files fully passing (harness OK and
every subtest PASS), subtests, passed, failed, other (timeout, not run, precondition failed). A summary table prints on stdout.

## Floors

`onewebruntime-wpt-floors/1`: per area (a directory path), `filesFullyPassing` and `subtestsPassed` minimums, and `known`: test id to the
reason its failures are accepted.

- `oracle wpt floors check --report r.json --floors f.json` exits 1 when a covered area is below a floor, and counts failing files without a
  `known` reason.
- `oracle wpt floors raise ...` raises floors to the report's numbers and never lowers one.
