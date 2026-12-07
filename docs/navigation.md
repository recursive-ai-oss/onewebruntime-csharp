# Navigation across documents

HTML §7.3 (navigables), §7.4 (navigating, session history), §7.1.1 (origins), §7.2.3 (`WindowProxy`).

## Model

- `Navigable` (`OneWebRuntime.Navigation`) is a top-level traversable: it owns the session history and shows one document at a time. `Navigable.Create(host)` makes an empty one; `Navigable.Adopt(context)` makes an existing `ScriptingContext` its first document. The headless page adopts one by default (`HeadlessPage.Navigable`).
- One `ScriptingContext` (engine, realm, `Window`, event loop state) per document. The navigable owns one `WindowProxy`: the C# object and the JS object keep their identity across navigations; the JS one is retargeted at each new global.
- Session history is one list shared by every document of the navigable. Entries remember their document id; a traversal within one document's entries happens in place, any other entry is loaded again through the navigable (there is no back/forward cache, so the URL is refetched and `history.state` restored; `pageshow.persisted` is always false).
- C# API: `NavigateAsync(url, kind)`, `ReloadAsync()`, `TraverseAsync(delta)`, `HistoryLength`, `HistoryIndex`, `HistoryUrls`, `DocumentCreated`/`DocumentActivated`/`DocumentLoaded`. A navigation started while another is pending supersedes it (`NavigationOutcome.Superseded`).

## Navigate

Fragment-only navigations and `pushState` stay in the document. Everything else goes through the navigable: fetch through the resolver, then by content type: HTML is parsed into a new document; `text/plain` and `image/*` get a generated document; XML types are handled; other types end as `NavigationOutcome.Unsupported` (no download seam). 4xx and 5xx responses show their body. The `Referer` header is not sent. Only BOM and UTF-8 decoding is done.

Order, as the spec gives it: policy `Decide`; `beforeunload` (cancelled: the policy's `ConfirmLeave`, default leave); fetch; `pagehide` and `unload` on the old document, which is then discarded (timers cleared, workers terminated, queued tasks dropped); the new document is created, parsed, `DOMContentLoaded`, `pageshow`, `load`. `javascript:` URLs run in the current document; a string result replaces the document with a history Replace, other results change nothing. `about:blank` inherits the creator's origin; `data:` documents have an opaque origin.

Unverified against Chrome (traces in `testdata/oracle/navigation`): `beforeunload` is fired synchronously in the navigating task; a `javascript:` string result replaces the entry and skips `beforeunload`.

## Host seams

`WebHost.NavigationPolicy` (`INavigationPolicy`): `Decide(request)` answers `Proceed`, `Cancel` or `Handled` before anything happens (open an external link in the system browser, answer `Handled`), and `ConfirmLeave` is the prompt when `beforeunload` was cancelled. `WebHost.Navigation` (`INavigationHost`) still receives navigations of a document that no navigable shows, so existing hosts keep working.

## Hosts

- **Headless**: real navigation by default; `HeadlessOptions.NavigationPolicy`. The WPT harness is injected into the first document only, so a test that navigates its own page loses its results.
- **OneApp**: the window's document belongs to OneApp's page, so the engine cannot swap it for another: no navigable is adopted. Cross-document navigations reach `OneAppWebRuntimeOptions.NavigationPolicy` and then `.Navigation`; by default they are ignored. OneApp has no shell seam for opening an address in the system browser, so no default does that; a host that wants it implements `INavigationPolicy`. Links are not followed.
- **Browser (`browser-wasm`)**: the real browser owns navigation; `location` and `history` are the browser's own, and there is no `Navigable`.

## Origin access

`Hosting/OriginAccess.cs` has the shared same-origin check and `CheckLocationAccess` (HTML §7.2.4). It is what iframes use for cross-origin `WindowProxy` access.

## Not done

Back/forward cache; `BeforeUnloadEvent.returnValue` strings (a handler's `preventDefault` or return value cancels); legacy encodings; downloads; `blob:` navigation; named and `_blank` link targets and `download` links (nothing happens); `visibilitychange` on unload; document `contentType` for plain-text and image documents.
