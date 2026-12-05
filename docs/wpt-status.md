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
