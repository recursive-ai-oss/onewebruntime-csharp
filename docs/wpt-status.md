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
