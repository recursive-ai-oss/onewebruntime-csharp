# Frames

HTML §4.8.5 (`iframe`), §7.2 (cross-origin objects), §7.3 (child navigables), §7.1.5 (sandboxing).

A document shown by a `Navigable` gives each connected `iframe` a child navigable: `Children`, `Parent`, `Top`, `Id`, `Name`, `ContainerElement`, and `FrameAttached`/`FrameDetached` on the top. Each frame raises the same document events a top-level navigable does, and the top's `InitScripts` run in every frame. `NavigationRequest.Frame` names the frame that navigates.

A frame is laid out in its element's content box, which is its viewport; it follows the element when the frame next reads layout. `Navigable.TryGetContentRect` gives that box in the top-level viewport.

## Engines and isolation

Documents of one origin that can reach each other (a page and its frames) are realms of one `ScriptEngine` with one microtask queue, so their objects pass between them directly. Another origin, and an opaque one (`sandbox` without `allow-same-origin`, `data:`), has its own engine: nothing of it can be referenced. There is one object per engine and navigable that stands for its window; it keeps its identity across navigations and is either the window or a stand-in with the members HTML allows across origins (`Navigation/CrossOriginWindow.cs`). `document.domain` cannot relax an origin: setting it changes nothing.

A frame's script runs through `ScriptingContext.JsRealm`; `ScriptingContext.Engine` may be shared, and its `Evaluate` runs in the engine's first realm: the first document's, or no document's with `WebHost.FreesReplacedDocuments`.

A removed or navigated frame's realm is given back to the engine, and what script still holds of it works as before. The engine's first realm stays as long as the engine does. The engine's script limits are shared by its documents.

## Cookies, storage, history

A frame's requests are not top-level navigations. Cookies are judged against the top-level page, or against the nearest ancestor of another site. A third-party frame has its own `localStorage` partition. Frames share the top's session history and `sessionStorage`; going back moves whichever navigable changed at that step.

## Bounds

Frames nest 10 deep, a page holds 1000 at a time, one frame shows at most 200 documents in ten seconds (which stops a document that reloads itself), and a URL already shown by two ancestors is not loaded. A frame over a limit stays empty and a console warning says why.

## Painting and input

With the OneRender layout (`OneRenderLayoutFactory`), each frame's document has a layout of its own, which the page that holds the frame paints inside the element's content box and gives pointer, wheel and key input to (`HtmlPageOptions.FrameHost`), whatever the frame's origin; what script may read across origins does not change. `UpdateStyleAndLayout` on a document's layout brings its frames up to date, so call it before painting. A frame is resized there, and its `resize` event fires in its own next rendering update. `scrolling="no"` hides the frame's scroll bars (a host that wraps the frame factory implements `IFrameLayoutFactory` to keep that). A frame that may not be shown stays empty. A canvas and the current frame of a video in a frame are drawn with the top page's `CanvasBitmaps`. One document of a page has the focused element: `focus()` in one takes it from the others, and a frame's script cannot take it from a document of another origin without a user activation.

## Not done

Frames in a page the host made itself (`WebPage`, `ExistingPage`, and so OneApp windows); copy, cut, paste, select-all and composition through the embedding page; Tab out of a frame that its own script focused; `document.activeElement` when a frame has focus but nothing in it has; `frame`, `object` and `embed`; `IndexedDB` partitioning.
