# Images

`img` elements load through the host resolver and decode through the host's `IImageDecoder` (`WebHost.ImageDecoder`). With no decoder the
library behaves as before: nothing is fetched and `HTMLImageElement` answers from `WebHost.Images` (`IImageSource`). The core has no decoder
of its own, so a C#-only app pays nothing.

## What runs (HTML §4.8.3, §4.8.4.3)

- **Update the image data** runs in a microtask after `src`, `srcset`, `sizes` or `crossorigin` change, when an `img` is inserted, cloned, or
  gains or loses a `<picture>` parent, and when a `source` of its picture changes. A later update supersedes an earlier one. A document with no
  browsing context (`createHTMLDocument`) loads nothing.
- **Selection**: sources of the parent `picture` before the `img` (a `type` the decoders do not know, or a `media` that does not match, skips
  the source), then the `img`'s own `srcset` and `src`. `w` candidates take their density from `sizes` (media conditions through the document's
  media environment; `calc()` over lengths; `em`/`rem` are 16px, `vh`, `vmin` and `vmax` are not evaluated and skip the entry); the smallest density at or above the device
  pixel ratio wins, else the largest. `src` is the 1x candidate when none has one. Environment changes select again and keep the request when the choice is unchanged.
- **Requests**: a current and a pending request, as in the specification. An image already in the document's list of available images is completely
  available at once and fires `load` from a task. `data:` URLs are decoded by the engine; others go to `Resolver` with `ResourceKind.Image`
  (`no-cors`, credentials included; `crossorigin` selects `cors`). Bodies over 64 MiB are errors.
- **Events**: state changes in the networking task, then `load` or `error` from a DOM-manipulation task. `src=""`, an unparsable URL, a non-2xx
  response and bytes the decoder rejects fire `error`; an absent `src` fires nothing. `complete`, `currentSrc` and `naturalWidth/Height` (density
  corrected, rounded) follow the spec's request states; `decode()` resolves when the current request is completely available and rejects
  with `EncodingError` when it is broken or replaced.
- **The load event** of the document waits for every request that is in flight, and for the `load`/`error` task of one that just finished.
- **Lazy loading** (`loading=lazy`): with a layout provider, the request starts at a rendering update when the element is within 1250 CSS px
  of the viewport, and does not delay the load event meanwhile; with none it loads at once.

## Host side

`RecursiveAI.OneWebRuntime.Layout` has `OneRenderImageDecoder(ImageStore)`: it decodes through the store OneRender paints from. The headless
page wires it (`HeadlessOptions.LoadImages`, default true).

## Known gaps

- A store answers a missed lookup forever, so a host whose store cannot read the bytes at layout time shows the image only after the next rebuild.
- `blob:` URLs, `image-set()`, `referrerpolicy`, `fetchpriority` and `HTMLImageElement.x/y` are not handled yet.

## Layout follows the choice

`OneRenderLayoutFactory.ImageDecoder` (the same `OneRenderImageDecoder` given to `WebHost.ImageDecoder`) makes the layout page read each `img` through
OneRender's per-element source lookup (`IImageSource.TryGetElementSource`): the decoder implements `IImageElementSink`, `ImageHost` tells it which
image an element shows when its request becomes available (address and density), and the page sizes and paints the element from that image, the
density divided out of the natural size. When an element's image changes or arrives, the next layout query calls `InteractivePage.ImageAvailable()`,
which lays the document out again and keeps scroll, focus and form state. A factory without `ImageDecoder`, or a host that supplies its own page
(`ExistingPage`), reads `src` as before.
