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

None recorded yet; the Chrome comparison is the place to find them.
