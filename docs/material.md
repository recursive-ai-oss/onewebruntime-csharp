# Material Web in a OneApp window

`samples/MaterialApp` runs @material/web 2.5.0 from npm in a OneApp window and drives it from C# through generated proxies. `samples/MaterialApp.Elements` holds the npm packages (@material/web, Roboto from @fontsource/roboto), the page's module and the proxies. The package has no root declaration file, so the generator takes its elements from `custom-elements.json` (diagnostic `OWR007` is an info in that case) and reads the mixin-typed base classes of the `.d.ts` files.

## What is in it

- A form in OneUI markup: filled and outlined text fields, select, checkbox, radio group, switch, slider, filter chips, icon button, FAB, tabs, menu, dialog, list and progress. It exercises form association through `ElementInternals`, constraint validation, `:focus-visible`, slots and Material's tokens as custom properties.
- `js/app/facts.js` reports what a user sees as one plain object; `Tour` builds it after each of 20 steps by driving the window with real input. `js/app/main.js` records the menu and dialog events in `window.__events` for the tour to wait on.
- From C#: `Shell.Dialog.Proxy.Show()`, `Close(value)`, `ReportValidity()`, typed properties and events, no `JsValue` (`MaterialAppTests`).

## Running and checking

- `MaterialApp --headless --tour [--capture <dir>] [--probe <js>]` prints one `label: facts` line per step.
- `testdata/oracle/material/run.sh <work dir>` runs the same trace on Chrome for Testing, compares the facts and the pixels at three steps (mounted, form, dialog).

## Known differences

- **Dialog animations.** `md-dialog.show()` and `close()` wait for every animation's `finished`. The two on the container's `::before` box never finish once the document changes after they start, because the renderer loses the animation's target (reproduced in `ScriptAnimationTests`, skipped until it is fixed there). The dialog opens and closes visually; `opened` and `closed` fire late (the tour sees them after Escape) and the C# `Show()`/`Close()` tasks do not complete in time.
- **Slider keys.** `ArrowRight` on the inner native `input type=range` does not step its value in the window (HTML section 4.10.5.1.13: the value moves by `step`, `input` and `change` fire); Chrome steps it.
