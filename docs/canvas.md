# Canvas 2D

HTML §4.12.5 (the canvas element and its 2D context), the `OffscreenCanvas` that a window can make, `ImageBitmap` and `createImageBitmap`
(§8.10), and Geometry Interfaces' `DOMMatrix` for `getTransform`/`setTransform`.

## One implementation, a rasterizer seam

All context behaviour (state stack, transforms, path algorithms, style parsing and serialization, `ImageData`, `drawImage` source rules,
errors) is `Canvas2DEngine` in `RecursiveAI.OneWebRuntime` (`Html/Canvas`). `CanvasRenderingContext2D` and `OffscreenCanvasRenderingContext2D`
are the generated surface forwarding to it, so both contexts, C# and script, run the same code.

Pixels are not made in the core. `ICanvasHost` (`OneWebRuntime.Host`, set as `WebHost.Canvas`) creates `ICanvasSurface` bitmaps and does
the drawing, text layout, image decoding and encoding. With no host `getContext('2d')` returns null and a canvas that the page lays out
stays an empty replaced element; the core references no rasterizer, so a C#-only app does not grow.

`RecursiveAI.OneWebRuntime.Layout` has `OneImageCanvasHost`: fills, strokes, gradients and patterns, shadows, the compositing and blend
operators, clipping and PNG/JPEG encoding on OneImage; text is shaped with OneRender's `TextShaper` and font catalog and its glyph outlines
are filled, so `measureText` agrees with layout. `UseFontsOf(layout)` makes canvas text use the document's fonts, `@font-face` included;
`HeadlessPage` does that.

A line of text is split into bidi runs (UAX #9, the canvas `direction` as the paragraph's), each shaped on its own and placed in visual order.
Colour glyphs are not outlines: `CanvasTextLayout.Pictures` carries them, and they are drawn as images, with the alpha of the text's paint and
for layered fonts its colour.

Paths are kept in device space, as the specification has it, and handed to the surface in user space through the inverse transform.

## Workers

A worker's script can draw on an `OffscreenCanvas`, and has `self.fonts` and `FontFace` of its own. Its canvases use a host of their own,
asked of the page's with `ICanvasHost.CreateWorkerHost`; a loaded face that is added to `self.fonts` goes to it through `AddFont`.
`OneImageCanvasHost` shapes text that names such a family with the added fonts and the packaged faces, and any other text as before. So a
fallback family listed beside an added one is looked up among the packaged faces, not the host's. The page's `@font-face` fonts are also
still found by worker text, which browsers do not do.

## Showing a canvas in a page

The renderer draws a canvas bitmap itself, in the content box with `object-fit` and `object-position`, through `IImageSource.TryGetCanvas`
(HTML §4.12.5, CSS Images 3 §5.5). `CanvasBitmaps` (layout package) is that source: it wraps an `ImageStore`, hands the page a handle per
`canvas` element, and copies a surface's pixels out when the rasterizer asks for them, so any number of draws between frames cost one copy.
Wire `OneImageCanvasHost.CanvasChanged` and `CanvasCleared` to it and set it as `OneRenderLayoutFactory.Canvases` and as the rasterizer's
image resolver (`HeadlessPage` and the oracle do). A host that keeps a retained display list passes `CanvasBitmaps.Invalidated` handles to
`LivePage.InvalidateImage`; one that paints afresh needs nothing. A canvas inserted after the page was built makes the page lay out again
once, at its first drawing. The canvas's size comes from its `width` and `height` attributes, parsed by the renderer.

A page a host made itself (`ExistingPage`, as in an OneApp window) has the host's own image source, which must answer `TryGetCanvas` from
the same surfaces; until it does, the host composites canvas bitmaps into its captures itself.

A OneApp window gets the same host: `OneAppWebRuntimeOptions.Canvas` (default an `OneImageCanvasHost`) is passed to `WebPageOptions.Canvas`, so canvas scripts run. The window draws the bitmaps: `UseWebRuntime` hands it `OneAppWebRuntime.ImageSource`, a `CanvasBitmaps` that answers `TryGetCanvas` and resolves the pixels, as the headless page does, and a canvas that script draws into is repainted with `AppWindow.InvalidateImage`. A canvas whose size changes needs the page rebuilt.

## Deviations and limits

- `filter` is stored and serialized but not applied; `CanvasFilter` and layers (`beginLayer`/`endLayer`) do not exist.
- Colour spaces and pixel formats other than sRGB `unorm8` are accepted and treated as sRGB; `float16` `ImageData` round-trips through
  8-bit pixels.
- Shadow blur is a Gaussian with sigma = blur / 2 over a canvas-sized layer. A shadow of a pattern-filled shape is not offset with the pattern.
- Clearing operators (`source-in`, `destination-in`, `copy`, ...) draw the shape on a layer and composite the layer over the clip.
- `getContext` options given as a script object are ignored; only a C# settings object is honoured.
- `ctx.fillStyle = {r, g, b}` colour objects, `color-mix()` and relative colours are not serialized as the colour functions they came as.
- Text: the em box splits the font size in the ratio of the font's ascent to descent; hanging and ideographic baselines come from
  0.8 of the ascent and the descent (no OpenType BASE table yet). Not done: `getIndexFromOffset`, `getSelectionRects`,
  `getActualBoundingBox`, `getTextClusters` and `fillTextCluster` (tentative in the specification), `fontVariantCaps`,
  variation selectors, `fontKerning` effects, `lang` dependent shaping, `{bogus}` family serialization.
- An `HTMLImageElement` source is drawn from the response the element loaded: the document keeps each image's encoded bytes with whether
  they came from another origin without CORS, and `ICanvasHost.DecodeImage` makes pixels of them (`OneImageCanvasHost` draws SVG too, at
  its natural size). `ICanvasHost.GetImage` is asked only when the host loads no images itself. An SVG `image` element as a source draws
  nothing yet.
- Wide strokes of arcs wider than their radius (`path.arc.shape.*`) come out wrong in OneImage's stroker.

## Comparison with Chrome

`testdata/oracle/canvas/run-compare.sh <work>` runs the fixture page on Chrome for Testing and on the engine (`oracle trace run --engine owr`, which
wires `OneImageCanvasHost` as an app would), compares the facts the page computes, and diffs the capture; `WPT=1` adds the canvas web-platform-tests
against the floors. Observed: every pixel read agrees except two gradient reads that differ by one level (Chrome dithers gradients, OneImage does
not); the capture differs on about 11% of pixels, from gradient dithering, anti-aliased edges and glyph rasterization (largest channel delta 41).
Solid fills, the shadow, the clip and the xor hole match.

## web-platform-tests

`html/canvas/element` and `html/canvas/offscreen`, fetched with `tools/Oracle/fetch/fetch-wpt.sh html/canvas images fonts`; floors per
subdirectory in `tests/wpt/floors.json`; counts in `wpt-status.md`. Remaining failures by reason, outside `manual/` and wide-gamut:

| Reason | Subtests |
|---|---|
| tentative text APIs (`getIndexFromOffset`, `getSelectionRects`, `getActualBoundingBox`, `getTextClusters`) | ~170 |
| layers and filters (`beginLayer`, `CanvasFilter`, `filter` not applied) | ~50 |
| `fillStyle` colour objects, `color-mix()`, relative colours | ~20 |
| arcs scaled or wider than their radius stroked wrongly by the rasterizer | ~14 |
| text details (spacing/ font serialization, caps, kerning, variation selectors, `lang`, rtl bounds, ideographic baseline) | ~25 |
| `img` sources (loading pipeline), SVG images (timeouts) | ~10 |
| colour-type conversions between display-p3 and sRGB | 4 |
