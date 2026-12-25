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
3. otherwise the bridge walks the object's prototype chain to the nearest interface the C# side registered (`Registry.Register<Group>`, generated per spec group; `WebGroups.Platform` holds the specs too small for a bit each: device information and wake locks, web locks, reporting, task scheduling, speech synthesis, Trusted Types and view transitions), and the generated factory makes the instance of that class (`HTMLDivElement`, `CustomEvent`, ...). A custom element defined in script reports `HTMLElement`, or the typed proxy class registered for its tag name.

So `ReferenceEquals(el.ParentNode, parent)` holds and `is HTMLInputElement` works. A C# instance lives as long as it is reachable; a page object kept alive only by the page gets a new instance when C# sees it again, which differs from the engine only for state a program keeps in a subclass instance. Where the page's browser lacks an interface the spec names (a style declaration that is a `CSSStyleDeclaration` where the spec says `CSSStyleProperties`), the object gets the declared C# class over the same page object.

## The boundary

Every member is one of a few generic bridge calls (`owr-bridge.js`, embedded in the assembly and loaded from a `data:` URL by `InitializeAsync`): get, set, invoke, construct, each taking the page object, the member name and the arguments. The number of `[JSImport]` declarations (`Interop.cs`) therefore does not grow with the API. `[JSImport]` appears only in this package.

- **Arguments.** `Js.Arg` turns a C# argument into the page's: platform objects into their page objects, a union into its held value, a dictionary (`AddEventListenerOptions`, `EventInit`, ...) into a plain object (each generated dictionary writes its own members), numbers into numbers, a sequence into an array, callbacks into page functions. Web IDL's own conversions (WebIDL §3.2) are then the browser's: a bad argument fails the way it does in script.
- **Absent arguments.** Trailing `null` arguments are dropped before the call, because Web IDL converts an absent optional argument and `null` to the same value for every nullable or dictionary parameter.
- **Results.** Strings, numbers, booleans, enums (by their spec strings), platform objects and sequences of them or of strings; `Promise<T>` becomes `Task<T>`.
- **Callbacks.** A C# delegate, listener or typed-proxy callback is registered once and given a page function that reports its number and its first two arguments to one dispatcher. Every argument the page passes reaches the callback, and its result goes back (a task as a promise). A registered callback stays registered for the life of the program. The generated surface adapts each other callback type where it is passed, reading the page's arguments as the delegate declares them; an optional dictionary the page passes to a callback arrives as null, a member whose callback needs a required one keeps the not-implemented body, and a custom element constructor cannot be passed (define elements from script).
- **Batching.** One member is one crossing, and a list-returning member (`querySelectorAll`, `children`, `classList` iteration) is one crossing for the whole list. Code that makes many nodes or reads many properties should do the bulk in one markup string (`innerHTML`, `DOMParser`) or one call into the page, which is also the cheaper shape in a browser. This slice has no change-set batching layer; the OneUI change sets are the recommended path for UI.
- **Errors.** The bridge describes every error the page throws (`owr-dom:` for a `DOMException`, `owr-err:` for the others, with the page's stack text) and `PageErrors` maps it: a `DOMException` is a `DomException` with the spec name and legacy code (WebIDL 3.14.3), a `TypeError` an `ArgumentException`, a `RangeError` an `ArgumentOutOfRangeException` (the reverse of how the engine's bindings throw them into script), any other error a `JSException` whose message holds the stack. The mapped exception keeps the page's stack in `Exception.Data["page.stack"]`, and its .NET stack is the async stack of the call awaited, so a failure shows both. A .NET exception thrown in a callback reaches the page as an `Error` whose message is the exception's `ToString()` (type, message, .NET frames); a task a callback returns becomes a promise that rejects with the same text.

## The loop

The browser runs managed code and script on one thread. `Task` continuations, timers (`Task.Delay`) and the page's tasks and microtasks interleave on the browser's own loop, in the browser's order: a microtask queued with `Window.QueueMicrotask` runs before a `SetTimeout` task, and a C# `await` of a page promise resumes when the page settles it. `AbortSignal.Token` and `CancellationToken.ToAbortSignal()` convert between `AbortSignal` and `CancellationToken`. `BrowserWeb.SettleAsync()` completes after the page's microtasks and its next task.

## Scripts and modules

`BrowserWeb.RunScriptAsync`, `LoadScriptAsync` (classic or module), `AddImportMap` and `ImportModuleAsync` use the page's own script loading, so the page's import map, module graph and CSP apply. `ImportModuleAsync` keeps the namespace object, which is how typed proxies reach a module's exports. The npm step (`RecursiveAI.OneWebRuntime.Build`) writes `assets.zip` with the converted modules and the import map; a host serves its `_npm/` tree and puts `importmap.json` in the page before the first module script (`tools/browser-tests/run.py` does this for the tests).

## Typed proxies

The proxy generator's output compiles against this package as it does against the engine's: the proxy runtime (`JsBridge`, `JsProxy`, `JsRecord`, `ProxyCallback`, ...) is the same source, with `BrowserProxyHost` behind it. A custom element's tag name picks its proxy class, so `document.CreateElement(OwrCounterCard.Tag)` or markup gives the typed object and the page's element is one C# instance. Property reads and writes, method calls (`Task` results are promises), typed events with typed `CustomEvent<T>` details and records work. Module-level members work for modules imported first with `ImportModuleAsync`. A member typed as `any` is `RecursiveAI.OneEcma.JsValue`, which this package declares as a thin holder of the page's value so generated code compiles unchanged; do not reference both this package and OneEcma in one project. Delegate-typed members are passed as page functions; their result goes back to the page.

## In OneApp's browser host

`RecursiveAI.OneWebRuntime.Browser.OneApp` puts the web runtime into OneUI components that run in `RecursiveAI.OneApp.Browser`. Each top-level component is a custom element there, and the element is its root (a shadow root by default), so there is no window: the page is the host.

```csharp
await BrowserWeb.InitializeAsync();                       // before Define: mounting happens in connectedCallback, during Define
BrowserApp.Define("owr-shell", _ => new Shell(), o => o.WithWebProxies());
```

`WithWebProxies()` sets `ElementOptions<T>.ElementProxies` to `BrowserElementProxies`, which answers a template's `ref="{Card}"` on a script element with the platform object the web runtime made for the page's element: the typed proxy class registered for the tag, the same instance `document.GetElementById` gives. OneUI's markup compiler finds the proxy classes by the metadata names of `JsElementAttribute`, `JsNameAttribute` and `JsSlotAttribute`, which `.Browser` declares under the same names. The page loads OneApp's `boot()` from `oneui-browser.js`; `tests/BrowserTests` mounts the native sample's `Shell` component unchanged and drives its Lit card and tab container through the proxies.

**Serving npm modules.** The library that holds the `<JsPackage>` items is marked on the app's reference, `<ProjectReference Include="...Elements.csproj" OwrNpmAssets="true" />`, and the app imports `RecursiveAI.OneWebRuntime.Build` (the package does it). The converted modules are then static web assets under `_npm/` (from `dotnet run`, `dotnet watch` and the published site), together with `_npm/importmap.js`, a classic script the page loads before its first module script; it inserts the import map, which cannot be loaded from a file. The assets are defined with their own content root, not as `Content` items in `wwwroot` (the development server answers those with empty bodies). The import map's URLs are absolute under `JsPackageBasePath` (`/_npm/` by default); a `browser-wasm` project defaults to the relative `_npm/`, which `importmap.js` resolves against the document's base URL when it runs (the map in the archive keeps the absolute form, so the engine's host reads the same archive), so an app served under a path works without setting it; set `JsPackageBasePath` to `/_npm/` to pin the absolute form.

## What is covered

The generated surface covers every group in `idl/app-tier.txt`; `Generated/COVERAGE.md` counts the members still not forwarded: union results other than two interfaces (or a string), `ObservableArray`, indexers by name, buffer sources other than `ImageData.data`, promise-typed attributes and callbacks of platform delegate types other than `Function`, `VoidFunction`, `FrameRequestCallback` and `EventListener`. The corpus tests use none of them.

`tests/PlatformTests` (shared with the engine) and `tests/BrowserTests` cover the platform; the corpus entries are `tests/Corpus/<Entry>Corpus.cs`, one source run by the native suite (`tests/OneWebRuntime.Samples.Tests`) on a OneApp window and by the browser host in a page (`run.py --corpus-obj`, one fresh page per test because an app's modules cannot be unloaded). A test drives the app through `IAppDriver` (`samples/Driver`): the window implements it with its own input injector, the browser host with `owr-driver.js` (pointer and keys through the runner's input pipeline). The sample's component is the native `Shell` compiled for the browser (`tests/BrowserShells`) and mounted as a light-DOM custom element.

What differs from the native run, per entry:

- **All:** input is dispatched events, not the window's injector, so a control's default action that a dispatched event does not run is emulated (see above); the page's loop is Chrome's, so a wait is an `await`; the viewport is set to the native window's size by the runner; pixels are not compared (the browser is Chrome).
- **Chart:** the canvas capture test (`The_window_paints_the_charts_canvas_bitmaps_into_a_capture`) is native-only.
- **Utilities:** the host-clock test is native-only; the schema test is given a dictionary where the native one also feeds a script-made object.
- **Vue:** the development/production pair is native-only (two builds of one page).
- **Pointer:** moves, presses, releases, clicks, drags and wheel turns are sent by `run.py` to the browser's own input pipeline (`Input.dispatchMouseEvent` at page coordinates): trusted pointer and mouse events, hover state, focus on press, label and checkbox activation, caret placement, and scrolling by the wheel are the browser's, so a click that a page changes the layout under (a field's blur shows an error and moves the button) behaves as a user's. Without the runner's channel the driver falls back to dispatched events (release where the pointer now is, `change` on blur, a wheel default that scrolls).
- **Keyboard:** typing and every key press (Enter, Space, Escape, Tab, arrows, Home/End, chords such as Control-Z and Control-F) are sent by `run.py` to the browser's own input pipeline (`Input.dispatchKeyEvent`, `Input.insertText`): trusted keydown, beforeinput, input and keyup, the browser's default actions (focus moves through shadow trees, button activation, implicit submission, a dialog's close request, editing commands) and user edits, so constraint validation such as `minlength` applies. The page queues the events and waits until the runner has sent them. Without the runner's channel the driver falls back to dispatched events and `execCommand`.
- **Page setup:** the test page has no body margin and the shell's host element is a block, as the window's page root is (tests click at window coordinates); the runner sets the page's time zone to UTC (the engine's clock zone) and emulates focus so `focus()` and `blur()` fire events. A test that provokes a page error on purpose names it (`CorpusCase.AllowedPageError`); any other console error, uncaught error or unhandled rejection fails the test. A failing test's message begins with the page's `__facts()`, and a timed-out wait adds the focused element, the console tail and the shell log.
- **Editor, Material, Shoelace:** a step passes when the page reaches the state the tour waits for, as natively; nothing is waived.

## Building and running the tests

```
dotnet run --project tools/IdlGen -- surface --backend browser --src src/RecursiveAI.OneWebRuntime.Browser          # regenerate; add --check for the drift check
dotnet publish tests/BrowserTests -c Release -o <out>                                                              # the browser-wasm app; warning-free
python3 tools/browser-tests/run.py --app <out>/wwwroot --assets <obj>/BrowserTests.Elements/release/owr-npm/assets.zip \
    --chrome <chrome> --driver <chromedriver> --out <work dir> [--corpus-obj <artifacts obj folder> [--samples react,vue] [--only-corpus]]                                                    # headless Chrome for Testing
```

`run.py` serves the app and the npm assets on loopback, opens the page through chromedriver in a fresh profile, waits for `globalThis.__owrResults`, prints pass or fail per test and fails on any `console.error`, uncaught error, unhandled rejection or severe browser log entry the page produces. `.Browser` sets `AllowUnsafeBlocks` (the only project that does): the `[JSImport]` source generator writes marshalling code that needs it; no hand-written code uses unsafe blocks. Run the fetch script with `bash` and pass its output line as `--fetched "$(bash tools/Oracle/fetch/fetch-chrome.sh)"`. The Chrome and chromedriver builds are the pinned ones from `tools/Oracle/fetch/fetch-chrome.sh`.
