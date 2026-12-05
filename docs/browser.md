# The browser backend

`RecursiveAI.OneWebRuntime.Browser` runs the web API in `browser-wasm` over the real DOM of the page the program is served in. Code written against `RecursiveAI.OneWebRuntime` (`Document`, `Element`, `AddEventListener`, `GetComputedStyle`, typed proxies) compiles against this package unchanged and does the same thing; nothing in the app says which one it runs on.

```csharp
await BrowserWeb.InitializeAsync();                       // once, first
Document document = BrowserWeb.Document;                  // the page's own document
Element root = document.GetElementById("root")!;
root.AddEventListener("click", new MyListener());          // the page's own addEventListener
```

## Architecture

One public type, two implementations, chosen by which package the app references:

| | `RecursiveAI.OneWebRuntime` | `RecursiveAI.OneWebRuntime.Browser` |
|---|---|---|
| Targets | `net10.0` | `net10.0-browser` (browser-wasm) |
| A `Node` is | a C# object over OneHtml's mutable tree | a C# object standing for the page's node |
| Members | generated surface plus hand-written behaviour | generated surface whose bodies call the page |
| Needs | OneHtml, OneEcma, OneLite | the BCL only |

Both packages emit the same public surface from the same Web IDL (`tools/IdlGen`): the same namespaces, type names, member names and signatures. The engine's generated files leave the behaviour of a member to hand-written partial classes. The browser's generated files (`surface --backend browser`, under `src/RecursiveAI.OneWebRuntime.Browser/Generated`) fill in every member that no hand-written browser code implements with a call into the page, so the browser backend has no per-member binding code to write or to keep in step with the IDL. A member whose types the forwarding cannot carry yet keeps the `PlatformMemberNotImplementedException` body of the engine surface (`Generated/COVERAGE.md` counts them).

**Why a separate assembly with the same names, and not one assembly with two behaviours.** The engine's types hold OneHtml nodes and call into the mutable layer from hundreds of hand-written files; a second implementation inside them would put a branch in every member and bring OneHtml and OneEcma into the browser build. A separate assembly keeps the engine and a native app exactly as they are (the engine package is not touched by this backend, so a C#-only native app's size is unchanged), keeps the browser build to the BCL, and lets the trimmer see only what one backend uses. The price is that a library compiled against the engine package does not load in the browser; app code and libraries built from source for the browser reference this package instead. Both packages must not be referenced by one project (the types would be ambiguous). Types with no behaviour of their own (`Union<...>`, `InheritanceToken`, `PlatformMemberNotImplementedException`, `EventTargetExtensions`, the typed proxy runtime) are compiled into both from the same source files, so they are the same shape in both.

Rejected: an internal backend interface that the generated surface calls (every member would pay an interface call on the native path, and the native types' state would still be OneHtml's); a reference assembly with per-RID implementation assemblies (a package cannot replace another package's assembly in the graph reliably, and the native package would have to carry the browser build).

## One C# object per page object

A platform object in the browser is a C# object that holds the page's object (`JSObject`) and nothing else. `Js.Wrap` finds or makes it:

1. a weak table keyed by the runtime's proxy answers when the same proxy comes back;
2. otherwise the bridge gives each page object a number (a `WeakMap` in the page), and a weak table keyed by that number answers, so one object has one C# instance even if the runtime hands out a new proxy for it;
3. otherwise the bridge walks the object's prototype chain to the nearest interface the C# side registered (`Registry.Register<Group>`, generated per spec group), and the generated factory makes the instance of that class (`HTMLDivElement`, `CustomEvent`, ...). A custom element defined in script reports `HTMLElement`, or the typed proxy class registered for its tag name.

So `ReferenceEquals(el.ParentNode, parent)` holds and `is HTMLInputElement` works. A C# instance lives as long as it is reachable; a page object kept alive only by the page gets a new instance when C# sees it again, which differs from the engine only for state a program keeps in a subclass instance. Where the page's browser lacks an interface the spec names (a style declaration that is a `CSSStyleDeclaration` where the spec says `CSSStyleProperties`), the object gets the declared C# class over the same page object.

## The boundary

Every member is one of a few generic bridge calls (`owr-bridge.js`, embedded in the assembly and loaded from a `data:` URL by `InitializeAsync`): get, set, invoke, construct, each taking the page object, the member name and the arguments. The number of `[JSImport]` declarations (`Interop.cs`) therefore does not grow with the API. `[JSImport]` appears only in this package.

- **Arguments.** `Js.Arg` turns a C# argument into the page's: platform objects into their page objects, a union into its held value, a dictionary (`AddEventListenerOptions`, `EventInit`, ...) into a plain object (each generated dictionary writes its own members), numbers into numbers, a sequence into an array, callbacks into page functions. Web IDL's own conversions (WebIDL §3.2) are then the browser's: a bad argument fails the way it does in script.
- **Absent arguments.** Trailing `null` arguments are dropped before the call, because Web IDL converts an absent optional argument and `null` to the same value for every nullable or dictionary parameter.
- **Results.** Strings, numbers, booleans, enums (by their spec strings), platform objects and sequences of them or of strings; `Promise<T>` becomes `Task<T>`.
- **Callbacks.** A C# delegate, listener or typed-proxy callback is registered once and given a page function that reports its number and its first two arguments to one dispatcher. A callback's result is not returned to the page. A registered callback stays registered for the life of the program.
- **Batching.** One member is one crossing, and a list-returning member (`querySelectorAll`, `children`, `classList` iteration) is one crossing for the whole list. Code that makes many nodes or reads many properties should do the bulk in one markup string (`innerHTML`, `DOMParser`) or one call into the page, which is also the cheaper shape in a browser. This slice has no change-set batching layer; the OneUI change sets are the recommended path for UI.
- **Errors.** An exception the page throws arrives as `System.Runtime.InteropServices.JavaScript.JSException` with the page's message and stack text. Mapping it to `DOMException` with the spec names, and stitching stacks across `await`, is the next step; tests assert only that a call throws.

## The loop

The browser runs managed code and script on one thread. `Task` continuations, timers (`Task.Delay`) and the page's tasks and microtasks interleave on the browser's own loop, in the browser's order: a microtask queued with `Window.QueueMicrotask` runs before a `SetTimeout` task, and a C# `await` of a page promise resumes when the page settles it. `AbortSignal.Token` and `CancellationToken.ToAbortSignal()` convert between `AbortSignal` and `CancellationToken`. `BrowserWeb.SettleAsync()` completes after the page's microtasks and its next task.

## Scripts and modules

`BrowserWeb.RunScriptAsync`, `LoadScriptAsync` (classic or module), `AddImportMap` and `ImportModuleAsync` use the page's own script loading, so the page's import map, module graph and CSP apply. `ImportModuleAsync` keeps the namespace object, which is how typed proxies reach a module's exports. The npm step (`RecursiveAI.OneWebRuntime.Build`) writes `assets.zip` with the converted modules and the import map; a host serves its `_npm/` tree and puts `importmap.json` in the page before the first module script (`tools/browser-tests/run.py` does this for the tests).

## Typed proxies

The proxy generator's output compiles against this package as it does against the engine's: the proxy runtime (`JsBridge`, `JsProxy`, `JsRecord`, `ProxyCallback`, ...) is the same source, with `BrowserProxyHost` behind it. A custom element's tag name picks its proxy class, so `document.CreateElement(OwrCounterCard.Tag)` or markup gives the typed object and the page's element is one C# instance. Property reads and writes, method calls (`Task` results are promises), typed events with typed `CustomEvent<T>` details and records work. Module-level members work for modules imported first with `ImportModuleAsync`. A member typed as `any` is `RecursiveAI.OneEcma.JsValue`, which this package declares as a thin holder of the page's value so generated code compiles unchanged; do not reference both this package and OneEcma in one project. Delegate-typed properties are passed as page functions whose result is not returned.

## In OneApp's browser host

`RecursiveAI.OneWebRuntime.Browser.OneApp` puts the web runtime into OneUI components that run in `RecursiveAI.OneApp.Browser`. Each top-level component is a custom element there, and the element is its root (a shadow root by default), so there is no window: the page is the host.

```csharp
await BrowserWeb.InitializeAsync();                       // before Define: mounting happens in connectedCallback, during Define
BrowserApp.Define("owr-shell", _ => new Shell(), o => o.WithWebProxies());
```

`WithWebProxies()` sets `ElementOptions<T>.ElementProxies` to `BrowserElementProxies`, which answers a template's `ref="{Card}"` on a script element with the platform object the web runtime made for the page's element: the typed proxy class registered for the tag, the same instance `document.GetElementById` gives. OneUI's markup compiler finds the proxy classes by the metadata names of `JsElementAttribute`, `JsNameAttribute` and `JsSlotAttribute`, which `.Browser` declares under the same names. The page loads OneApp's `boot()` from `oneui-browser.js`; `tests/BrowserTests` mounts the native sample's `Shell` component unchanged and drives its Lit card and tab container through the proxies.

**Serving npm modules.** The library that holds the `<JsPackage>` items is marked on the app's reference, `<ProjectReference Include="...Elements.csproj" OwrNpmAssets="true" />`, and the app imports `RecursiveAI.OneWebRuntime.Build` (the package does it). The converted modules are then static web assets under `_npm/` (from `dotnet run`, `dotnet watch` and the published site), together with `_npm/importmap.js`, a classic script the page loads before its first module script; it inserts the import map, which cannot be loaded from a file. The assets are defined with their own content root, not as `Content` items in `wwwroot` (the development server answers those with empty bodies). The import map's URLs are absolute under `JsPackageBasePath` (`/_npm/` by default); an app served under a path sets the property to match, and a relative base is a follow-up.

## What is covered

The generated surface covers every group in `idl/app-tier.txt` (DOM, HTML, CSSOM, CSSOM View, events, geometry, fetch, streams, URL, storage, observers, animations, SVG, canvas, ...) because the page implements them; see `Generated/COVERAGE.md` for the members that are still not forwarded (union-typed results, `ObservableArray`, indexers by name, buffer sources, promise-typed attributes, callback results). What is exercised by tests today is in `tests/PlatformTests` (the same source runs on the engine and in the browser: DOM tree, attributes, identity, events with phases, once/duplicates/removal, `AbortSignal`, C# events) and `tests/BrowserTests` (computed style, `getBoundingClientRect`, microtask and timer order, `Task` ↔ `Promise` through `fetch`, scripts, modules, import maps, a custom element defined in script, a Lit component and `@github/tab-container-element` through their generated proxies). The other corpus apps' C# tests drive their window through OneApp and need OneApp's browser host to move over.

## Building and running the tests

```
dotnet run --project tools/IdlGen -- surface --backend browser --src src/RecursiveAI.OneWebRuntime.Browser          # regenerate; add --check for the drift check
dotnet publish tests/BrowserTests -c Release -o <out>                                                              # the browser-wasm app; warning-free
python3 tools/browser-tests/run.py --app <out>/wwwroot --assets <obj>/BrowserTests.Elements/release/owr-npm/assets.zip \
    --chrome <chrome> --driver <chromedriver> --out <work dir>                                                    # headless Chrome for Testing
```

`run.py` serves the app and the npm assets on loopback, opens the page through chromedriver in a fresh profile, waits for `globalThis.__owrResults`, prints pass or fail per test and fails on any `console.error`, uncaught error, unhandled rejection or severe browser log entry the page produces. `.Browser` sets `AllowUnsafeBlocks` (the only project that does): the `[JSImport]` source generator writes marshalling code that needs it; no hand-written code uses unsafe blocks. Run the fetch script with `bash` and pass its output line as `--fetched "$(bash tools/Oracle/fetch/fetch-chrome.sh)"`. The Chrome and chromedriver builds are the pinned ones from `tools/Oracle/fetch/fetch-chrome.sh`.
