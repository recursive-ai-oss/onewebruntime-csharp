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

## Import maps (§8.1.5.3, Import Maps)

`ImportMap.Parse` follows "parse an import map string" and "sort and normalize": URL-like keys are normalised against the base, bad entries drop with a warning (the console gets them as warnings), keys and scope prefixes sort longest first. `Resolve` is "resolve a module specifier": the first scope whose prefix matches the referrer, then the top level, then the specifier itself when it is a URL; prefix keys cannot backtrack out of their address; a `null` address blocks. `Merge` implements "merge existing and new import maps": a later map cannot change a rule that already exists or one that already resolved a specifier (`WebModuleLoader` records the resolved module set, up to 100,000 entries). Hostile input: text over 16 MB, nesting over 64 and invalid JSON give an empty map and a warning. URLs are `System.Uri`, so corner cases of normalisation follow .NET.

## Embedded npm packages

`EmbeddedAssetResolver(archive, inner, origin)` serves `GET`/`HEAD` for paths under the archive's base path (`/_npm/`) from the embedded archive and forwards everything else; a path under the base that is not in the archive answers 404. Registering `archive.ImportMapJson` with the loader makes `import "lit"` work offline. `EmbeddedPackageTests` imports `lit` this way when `OWR_NPM_SAMPLE` names a built `tests/NpmSample` assembly, with a few stub globals (`HTMLElement`, `document`, …) standing for the DOM the generated bindings will supply.

## Console (Console Standard)

`WebConsole` has the standard's methods over `IConsoleSink`: `log`, `info`, `warn`, `error`, `debug`, `trace`, `assert`, `count`, `countReset`, `group`, `groupCollapsed`, `groupEnd`, `table`, `time`, `timeLog`, `timeEnd`, `dir`, `dirxml`, `clear`. The formatter handles `%s %d %i %f %o %O %c`: `%d`/`%i` are `parseInt(x, 10)`, `%f` is `parseFloat`; the first argument is read once from left to right (text a specifier produced is not rescanned, unlike the specification's recursion); `%c` consumes its argument. Messages carry the group depth. `console.table` renders an index column and the columns in box characters. `time` uses the host's monotonic clock.
