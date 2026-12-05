# SVG DOM

`RecursiveAI.OneWebRuntime.Svg` implements the SVG 2 DOM interfaces over the document's elements. The public surface is generated from the published SVG IDL (the typedefs `SVGPoint`, `SVGRect` and `SVGMatrix` are added by the generator, as the published IDL leaves them to the prose; the SVG Paths and CSS Masking IDL files are part of the generated tier, in the same group); behaviour is hand-written in `src/RecursiveAI.OneWebRuntime/Svg/`.

## What exists

- **Creation.** `createElementNS(svgNamespace, name)` and the HTML parser give each element in the SVG namespace the interface of its local name; a name without one here (`filter`, `animate`, …) is an `SVGElement`. `path` is an `SVGPathElement` (path data API: `getPathData`, with `normalize` giving absolute M, L, C and Z, `setPathData`, `getPathSegmentAtLength`); `clipPath` and `mask` have their masking interfaces.
- **Reflection.** `SVGAnimated*` values re-read their attribute whenever its text changed and write it back when script changes the value, so `el.x.baseVal.value = 5` and `setAttribute("x", "5")` agree. The animated value is the base value, read only (no animation engine changes attributes). `SVGLength` converts `px`, `cm`, `mm`, `in`, `pt`, `pc`, `em`, `ex` and `%` (against the nearest view box, or the viewport's size). `SVGTransformList` parses the `transform` grammar, edits write the attribute, and `consolidate()` rewrites it as one matrix (what d3-transition's `interpolateTransformSvg` relies on).
- **Geometry.** `getBBox` is the object bounding box in the element's own user space (curves use their exact extrema; `stroke: true` widens by half the stroke width; groups union their children through the children's `transform`). `getCTM` composes the `transform` attributes, nested viewports and the `viewBox`/`preserveAspectRatio` matrix up to the outermost `svg`; `getScreenCTM` adds the page position of that `svg`, which comes from the layout provider. `getTotalLength`, `getPointAtLength`, `isPointInFill` (by `fill-rule`) and `isPointInStroke` work on the element's outline, flattened. `getBoundingClientRect` and `getClientRects` of an element inside an `svg` are its box (widened by half the stroke width) through the screen matrix; the outermost `svg` and everything outside it stay with the layout engine.
- **Text.** `getComputedTextLength`, `getNumberOfChars`, `getSubStringLength`, the position and extent methods and the text `getBBox` measure one line of text, in the element's computed font, through the canvas host's text layout (`ICanvasHost.LayoutText`). A host without one gets an estimate of half an em per character.

## Deviations and limits

- **Presentation attributes.** The style engine does not yet apply SVG presentation attributes, so the geometry reads `font-size`, `font-family`, `font-weight`, `font-style`, `text-anchor`, `fill-rule`, `stroke`, `stroke-width` and `display` through `SvgGeometry.Computed`, which lets the attribute count as an author rule of specificity zero (a style rule that declares a different value wins). `getComputedStyle` itself does not see them.
- **Not live.** Items of an `SVGPointList` are `DOMPoint`s and the base value of an `SVGAnimatedRect` is a `DOMRect`: changing one does not write the attribute; the list's own methods do.
- **Not modelled.** CSS `transform` on SVG elements in the CTM, `use` shadow trees, markers and clipping in `getBBox`, line caps and joins in `isPointInStroke`, per-character `x`/`y`/`rotate` lists and `tspan` positions in text metrics, `SVGMarkerElement.orientType` and the SVG elements of the filter IDL file (not in the generated tier), `SVGPathSegment` objects as plain dictionaries in `setPathData`, SMIL.
- **Inline SVG is drawn and hit-tested by the layout engine as one replaced element.** Pointer and wheel events from the window go to the outermost `svg`, not to the shapes inside it; `elementFromPoint` finds the `svg`. Text inside an inline `svg` is not drawn there yet.

## web-platform-tests

Revision `ffc4686d`, files fully passing / subtests passed, our engine in the headless runner, before this change and after (`tests/wpt/floors.json` holds the floors):

| directory | before | after | what still fails |
|---|---|---|---|
| svg/types (types, scripted) | 0 / 62 | 29 / 524 | elements of the filter, masking and path-data IDL files (`feBlend` and others have no interface), `SVGPathElement` (now implemented; counts are from before) |
| svg/struct | 0 / 14 | 6 / 63 | `use` shadow trees, `getElementsByTagNameNS` on SVG documents, `SVGPathElement` |
| svg/coordinate-systems | 1 / 15 | 5 / 32 | `viewBox` animation, CSS `transform` on SVG |
| svg/geometry | 0 / 27 | 2 / 24 | animations of `cx`, `cy`, `r` (SMIL and Web Animations composition) |
| svg/path | 0 / 8 | 10 / 116 | `getPathData`/`setPathData` (a proposal), path animation |
| svg/text | 1 / 3 | 6 / 33 | per-character rotation and positions of `tspan` and `textPath`, `getCurrentTime` (SMIL) |
| svg/styling | 2 / 35 | 7 / 106 | presentation attributes in the style engine (`getComputedStyle`) |
| svg/interact | 6 / 3627 | 8 / 3707 | hit testing inside inline SVG (`pointer-events` on fill and stroke), the layout engine's |

svg/geometry passes three fewer subtests than before: some passed only because the elements were plain `Element`s. Reftests are not run by our runner.

## Known differences from Chrome

- **Single-precision transform numbers.** `SVGTransform.matrix` (and so `transform.baseVal.consolidate().matrix`) returns single-precision values, as observed in Chrome 156: `translate(110.92307692307693, 0)` reads back as `110.92308044433594`. A library that rebuilds a `transform` attribute from that matrix (d3's transitions) then writes the same text as Chrome. Other matrix readers (`getCTM`, `getScreenCTM`, `createSVGMatrix`) keep double precision; no Chrome trace has shown them rounding.
- **Inline SVG text is not drawn.** The layout engine draws no `<text>` inside inline SVG yet (no axis labels or captions in a capture), so d3 pixel comparisons differ from Chrome by the text only (6,500 to 7,400 of 604,800 pixels in the three d3 captures). Text metrics (`getBBox`, `getComputedTextLength`) are computed and agree with Chrome.
