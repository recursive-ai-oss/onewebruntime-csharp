# Frames

HTML §4.8.5 (`iframe`), §7.2 (cross-origin objects), §7.3 (child navigables), §7.1.5 (sandboxing).

A document shown by a `Navigable` gives each connected `iframe` a child navigable: `Children`, `Parent`, `Top`, `Id`, `Name`, `ContainerElement`, and `FrameAttached`/`FrameDetached` on the top. Each frame raises the same document events a top-level navigable does, and the top's `InitScripts` run in every frame. `NavigationRequest.Frame` names the frame that navigates.

A frame is laid out in its element's content box, which is its viewport; it follows the element when the frame next reads layout. `Navigable.TryGetContentRect` gives that box in the top-level viewport.

## Engines and isolation

Documents of one origin that can reach each other (a page and its frames) are realms of one `ScriptEngine` with one microtask queue, so their objects pass between them directly. Another origin, and an opaque one (`sandbox` without `allow-same-origin`, `data:`), has its own engine: nothing of it can be referenced. There is one object per engine and navigable that stands for its window; it keeps its identity across navigations and is either the window or a stand-in with the members HTML allows across origins (`Navigation/CrossOriginWindow.cs`). There is no `document.domain`.

A frame's script runs through `ScriptingContext.JsRealm`; `ScriptingContext.Engine` may be shared, and its `Evaluate` runs in the first document's realm.

The engine cannot release a realm, so a removed or navigated frame's realm stays until no document uses its engine, and the engine's script limits are shared by its documents.

## Cookies, storage, history

A frame's requests are not top-level navigations. Cookies are judged against the top-level page, or against the nearest ancestor of another site. A third-party frame has its own `localStorage` partition. Frames share the top's session history and `sessionStorage`; going back moves whichever navigable changed at that step.

## Bounds

Frames nest 10 deep, a page holds 1000, an engine holds 250 documents (each is about 4 MB until the engine goes, a removed one too), and a URL already shown by two ancestors is not loaded. A frame over a limit stays empty and a console warning says why.

## Not done

Painting and pointer or keyboard input inside frames (the renderer has no way yet to take a live document for an element); `frame`, `object` and `embed`; `IndexedDB` partitioning; `X-Frame-Options` and `frame-ancestors`.
