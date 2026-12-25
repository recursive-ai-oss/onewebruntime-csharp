# Navigation across documents

HTML §7.3 (navigables), §7.4 (navigating, session history), §7.1.1 (origins), §7.2.3 (`WindowProxy`).

## Model

- `Navigable` (`OneWebRuntime.Navigation`) is a top-level traversable: it owns the session history and shows one document at a time. `Navigable.Create(host)` makes an empty one; `Navigable.Adopt(context)` makes an existing `ScriptingContext` its first document. The headless page adopts one by default (`HeadlessPage.Navigable`).
- One `ScriptingContext` (engine, realm, `Window`, event loop state) per document. The navigable owns one `WindowProxy`, and the C# object keeps its identity across navigations. The JS object is retargeted at the new global only where something outside the old document can hold it: in a frame, in a window that has ever opened one with an opener or been opened so, from the initial `about:blank` to a document of its origin, and for a `javascript:` URL's markup. Elsewhere each document has its own, because what a script keys on it (a `WeakMap` entry) would otherwise keep every earlier document. Script still run in a document left that way reaches its own window and can do nothing to the tab (`ScriptingContext.LeftBehind`).
- Session history is one list shared by every document of the navigable. Entries remember their document id; a traversal within one document's entries happens in place, any other entry is loaded again through the navigable (the URL is refetched and `history.state` restored), unless the host kept its document (`WebHost.KeepDocument`), which is then shown as it was left, with `pageshow.persisted` true. A page that after `pagehide` still has or waits for a Web Lock, or has an unfinished IndexedDB transaction or request, is not kept; its transactions run to their end first, for at most about half a second; what has not committed then is rolled back. A kept page connected to a database is discarded when another page upgrades or deletes it.
- A navigation started while another is pending supersedes it (`NavigationOutcome.Superseded`), and so does one whose document replaces a document that was still loading. One exception, as browsers have it: while a navigation the host asked for (`NavigateAsync`, `ReloadAsync`, `TraverseAsync`) is being fetched, one that a page starts without a user's act (`location`, a meta refresh, `history.go`, a script's click or submit) is dropped, so a page that keeps reloading itself can be left. A user's click or submit still wins.

## C# API

- Start: `NavigateAsync(url, kind)` or `NavigateAsync(NavigationRequest)` with `Method`, `Body`, `ContentType` and `Referrer`; `ReloadAsync()`; `TraverseAsync(delta)`. The task gives a `NavigationResult`: outcome, URL, HTTP `Status` and, for a failed request, `Error`.
- History: `HistoryLength`, `HistoryIndex`, `HistoryUrls`; go to entry `i` with `TraverseAsync(i - HistoryIndex)`. `HistoryUrls` gives the top-level address at each entry, so a frame's entry repeats its page's.
- Events: `DocumentCreated` (environment exists), `DocumentActivated` (commit), `DocumentContentLoaded`, `DocumentLoaded` (after `load` and `pageshow`), `SameDocumentNavigated` (with a `SameDocumentNavigationKind`: fragment, history update or traversal), `NavigationRefused` (the address and the rule that refused it; a refused frame shows an empty document, which the events above report too).
- `Stop()` gives up the navigation being fetched. It is how a host ends a page that keeps reloading itself; what the scripts of a document still loading ask for after it is ignored too.
- `InitScripts` run in every new document once it is the active one, before its own scripts.

## Navigate

Fragment navigations and `pushState` stay in the document. Everything else goes through the navigable and `WebHost.Resolver`.

- What is shown: HTML; XML types; `text/plain`, CSS, JavaScript, JSON and `text/vtt` as text; images. 4xx and 5xx responses show their body. 204 and 205 leave the document (`NoContent`). Bytes are decoded as HTML says: byte order mark, the `Content-Type` charset, the `<meta>` declaration (looked for in the first 64 KiB), then windows-1252. XML types use their XML declaration and default to UTF-8, as JSON does. `document.characterSet` reports the result, and a classic script without a charset of its own is read in it. Style sheets, modules and workers are read as UTF-8.
- A fragment scrolls to the element with that id, or the `a` with that name, after a fragment navigation and after `DOMContentLoaded`; `:target` does not match yet. A URL that `System.Uri` cannot hold is not requested.
- Anything else, `Content-Disposition: attachment` and links with a `download` attribute are offered unread to `INavigationPolicy.TakeResponse`, which is how a host downloads. Nobody taking it ends as `Unsupported`.
- Links and `location` send `Referer` as the document's referrer policy says (`Referrer-Policy` header or `meta name=referrer`, by default `strict-origin-when-cross-origin`); a link's `referrerpolicy` attribute and `rel=noreferrer` come first. `document.referrer` reports what was sent.
- A reload, or a traversal to a document that came from a POST, sends the same request again without asking; `Decide` sees the method and can refuse. A redirected POST is reloaded as a GET of the final URL.
- `sessionStorage` belongs to the navigable: its documents share it, another navigable has its own.
- Entries that shared a document keep sharing the one loaded again for any of them.

Order: policy `Decide`; `beforeunload` (cancelled: `ConfirmLeave`, default leave); fetch; then on the old document `pagehide`, `visibilitychange` (hidden) and `unload`, after which it is discarded (timers cleared, workers terminated, queued tasks dropped) and cannot navigate; the new document is created, init scripts run, it is parsed, `DOMContentLoaded`, `load`, `pageshow`.

`beforeunload` fires inside the navigating task, before the script that navigated continues, as Chrome does; the specification queues a task for it.

`javascript:` URLs run in the target document. A string result replaces the document and always replaces the history entry (HTML "the navigation must be a replace"); other results change nothing. The first navigation away from the initial `about:blank` replaces it, and so does a `location` navigation from a document that has not finished loading. `about:blank` inherits the creator's origin; `data:` documents have an opaque origin.

## Forms, targets and new windows

In a document a `Navigable` shows, the engine submits forms itself unless the host set `WebHost.FormSubmission`: GET, and POST as URL-encoded, `multipart/form-data` (with files) or `text/plain`, with the submitter's `formaction`, `formmethod`, `formenctype` and `formtarget`. A form has one planned submission; submitting again before it starts replaces it. A POST names its `Origin`. Text is encoded as UTF-8 whatever `accept-charset` says.

Links, areas and forms go to their `target` (or `<base target>`): `_self`, `_parent`, `_top`, a frame or window of that name the document may navigate, or a new window. `window.open` follows the same rules and returns the window (another origin's has only what HTML allows), or null with `noopener`. A frame can open one: it is then the `opener`. A sandboxed frame needs `allow-popups`, and its popup stays sandboxed without `allow-popups-to-escape-sandbox`. A popup of its opener's origin shares its script engine, so objects pass between them. New windows come from the host (`WebHost.Windows`, an `IWindowHost`); without one nothing opens. A page needs transient user activation, which each new window uses up, unless the host allows popups, and one window and those opened from it can have 20 open at once. `_blank`, `rel=noopener` and `rel=noreferrer` give no opener. `Navigable.Close()` unloads and discards the document; `window.close()` works for a window a page opened or one with a single history entry.

When a `beforeunload` listener cancels, `WebHost.Dialogs` is asked (`ScriptDialogKind.BeforeUnload`) if the page has had a user gesture, else `INavigationPolicy.ConfirmLeave`. `beforeunload`, `pagehide` and `unload` listeners cannot open dialogs or windows. `Navigable.TryClose()` closes with that question; `Close()` does not ask.

A window asks another to navigate through that window's own loop. A `javascript:` URL runs only when the asker has the target's origin, and no page can take a window to a `data:` URL.

`<meta http-equiv=refresh>` and a `Refresh` header navigate after their delay, counted from the end of the load, and replace the history entry; `Navigable.Stop()` cancels a waiting one.

A person's click on a link with Control (or Meta, on a host that sets `IWindowHost.MetaKeyOpensTabs`), with Shift, or with the middle button leaves the page where it is and asks the window host for a new one, with no name and no opener; `WindowOpenRequest.Disposition` says whether it goes behind, in front or in a window of its own. Canceling `click` stops the modified clicks, canceling `auxclick` the middle one. Alt alone does nothing, and a `download` link downloads whatever is held.

## Navigation API

`window.navigation` is HTML's navigation API over the same session history: entries of the current origin, `navigate`, `reload`, `traverseTo`, `back`, `forward`, `updateCurrentEntry`, `activation`, the `navigate` event with `intercept()` (handlers, precommit handlers, `focusReset`, `scroll`), `transition`, and `currententrychange`, `navigatesuccess`, `navigateerror` and each entry's `dispose`. Nothing is kept for it until a script reads it.

- A document kept for going back to is shown again with its entries and `activation` brought up to date; entries that are gone get `dispose` after `pageshow`. The navigation that took it away is forgotten without events, and its promises stay pending. Kept documents shown at another of their entries change to it in place.
- A navigation the host starts fires no `navigate` event; a traversal the host starts does, and can be canceled only after the user acted on the page.
- No scroll position is kept per entry: an intercepted traversal scrolls to the fragment or the top, like a new navigation.
- `window.stop()` gives up loading only for a navigation the API is following.
- At most 15 `navigate` events nest; a navigation from the sixteenth is dropped.
- A `blob:` document has an opaque origin here, so it has no entries.
- A `null` passed as `state` or `info` counts as not passed to `navigate()` and `reload()`.

## Bounded

A page may navigate forever. An unloaded document's scheduled callbacks (timers, frame requests, timeouts) are cancelled, its subscriptions to host-wide objects (media environment, storage areas, `BroadcastChannel`, image and canvas sources) are undone, and nothing keeps it reachable. The session history holds at most 50 entries; the oldest is dropped. A host that runs the loop itself bounds each run (`HeadlessOptions.StepBudget`).

## Host seams

`WebHost.NavigationPolicy` (`INavigationPolicy`): `Decide(request)` answers `Proceed`, `Cancel` or `Handled` before anything happens (open an external link in the system browser, answer `Handled`), `ConfirmLeave` is the prompt when `beforeunload` was cancelled, and `TakeResponse` receives downloads. `WebHost.Navigation` (`INavigationHost`) still receives navigations of a document that no navigable shows, so existing hosts keep working.

## Hosts

- **Headless**: real navigation by default; `HeadlessOptions.NavigationPolicy`. The WPT harness is injected into the first document only, so a test that navigates its own page loses its results.
- **OneApp**: the window's document belongs to OneApp's page, so the engine cannot swap it for another: no navigable is adopted. Cross-document navigations reach `OneAppWebRuntimeOptions.NavigationPolicy` and then `.Navigation`; by default they are ignored. OneApp has no shell seam for opening an address in the system browser, so no default does that; a host that wants it implements `INavigationPolicy`. Links are not followed.
- **Browser (`browser-wasm`)**: the real browser owns navigation; `location` and `history` are the browser's own, and there is no `Navigable`.

## Origin access

`Hosting/OriginAccess.cs` has the shared same-origin check and `CheckLocationAccess` (HTML §7.2.4). It is what iframes use for cross-origin `WindowProxy` access.

## web-platform-tests

`html/browsers/browsing-the-web`, `history` and `origin` have floors in `tests/wpt/floors.json`: 507 files, 87 passing fully and 220 of 1201 subtests. Most of the rest need what is not built: iframes and `window.open` (including most of `navigating-across-documents`, `unloading-documents`, `replace-before-load`, `overlapping-navigations-and-traversals`, `joint-session-history` and `origin/cross-origin-objects`), the back/forward cache, the Navigation API, the `Origin` object, and a WPT server's `{{...}}` substitutions.

## Not done

Back/forward cache; `blob:` navigation.
