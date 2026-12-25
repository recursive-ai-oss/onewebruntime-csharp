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

Several script environments can live in one process (several windows, tests): a typed proxy reaches the environment its target belongs to (an element or window through its document, a proxy or handle through its realm). `JsBridge.Host` is only the fallback for module-level members, which have no target.

## The page's thread and its stack

A page's scripts, timers and events run on the thread that drives its `SynchronizationContext`, on that thread's stack; a headless page
runs them on the thread that calls it. Workers have threads of their own. Default sizes differ: 8 MB on Linux for the main thread and
for new and pool threads, 1.5 MB for the threads of a .NET application on Windows.

.NET ends the process when a thread runs out of stack, and nothing can catch it. The walks over nested content in this library do not
recurse with the depth of the page, and the script engine keeps part of the stack free for the .NET code that script calls: 1 MiB on a
thread with 2 MiB or more, less on a smaller one. Script that recurses further gets a `RangeError`.

- Run pages on a thread with at least 2 MB of stack, better 8 MB (`new Thread(run, 8 * 1024 * 1024)`). The DOM calls we measured need
  about half a megabyte at most, for the layout of some nested content. On a smaller thread that can be more than the engine keeps free.
- .NET functions you add that need more than that stack can still end the process. Set `EngineLimits.HostStackReserve` in
  `WebHost.ScriptLimits` for them. Limits you set there replace this library's: also set `Fuel` and `MaxAllocatedBytes` high
  (`1L << 62`), because the engine counts both over a page's whole life.
- Drive a page from near the top of its thread. Called with less stack left than the engine keeps free, its script gets the `RangeError`
  at once.

This is not a security boundary. A host that runs pages it does not trust should run them in a process it can afford to lose.

## Full screen

The Fullscreen API works where the host gives it a screen: set `WebHost.Fullscreen` to an `IFullscreenHost`. Without one `fullscreenEnabled` is false and every request is refused. `HeadlessPage` grants by default (`HeadlessOptions.Fullscreen`).

- The engine checks what the standard asks before the host is asked: transient user activation (`ScriptingContext.NotifyUserActivation`), the permissions policy (`Permissions-Policy: fullscreen=...`, a frame's `allow` and `allowfullscreen`; a same-origin frame is allowed without them) and the element.
- `Enter(FullscreenRequest)` gives the window the screen or returns false. `Exit(window)` says the page left by itself.
- While an element other than the root is shown, the root of its document (and of the documents around it) has `overflow: hidden`, without a change to the page's `style` attribute.
- `Navigable.ExitFullscreen()` takes the screen back from any thread, whatever the page is doing. The host calls it for Escape (the engine does not read that key) and should show which origin took the screen. `Navigable.IsFullscreen` says whether the window is shown full screen.
- The full-screen button of the built-in video controls works through `PageInput`.

The element goes to the top layer and fills the viewport; the host resizes the viewport to the screen. `::backdrop` applies to it. It does not match `:modal` (it is held in the renderer's top layer as a popover, because OneRender blocks the whole page after an element with its modal state is removed). Selectors do not match `:fullscreen` yet: OneHtml treats it as matching nothing, and needs a form state for it, as it has for `:modal`, that OneRender passes through.

## Printing

`window.print()` calls `WebHost.Print` with the environment of the window that asked; without it, the call does nothing. The engine fires `beforeprint` at that window and its frames, calls the host on the page's event-loop thread and fires `afterprint` when it returns, so the host takes its copy before returning. A sandboxed document without `allow-modals` cannot print, and `print()` from inside those events is ignored. For a print the user asks for (Ctrl+P), `ScriptingContext.Print(print)` fires the same events around the host's own copy.

## Settings a host changes while a page is open

`WebHost.Navigator` (User-Agent, languages, `Intl` locale, touch points) and `WebHost.Settings` (screen size and orientation, `devicePixelRatio`, scripting) are one object each for a page, its frames and its workers. Change them on the page's thread (`Navigator.Update` with a new `NavigatorInfo` that has every value; the properties of `Settings` are settable), then call `ScriptingContext.HostSettingsChanged` on each document for `languagechange` and the orientation's `change`. Values are read as they are asked for, with two exceptions: an engine keeps the `Intl` locale it first read, and `ScriptingEnabled` is read when a document is made.

`WebHost.Media` holds the media features. Setting `Type` to `Print` makes OneRender layout build the page again for print (and back): the viewport's scroll position and what script set on controls are kept, hover and inner scroll positions are not.

`WebHost.Geolocation` holds the position `navigator.geolocation` reports, null for unavailable. `WebHost.Permissions` decides who gets it; call `GeolocationSource.Refresh` after a permission changed.
