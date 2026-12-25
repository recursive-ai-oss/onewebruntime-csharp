# Scripts, modules, import maps and the console

Implemented by `ScriptElements` (`Html/`), `ScriptingContext`, `WebModuleLoader`, `WebScriptHost`, `ImportMap`, `ScriptFetcher` (`Hosting/`), `EmbeddedAssetResolver` (`Host/`) and `WebConsole` (`ConsoleApi/`).

## The environment of a document

`ScriptingContext` creates, when a document first needs script, its event loop, engine, realm, timers, module loader and console, and installs the globals `window`, `self`, timers, `queueMicrotask`, animation frames, idle callbacks, `reportError` and `console` (written by hand until the generated bindings of `Window` and the console namespace replace them; the C# objects behind them stay). Given a `MutableDocument` it also commits it once per task, sets its event window, and starts the script element behaviour. `WindowObject` is the generated `Window`, with its timer, microtask, animation frame and `reportError` members implemented over the same services.

## The script element (§4.12.1)

`ScriptElements` registers a `MutationHooks` for `script` elements: post-connection steps, children-changed steps (text added) and `src`/`async` attribute changes call "prepare the script element". Classic scripts, module scripts and inline import maps are recognised; other `type`s are data blocks. `nomodule` skips classic scripts; `integrity` is checked against the fetched bytes (SRI: the strongest algorithm's tokens, any match); `crossorigin` becomes the request mode and credentials (CORS itself is not enforced).

| Script | Runs |
|---|---|
| inline classic | at once, inside the insertion; the stack's outer checkpoint follows |
| classic `src`, DOM-created (force async) or `async` | as soon as fetched |
| classic `src`, `async` cleared (`SetForceAsync(el, false)`) | in insertion order, when ready |
| parser-inserted classic `src` | blocks the parser: `ParsingBlockingScriptReady`, then `ExecutePendingParsingBlockingScript()` |
| parser-inserted `defer`, parser-inserted module | in order at `DocumentFinishedParsing()` |
| module, DOM-created | as soon as its graph has loaded (`async`/force async), else in insertion order |
| import map | immediately; a `src` import map fires `error` |

The parser (OneHtml's, later) calls `MarkParserInserted` before insertion and `Prepare` at the end tag; `ScriptNestingLevel` is the counter it needs for the microtask checkpoint rule. Until then the same paths are tested with DOM-inserted scripts and by calling those methods directly.

A module graph is fetched and evaluated by the engine, which evaluates a graph when it has it all. To keep list order, the next module of an ordered list starts when the previous one has finished evaluating, or has loaded everything and waits on top-level `await` (it does not block the list). `CurrentScript` is `document.currentScript` for a classic script outside shadow trees.

**Events and errors.** A fetch that fails (network error, status outside 2xx, integrity mismatch, a module graph that failed to fetch) queues `error` at the element; a script that throws is reported and still fires `load` when it has a `src`; a module that throws is reported with no `load`. A `type="importmap"` with `src` fires `error`.

## Loading a document: the parser driver (HTML §13.2, §8.4)

`DocumentParser` (`Html/`) drives OneHtml's `IncrementalParser` on the event loop. A document loaded from bytes goes through it; `HeadlessPage` does, and a host can `Attach` its own parser.

- **Tasks.** `Feed` and `End` each queue one networking task. In a task the driver feeds the parser and handles the result until it needs more input.
- **Pauses.** A parser that has worked for 100 ms on `WebHost.Clock` stops after the next script it runs (its microtasks done, nothing on the stack) and goes on in a later networking task, as if the rest had not arrived yet, so input, timers and the host's drawing take their turns and a long page shows its beginning while it loads. There is no pause inside `document.write`, in a document `document.open` reopened, or while a style sheet blocks. A single long script cannot be split. A `write` or `open` from a timer or an event handler during a pause replaces the document, as between two chunks from the network, and the rest of the response is dropped; the same holds while the parser waits between scripts for a script or a style sheet, whose script then never runs. On a `ManualClock`, which stands still while scripts run, nothing pauses.
- **Script end tag** (§13.2.6.4.8). The parser stops with `ScriptReady`; the driver runs a microtask checkpoint (only when no script is running), then "prepare the script element" (`ScriptElements.Prepare`). An inline classic script runs at once with `document.currentScript` set and only the part of the tree the parser has built. A parser-inserted classic script with `src` becomes the pending parsing-blocking script; the driver leaves the parser paused, without holding the loop, and the task that delivers the script executes it and resumes.
- **Style sheets** (§4.2.7). A script the parser made, inline or external, waits while a sheet the parser added is on its way: a `link rel=stylesheet`, or what it or a `style` element imports, for matching media (`StyleHost.HasScriptBlockingStyleSheet`). Deferred and module scripts wait too, and `load` waits for every sheet on its way. A sheet that is removed, disabled or pointed elsewhere by then is given up, and scripts stop waiting for one whose media no longer match; the standard lets a browser give up on a sheet. While the parser waits for a sheet, a fetched script that does not block the parser (`async`, or added by a script) waits too and runs after it: browsers have asked for the sheets further down the document ahead of the parser (speculative parsing) and before such a script's request, so the sheets arrive first.
- **Already started.** The flag that keeps a script from running again is kept for every document, responses of `XMLHttpRequest` included, and goes with the element through `adoptNode`, `importNode` and `cloneNode`, of a whole document and its template contents too. Scripts from the fragment parser, and connected ones in a document without scripting, have it; template contents, empty scripts, data blocks and scripts merely created elsewhere do not.
- **No requests outside the page.** Markup in a document without a browsing context (`createHTMLDocument`, `DOMParser`, a clone, an `XMLHttpRequest` response, an unloaded page) or in template contents fetches nothing: no style sheet, `@import`, preload, image, media or track. It does once it is moved into the page; an image as soon as the page adopts it. What script asks for itself (`fetch`, `new Image()` of the page) is fetched.
- **`document.write`** goes to `DocumentInput`: at the parser's insertion point while one is active (a script that the parser is running can write another script, which runs inside the write), otherwise it opens the document first (implied `document.open`). `open` aborts the active parser, `close` ends the input stream. An XML document (`new Document()`, `createDocument`) throws `InvalidStateError`. A document no window shows (`createHTMLDocument`, `DOMParser`, a clone, the document of a removed frame) has a parser of its own: what is written is parsed inside the call with scripting disabled, its URL stays, and `close` makes it `interactive`, fires `DOMContentLoaded` and makes it `complete` before returning, as browsers do (the standard queues tasks); it gets no `load`.
- **The end.** `readyState` is `loading` from the first byte, `interactive` when the parser ends; `defer` scripts and modules then run in order, `DOMContentLoaded` fires, then `readyState` is `complete` and `load` fires at the window; `async` scripts run when they arrive. `DOMContentLoaded` and `load` are each a task of their own. The fetching of a module graph delays `load`; a top-level `await` in it does not. While a document loads, the answer to `fetch()` waits behind the tasks already queued, those two among them: a resolver can answer at once, a network cannot.
- **Known differences.** the headless host feeds decoded text, so a late `<meta charset>` changes nothing; scripts and sheets are fetched through the resolver, so a hung resolver hangs the parser, as a hung server would.

The order is compared with Chrome for Testing in `testdata/oracle/script-order` (inline, blocking, `defer`, `async`, module, written scripts, a blocking style sheet).

## Modules (§8.1.5)

`WebModuleLoader` implements the engine's asynchronous `HostLoadImportedModule` over the resolver:

- **Identity.** A module's id is its URL without the fragment; the engine caches by id. An inline module gets `<document URL>#inline-module-N`, and `import.meta.url` shows the document URL.
- **Module map.** `FetchModuleAsync` memoises one fetch per (URL, type), failures included.
- **Entry points** (`<script type=module>`, `ScriptingContext.ImportModuleAsync`) name the module by absolute URL and skip the import map.
- **Types.** `with { type: "json" }` gives a JSON module (default export), `type: "css"` a CSS module: its default export is one constructed `CSSStyleSheet` per module in a document with a DOM (`WebModuleLoader.CssModuleFactory` is the seam; a document without a DOM, or a realm without the CSSOM bindings installed, gets a plain object with `cssText`). Any other `type` fails with a `TypeError`; an unsupported attribute key is a `SyntaxError` from the engine (`SupportedImportAttributes` is `["type"]`).
- **MIME types.** JavaScript modules need a JavaScript MIME type, JSON a JSON one, CSS `text/css`; a response with no `Content-Type` is accepted as what was asked for (this suits resolvers that serve files without headers).
- **Import meta.** `import.meta.url`, `import.meta.resolve(specifier)` (a `TypeError` when it cannot resolve).
- **Dynamic `import()`** from classic scripts resolves against the script's name when it is a URL (else the document URL); from modules against the module.
- **Errors.** A failed fetch rejects with a `TypeError` `Failed to fetch module <url>: <reason>`; the script element tells it apart from a thrown error by that message.

## Parsing ahead

External classic scripts and module scripts are parsed on a pool thread as soon as their fetch has passed its checks, `preload` and `modulepreload` links included, and the loop's thread does not stand waiting for a long one: a fetched script or module of 32 KiB of text or more that is still being parsed is not ready, so what waits for it (the parser, the in-order and deferred lists, `load`) waits as for its fetch while other tasks run. `HtmlEventLoop.ExternalOperations` and `WorkerOperations` count the wait, for hosts on virtual time. A shorter script is waited for, and in a browser, with one thread, a script is parsed when it is needed. The parses are kept in `WebHost.PreparedScripts` under the script's address and exact text, so a later document, frame or page that loads the same script does not parse it again. Every load is still fetched and checked. A host with several pages gives their `WebHost`s one `PreparedScriptCache`, can call `Prepare` for bytes it has before a document asks, and `Trim` under memory pressure; null turns it off. A classic worker's script and what it imports with `importScripts` go through the same cache, parsed on the worker's thread when they run unless the parse is already there. A script with a `blob:` URL is not kept: the address is new each time. Inline scripts are parsed when they run. While the parser, or the next deferred script, stands for such a parse, `async` scripts that arrive meanwhile wait for it too, so they do not overtake it; timers, input and drawing go on. A parse that the parser or a synchronous call stands for goes ahead of the others, on a thread of its own. What runs the loop's tasks itself and cannot return to the host waits for such a parse and goes on with its task: a C# call through a module proxy made outside any task (for module scripts), and the headless host's `RunOnLoop` and `Interact`.

## Import maps (§8.1.5.3, Import Maps)

`ImportMap.Parse` follows "parse an import map string" and "sort and normalize": URL-like keys are normalised against the base, bad entries drop with a warning (the console gets them as warnings), keys and scope prefixes sort longest first. `Resolve` is "resolve a module specifier": the first scope whose prefix matches the referrer, then the top level, then the specifier itself when it is a URL; prefix keys cannot backtrack out of their address; a `null` address blocks. `Merge` implements "merge existing and new import maps": a later map cannot change a rule that already exists or one that already resolved a specifier (`WebModuleLoader` records the resolved module set, up to 100,000 entries). Hostile input: text over 16 MB, nesting over 64 and invalid JSON give an empty map and a warning. URLs are `System.Uri`, so corner cases of normalisation follow .NET.

## Embedded npm packages

`EmbeddedAssetResolver(archive, inner, origin)` serves `GET`/`HEAD` for paths under the archive's base path (`/_npm/`) from the embedded archive and forwards everything else; a path under the base that is not in the archive answers 404. Registering `archive.ImportMapJson` with the loader makes `import "lit"` work offline. `EmbeddedPackageTests` imports `lit` this way when `OWR_NPM_SAMPLE` names a built `tests/NpmSample` assembly, with a few stub globals (`HTMLElement`, `document`, …) standing for the DOM the generated bindings will supply.

## Console (Console Standard)

`WebConsole` has the standard's methods over `IConsoleSink`: `log`, `info`, `warn`, `error`, `debug`, `trace`, `assert`, `count`, `countReset`, `group`, `groupCollapsed`, `groupEnd`, `table`, `time`, `timeLog`, `timeEnd`, `dir`, `dirxml`, `clear`. The formatter handles `%s %d %i %f %o %O %c`: `%d`/`%i` are `parseInt(x, 10)`, `%f` is `parseFloat`; the first argument is read once from left to right (text a specifier produced is not rescanned, unlike the specification's recursion); `%c` consumes its argument. Messages carry the group depth. `console.table` renders an index column and the columns in box characters. `time` uses the host's monotonic clock.
