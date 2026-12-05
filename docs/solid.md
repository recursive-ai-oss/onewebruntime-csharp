# Solid in a OneApp window

`samples/SolidApp` runs a Solid 2 application from npm in a OneApp window, drives it with the window's own input, and renders Solid components from C#. It follows the pattern of the React sample (`docs/react.md`): resolve at build time, run the application's own module in the window, drive it from C# through typed proxies.

## The pieces

- **`samples/SolidApp.Elements`**: a library with the `<JsPackage>` items (`solid-js`, `@solidjs/web`, `@solidjs/html`), the application's own modules under `js/app/` and the C# proxies the generator writes from the declarations of `solid-js` and `@solidjs/web`. `onewebruntime.lock.json` pins versions and integrity values. `Debug` builds use Solid's development build (which reports misuse through the console) and `Release` builds the production build.
- **`samples/SolidApp`**: the window. Its OneUI component (`Shell.html`) has three elements: `#root` for the Solid application, `#csharp-root` for components C# renders and `#portal-root` for the application's portal.
- **`js/app/app.js`**: the application, written with the tagged-template runtime `@solidjs/html`. Solid 2 has no `html` or `h` subpath any more (they are the packages `@solidjs/html` and `@solidjs/h`); the tagged template needs no compiler, parses its template at run time and does not use `eval`, so the build stays a package resolution. It uses signals, memos, a store (`createStore` with draft-first setters), `For` keyed by identity and non-keyed, `Show`, `Switch`/`Match`, `Portal`, `Loading` over a memo that returns the promise of a `fetch` (served from the assembly), `Errored`, context and `onSettled`; controlled text, checkbox, select and textarea; delegated events (click, input, keydown, pointer) and direct ones (change, submit).
- **`js/app/components.js`**: components C# renders (`Counter`, `Readout`), declared for the generator in `js/owr/types/owr-solid-app@1.0.0/index.d.ts` and mapped to the import specifier `owr-solid-app` by the window.

## From C#

```csharp
var props = new CounterProps { Label = "From C#", Start = 3, Step = 2, OnChange = changes.Add };   // a C# delegate as a callback prop
Action dispose = SolidWebExports.Render(() => SolidWebExports.CreateComponent(AppModule.Counter, props), container);
...
dispose();                                       // the DOM goes with the root

(Func<double> count, Setter<double> setCount) = SolidExports.CreateSignal.Invoke<double>(1);   // a signal C# owns
SolidWebExports.Render(() => SolidWebExports.CreateComponent(AppModule.Readout, new ReadoutProps { Source = count }), container);
setCount.Invoke<double>(42);                     // the page follows when the batch flushes
```

The components are callable constants, so they are facade methods and a method group is the `Func<P, JsValue>` `CreateComponent` takes. A module export is found from inside script (the render callback) once C# has read one export of that module outside script; the sample does that in `Mount`. Solid's `Component<P>` and `JSX.Element` are `Func<P, JsValue>` and `JsValue` in C# (the element type contains itself through `ArrayElement`, so it is a script value, like React's `ReactNode`). A script function that comes back as a result converts to a `Func`/`Action` and a script array to a value tuple: the generated code registers the shape before it converts (`JsConversions`; nothing is looked up by reflection).

## Running it

```
SolidApp                                  the window
SolidApp --headless --tour                no window system: mount Solid, drive the page with the window's input, print the page's facts after every step
SolidApp --headless --capture <dir>       the same, with PNGs of the window at mounted, filled the form, portal shown and the end
```

`tests/OneWebRuntime.Samples.Tests` runs the tour and the C# tests. `testdata/oracle/solid` holds the Chrome trace of the same steps (`trace.json`, `make-fixture.sh`, `compare-facts.py`, `run-compare.sh`); see `docs/oracle-traces.md` for running traces.

## What Solid needed from the platform

Found by running it, each with a test: a listener the platform calls from outside the event loop runs with its document's settings, so the microtask that Solid's batch flush runs in can call a relative `fetch` (`CallbackSettingsTests`); the proxy generator reading `solid-js` and `@solidjs/web` (a constructor signature `new <T>(...)` of a generic interface, a derived indexer, the JSX element alias that holds an array of itself) and converting script functions and arrays to delegates and tuples (`MappingTests`, `SolidAppTests`).

Solid 2 writes land when the batch flushes: a handler that sets a signal and then reads a memo sees the old value. The sample validates from the values the handler holds.
