# web-platform-tests status on our engine

Revision `ffc4686d117de150daf1287809302e3edea82dc6`, run with `oracle wpt run --engine owr` on the headless host (virtual time). The floors are in
`tests/wpt/floors.json` (`oracle wpt floors check --report r.json --floors tests/wpt/floors.json`). Floors only rise.

## First run: `dom/nodes` and `dom/events`

| Directory | files | harness OK | fully passing | subtests | passed | failed | other |
|---|---|---|---|---|---|---|---|
| dom/events | 99 | 77 | 53 | 565 | 383 | 130 | 52 |
| dom/events/non-cancelable-when-passive | 42 | 2 | 1 | 13 | 9 | 4 | 0 |
| dom/events/scrolling | 61 | 6 | 4 | 21 | 8 | 2 | 11 |
| dom/nodes | 292 | 227 | 123 | 4796 | 2178 | 1894 | 724 |
| dom/nodes/Document-contentType/contentType | 15 | 2 | 0 | 15 | 0 | 2 | 13 |
| dom/nodes/insertion-removing-steps | 22 | 17 | 5 | 36 | 7 | 29 | 0 |
| dom/nodes/moveBefore | 60 | 41 | 0 | 139 | 2 | 120 | 17 |
| **total** | 591 | 372 | 186 | 5585 | 2587 | 2181 | 817 |

## Why the rest fails

Grouped by cause, by the number of failing subtests (one subtest can fail for one cause only; counts are of the first failure message).
Nearly all are members the bindings call that have no behaviour yet: the generated surface throws `PlatformMemberNotImplementedException`.

| Cause | Subtests |
|---|---|
| `HTMLIFrameElement.contentDocument` / `contentWindow` (no child browsing contexts yet) | ~500 |
| `Document.implementation` (`DOMImplementation`) | ~300 |
| `createElementNS` accepts only unprefixed HTML, SVG and MathML names | ~250 |
| `HTMLScriptElement.src` | ~245 |
| `Element.setAttributeNS` (and the namespaced attribute family) | ~220 |
| `Document.defaultView`, `createProcessingInstruction`, `createCDATASection`, `createAttribute(NS)`, `getElementsByTagNameNS` | ~270 |
| `DOMParser` (XML documents) | ~70 |
| selectors on a detached tree (needs OneHtml's live queries) | ~77 |
| `Element.moveBefore` | ~48 |
| `Text`, `Comment`, `Document` constructors | ~55 |
| harness completion missing: `Document.currentScript` unimplemented (107 files), XHTML test files unparsed (14), allocation limit (7) | files |

The DOM behaviour belongs to the DOM unit; the iframe and browsing-context members to the navigation work.

## `custom-elements`, `shadow-dom` and the template element

Run with `oracle wpt run --engine owr` on the headless host (virtual time), at the same revision. The checkout needs `html/resources` and
`wai-aria/scripts` besides the directories (`fetch-wpt.sh` fetches both with the harness files). Numbers are in `tests/wpt/floors.json`.

| Directory | files | harness OK | fully passing | subtests | passed | failed | other |
|---|---|---|---|---|---|---|---|
| custom-elements | 193 | 164 | 74 | 4038 | 1313 | 2611 | 114 |
| shadow-dom | 313 | 267 | 106 | 15271 | 14415 | 814 | 42 |
| html/semantics/scripting-1/the-template-element | 69 | 64 | 11 | 814 | 300 | 513 | 1 |

### Why the rest fails

`custom-elements` (counts are failing subtests):

| Cause | Subtests |
|---|---|
| `custom-elements/registries`: scoped registries (`new CustomElementRegistry()`, `initialize`, `ShadowRoot.customElementRegistry`) | ~2100 |
| child browsing contexts: `HTMLIFrameElement.contentDocument`, `contentWindow`, `srcdoc` (the adopted, connected, disconnected and reaction tests that move nodes between documents) | ~600 |
| a customized built-in made with `new` has no `is` value, so its clone is a plain element (OneHtml sets it when constructing for script) | ~110 |
| testdriver `get_computed_role` / `get_computed_label` (accessibility tree queries) | ~90 |
| `ElementInternals.setFormValue` test needs form submission into a frame | ~55 |
| style declaration writes do not enqueue `attributeChanged` (`reactions/CSSStyleDeclaration`) | ~24 |
| `FrozenArray` results are not frozen (`ariaControlsElements` and the other element lists) | 7 |
| `behaviors` (`HTMLSubmitButtonBehavior`, tentative) | ~25 |

`shadow-dom`:

| Cause | Subtests |
|---|---|
| `reference-target` (tentative; `shadowrootreferencetarget`) | ~450 |
| `HTMLIFrameElement.contentWindow` in the `untriaged` tests | ~50 |
| `elementFromPoint` / `elementsFromPoint` on a shadow root (the pinned IDL has them on `Document` only) | 41 |
| `:focus` on shadow hosts and focus delegation (`delegatesFocus`) in the cascade and focus algorithm | ~45 |
| `focus-navigation/reading-flow` (tentative) | ~60 |
| `accesskey` (needs testdriver actions) | ~50 |
| relatedTarget is not cleared after dispatch when it was retargeted into a shadow tree | ~12 |
| `DOMParser` constructor, `Document.parseHTMLUnsafe` | ~15 |
| `HTMLSelectElement.remove()` with no argument (the generator drops the `ChildNode` overload the select redeclares) | 388 (3 files) |

`the-template-element`: the `template-for` directory (an experimental patching proposal, ~480 subtests) and iframe-based tests make up
nearly all of the failures. Host-including ancestors of a template's content are not rejected by `appendChild` (OneHtml).

The nested shadow tree trace (`testdata/oracle/shadow-nested`) matches Chrome for Testing 156 step for step (event order and paths,
composedPath, slot assignment, slotchange, focus delegation, activation, manual assignment) with one difference: Chrome marks the
`slotchange` event it fires as trusted and the mutable layer's is not.

## Structured clone, CSSOM style accessors and WebIDL bindings

Same revision. "Before" is the tree before structured clone through the engine, the style accessors and collection iteration (same package pins);
"now" is the current tree. Columns: files, harness OK, fully passing, subtests, passed, failed, other (timeouts and harness errors).

| Directory | before | now |
|---|---|---|
| css/cssom | 266 / 244 / 71 / 3858 / 554 / 3267 / 37 | 266 / 245 / 127 / 3858 / 2458 / 1363 / 37 |
| html/infrastructure/safe-passing-of-structured-data | 28 / 15 / 0 / 80 / 8 / 60 / 12 | 28 / 15 / 0 / 80 / 15 / 53 / 12 |
| webidl | 46 / 37 / 18 / 308 / 209 / 81 / 18 | 46 / 38 / 19 / 325 / 222 / 85 / 18 |

Floors for these three areas are the "now" numbers (files fully passing, subtests passed).

Why the rest fails:

- **css/cssom.** Most of the ~1360 failures are `getComputedStyle` of positioned elements: `top`/`bottom` resolve to `%`, `calc()` or `auto` instead of
  used pixel values (the resolved-value rules for positioned boxes belong to layout), about 750 subtests. Others: `@import` layer/media tests time out,
  `CSSFontFeatureValuesRule` and `CSSCounterStyleRule` have no behaviour, `CSS.supports` edge cases.
- **safe-passing-of-structured-data.** `Worker` and `SharedWorker` constructors are not implemented (18 and the nested-worker files),
  `WebAssembly` is not defined, `createImageBitmap` and `ImageData` structured clone are missing, `history.pushState` does not reject
  `SharedArrayBuffer` payloads. The `messagechannel` and blob-data files stop at harness errors for the same reasons.
- **webidl.** Tests that need a child browsing context (`HTMLIFrameElement.contentWindow`, about 43), `Animation` constructor, and
  `SharedArrayBuffer` constructors; `Error.stack` is not a string on some host errors.

## Handler attributes, CSS namespace, geometry

| Directory | files | harness OK | fully passing | subtests | passed | failed | other |
|---|---|---|---|---|---|---|---|
| html/webappapis/scripting/events | 47 | 35 | 19 | 119 | 71 | 42 | 6 |
| css/css-conditional | 232 | 191 | 13 | 2796 | 1861 | 927 | 8 |
| css/geometry | 28 | 27 | 19 | 720 | 654 | 66 | 0 |
| css/cssom | 266 | 248 | 130 | 3890 | 2498 | 1356 | 36 |

Known reasons: the `event-handler-attributes-*` and `event-handler-all-global-events` files load `/resources/WebIDLParser.js`, which the WPT
server builds from `resources/webidl2` and the pinned checkout does not contain, so they end in an unhandled rejection; files that need
child browsing contexts (`compile-event-handler-settings-objects`, `onerroreventhandler`, the frameset files) wait on iframes; css-conditional
container-query and `@supports` subtests mostly need layout-dependent or animation behaviour; CSS Typed OM is covered in `typed-om.md`.
Reftests that never clear `reftest-wait` on this host fall into four groups: animation APIs (`getAnimations`, `animate`), view transitions
(`startViewTransition` is not supported), `canvas.getContext`, and `img` load events (the default image seam never loads an image); iframes
make up the rest.


## Mutable layer adoption: XML, form state, element sheets, registered properties

Run on the headless host with `oracle wpt run --engine owr`, revision `ffc4686d117de150daf1287809302e3edea82dc6`. Floors for the areas below are in
`tests/wpt/floors.json`; `css/cssom`, `dom/nodes`, `custom-elements` and `html/webappapis/dynamic-markup-insertion` rose.

| Directory | files | harness OK | fully passing | subtests | passed | failed | other |
|---|---|---|---|---|---|---|---|
| domparsing | 90 | 67 | 30 | 2127 | 428 | 1541 | 158 |
| html/semantics/forms | 529 | 449 | 234 | 5257 | 3566 | 936 | 755 |
| css/css-properties-values-api | 110 | 106 | 14 | 1029 | 504 | 525 | 0 |
| css/cssom | 266 | 249 | 135 | 3895 | 2518 | 1341 | 36 |
| dom/nodes | 389 | 330 | 224 | 6302 | 4627 | 927 | 748 |
| custom-elements | 193 | 164 | 78 | 4067 | 3098 | 829 | 140 |
| html/webappapis/dynamic-markup-insertion | 159 | 101 | 71 | 329 | 84 | 91 | 154 |

The forms run before the change (same engine without the node-held value model): 228 files fully passing, 3558 subtests.

Known reasons: `domparsing` fails mostly on the `tentative/` stream and positional-insertion methods (`CharacterData.beforeHTML`,
`Element.appendHTML` and the like are not implemented) and on `parseFromString` URL-base files that need history and iframes; the
XML and XHTML files (`DOMParser-parseFromString-xml*`, `XMLSerializer`, `innerhtml-0*.xhtml`, `insert_adjacent_html-xhtml`,
`xml-serialization.xhtml`) pass except `createContextualFragment` in an XHTML document (the `html`/`head`/`body` stripping) and
`innerhtml-05.xhtml` (needs an iframe). `css-properties-values-api` fails mostly because `Element.animate` is not implemented (199) and on
`calc()` font-relative unit tests of the cascade. `forms` timeouts are the `select-event`, form submission navigation and picker files.

## DOM node model, ranges, traversal and dynamic markup insertion

Totals include sub-directories. "Other" is timeout, crash or harness error.

| Directory | files | harness OK | fully passing | subtests | passed | failed | other |
|---|---|---|---|---|---|---|---|
| dom/nodes | 389 | 333 | 226 | 9955 | 8292 | 915 | 748 |
| dom/events | 202 | 163 | 99 | 713 | 503 | 146 | 64 |
| dom/ranges | 69 | 64 | 37 | 44715 | 40286 | 253 | 4176 |
| dom/traversal | 18 | 16 | 13 | 1606 | 1596 | 9 | 1 |
| custom-elements | 193 | 170 | 91 | 4200 | 3274 | 783 | 143 |
| shadow-dom | 313 | 267 | 109 | 15276 | 14424 | 813 | 39 |
| html/webappapis/dynamic-markup-insertion | 159 | 101 | 73 | 329 | 86 | 88 | 155 |
| html/semantics/scripting-1 | 504 | 334 | 107 | 2624 | 788 | 1490 | 346 |

### Why the rest fails

By subtests, from each run's first failure message.

**dom/ranges** (4176 of the 4434 not passing are five files that time out):

| Cause | Subtests |
|---|---|
| `Range-cloneContents`, `deleteContents`, `extractContents`, `insertNode`, `surroundContents` build iframes (`HTMLIFrameElement.contentDocument` is not implemented) | 4176 (timeout) |
| `OpaqueRange` / `createValueRange` (tentative, not in the pinned IDL) | ~190 |
| An `Attr` node as a range boundary point (an `Attr` is not a mutable-layer node, so `setStart(attr, 0)` has no node to name) | ~25 |
| `Range.expand` and ranges around shadow roots (tentative) | ~20 |

**dom/nodes:**

| Cause | Subtests |
|---|---|
| `HTMLIFrameElement.contentDocument` / `srcdoc` | ~500 |
| files that time out (iframes, XHTML test files that need the XML parser) | 756 |
| `DOMParser` constructor | ~62 |
| `ProcessingInstruction` attribute members (tentative) | ~60 |
| `Element.moveBefore` | ~47 |
| `Document.createEvent` interface list | ~41 |

**custom-elements** (the failures are mostly in `registries/`): `valid-custom-element-names.html` is 1975 subtests, 1863 of them failing: names the test calls valid (for instance `a-` followed by a control character) that `CustomElementNames.IsValid` rejects. Whether Chrome accepts them is not settled; it needs a trace against Chrome before the check changes. The rest: `Document.customElementRegistry` in iframes (~117), `initialize()` of nodes of other documents and null-registry cases that need document-level registries (~80, OneHtml's next preview has them), adoption of scoped registries across documents (11), and a scoped definition affecting shadow roots in other documents (file error).

**html/webappapis/dynamic-markup-insertion:** iframes and `document.open` of other documents (the 142 "other" are timeouts), `setHTMLUnsafe`/`parseHTMLUnsafe` (not implemented), `Document.open` doctype and quirks tests.

**html/semantics/scripting-1:** `template-for` (6 of 47 files pass: the feature is not implemented), `<template>` parsing tests that read `iframe` documents, and test files that need navigation.

### Run next

The directories named for the public testharness run: `dom/nodes`, `dom/ranges`, `dom/traversal`, `html/webappapis/dynamic-markup-insertion`, `html/semantics/scripting-1`, `custom-elements/registries`.

### C#-data-driven tests

url 896/896, URL setters 278/278 and toascii 87/87 (see `docs/url-streams-files.md`).

## Buffer sources, encoding, streams, File API (typed arrays through the engine's buffer API)

Same revision and runner. `encoding`: 26 files fully passing, 8448 subtests (was 5, 666: typed-array and `ArrayBuffer` arguments, `encodeInto`,
`Uint8Array` results). `FileAPI`: 29 files, 457 subtests (was 21, 298). `streams`: 3 files, 170 subtests. `webidl`: 20 files, 224 subtests. Not diagnosed yet: about 980 `encoding` files (the `legacy-mb-*` decoder pages and the unsupported-encoding pages) end in a harness timeout, and `FileAPI/url` and most of `streams` fail or time out; none of these changed with this work.

## `shadow-dom` and `css/css-shadow` script behaviour

Run with `oracle wpt run --engine owr --dir shadow-dom --dir css/css-shadow` on the headless host (virtual time). The checkout needs `shadow-dom`, `css/css-shadow` and `css/support` (`fetch-wpt.sh shadow-dom css/css-shadow css/support`).

| Root | files fully passing | subtests passed | before |
|---|---|---|---|
| shadow-dom | 181 of 313 | 14532 of 15332 or more (the count of `declarative/gethtml.html`, 6,2xx to 6,9xx, depends on load) | 145 / 14532 |
| css/css-shadow | 72 of 91 | 335 of 366 | 67 / 321 |

What the rest needs, by cause:

| Cause | Where it sits |
|---|---|
| `iframe.contentWindow`, `srcdoc` (about 31 files) | browsing contexts, not in the app tier |
| `shadowrootadoptedstylesheets` through an iframe (`async-fetch-disconnect-iframe`, `clonenode` importNode cases), `getComputedStyle().textDecoration` of a shorthand | browsing contexts; the computed shorthand is empty |
| `elementFromPoint` on a text node assigned to a slot (11 subtests) | the layout host answers with the flat-tree parent; CSSOM View wants the text node's parent in the DOM tree |
| `offsetTop`/`offsetLeft` across shadow boundaries, `offsetParent` of fixed boxes | layout |
| `:hover` is set after `mouseover` is dispatched (`part/invalidation-part-pseudo`, `hover-invalidates-slotted-descendant`) | input in the renderer; the test driver itself works |
| `test_driver_internal.get_computed_label`, reftests, `Highlight`/`highlightsFromPoint`, `caretPositionFromPoint` options, `Document.all`, `WebIDLParser.js` for `idlharness` | not implemented |
| `property-reflection*` of reference-target element properties, `popovertarget`/`commandfor`/`interestfor` through a reference target | element-reflecting properties do not resolve a host's reference target yet |

## HTML semantics: reflection, popovers, dialogs, focus, `innerText`, window platform

Local runs at the pinned revision on a loaded machine (the runner's 20 s wall-clock timeout makes loaded runs flap on files that wait for a
real fetch; see the notes below). Files fully passing / subtests passed of total.

| Directory | Before | After |
|---|---|---|
| `html/dom` | 104 / 61,012 of 65,397 | 130 / 64,037 of 65,440 |
| `html/dom/elements/the-innertext-and-outertext-properties` | 4 / 595 of 1,406 | 18 / 1,399 of 1,406 |
| `html/semantics/popovers` | 3 / 2,267 of 3,917 | 36 / 3,761 of 3,918 |
| `html/semantics/interactive-elements` | 29 / 208 of 547 | 42 / 368 of 547 |
| `html/interaction` | 27 / 208 of 404 (focusgroup tests were not in the run) | 63 / 353 of 824 |
| `html/browsers/the-window-object` | 11 / 275 of 739 | 11 / 275 of 741 |
| `html/webappapis` | 40 / 147 of 310 (a subset) | 134 / 707 of 1,425 |

Skipped by the runner and not counted: iframe-only, `.py`-served, navigation (`window.open*`, `open-close`: 38 files, mostly website tier), `.sub.` files and
reftests.

What changed: `Document.URL` follows the loaded address (every URL reflection test), the Web IDL union conversion takes any object through the string
member, reflection rules (clamped, limited, enumerated, `script.*` setters, media `loading`/`preload`, `textarea.wrap`, legacy document colours),
popover and modal state fed to the selector layer and the renderer (`:popover-open`, `:modal`, `[popover]:not(:popover-open)` in layout), light dismiss and
close requests, `closedby`, dialog attribute removal running the closing cleanup, `showModal()` leaving a dialog that beforetoggle changed alone,
`dialog` form submission result, `tabIndex` of summaries and delegating hosts, `dataset` named getter, and the `innerText` getter (the rendered text
collection steps over computed styles: no layout needed, since the specification names display, visibility, white-space and text-transform).

Why the rest fails (counts are subtests):

| Reason | Where | Count |
|---|---|---|
| `aria-*` reflection tentative test expects enumerated reflection of ARIA attributes (`aria-attribute-reflection-enumerated.tentative`) | html/dom | 1,160 |
| top layer: `requestFullscreen`, stacking of dialogs and popovers by hit testing the backdrop, `overlay` computed style, centering of `dialog` (`dialog-popover-closedby-complex`, `popover-top-layer-*`, `centering`) | popovers, dialog | about 110 |
| Tab order of a popover after its invoker, focusgroup (tentative), focus reset (tentative), `get_computed_role` of testdriver | interaction, popovers | about 600 |
| iframes, `window.open`, `Document.currentScript` in frames, named access across frames | window object, dom | about 250 |
| SVG elements are plain `Element`s (no `focus()`, `tabIndex`) | interaction | 15 |
| `::first-line`/`::first-letter` styles in `innerText`, Turkish casing, `visibility: collapse` table order | innerText | 7 |
| `details` name exclusivity in fragments, auto-expand, `accesskey` on `option` | interactive-elements | about 30 |

Known timing sensitivity: the headless host completes a fetch in real time while timers run in virtual time, so on a busy machine a file that
waits on a first fetch can time out (`dom/nodes` `Element-matches` and `ParentNode-querySelector-All` do on a loaded machine and on a build of main
from before this work). The floors for `dom/nodes` (226 / 8,298) were measured on a quiet machine; a loaded run misses them for this reason alone.

Open defect found here: a script element appended by script while the parser is blocked on a script never reports its fetch result in the headless
host (no `load`, no `error`, even after the fetch finished), so `event-handler-processing-algorithm-error/script-element.html` times out. Before the
`script.src` setter existed that file failed fast and its two other subtests passed, so `html/webappapis/scripting/events` reads 69 against a floor of 71.
Repro: a headless page whose body script creates `script`, sets `onerror`, `src = '/missing.js'` and appends it; `RunUntilIdle` ends idle with no event.
## Data APIs: url, encoding, streams, FileAPI, webstorage, IndexedDB

Revision `ffc4686d`, headless runner, local runs. Before is the main branch before this work; after is the final run. Passed / total subtests, files
fully passing in brackets.

| Directory | Files | Before | After |
|---|---|---|---|
| url | 49 | 469 / 604 (16) | 10192 / 10598 (43) |
| encoding (without `legacy-mb-*`) | 59 | 3939 / 12005 | 11492 / 12116 (37) |
| streams | 89 | 164 / 1273 | 990 / 1277 (47) |
| FileAPI | 66 | 286 / 671 (20) | 518 / 686 (32) |
| webstorage | 52 | 1247 / 1279 (21) | 1247 / 1279 (21) |
| IndexedDB | 231 | 1141 / 1365 | 1166 / 1366 (172) |
| dom/nodes (re-run) | 389 | floor 226 / 8298 | 227 / 8306 |
| html/semantics/forms (re-run) | 529 | 236 / 3566 | 236 / 3569 |

`encoding/legacy-mb-*` (about 1200 files) are skipped: every file builds an iframe per index, which needs browsing contexts (1.x). Floors for all six
directories are in `tests/wpt/floors.json`.

### Why the rest fails

- **url:** `javascript-urls.window` (navigation), `percent-encoding.window` and `data-uri-fragment` (iframes and document encodings), two
  `urlsearchparams-constructor` cases with unpaired surrogates, form-data cases of `urlencoded-parser` (Fetch), `idlharness` (needs the WebIDL
  parser script served).
- **encoding:** `single-byte-decoder` XMLHttpRequest variants and `unsupported-*` (need the `.py` server and iframes); `encodeInto` with a
  `SharedArrayBuffer` (no shared buffers yet); `big5-encoder` (3 subtests, index data); `streams/` text decoder/encoder streams (chunk conversions, backpressure).
- **streams:** `ReadableStream.from` of async sequences (32), transferable streams (68, structured clone of streams), byte streams that need
  BYOB views over script buffers (the remaining `readable-byte-streams` cases), `owning` type, `VideoFrame` and `WebAssembly` cases, per-global
  size checks through `HTMLIFrameElement.contentWindow` (1.x), `values()` on a locked stream.
- **FileAPI:** iframes, workers, `DataTransfer`, `input.files`, form submission through the `.py` server, `Blob` streams reading detached buffers, fetch- and
  XHR-backed URL tests (Fetch).
- **webstorage:** iframes, `window.open` and cross-window `StorageEvent` (1.x).
- **IndexedDB:** iframes and cross-realm cases, `ImageData`/`DOMMatrix`/`bigint` structured clones, origin handling of hosts the BCL `Uri` rejects
  (`UriFormatException`, 3 files), and four files (`event-dispatch-active-flag`, `idb-explicit-commit`, `transaction-deactivation-timing`,
  `upgrade-transaction-deactivation-timing`) whose test code keeps a transaction alive by chaining requests while waiting for a `setTimeout(0)`: the page
  runs the whole chain in one go before the timer, and the script watchdog (allocation limit) ends it. A timer-versus-database-task fairness question to settle against Chrome.
- **dom/nodes:** `NodeList-static-length-getter-tampered-*` (6 files crash the page: the external script is not ready when the parser needs it; not
  caused by this work, floor unchanged).

### Seams added for these runs

`HtmlEventLoop.ExternalOperations` counts work that has finished or is about to finish on another thread and will queue a task (every task handed to
script through the promise bridge, plus other pool continuations). `TaskPromiseBridge.InFlight` reads the same counter. A host whose clock moves on
whenever nothing is queued waits for it first: `HeadlessPage` waits in real time, at most 250 ms per run (and per load), until the counter is zero and
the thread pool is idle. Without the wait, timers overtook settlements and results depended on machine load.

Two fixes found by the runs: an omitted IndexedDB `key` argument is absent (not the key `undefined`), and the WPT fetch script now also fetches `dom/constants.js` and `dom/common.js`.

## `<img>`: html/semantics/embedded-content/the-img-element

Revision `ffc4686d`, headless runner, local run (82 files in the directory, 117 with sub-directories). Final run: **48 files fully passing, 724 / 1183 subtests**
(floor in `tests/wpt/floors.json`). Before this work images never loaded, so every test waiting for `load`/`error` timed out; the run was not repeated on the old code.

Why the rest fails:

- `sizes/*` tests that need the laid-out width (`sizes="auto"`) and the broken-image box tests still fail; `current-pixel-density` needs re-measuring after the per-element source lookup.
- SVG images have no natural size from the decoder (`naturalWidth-naturalHeight-width-height`, `image-decode-svg`, about 200 subtests).
- `sizes="auto"` needs the laid-out width of a lazy image; `display: none` and lazy-loading `load`-never-fires tests need the lazy gate to consult layout visibility.
- `drawImage` of an `img` into a canvas (the canvas host reads the image through the layout store; see canvas.md), `adoption.html` (second document with its own loader), `list-of-available-images-matching.https.html` (needs the server).

## Canvas 2D: `html/canvas/element` and `html/canvas/offscreen`

Run with `fetch-wpt.sh html/canvas images fonts` fetched. Files fully passing / subtests passed, outside `manual/`, wide-gamut and `video`; every
failure reason is listed in `canvas.md`.

| Directory | element | offscreen |
|---|---|---|
| the-canvas-state, transformations, reset, drawing-rectangles, canvas-context (offscreen 14/15), conformance | all | all |
| path-objects | 194/203 | 195/204 |
| fill-and-stroke-styles | 220/257 | 242/247 |
| compositing | 95/98 | 95/98 |
| shadows | 53/59 | 56/56 |
| pixel-manipulation | 66/71 | 57/59 |
| line-styles | 32/33 | 32/33 |
| text | 74/108 | 76/104 |
| canvas-host | 36/52 | 35/35 |
| drawing-images-to-the-canvas | 32/37 | 26/28 |
| filters, layers | 1/12, 4/20 | 1/12, 4/20 |

## svg (SVG DOM, headless runner, revision ffc4686d)

Per-directory counts before and after the SVG DOM, and the reasons for what fails, are in [svg.md](svg.md). Floors: `tests/wpt/floors.json` (`svg/*`).

## Workers and web messaging

Run with `--workers` (WPT `ffc4686d`, our headless engine). Before the worker implementation `workers/` ran 99 files (worker globals were
skipped); now the worker globals run too.

| Area | Files | Fully passing | Subtests passed / total |
|---|---|---|---|
| `workers` | 280 | 183 (first worker run: 146) | 481 / 923 |
| `webmessaging` | 140 | 95 | 207 / 264 |

Floors are in `floors.json` (`workers`, `webmessaging`); a run without `--workers` does not reach them.

Why the rest fails:

- **Server-side files** (`.py` scripts and handlers, `nosniff`, `.sub.` substitutions, redirects, `importscripts_mime`): served raw by the
  runner (the `.py` source arrives as script, `Unexpected identifier 'main'`). Needs the server-backed resolver.
- **Documents and frames**: tests that need `<iframe>` (`ContentWindow`), `with_iframe`, navigation, cross-origin hosts
  (`{{host}}` substitutions), `extendedLifetime`, `data:`/blob shared-worker lifetimes across documents, CSP, cookies and
  `sameSiteCookies`: website tier.
- **Virtual clock**: `WorkerPerformanceNow`/`SharedWorkerPerformanceNow` (`performance.now()` is 0), `terminate.html` (`Date.now`),
  `WorkerGlobalScope-close` (pending timer while a loop spins on `Date`), and a few nested-worker timing tests that are flaky under load
  (`no-start.any.worker`).
- **Cloning**: `ImageData` and `OffscreenCanvas` across threads (`structured-clone-imagedata`, `imagedata-cloned-canvas-in-array`).
- **Smaller gaps**: `WorkerNavigator.permissions`, `userAgentData`, frozen `ports` arrays (`FrozenArray` is not frozen),
  `setting-port-members` (an `EventHandler` set to a non-callable object is kept), the "Uncaught " prefix of `ErrorEvent.message`,
  `JsLimitException` for the recursive-construction test, the UTF-16 BOM scripts, module `import.meta.url` with a fragment, blob/data
  module imports in a worker.

## `editing`, `selection` and `input-events` (contenteditable, selection and `beforeinput`)

Run with `oracle wpt run --engine owr --dir editing --dir selection --dir input-events` before and after the editing-host work of the CodeMirror sample
(`docs/codemirror.md`); the floors are the "after" numbers.

| Directory | files | fully passing before / after | subtests passed before / after | failed after |
|---|---|---|---|---|
| editing | 708 | 18 / 21 | 6,215 / 6,359 | 84,317 |
| selection | 89 + 78 in sub-directories | 58 / 58 | 33,403 / 33,403 | 3,945 across the run |
| input-events | 34 | 2 / 2 | 107 / 115 | 3,118 |

What fails, by the number of subtests:

- **`document.execCommand`** runs `insertText`, `delete`, `forwardDelete`, `insertParagraph`, `insertLineBreak`, `selectAll`, `undo` and `redo` in an editing host, and the inline formatting commands such as `bold` through the renderer; `copy` and `cut` run with transient activation and `paste` is refused. A command the renderer does not support answers false. The `editing/other` and `editing/run` subtests, which assert the exact HTML a command produces, are mostly not expected to pass; the figures in this document predate the commands and were not re-measured.
  Editing commands (`bold`, `delete`, `insertParagraph`, ...) and the DOM an editor's own default actions leave behind are a later piece; the typing default action here makes only `insertText`.
- **Deleting and splitting by key** (`input-events-get-target-ranges-*`, `editing/other` joins of blocks and white-space preservation): Backspace, Delete and Enter in a `contenteditable` host do nothing by default; an editor that handles them itself (CodeMirror) is unaffected.
- **Selection modification**: `selectAllChildren` and `addRange` offsets in some documents, and the initial selection of a focused host (`selection/contenteditable/initial-selection-on-focus`): focusing an editing host does not place a caret.
- **`editing/whitespaces`**, **`edit-context`**: need the white-space rewriting of inserted text and `EditContext`, neither of which exists.


## `clipboard-apis` and `html/editing/dnd`

Run with `oracle wpt run --engine owr`; the runner's pages have an in-memory clipboard and a permission store that `test_driver.set_permission` sets, and `test_driver.bless` gives the page transient activation. Before the Clipboard API and drag and drop were implemented every member threw not-implemented, so these directories passed only what needs no API (the idlharness-free `clipboard-item` constructor checks aside). Details in `docs/clipboard.md`.

| Directory | files | harness OK | fully passing | subtests | passed | failed | other |
|---|---|---|---|---|---|---|---|
| clipboard-apis | 48 | 41 | 24 | 160 | 101 | 25 | 34 |
| html/editing/dnd | 195 | 173 | 135 | 322 | 268 | 46 | 8 |

What fails, by reason: tests that load an iframe or open a window (`detached-iframe`, the `images` tests that drop into an iframe, `drop`, cross-origin drags: website tier); `clipboardchange` and the stale or cached `getType()` checks (tentative); `clipboard-copy-selection-line-break` (the selection's text with line breaks); text selection, canvas and image drags that need a drag image or a hit-tested non-element source; `dropzone`; `idlharness` (needs `WebIDLParser.js`).

## `css/cssom-view`, `css/selectors`, `html/semantics/scripting-1`, `domxpath`

Run with `oracle wpt run --engine owr --workers`; floors are in `tests/wpt/floors.json`.

| Directory | files | fully passing | subtests | passed |
|---|---|---|---|---|
| css/cssom-view | 231 | 130 | 2,513 | 1,665 |
| css/selectors | 296 | 186 | 5,063 | 4,591 |
| html/semantics/scripting-1 | 557 | 226 | 3,847 | 2,159 |
| domxpath | 34 | 25 | 142 | 118 |

What fails, commonest first:

- **css/cssom-view**: `scrollWidth`/`scrollHeight` with negative margins and under `contain: layout` (layout engine, about 370 subtests);
  tests that resize or look into an `iframe` (`matchMedia` change events among them); smooth and interruptible scrolling (scrolls are
  instant); `GeometryUtils` (`convertQuadFromNode` and the others, not implemented); scrolling in vertical and sideways writing modes;
  `elementsFromPoint` in SVG and tables; `scrollParent`; a promise-returning operation called on the wrong object throws instead of
  rejecting.
- **css/selectors**: invalid `An+B` arguments are accepted; the `:focus-visible` heuristics; `:dir()` on form controls; tentative
  class prefix selectors.
- **html/semantics/scripting-1**: text module scripts and `<template for>` (proposals, not implemented); CSS module scripts that wait on
  `@import` or a charset; tests that need `iframe`, `document.write` into another document or the test server's Python handlers and
  delays; moving a script between documents; XHTML parsing.
- **domxpath**: tests in another realm (`iframe`), and non-ASCII names in HTML documents.
