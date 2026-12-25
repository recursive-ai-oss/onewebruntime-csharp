# Window-level platform APIs

History and Location (same document), messaging, Web Crypto, timing and Navigator. All run on the event-loop thread of a `ScriptingContext`; platform constructors (`new MessageChannel()`, `new BroadcastChannel(name)`, `new PerformanceObserver(cb)`, `new PerformanceMark(name)`) need an active environment: call them inside a loop task or under `ScriptingContext.MakeCurrent()`.

## History and Location (HTML §7.2, §7.4)

- `SessionHistory` holds this document's entries only; `history.length` counts them.
- Fragment navigation (`location.hash`, `location.assign("#x")`): new entry, `popstate` fired synchronously, `hashchange` queued as a DOM-manipulation task. `pushState`/`replaceState` fire nothing. `go/back/forward` queue a history-traversal task that fires `popstate`, then queues `hashchange` when the fragment differs.
- Anything else (other path/query, other document, `reload()`, `go(0)`, traversal past the ends) is performed by the `Navigable` showing the document (see `navigation.md`; `history.length` then counts the whole session history); a document no navigable shows hands it to `WebHost.Navigation` (`INavigationHost`), whose default ignores it. `RecordingNavigation` is for tests.
- `pushState` URL rules follow "can have its URL rewritten"; `history.state` is a structured clone, the same object until the entry changes.
- Not done: `:target` (waits for OneHtml's host-fed target).
- Deviation, observed in Chrome 156: a `setTimeout(0)` set right after `history.back()` can run before the traversal; here the traversal task is queued first and runs first.

## Messaging (HTML §9)

`MessagePort` state (`PortState`) is separate from the port object so a transferred port keeps receiving while in transit. The queue starts disabled: `Start()` or setting the `message` handler (`SetEventHandler`) enables it; `addEventListener` and the C# `Message` event do not. `window.postMessage` checks `targetOrigin` and queues a posted-message task on the target window's loop. `BroadcastChannel` reaches other environments of the same origin that share the host's `Storage` resolver, in DOM-manipulation tasks. Script values go through `ScriptingContext.ForeignCloneHost` (set by the bindings). `MessageEvent.source` is not generated (the IDL union names `ServiceWorker`).

## Web Crypto

SHA-1/256/384/512; HMAC; AES-CTR/CBC/GCM/KW; RSASSA-PKCS1-v1_5, RSA-PSS, RSA-OAEP; ECDSA and ECDH on P-256/384/521; PBKDF2; HKDF; generate/import/export (raw, spki, pkcs8, jwk), derive, wrap/unwrap. Operations run on the loop thread and settle in a later loop task. BCL limits: AES-GCM takes every tag length and iv length the specification allows (the BCL for 12-byte ivs and the tag sizes the platform reports, a managed GCM over AES otherwise); RSA exponent 65537 only; RSA-OAEP no label; RSA-PSS salt equal to the hash length. Ed25519, X25519, SHA-3 and post-quantum algorithms report `NotSupportedError`. On `browser-wasm` the BCL supports only hashing and HMAC; the browser backend uses the browser's own SubtleCrypto. SHA-1 is kept because the specification registers it.

## Timing and idle

`performance.now/timeOrigin` read the host clock; marks, measures and `PerformanceObserver` (`mark`, `measure`, `navigation`, `resource`, `paint`, `largest-contentful-paint`, `layout-shift`, `longtask`) follow User Timing and Performance Timeline. `requestIdleCallback` is in `IdleCallbackService`.

Navigation Timing and Resource Timing: the engine notes when it asked the host's resolver, when the answer came, when the body ended and how long it was; a resolver adds the network's side with `ResourceResponse.Timing` (offsets from the call, so no clock is shared). A host that had begun before it was asked sets `ResourceTiming.Start`, and reports a fetch the engine never asked for with `ScriptingContext.ReportResourceTiming`; an address makes one such entry. Without it the name lookup and connection times equal `fetchStart`. `Timing-Allow-Origin` decides what a page sees of another origin. The time origin of a navigated document is the start of its navigation; a document the embedder made itself has no fetch times. Requests of workers and the loads of frames' documents make no entries in the page.

Paint, largest paint, layout shift and long task entries: after a rendering update the engine looks for the first paint. Largest paints and layout shifts are only computed while a page has observed them, so a buffered observer that comes late gets the largest thing on screen then, and no earlier shifts. A shift is a box whose offset position moved by 3 pixels or more between two updates with the same scroll position, so transforms and scrolling do not count. A look for either of these two visits the whole document. In a document of 2,000 nodes or more the looks are therefore spaced out (a millisecond for each 20 nodes, at most half a second): a shift is then a move between two looks, so moves of under 3 pixels a frame can add up to one. Background images do not count as contentful. An image of under 0.05 bits for each pixel it covers is not a largest contentful paint (observed in Chrome). On a manual clock no time passes during a fetch, so its times can be equal, and zero for the document. Long tasks are tasks of the loop over 50 ms on the host's clock.

## Navigator

Values come from `WebHost.Navigator` (`NavigatorInfo`, defaults documented on each member). `ScriptingContext.SetOnLine` fires `online`/`offline`.

## The device, and what there is none of

`navigator.connection`, `deviceMemory`, `doNotTrack` and `getBattery()` answer from `NavigatorInfo`, whose defaults say nothing about the machine: a 4g connection, 8 GB, no preference, a full battery. Change them with `NavigatorInfo.Update` and `HostSettingsChanged` for the `change` events. Camera and microphone, wake lock, voices and recording are refused or empty, as their specifications say for a browser without them; `vibrate()` does nothing.

## Scheduling, locks, transitions and trusted types

- `scheduler.postTask` runs one task per loop task, highest priority first. `scheduler.yield` takes the priority and signal of the running callback only until that callback awaits.
- Web Locks are shared by the documents and workers of a storage key, between pages that share a storage resolver.
- `document.startViewTransition` always skips the animation: the update runs in its own task and `ready` rejects with `AbortError`.
- Trusted Types are not enforced, so CSP's `require-trusted-types-for` and `trusted-types` have no effect; enforcing them needs the default policy run at each string sink, the policy names checked, and a script engine hook for `eval` (HostGetCodeForEval). Without that hook, `createScript` returns the policy's string.
- `ReportingObserver` is never called: no reports are made, and Content Security Policy violations are not yet delivered to it.

## Event handler content attributes (HTML §8.1.8.1, §8.1.8.2)

`onclick="..."` and the other handler attributes compile lazily, on the first dispatch or the first read of the IDL property. The function is
built by `Hosting/EventHandlerCompiler` with the document, the form owner and the element in its scope chain (in that order, innermost last) and
`event` as its parameter (`onerror` on a Window gets the five arguments). A source that does not parse is reported as an error event and
the handler stays `null`; it is never thrown into the setter. Setting the IDL property to `null` deactivates the handler (its place in the
listener list is lost) and setting it back activates it at the end. `<body>` and `<frameset>` forward the window-reflecting handlers
(`onload`, `onerror`, `onhashchange`, ...) to the Window. Nodes that arrive without attribute changes (fragment parsing, cloning, a document
parsed before its scripting context existed) activate their attributes on insertion, cloning or when the context is created. Source positions
are the document URL and the line within the attribute value. No script realm is created for a document without handler attributes.

## The `CSS` namespace

`CSS.escape`, `CSS.supports` (both forms) and `CSS.registerProperty` are bound. The CSS Typed OM numeric factories (`CSS.px`, `CSS.deg`, ...) are
bound too; see `typed-om.md`.

## Selection, DOMParser, geometry

- `Selection` (`getSelection()`, `document.getSelection()`): one per document over the live ranges; `selectionchange` is queued once per change on
  the user-interaction task source.
- `DOMParser.parseFromString` for the HTML and XML types (a well-formedness error gives a document with a `parsererror` element). In an XML document `insertAdjacentHTML` and `Range.createContextualFragment` use OneHtml's XML fragment parsing, with the namespaces in scope at the context element.
- `DOMMatrix`, `DOMMatrixReadOnly` (including the CSS transform-list parser and `DOMPointReadOnly.matrixTransform`), `DOMQuad`, and
  `getBoxQuads` on elements, text nodes and the document. `margin` boxes report the border box (the layout seam has no margins), and
  `Range.getClientRects` covers ranges that select whole elements only (no text geometry yet). `fromFloat32Array` and `toFloat32Array` work from
  C# only.
- `HTMLCanvasElement.width`/`height` reflect their attributes (default 300x150). `getContext` returns null until the host sets `WebHost.Canvas`
  (see `canvas.md`), as in a browser that cannot make the context.
- Not supported on purpose, feature-detectable: `document.startViewTransition`, `Highlight` and `CSS.highlights`.
- `HTMLImageElement` loads images when the host sets `WebHost.ImageDecoder`; see `images.md`. Without a decoder `IImageSource` answers and `load`/`error` do not fire.

## Tests and Chrome comparison

`WindowPlatformTests`, `PerformanceTests`, `CryptoTests` (vectors: FIPS 180, RFC 2202/4231/3394/6070/5869/6979, NIST SP 800-38A, GCM test case 2), `OracleOrderTests` against `testdata/oracle/window-order/chrome.expected.json` (Chrome for Testing 156.0.8078.47).

## WPT files for later (need the bindings)

`html/browsers/history/` (same-document parts), `webmessaging/`, `WebCryptoAPI/`, `hr-time/`, `user-timing/`, `performance-timeline/`, `requestidlecallback/`.
