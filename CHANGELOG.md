# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- `RecursiveAI.OneWebRuntime.Headless`: `HeadlessPage`, a deterministic host that loads a document through a resolver, runs it on a manual clock with rendering updates, completion conditions (idle, condition, `reftest-wait`) and a step budget, and exposes the live OneRender page; a minimal `FontFaceSet`. `ManualClock.NextTimerDue` and `HasPendingFrames`; `OneRenderLayoutFactory.Images`. See `docs/headless.md`.
- `tools/Oracle`: `wpt run --engine owr` runs tests on the headless host in virtual time; `capture --engine headless|chrome`.
- Layout queries, scrolling and observers (CSSOM View, Geometry Interfaces, Resize Observer, Intersection Observer): `getBoundingClientRect`, `getClientRects`, the offset, client and scroll metrics, `scroll*`, `scrollIntoView`, `checkVisibility`, the `Window` viewport, scroll and screen members, `elementFromPoint`, `elementsFromPoint` and `caretPositionFromPoint`, `DOMRect`, `DOMRectList`, scroll and `scrollend` events in the rendering update, and `ResizeObserver` and `IntersectionObserver` with their loop. A document asks its `ILayoutProvider` (`WebHost.Layout`); the new package `RecursiveAI.OneWebRuntime.Layout` provides one over OneRender, so apps that do not lay out do not take OneRender. Documents without a provider answer as documents that are not rendered. See `docs/layout.md`.
- `ScriptingContext.DocumentObject`: the `Document` platform object of the tree.
- `tools/Oracle` `layout` command: layout-query numbers from the C# API against Chrome for Testing's script values on a fixture (`testdata/oracle/layout-queries`).
- Repository skeleton: the four packages, the Web IDL tool, tests, fuzz and benchmark projects, and the NativeAOT and browser-wasm smoke apps.
- `RecursiveAI.OneWebRuntime.Build`: `<JsPackage>` items (and an existing `package.json`) are resolved from the npm registry at build time with a deterministic lock file, integrity-checked tarballs, CommonJS to ES module conversion, an import map with scopes and an embedded asset archive; offline and locked modes; declaration files and custom-elements manifests extracted for the proxy generator (see `docs/npm-build.md`).
- `RecursiveAI.OneWebRuntime.Assets.EmbeddedAssetArchive`: reads the embedded archive so a host can serve the packages and the import map.
- The HTML event loop on a host `SynchronizationContext` (`HtmlEventLoop`): task queues per source, one microtask queue shared with the script engine's host-owned job queue, one commit per task, rendering steps, reporting exceptions and unhandled rejections (see `docs/event-loop.md`).
- `TaskPromiseBridge` and `AbortSignalSource`: `Task` to promise and back with exception mapping in both directions, .NET stacks kept, C# `await` continuations that resume in microtask order, `AbortSignal` and `CancellationToken` as one cancellation.
- Timers, `queueMicrotask`, `requestAnimationFrame` and `requestIdleCallback` as services and as the `Window` members; the `Console` namespace with the standard's formatter.
- `ScriptingContext`: the script environment of a document, and `ScriptElements`: prepare and execute the script element (classic, module and import map scripts, `async`/`defer`/force-async/parser-inserted ordering, `integrity`, `load` and `error` events, `document.currentScript`).
- Module loading over the resolver (`WebModuleLoader`): import maps with scopes and merging, JSON and CSS modules, `import.meta`, dynamic `import()`, top-level `await`; `EmbeddedAssetResolver` serves the build step's npm archive (see `docs/scripts-and-modules.md`).
- `ManualSynchronizationContext` and `SystemScheduler` host defaults.
- The CSS Object Model: style sheets and every rule type, declaration blocks with the spec serialization, inline `style` over the attribute, `getComputedStyle` (live, read-only, pseudo-elements, a seam for layout-resolved values), constructable and adopted style sheets on documents and shadow roots, `<style>` and `<link>` sheets, `matchMedia` over a host media environment, the `CSS` namespace, and CSS module scripts as constructed sheets (see `docs/cssom.md`).
- CSSOM: `@import` rules in style and link sheets load through the resolver and fill `CSSImportRule.styleSheet`; `CSSFontFaceDescriptors` and `CSSPageDescriptors` attributes; `CSS.registerProperty` validates the syntax and reports initial values; `CssPropertyNames` and `CSSStyleProperties.TryGetPropertyAttribute`/`TrySetPropertyAttribute` for the camel-cased, webkit-cased and dashed property attributes.
