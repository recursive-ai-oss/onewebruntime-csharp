# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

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
- Networking: `Headers`, `Request`, `Response` and `fetch()`; `XMLHttpRequest` with `ProgressEvent`; `WebSocket` with `CloseEvent`; `EventSource` with the event-stream parser and `MessageEvent`; all through the resolver, which gained request bodies, request modes, manual redirects and WebSocket close codes. `NetworkResolver` is an opt-in default over `HttpClient` and `ClientWebSocket`. Continuations after host awaits resume in loop tasks (`WebContext.SwitchToLoopAsync`, `ReadOnLoop`). See `docs/networking.md`.
