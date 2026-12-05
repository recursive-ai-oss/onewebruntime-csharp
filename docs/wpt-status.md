# web-platform-tests status on our engine

Revision `ffc4686d117de150daf1287809302e3edea82dc6`, run with `oracle wpt run --engine owr` (virtual time, the headless host). The floors are in
`tests/wpt/floors.json`; `oracle wpt floors check|raise --report r.json --floors tests/wpt/floors.json` compares or raises them. Floors only rise.
The checkout comes from `tools/Oracle/fetch/fetch-wpt.sh <dir>...`, which also brings `dom/common.js` (the range and traversal tests include it).

## Where the engine stands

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

## Why the rest fails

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

## Run next

The directories named for the public testharness run: `dom/nodes`, `dom/ranges`, `dom/traversal`, `html/webappapis/dynamic-markup-insertion`, `html/semantics/scripting-1`, `custom-elements/registries`.

## C#-data-driven tests

url 896/896, URL setters 278/278 and toascii 87/87 (see `docs/url-streams-files.md`).
