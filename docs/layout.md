# Layout queries, scrolling and observers

CSSOM View, Geometry Interfaces, Resize Observer and Intersection Observer, over a layout engine the host supplies.

## The layout seam

`RecursiveAI.OneWebRuntime` does no layout. A document asks one object, its `ILayoutProvider` (`OneWebRuntime.Host`), made on first use by the host's `WebHost.Layout` factory. The provider answers in CSS pixels from the document's current state; every member first commits the document's pending edits and brings style and layout up to date, which is the "update style and layout" step the specifications put in front of a query. A script that edits and then reads sees its own edit without waiting for the task to end.

A host that sets no factory gets documents that answer as a document that is not rendered: every rectangle and metric is zero, `getClientRects()` is empty, `offsetParent` is null, `elementFromPoint` finds nothing, `innerWidth` is 0, scrolling does nothing, and observers never fire. Nothing throws. Pure C# DOM use and tests need no layout.

`RecursiveAI.OneWebRuntime.Layout` is the provider over OneRender (`OneRenderLayoutFactory`, `OneRenderLayoutProvider`). It is a separate package so that a C#-only app, or an app that lays out some other way, does not restore or ship OneRender: `RecursiveAI.OneWebRuntime` references OneHtml, OneEcma and OneLite only. The factory carries the viewport size, device pixel ratio, fonts and the style sheet reader; `Current` and `Created` give the host the provider so it can paint `Page` and feed it pointer, key and wheel input. When the factory is given the host's `MediaEnvironment`, the provider keeps its width, height and device pixel ratio in step, so `matchMedia` and layout agree.

```csharp
var factory = new OneRenderLayoutFactory { ViewportWidth = 800, ViewportHeight = 600, Media = host.Media };
var host = new WebHost { Layout = factory, /* clock, scheduler, ... */ };
```

When the host resizes the viewport (`OneRenderLayoutProvider.Resize`) or changes the device pixel ratio (`SetDevicePixelRatio`), the page raises `ViewportChanged`; the provider updates the `MediaEnvironment` at once, so `matchMedia` lists and `innerWidth`, `innerHeight` and `devicePixelRatio` agree inside the same task, and the next rendering update fires `resize` at the window (only when the size changed; a ratio change alone fires none) and runs the observers. When the host changes the page in a way the document cannot see (a wheel scroll through `Page`), `Touched()` asks for a rendering update.

## What is implemented

| Area | Members |
|---|---|
| Geometry | `DOMRectReadOnly`, `DOMRect` (constructors, `fromRect`; the setters need the generator's `inherit attribute` support), `DOMRectList` |
| Element | `getBoundingClientRect`, `getClientRects`, `clientTop/Left/Width/Height`, `scrollTop/Left` (get and set), `scrollWidth/Height`, `scroll`, `scrollTo`, `scrollBy`, `scrollIntoView`, `checkVisibility` |
| HTMLElement | `offsetParent`, `offsetTop/Left/Width/Height` |
| Window | `innerWidth/Height`, `outerWidth/Height` (equal to inner), `scrollX/Y`, `pageXOffset/YOffset`, `devicePixelRatio`, `screen`, `visualViewport` (no zoom: the layout viewport), `screenX/Y`, `scroll`, `scrollTo`, `scrollBy`; `moveTo`, `moveBy`, `resizeTo`, `resizeBy` do nothing |
| Document | `scrollingElement` (the root element), `elementFromPoint`, `elementsFromPoint` (results retargeted against the document), `caretPositionFromPoint` |
| Screen, VisualViewport, CaretPosition | basics; the screen is the viewport |
| ResizeObserver | content, border and device-pixel content boxes; the depth-limited gather and broadcast loop; the loop error |
| IntersectionObserver | root (implicit viewport or an element), `rootMargin`, `scrollMargin`, thresholds, entries, `takeRecords` |

### Scrolling

Scrolling is instant whatever `behavior` says, so the `Task<ScrollResult>` the scroll methods return is complete when they return and `Interrupted` is false. A scroll that changes a position queues a `scroll` event for the target (the document, bubbling to the window, for the root element and the viewport; the element, not bubbling, otherwise). The layout engine keeps the queue: the provider turns on its deferral (`DeferScrollEvents`), so no scroll fires inside the call that moved a position, whoever made the move (script, the host's wheel or keys through `Page`, a viewport resize that clamps a position). The events are fired by the "run the scroll steps" of the next rendering update (`DispatchPendingScrollEvents`), in the order they were queued, one `scroll` and one `scrollend` per target however many times it moved. Offsets are snapped to device pixels, clamped and scroll-snapped by the engine; `scrollIntoView` is the engine's too (`scroll-margin`, `scroll-padding` apply), always with instant behavior.

`scrollIntoView` implements the alignment algorithm of CSSOM View for `block` and `inline` `start`, `center`, `end` and `nearest`, through every scroll container above the element and then the viewport. Horizontal writing mode only. Quirks mode (where the body is the scrolling element) is not told apart.

### Rendering update

The loop's rendering steps run in HTML order; this unit adds its parts to the steps that were already declared.

1. `Resize`: fire `resize` at the window when the viewport size changed since the last update.
2. `Scroll`: the scroll and scrollend events above.
3. (animation frame callbacks)
4. `StyleAndLayout`: bring layout up to date, then the Resize Observer steps: gather active observations at depth 0; while any is active, broadcast, update layout, and gather at the depth just delivered. Observations whose target is not deeper than what was delivered are skipped; at the end they make the loop error (`ResizeObserver loop completed with undelivered notifications.`, reported as an uncaught error at the window) and stay active for the next update, which is requested.
5. `IntersectionObservers`: compute every observation; queue an entry when the threshold index or `isIntersecting` differs from the last one queued; queue one task that notifies each observer with entries.

A frame is requested from the host scheduler when an observer starts observing, when a scroll is queued, when the provider reports a change, and after a commit when observers exist and the provider's `Version` moved. Nothing is scheduled for a document that uses none of this.

### Resize Observer details

Sizes are the engine's (`GetResizeObservation`): the content box is the border box less border and padding, and less a classic scroll bar. A non-replaced inline element, an element with `display: none` and a detached one are 0 by 0. Initial observation sizes are 0 by 0, so an element is reported on the first update unless it is empty. The device-pixel content box is snapped to whole device pixels by position, as the engine does.

### Intersection Observer details

The engine computes the intersection (`ComputeIntersection`): the target's box is clipped along the containing block chain (an absolutely positioned element is not cut by the overflow of an ancestor that is not its containing block; `overflow`, `overflow-clip-margin`, `contain: paint`, `clip-path` and `clip` clip), each clip grown by `scrollMargin`, then by the root rectangle grown by `rootMargin`. The implicit root rectangle is the viewport less classic scroll bars, as in Chrome. Percentages of `rootMargin` are resolved by the provider against the root's client width (left and right) and height (top and bottom), as observed in Chrome (`testdata/oracle/io-margin`); the engine resolves all of them against the width. A target outside an element root never intersects. `delay` and `trackVisibility` are stored; visibility is not tracked, so `isVisible` is false. `time` is the monotonic time of the rendering update.

## Known gaps

- `checkVisibility` is the engine's: box existence, `content-visibility`, `opacity: 0`, `visibility`; it is not told apart from `contentVisibilityAuto` skipping that the engine does not report as skipped.
- `getBoxQuads` gives one quad per box fragment of an element (`box: margin` gives the border box), the viewport for a document and none for a text node. `convertQuadFromNode` and its companions are not implemented.
- `Range.getClientRects/getBoundingClientRect` report the line fragments of a range's characters in text nodes (`ILayoutProvider.TryGetRangeClientRects`, answered by the renderer's `LayoutQueries.GetRangeClientRects`; see `codemirror.md`).
- `CaretPosition.getClientRect()` is null.
- `scrollParent` is not implemented. `currentCSSZoom` is the product of the computed `zoom` of the element and its ancestors (1 without a box).
- Smooth scrolling (the engine supports it on the host clock; the web API always scrolls instantly) and vertical and right-to-left writing modes in `scrollIntoView`.

## Comparison with Chrome for Testing

`tools/Oracle` has a `layout` command: `oracle layout --probe testdata/oracle/layout-queries/probe.json --out <dir>`. It loads the fixture on Chrome for Testing and on our engine, runs the same scroll steps, and after each step reads the same numbers (rectangle, client rect count, `offsetParent`, offset, client and scroll metrics, `elementFromPoint` and `elementsFromPoint` at the element's centre; window scroll and size; root client and scroll size) by script in Chrome and by the C# API here, then compares them value by value (0.01 px). Our run uses `ScrollbarMode.Hidden` because the Chrome run has no scroll bars. Each step also compares the device-pixel content box (Resize Observer) of every element, read in Chrome through a `ResizeObserver` after two frames and on our side from the engine's resize observation.

The fixture (`testdata/oracle/layout-queries`) has margins, padding and asymmetric borders, fractional sizes and margins, a rotated and a scaled box, three nested `offsetParent`s, a scroll container with a positioned marker, a hidden element and a fixed one; the steps scroll the container (fractional, then past its end), the window (fractional and by a delta) and call `scrollIntoView` with `center`, `nearest`, `end` and `start`. It runs at two ratios: `oracle layout --probe ... --out <dir>` (ratio 1) and `--dpr 1.5`. The second starts Chrome with `--force-device-scale-factor=1.5`, so it snaps borders and scroll offsets to device pixels as a display of that ratio does (the device-metrics emulation does not). At both ratios every number matches Chrome for Testing 156.0.8078.47: 14 elements, 12 steps, rectangles to 0.01 px, device-pixel boxes exactly. Found by it earlier: scroll offsets are whole device pixels, rounded half away from zero (`scrollTop = 10.5` reads 11).

`testdata/oracle/io-margin` records what Chrome gives for percentage root margins (a Chrome-only trace; there is no script binding to run it on our engine yet).

## WPT files to run once the script bindings land

`css/cssom-view/`: `elementFromPoint*.html`, `elementsFromPoint*.html`, `getBoundingClientRect*.html`, `getClientRects*.html`, `offsetTopLeft*.html`, `offsetParent*.html`, `scrollingElement*.html`, `scrollTop*.html`, `scrollLeft*.html`, `scrollWidthHeight*.html`, `clientTopLeft*.html`, `scrollIntoView*.html`, `scroll-behavior-*` (instant paths), `window-scroll-*.html`, `scrollTo-*.html`, `scrollBy-*.html`, `screen-*.html`, `innerWidth-*.html`, `CaretPosition-*.html`, `scrollend-*.html`, `DOMRect*` under `geometry/`; `resize-observer/` (observe, unobserve, disconnect, `observe-*`, `ResizeObserverEntry-*`, `eventloop.html`, `resize-loop-error`, box-size tests), `intersection-observer/` (`observer-*`, `root-margin*`, `threshold*`, `containing-block`, `isIntersecting-*`, `same-document-*`, `edge-inclusive-*`, `zero-area-element-*`, `display-none`, `unobserve`, `disconnect`, `takeRecords`, `scrollMargin*`).
