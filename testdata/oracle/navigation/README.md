# Navigation traces

Two traces for the order of events across a cross-document navigation, to run on Chrome for Testing and on this engine
(`oracle trace run` then `oracle trace compare`, see docs/oracle-traces.md). The pages log into `sessionStorage`, which
survives a same-origin navigation, so the order is read back with `eval` after the second document loaded.

- `trace-unload-order.json`: where `beforeunload`, `pagehide`, `unload` fire relative to the rest of the task that set
  `location.href` (the microtask, a 0 ms timer, the lines after the assignment), and relative to the new document's
  scripts, `DOMContentLoaded`, `pageshow` and `load`. Also `history.length` in each.
- `trace-javascript-url.json`: `javascript:void(0)` (no new document); `javascript:` returning a string (is there a new
  document, is the history entry replaced or added, are `beforeunload` and `pagehide` fired); `history.back()` from it.

The engine's current reading (not yet checked against Chrome): `beforeunload` runs synchronously inside the navigating
task, before the lines after the assignment; a `javascript:` string result replaces the document and the current entry,
and fires no `beforeunload`.
