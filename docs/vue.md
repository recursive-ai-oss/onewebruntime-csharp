# Vue in a OneApp window

`samples/VueApp` runs a Vue 3.5 application from npm in a OneApp window and drives Vue from C# through the proxies generated from Vue's own declarations. `samples/VueApp.Elements` is the library that holds the npm packages, the page's modules and the generated proxies (OneUI's markup compiler reads typed elements from referenced assemblies).

## What is in it

- **`js/app/app.js`** is the page's application. Vue's **full browser build** (`vue/dist/vue.esm-browser.js`) is used, so the string templates are compiled in the page by the runtime compiler (which uses `new Function`). The npm item gives it as the entry of the bare specifier `vue` (`Entry="dist/vue.esm-browser.js"`), so the typed proxies and the page share one Vue. `window.__vueBuild = "production"` makes `main.js` load `vue/dist/vue.esm-browser.prod.js` instead (no warnings, no checks): `VueAppHost.Start(production: true)`, `VueApp --production`.
- The application covers `ref`, `reactive`, `computed`, `watch`, `watchEffect`, props and emits, `v-model` on text (`.trim`, `.number`, `.lazy`), checkbox, radio, `select`, `select multiple` and `textarea`, keyed `v-for` with filtering and reordering, `v-if`/`v-else`/`v-show`, `Teleport`, `Transition` (a CSS transition), `KeepAlive`, `Suspense` with an async `setup` that calls `fetch` through the resolver, `provide`/`inject`, `errorCaptured`, a custom directive, event modifiers (`.prevent`, `.stop`, `.once`, key modifiers) and the order of watchers, hooks, `nextTick` and promise jobs.
- **`js/app/components.js`** is a component C# renders (`Counter`), declared for the generator in `js/owr/types/owr-vue-app@1.0.0/index.d.ts` and mapped to the specifier `owr-vue-app` by the window.
- **`js/app/facts.js`** is `window.__facts()`: what a user sees, as one plain object. `Tour` builds the same object after every step by driving the window with its own input.
- The window's style sheet (`Shell.css`) is scoped to the elements the window's own template made. The rules for what Vue makes under `#app` are written `:global(...)`; the Chrome fixture strips the wrapper.

## From C#

```csharp
Ref<double, double> count = VueExports.Ref<double>();      // Vue's ref(), typed by its declaration
count.Value = 3;
var props = new CounterProps { Label = "From C#", Step = 2, Model = count, OnChange = changes.Add };
App<Element> app = VueExports.CreateApp(AppModule.Counter, props.ToProperties());
app.Mount(container);        // a click reaches Vue's listener, then OnChange: a C# delegate
count.Value = 40;            // rendered at Vue's next flush
app.Unmount();
```

`createApp` is a constant of a function type in the declarations; the generator makes it a static method (docs/proxies.md). Its props are a `Record<string, unknown>`, so a typed record's `ToProperties()` is passed. The component itself is a `JsValue` (`Component` is a union of classes and option objects the mapper does not spell out).

## Running and checking

- `VueApp --headless --tour [--capture <dir>] [--production]` prints one `label: facts` line per step and writes PNGs at the steps the Chrome trace snapshots.
- `tests/OneWebRuntime.Samples.Tests/VueAppTests.cs` asserts the tour, the proxy test, the development warnings (through the console sink) and the production build.
- `testdata/oracle/vue/run.sh <work dir>` runs the same steps (`trace.json`) on Chrome for Testing, compares the facts step by step (`compare-facts.py`) and the pixels at four steps.

The async component waits for `window.__remoteGate` when a page sets one. The tour and the Chrome trace hold it while they look at the fallback and open it afterwards: without the gate the fetch completes in a few milliseconds in Chrome, so whether the first look sees the fallback or the content is a race (it was, on the first Chrome run).

## Known differences

- A `select multiple` whose options script selects keeps painting (and matching `:checked` as the cascade sees it) the options the markup selected; the DOM and `selectedOptions` are right. A single select is repainted through `SetSelectedIndex`.
- The window paints a control's state from its attributes: a checkbox or radio set by `checked`, or a `select` set by `value`, shows its old state although the DOM reports the new one (facts are right, pixels are not).
- `TransitionEvent` and `AnimationEvent` reach script as plain events (no `propertyName`, `elapsedTime`, `pseudoElement`). Vue's `Transition` does not read them.
- Resolved style during a running transition reports the end value at once (`getComputedStyle(el).opacity` is the target value); Chrome reports the animated value.
