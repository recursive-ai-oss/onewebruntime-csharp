# CSSOM, computed style, media queries and the CSS namespace

The CSS Object Model of a document (CSSOM, CSS Conditional, CSSOM View §4.2) in `RecursiveAI.OneWebRuntime.Cssom`, over OneHtml's cascade. Types come from the IDL (`idl/app-tier.txt` lists `cssom`, `css-conditional`, `css-conditional-5`, `css-cascade`, `css-cascade-6`, `css-nesting`, `css-animations`, `css-transitions-2`, `css-properties-values-api`, `css-fonts-5`, `cssom-view`); behaviour is hand-written beside them.

## Model

- **Rules** are objects (`CSSStyleRule`, `CSSMediaRule`, `CSSSupportsRule`, `CSSContainerRule`, `CSSLayerBlockRule`, `CSSLayerStatementRule`, `CSSScopeRule`, `CSSStartingStyleRule`, `CSSImportRule`, `CSSNamespaceRule`, `CSSKeyframesRule`/`CSSKeyframeRule`, `CSSFontFaceRule`, `CSSPageRule`, `CSSPropertyRule`, `CSSNestedDeclarations`) built from OneHtml's CSS parse. A rule keeps its parts (selector text, condition, declaration block, child rules) and serializes itself (CSSOM §6.7.2). `@charset` and unknown at-rules are dropped, as in browsers. `cssRules` is the same live list each time.
- **Declaration blocks** (`DeclarationBlock`) keep declarations in order. A shorthand written whole stays one entry and splits into longhands when one of them is changed alone; a longhand that is already in the block keeps its place when set again. Longhands that make a box-style shorthand (`margin`, `padding`, `inset`, `border-width|style|color`, `overflow`, `gap`, `place-*`, the logical pairs, scroll margin and padding) are written back as it. A parsed block puts its `!important` declarations after the others (observed in Chrome). Values go through `DeclarationSupport` (OneHtml) to decide validity and are serialized with lower-case units, `, ` after commas, hex colours as `rgb()`, quoted `url()`, `0px` for a bare zero where a length is the only thing allowed (size properties through `<box-size>`, `background-position`, the lengths of `box-shadow`, `text-shadow` and `translate`, the basis of `flex`, and the arguments of `translate*()` and `perspective()` in `transform`, where `rotate*()` and `skew*()` get `0deg`), a number read with at most seven digits after the point and written with six significant digits, ties to even, as `d.ddddde+XX` from 1e6 up or below 1e-4 (observed in Chrome: `892.8125000000001px` is `892.812px`, `1234567px` is `1.23457e+06px`, `0.000123456789px` is `0.0001234px`; a unitless whole number and custom properties keep their text), shadows with the colour first and `inset` last, `flex` with its basis (`0 0` is `0 0 0%`), `translate` and `border-spacing` without trailing or repeated values, `rotate: 0` rejected, and a lone keyword in lower case. `testdata/oracle/cssom-serialize` runs the same cases on Chrome and on our engine.
- **`CSSStyleDeclaration`** has three backings: a rule's block (a change calls `Changed` on the owning sheet), an element's `style` attribute (parsed again whenever the attribute text differs from what was last parsed, written back as the block's serialization, so the attribute and the block agree both ways), and a computed style (read-only, live: every read asks the document's current cascade).
- **Sheets.** `CSSStyleSheet.InsertRule`/`DeleteRule` implement "insert/remove a CSS rule" with the spec's errors (`SyntaxError`, `IndexSizeError`, `HierarchyRequestError`, `InvalidStateError`); a constructed sheet refuses `@import` in `insertRule` and drops it in `replaceSync`/`replace`. `replace()` and `replaceSync()` drop `@import` rules (CSSOM §6.2.2), so `replace()` finishes at once.
- **`@import`** (owned sheets only). When a `style` or `link` sheet has top-level `@import` rules (after the first non-import, non-layer rule they are ignored), the style host fetches each URL through the resolver as a style request, gives `CSSImportRule.styleSheet` its sheet when the text arrives (`ownerRule`, `parentStyleSheet` and `href` set, `ownerNode` null) and follows imports inside it to a depth of 8, skipping cycles. The text is also served to the cascade's resolver, which applies the import. A failed fetch leaves `styleSheet` null. Editing an imported sheet restyles. Imports added later with `insertRule` load at once.
- **Descriptor blocks.** `@font-face`, `@page` and `@property` keep their declarations as written; `CSSFontFaceDescriptors` and `CSSPageDescriptors` read and write them through their IDL attributes (`FontFamily` is `font-family`) and `getPropertyValue`/`setProperty`, which accept any descriptor name on these blocks.

## Sheets and the cascade

`StyleHost` (one per document, created with the loop) owns the sheets of `style` and `link` elements, the adopted lists, the cascade, `getComputedStyle` and `matchMedia`.

| Source | How a CSSOM edit reaches the cascade |
|---|---|
| Constructed sheet, `document.adoptedStyleSheets`, `shadowRoot.adoptedStyleSheets` | The sheet's serialization becomes an OneHtml `ConstructedStyleSheet`; every change (rule edit, `replaceSync`, media) sets the roots' `AdoptedStyleSheets` again, so the next commit restyles. The lists check each sheet (`NotAllowedError` for a sheet that is not constructed or was constructed for another document). |

**Declarative adoption.** A declarative shadow root's `shadowrootadoptedstylesheets` is resolved by the document's script environment: each token goes through the import map, then the module map. A sheet the module map already made (`import()`, or a `modulepreload` that has fired `load`) and a `data:` URL are adopted as the same `CSSStyleSheet` object `import()` returns; any other sheet is an empty stand-in until the fetch finishes, and a failed fetch leaves it empty. `adoptedStyleSheets` first takes up whatever the cascade holds, so lists filled by the parser, by completion or by script agree. `link rel=modulepreload` (`as=script` or `as=style`) puts only the named module, not its imports, in the module map. A `data:` URL is decoded in place and never reaches the resolver.
| `style` element | The sheet is kept while the element's text is unchanged; changing the text makes a new sheet. A CSSOM edit writes the sheet's serialization back as the element's text. *Workaround: OneHtml has no per-element sheet override, so the edit shows in `textContent` and in mutation records.* `sheet.disabled` sets the element's `disabled` attribute for the same reason. |
| `link rel=stylesheet` | The fetch starts when the element is connected (or `href`/`rel` change) and goes through the host resolver as a `Style` request; `load` or `error` fires as a task. The text is what OneHtml's resolver delegate serves for the URL, so an edit of the sheet replaces that text. Until OneHtml can be told a resource arrived, the document's styles are rebuilt from scratch when one does. |

The cascade is OneHtml's `DocumentStyles` over the latest snapshot; a read first commits pending edits (the same early commit selector matching uses) and then restyles from the previous snapshot's change set, or builds anew when the journal does not reach back.

## `getComputedStyle`

The returned block is read-only and live. Each longhand is the renderer's resolved value (from `WebHost.ResolvedStyles` when the host sets one, then the document's layout provider), or without one the cascade's computed value; a flow-relative property reads the physical one its writing mode maps it to. On top of that, lengths are `px`, a colour is `rgb()`/`rgba()`, `currentcolor` is the element's colour and border widths follow the border style. Shorthands are put back together from their longhands (CSSOM §6.7.2), in the forms Chrome uses where the specifications leave it open; one that cannot express its longhands reads as the empty string. The property list is alphabetical. `::before`, `::after`, `::marker`, `::selection` and `::placeholder` are served by the cascade; a pseudo-element with no rules gives an empty block.

## Media

`WebHost.Media` (`MediaEnvironment`) holds the `MediaFeatures` queries are evaluated against (viewport, device pixel ratio, colour scheme, motion, pointer, …). The host assigns a new value when the window or a preference changes; computed styles see it on their next read, and the document's `matchMedia` lists are evaluated in the *media queries* step of update-the-rendering, which fires `change` (`MediaQueryListEvent`) at each list whose result differs from the last one reported, oldest first. `addListener`/`removeListener` are `addEventListener("change", …)`.

## `CSS`

`CSS.supports` (both forms; the one-argument form retries inside parentheses), `CSS.escape` (OneHtml's identifier serializer), `CSS.registerProperty` (checks the name and the syntax string against CSS Properties and Values §5, rejects a second registration). The cascade does not apply registered properties, so the one effect is in `getComputedStyle`: a registered property no declaration sets reports its initial value.

## CSS module scripts

`import sheet from "./a.css" with { type: "css" }` gives one constructed `CSSStyleSheet` per module (`ScriptingContext.MakeCssModuleSheet`, base URL the module URL). A realm without CSSOM bindings installed still gets the old plain object with `cssText`.

## Known differences from Chrome (Chrome for Testing 156 observed)

- Type selectors and attribute names keep their case in `selectorText` (Chrome lowercases them in HTML documents): OneHtml's selector serializer.
- `calc()` is not simplified (Chrome gives `calc(3px)` for `calc(1px + 2PX)`), and `CSS.supports('width', 'calc(1px+2px)')` and `width: x` count as supported: OneHtml's `DeclarationSupport` only checks syntax for properties without a typed parser.
- `font`, `flex`, `background` and other shorthands keep their authored text; Chrome rebuilds them from longhands (`font: 12px / 1.5 Arial`, `flex: 1 1 0%`, `url("a.png") red`).
- The initial `font-family` computes to the empty string (Chrome: the platform default).
- Registered custom properties (`@property`, `CSS.registerProperty`) do not change computed values.
- The camel-cased, webkit-cased and dashed property attributes of `CSSStyleProperties` (`style.backgroundColor`) are not in the IDL. `CssPropertyNames` lists them (from OneHtml's property table) and `CSSStyleProperties.TryGetPropertyAttribute`/`TrySetPropertyAttribute` read and write them; see below.
- Registered custom properties (`@property`, `CSS.registerProperty`) do not change inheritance or typed computation (OneHtml's cascade has no registration input).

## Property attributes in bindings

CSSOM §6.7.1 defines one attribute per supported property in three spellings. A binding exposes them as accessors on `CSSStyleProperties.prototype`, one pair per entry of `CssPropertyNames.All` (name → `TryGetPropertyAttribute(name, …)` / `TrySetPropertyAttribute(name, value)`; the setter treats `null` as the empty string, as `[LegacyNullToEmptyString]` says). The list is built on first use, so a realm pays for it only when script touches `CSSStyleProperties`. `CSSFontFaceDescriptors` and `CSSPageDescriptors` need nothing extra: their attributes are in the IDL.
