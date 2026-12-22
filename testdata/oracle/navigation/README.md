# Navigation traces

Two traces for the order of events across a cross-document navigation, to run on Chrome for Testing and on this engine
(`oracle trace run` then `oracle trace compare`, see docs/oracle-traces.md). The pages log into `sessionStorage`, which
survives a same-origin navigation, so the order is read back with `eval` after the second document loaded.

- `trace-unload-order.json`: where `beforeunload`, `pagehide`, `unload` fire relative to the rest of the task that set
  `location.href` (the microtask, a 0 ms timer, the lines after the assignment), and relative to the new document's
  scripts, `DOMContentLoaded`, `pageshow` and `load`. Also how many entries were added.
- `trace-javascript-url.json`: `javascript:void(0)` (no new document); `javascript:` returning a string (is there a new
  document, is the history entry replaced or added, are `beforeunload` and `pagehide` fired); `history.back()` from it.

A driven browser may start with an entry of its own before the page (a `data:` URL), so the traces count history entries
from the start of the trace and write URLs relative to the origin.

## What differs from Chrome 156

- `unload`: the engine fires it, as HTML specifies; Chrome is withdrawing it and logs none.
- `a timeout0` shows in Chrome when the next document's response takes longer than the 0 ms timer. Here the in-memory answer
  comes first.
- `history.back()` from a `javascript:` document to an entry that shared the replaced document's state: HTML gives the
  `javascript:` document a new document state, so the engine loads the older entry again. Chrome stays in the `javascript:`
  document.

Everything else matches: `beforeunload` inside the navigating task, then `pagehide` and `visibilitychange`, the number of
history entries, and what a `void` `javascript:` URL leaves alone.
