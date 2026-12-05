# Embedding the web platform in a host's document

A host that already owns a `MutableDocument`, an OneRender `InteractivePage` over it and a UI `SynchronizationContext` (OneApp's windows) attaches the web platform to that document instead of creating a page of its own. The package is `RecursiveAI.OneWebRuntime.Layout`: it is the only package that sees both the event loop and OneRender, so the core stays free of OneRender.

```csharp
WebPage web = WebPage.Attach(page, new WebPageOptions
{
    Url = new Uri("https://app.local/"),   // the document's address and origin
    Resolver = resolver,                    // every request: scripts, modules, fetch
    Changed = window.Invalidate,            // script changed the document: draw
});
window.BeforeFrame += web.RenderingOpportunity;   // once per presented frame
```

- **One document.** `web.Document` and `web.Window` wrap the host's tree. A node the host created has its C# object on first access; the same node is always the same object (`ReferenceEquals`), and the same wrapper in script (`===`).
- **Pay for what you use.** `Attach` records the page and nothing else. No engine, realm or bindings exist until `Document`, `Window`, `Script`, `RunScript` or `ImportModuleAsync` is first used (`HasScript` says whether that happened).
- **One loop.** The HTML event loop runs on the host's `SynchronizationContext` (the one current at `Attach`, or `WebPageOptions.SynchronizationContext`): C# continuations and script tasks and microtasks interleave in spec order on the UI thread.
- **Input.** The host keeps feeding its page. Pointer, key and wheel events reach script listeners and C# listeners as the same event objects; nothing is forwarded by `WebPage`.
- **Drawing.** Edits land in the host's `MutableDocument`. `Changed` runs on the loop thread after a task's commit when there are edits the host has not drawn. `RenderingOpportunity()` runs the update-the-rendering steps (animation frame callbacks, resize/scroll/intersection observers).
- **Layout queries** (`getBoundingClientRect`, `offsetWidth`, `elementFromPoint`, …) are answered from the host's page.
- **Requirement.** `page.MutableDocument` must not be null.

## Typed proxies for npm elements

Packages named by `<JsPackage>` in the project are resolved at build time; their `.d.ts` and `custom-elements.json` become generated element proxy classes (see `proxies.md`). The generated code registers each class for its tag, so an element created from markup, `createElement` or `innerHTML` is already the typed class, and `document.GetElementById("x")` casts to it. The same instance is `===` to the script element.

What a proxy supports at runtime: property get and set, method calls (`Task` results are promises), C# events for the element's DOM events (`CustomEvent<T>` with typed `Detail`), record-typed arguments and results. Module-level members (constructing a class from C#, statics, module exports) throw `NotSupportedException`; so do delegate-typed members.

Generated metadata a host can read without reflection over names: `JsName(name)` on every generated property, method and event (the script name or the DOM event type), `JsSlot(name)` once per named slot on element classes, `JsElement(tag)` on element classes, and `IJsTextProperties.TrySetPropertyFromText(name, text)` which sets a property from its text form (strings as is, `true`/`false`, invariant-culture numbers, enum member names).

## OneApp seams still needed for OneUI markup

OneUI markup compiles custom elements and matches proxies by the `JsElement` attribute's metadata name. Two seams are missing for the native host to supply them, so the sample creates its elements from the document's HTML:

1. `UiContext.ElementProxies` cannot be set by the host before the root component builds (no hook gives the host the context first).
2. `IElementProxyHost.GetProxy(node, tag)` is asked for before the host has made the element for `node`, and the element is made by OneApp's host, so the proxy cannot be the element that ends up in the document. The host needs to supply the element for a node (or be told when it is made).
