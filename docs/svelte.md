# Svelte in a OneApp window

`samples/SvelteApp` runs a Svelte 5 application from npm in a OneApp window, drives it with the window's own input, and mounts Svelte components from C#. It follows the React and Solid samples (`docs/react.md`, `docs/solid.md`): packages resolved by the npm step with integrity checks, an import map, proxies generated from the package's own declarations. Svelte differs in one way: components are source that must be compiled.

## The pieces

- **`samples/SvelteApp.Elements`**: a library with `<JsPackage Include="svelte">`, the `.svelte` files under `js/app/` as `<SvelteComponent>` items, and the generated C# proxies. The compile step is part of `.Build` (`docs/npm-build.md`, "Svelte components"): Svelte's own compiler runs on OneEcma during the build, no Node. It was chosen over a committed-output tool because the compiled files then can never drift from the sources and the cache (content hash) keeps rebuilds fast.
- **`samples/SvelteApp`**: the window. `Shell.html` has `#root` for the application, `#csharp-root` for components C# mounts and a `<owr-svelte-counter>` custom element, compiled from `CounterElement.svelte` with `customElement: true`.
- **`js/app/`**: the application: runes (`$state`, `$derived`, `$effect`, `$props`, `$bindable`), `bind:` on text, checkbox, radio group, select and textarea, a keyed `{#each}` reordered and filtered, `{#if}`, `{#await}` over `fetch` from embedded assets, snippets, context, actions (a `ResizeObserver` action), `transition:fade` (Web Animations), `<svelte:boundary>` and `<svelte:window>`. `counter-state.svelte.js` is a rune module C# reads and writes through a proxy.

## From C#

```csharp
CounterProps props = AppModule.CreateCounterProps(new CounterProps { Label = "From C#", Start = 3, Step = 2, Onchange = changes.Add });
JsValue mounted = SvelteExports.Mount(AppModule.Counter, new MountOptions<CounterProps, JsValue> { Target = container, Props = props });
props.Start = 10;                                  // a $state object: the component follows
await SvelteExports.Unmount(mounted);

CounterElement element = shell.Counter.Proxy!;     // the custom element, from OneUI markup, typed from the generated custom-elements.json
element.Count = 4; element.Reset();
```

Callback props are C# delegates; the element's `count-change` event is an `on:count-change` handler in markup.

## Running it

```
SvelteApp                                 the window
SvelteApp --headless                      no window system: mount, drive the page with the window's input, print the page's facts after every step
SvelteApp --headless --capture <dir>      the same, with PNGs at mounted, filled the form, panel shown and the end
```

`tests/OneWebRuntime.Samples.Tests` runs the tour and the C# tests. `testdata/oracle/svelte` holds the Chrome trace of the same 57 steps (`trace.json`, `make-fixture.sh`, `compare-facts.py`, `run-compare.sh`); see `docs/oracle-traces.md`.

## What Svelte needed from the platform

Found by running it, each with a test:

- A listener the platform calls from the window's own input runs in the document's settings object for the callback itself, not only for the microtasks after it (a handler's relative `fetch` resolved against nothing before); `this` in a listener is the current target (`CallbackSettingsTests`).
- `Element.currentCSSZoom`.
- A pending `SystemScheduler` timer was referenced only by a handle the frame request threw away, so a collection cancelled the next frame and a running animation (Svelte's outro, which removes the element) stopped (`SystemSchedulerTests`).
- Generator shapes (`docs/proxies.md`): conditional types in intersections, constructor types in unions, `any` type arguments, `Record<string, any>` parameters.

The compiler and its runtime come from the `svelte` package; the compiler adds about 2.6 MB of JavaScript to the embedded archive that a page never loads.
