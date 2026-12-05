# Architecture

OneWebRuntime implements the web platform once, in C#, and shows it to two languages. This page describes the contracts the parts share. The packages and the rules for names are in the [README](../README.md) and [naming.md](naming.md).

## One implementation, two faces

A Web IDL generator (`tools/IdlGen`) reads the specifications' IDL, kept as data in `idl/`, and emits two things from the same definitions: the public typed C# surface, and the script bindings over the same C# objects. Behaviour is hand-written C# in partial classes beside the generated files. Nothing is written twice and no binding is written by hand.

```
idl/*.idl ──► IdlParser ──► IdlModel (partials and mixins merged)
                                 │
                 ┌───────────────┴───────────────┐
                 ▼                               ▼
      generated C# surface            generated bindings (BindingGroup per spec group)
      (one type per interface)        over the OneEcma host API
                 │                               │
                 └─────── hand-written behaviour ┘
```

## Platform objects and wrappers

- Every interface type derives from `PlatformObject`. One C# instance exists per platform object for its whole life.
- A `WebRealm` pairs one script realm with the host seams and the installed bindings. `WebRealm.Wrap(obj)` returns the realm's one script wrapper for `obj`; the realm keys its cache on the C# object, weakly, so the wrapper lives as long as the object does. `el === el` in script and `ReferenceEquals` in C# state the same fact. A second realm wraps the same object to a different script object.
- Expando properties are properties of the wrapper. They survive while C# holds the object, even when script holds nothing.
- Unwrapping is a brand check: `WebRealm.Unwrap<T>(value, "Node.NodeType")` returns the platform object or throws a script `TypeError` that names the C# member and, for an argument, its path: `Node.NodeType: called on an incompatible receiver (this is number 5); expected a Node object`.
- Script classes extend platform interfaces: a binding's constructor gets `new.target` and builds the wrapper with the prototype of `new.target`, so `class X extends HTMLElement` instances are platform objects with `X`'s members. An existing wrapper becomes an instance of a later-defined class with `Object.setPrototypeOf` (custom element upgrade).

### Registration per spec group

A binding is data, not reflection:

- `InterfaceBinding`: the C# type, the script name, the parent binding, the `[Exposed]` set (`Exposure`) and an installer delegate that builds the constructor and prototype in a realm.
- `BindingGroup`: the bindings of one spec group (`Dom`, `Html`, `Fetch`, …), the groups it depends on, and an installer for the group's global properties.
- `BindingRegistry`: the groups a host offers to documents.

Generated code exposes one static `BindingGroup` per spec group. A group is built only when something reads its property, so an app that registers only the groups it wants lets the trimmer remove the rest, along with their types. There is no static registry and no assembly scan. A C#-only app never touches this namespace and its size does not change.

### One realm per document

`RealmHost<TOwner>` makes realms on demand. Nothing exists until a document first needs script: no engine, no realm, no binding. The first `GetOrCreate(document)` creates the shared engine (one agent, one job queue), the document's realm and installs the registered groups; every later call returns that realm. `HasRealm` and `EngineCreated` observe without creating.

### Nodes and the mutable tree

DOM node objects stand over OneHtml's `MutableNode`. `NodeTable<T>` is a side array indexed by `MutableNode.Slot`, with the node's `Key` checked so a reused slot never returns the old object. An entry is strong while its node is connected and weak once it is detached; `Release(detachedRoot)` forgets a tree's objects and returns its slots to the mutable document. The table does not watch the document: the code that applies tree changes calls `NodeConnected`, `NodeDisconnected` and `Release`, which is the seam for the hooks the mutable layer will provide. A detached tree is weak node by node, so a script that holds only a detached child can lose the parent's object and its expandos; closing that needs a tree-level owner and is the work this seam is for.

## The host decides what leaves the process

`WebHost` carries every host seam; each has a safe default.

| Seam | Type | Default |
|---|---|---|
| Network and WebSocket | `IResourceResolver` | `DenyAllResolver`: every request is a network error |
| Storage locations | `IStorageResolver` (`StorageLocation` → `IStorageArea` of named blobs) | `InMemoryStorageResolver` |
| Clock | `IClock` (wall time and a monotonic reading) | `SystemClock`, the only place real time is read |
| Timers and frames | `IScheduler` | none; supply one or a `ManualClock` |
| Console | `IConsoleSink` receiving `ConsoleMessage` | `DiscardConsole` |
| Permissions | `IPermissionPrompt` | `DenyPermissions` |
| Event-loop thread | `SynchronizationContext` | the caller's |

Nothing else in the engine opens a socket, a file or a clock. `ManualClock` is the deterministic clock and scheduler: `Advance` runs due timers in due order, `RunFrame` runs frame callbacks; `WebHost.Deterministic` builds a host from it.

## The event loop

`IEventLoop` is the HTML event loop on the host's `SynchronizationContext`, so C# continuations and script interleave in spec order on one thread.

- **Tasks** are queued by `TaskSource` (DOM manipulation, user interaction, networking, history traversal, timer, posted message, database access, file reading, idle). Each source keeps its order.
- **Microtasks** are one first-in-first-out queue (`IMicrotasks`) for promise jobs, `queueMicrotask` callbacks and the mutation observer notification, with checkpoints after every task and after callbacks that return to an empty script stack.
- **Commit.** `ICommitParticipant`s run after each task and each microtask checkpoint, so everything script did in between is one commit to the mutable document.
- **Rendering.** The host reports rendering opportunities. "Update the rendering" runs `IRenderingStep`s in the order of `RenderingStepKind` (resize, scroll, media queries, animations, fullscreen, animation frame callbacks, style and layout with resize observers, intersection observers, paint), then commits.

### Task and promise

`IPromiseBridge` fixes the mapping. A web API that returns `Promise<T>` is a C# method returning `Task<T>`, and the bridge makes the script promise. Rejection and exception map both ways: a `DOMException` rejects with its wrapper, a `JsException` with its script value, a cancellation with the abort reason or an `AbortError`, anything else with a script `Error` that names the .NET type and keeps its stack; a promise rejected with a platform exception faults the task with that exception, any other value with `JsRejectedException`. `IAbortSignalSource` is the one shape through which an `AbortSignal` and a `CancellationToken` are two views of the same cancellation.

## Modules

`IModuleLoader` implements HTML's module fetching (§8.1.5): a module map keyed by URL and type, import maps (`IImportMap`, registered before the first module load), and `FetchModuleGraphAsync`, which fetches a module and all its static dependencies through the resolver before anything evaluates. The script engine resolves imports synchronously, so evaluation reads the finished map with `TryGetFetched`; dynamic `import()` awaits a graph fetch first. JSON and CSS modules (`ModuleType`) are loaded by the same path.

## What the bindings need from the script engine

The feasibility tests in `tests/OneWebRuntime.Tests` build the wrapper contract on the script engine's public host API as released, and pass: one wrapper per object and realm, the same instance back, expandos, wrong-receiver and wrong-argument `TypeError`s naming the member, a non-constructible interface (`Illegal constructor`), script subclassing through `new.target`, upgrade through `Object.setPrototypeOf`, a C# exception reaching script with its type, one shared FIFO for promise jobs and host microtasks, and one realm per document created lazily. What the engine does not offer yet, and what each costs today:

| Need | Today |
|---|---|
| Host job-queue hook | Promise jobs live in the engine's own queue and `IJsHost.JobEnqueued` only observes. A host microtask is queued as a reaction on an already resolved promise, which shares the queue and the order; a hook to enqueue a host callback would remove the detour and its rejection bookkeeping. |
| Host-defined global object | The global is the engine's own object. A platform object cannot be the global, so `window === globalThis` and a `Window` prototype chain with native accessors need a way to attach a platform object and a prototype to a realm's global. |
| Exotic indexed and named objects | `NodeList[0]`, `HTMLCollection`, `DOMStringMap`, `Storage`, `CSSStyleDeclaration` and `window[name]` need indexed and named property handlers (Web IDL "legacy platform objects"). A `Proxy` over a wrapper fails the identity and brand checks (tested). |
| Module host hooks | `IJsHost.ResolveModule` is synchronous and returns source text only. JSON and CSS modules need synthetic modules with host evaluation; `import()` needs an asynchronous hook; `import.meta` has `InitializeImportMeta`, which is enough. |
| Error and stack capture | A .NET exception arrives as `Error` with `dotnetType` and its frames, and `JsException.Report` carries the stitched stack. Web APIs also need to capture the script stack at a call (for `console.trace`, `DOMException.stack`, `ErrorEvent`) and to create a `DOMException` that is an `Error` with the platform's prototype. |
| Brand checks and accessors | Done with `NewFunction` and `DefineAccessor` plus `WebRealm.Unwrap`; a generated class needs thousands of them, so the cost of creating a function per member per realm matters. Prototype objects shared across realms of one engine, or lazily created members, would cut it. |
| `new.target` and `class extends HTMLElement` | Works (`HostConstructor` receives `newTarget`). Construction that returns an existing object for upgrade works the same way. |

## Packages

`.Browser` runs the same C# surface over the real DOM in `browser-wasm`; `.Generators` turns TypeScript declarations and custom element manifests into typed proxies ([proxies.md](proxies.md)); `.Build` resolves npm packages at build time ([js-packages.md](js-packages.md)).
