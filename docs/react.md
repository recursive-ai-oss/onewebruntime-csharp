# React in a OneApp window

`samples/ReactApp` runs a React 19 application from npm in a OneApp window and renders React components from C#. It is the pattern for any framework that ships as npm packages: resolve at build time, run the application's own module in the window, drive it from C# through typed proxies.

## The pieces

- **`samples/ReactApp.Elements`**: a library with the `<JsPackage>` items (`react`, `react-dom`, and `@types/react`, `@types/react-dom` for the declarations), the application's own modules under `js/app/` (written with `createElement`; no JSX compiler is needed) and the C# proxies the generator writes from the declarations. `onewebruntime.lock.json` pins the versions and integrity values. `Debug` builds use React's development build and `Release` builds its production build (`JsPackageEnvironment`); CommonJS is converted to ES modules and `process.env.NODE_ENV` is replaced at build time.
- **`samples/ReactApp`**: the window. Its OneUI component (`Shell.html`) has three elements: `#root` for the React application, `#csharp-root` for components C# renders and `#portal-root` for the application's portal. React's DOM and the window's are the same tree.
- **`js/app/app.js`**: the application: function components with `useState`, `useReducer`, `useEffect`, `useRef`, `useContext`, `useMemo`, `useCallback`, `useId`, `useTransition` and `memo`; a lazy component behind `Suspense`; a controlled form (text, checkbox, select, textarea) with validation; a keyed list that is filtered and reordered; a portal; an error boundary; a `ResizeObserver` effect; `fetch` of `/app/items.json` through the resolver (served from the assembly); delegated events (click, change/input, focus, blur, keydown, pointer). Its styles are a CSS module script (`app.css`) adopted by the document, because the window component's own style sheet is scoped to the elements its markup makes.
- **`js/app/components.js`**: components C# renders (`Counter`), declared for the generator in `js/owr/types/owr-react-app@1.0.0/index.d.ts` and mapped to the import specifier `owr-react-app` by the window.

## From C#

```csharp
Root root = ReactDomExports.CreateRoot(container);                      // container: an Element
var props = new CounterProps { Label = "From C#", Start = 3, OnChange = value => seen.Add(value) };
root.Render(ReactExports.CreateElement(AppModule.Counter, props));      // props from C#, a C# delegate as a callback prop
props.Start = 10;
root.Render(ReactExports.CreateElement(AppModule.Counter, props));      // new props
root.Unmount();
```

`ReactNode` is `JsValue` (the alias contains itself); a record or proxy converts to it implicitly.

## Running it

```
ReactApp                                  the window
ReactApp --headless --tour                no window system: mount React, drive the page with the window's input, print the page's facts after every step
ReactApp --headless --capture <dir>       the same, with PNGs of the window at mounted, filled the form, portal shown and the end
```

`tests/OneWebRuntime.Samples.Tests` runs the tour and the C# test. `testdata/oracle/react` holds the Chrome trace of the same steps (`trace.json`, `make-fixture.sh`, `compare-facts.py`); see `docs/oracle-traces.md` for running traces.

## What React needed from the platform

Found by running it, each with a test: module exports reachable from C# and delegates passed to script (the proxy runtime); CSS module scripts with `adoptedStyleSheets`; the typed-proxy generator reading `@types/react`'s shape (`export =` a namespace with mixed `export` modifiers, recursive aliases, `Attributes & P`, `X[keyof X]` over empty interfaces, types shared between packages).
