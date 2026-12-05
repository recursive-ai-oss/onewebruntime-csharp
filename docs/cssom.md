# CSSOM, computed style, media queries and the CSS namespace

The CSS Object Model of a document (CSSOM, CSS Conditional, CSSOM View §4.2) in `RecursiveAI.OneWebRuntime.Cssom`, over OneHtml's cascade. Types come from the IDL (`idl/app-tier.txt` lists `cssom`, `css-conditional`, `css-conditional-5`, `css-cascade`, `css-cascade-6`, `css-nesting`, `css-animations`, `css-transitions-2`, `css-properties-values-api`, `css-fonts-5`, `cssom-view`); behaviour is hand-written beside them.

## Model

- **Rules** are objects (`CSSStyleRule`, `CSSMediaRule`, `CSSSupportsRule`, `CSSContainerRule`, `CSSLayerBlockRule`, `CSSLayerStatementRule`, `CSSScopeRule`, `CSSStartingStyleRule`, `CSSImportRule`, `CSSNamespaceRule`, `CSSKeyframesRule`/`CSSKeyframeRule`, `CSSFontFaceRule`, `CSSPageRule`, `CSSPropertyRule`, `CSSNestedDeclarations`) built from OneHtml's CSS parse. A rule keeps its parts (selector text, condition, declaration block, child rules) and serializes itself (CSSOM §6.7.2). `@charset` and unknown at-rules are dropped, as in browsers. `cssRules` is the same live list each time.
- **Declaration blocks** (`DeclarationBlock`) keep declarations in order. A shorthand written whole stays one entry and splits into longhands when one of them is changed alone; a longhand that is already in the block keeps its place when set again. Longhands that make a box-style shorthand (`margin`, `padding`, `inset`, `border-width|style|color`, `overflow`, `gap`, `place-*`, the logical pairs, scroll margin and padding) are written back as it. A parsed block puts its `!important` declarations after the others (observed in Chrome). Values go through `DeclarationSupport` (OneHtml) to decide validity and are serialized with lower-case units, `, ` after commas, hex colours as `rgb()`, quoted `url()`, `0px` for a bare zero where a length is the only thing allowed, and a lone keyword in lower case.
- **`CSSStyleDeclaration`** has three backings: a rule's block (a change calls `Changed` on the owning sheet), an element's `style` attribute (parsed again whenever the attribute text differs from what was last parsed, written back as the block's serialization, so the attribute and the block agree both ways), and a computed style (read-only, live: every read asks the document's current cascade).
- **Sheets.** `CSSStyleSheet.InsertRule`/`DeleteRule` implement "insert/remove a CSS rule" with the spec's errors (`SyntaxError`, `IndexSizeError`, `HierarchyRequestError`, `InvalidStateError`); a constructed sheet refuses `@import` in `insertRule` and drops it in `replaceSync`/`replace`. `replace()` finishes at once: it cannot load imports. `@import` rules do not load their sheet (`CSSImportRule.StyleSheet` is null).

## Sheets and the cascade

`StyleHost` (one per document, created with the loop) owns the sheets of `style` and `link` elements, the adopted lists, the cascade, `getComputedStyle` and `matchMedia`.

| Source | How a CSSOM edit reaches the cascade |
|---|---|
| Constructed sheet, `document.adoptedStyleSheets`, `shadowRoot.adoptedStyleSheets` | The sheet's serialization becomes an OneHtml `ConstructedStyleSheet`; every change (rule edit, `replaceSync`, media) sets the roots' `AdoptedStyleSheets` again, so the next commit restyles. The lists check each sheet (`NotAllowedError` for a sheet that is not constructed or was constructed for another document). |
| `style` element | The sheet is kept while the element's text is unchanged; changing the text makes a new sheet. A CSSOM edit writes the sheet's serialization back as the element's text. *Workaround: OneHtml has no per-element sheet override, so the edit shows in `textContent` and in mutation records.* `sheet.disabled` sets the element's `disabled` attribute for the same reason. |
| `link rel=stylesheet` | The fetch starts when the element is connected (or `href`/`rel` change) and goes through the host resolver as a `Style` request; `load` or `error` fires as a task. The text is what OneHtml's resolver delegate serves for the URL, so an edit of the sheet replaces that text. Until OneHtml can be told a resource arrived, the document's styles are rebuilt from scratch when one does. |

The cascade is OneHtml's `DocumentStyles` over the latest snapshot; a read first commits pending edits (the same early commit selector matching uses) and then restyles from the previous snapshot's change set, or builds anew when the journal does not reach back.

## `getComputedStyle`

The returned block is read-only and live. Values come from `ComputedStyle.GetComputedValue` with these steps on top: relative and absolute lengths become `px`, a bare zero a length, `currentcolor` the element's colour, system colours (`canvastext`, …) `rgb()`, border widths follow the border style, shorthands are rebuilt from longhands (box shorthands and `border`), the property list is alphabetical. **Layout-dependent properties** (`width`, `height`, margins, paddings, insets, `transform-origin`) go to `WebHost.ResolvedStyles` (`IResolvedStyleProvider`) when the host sets one; without it they are the computed values. `::before`, `::after`, `::marker`, `::selection` and `::placeholder` are served by the cascade; a pseudo-element with no rules gives an empty block.

## Media

`WebHost.Media` (`MediaEnvironment`) holds the `MediaFeatures` queries are evaluated against (viewport, device pixel ratio, colour scheme, motion, pointer, …). The host assigns a new value when the window or a preference changes; computed styles see it on their next read, and the document's `matchMedia` lists are evaluated in the *media queries* step of update-the-rendering, which fires `change` (`MediaQueryListEvent`) at each list whose result differs from the last one reported, oldest first. `addListener`/`removeListener` are `addEventListener("change", …)`.

## `CSS`

`CSS.supports` (both forms; the one-argument form retries inside parentheses), `CSS.escape` (OneHtml's identifier serializer), `CSS.registerProperty` (checks the definition and the name; the cascade does not apply registered properties, so it only records them).

## CSS module scripts

`import sheet from "./a.css" with { type: "css" }` gives one constructed `CSSStyleSheet` per module (`ScriptingContext.MakeCssModuleSheet`, base URL the module URL). A realm without CSSOM bindings installed still gets the old plain object with `cssText`.

## Known differences from Chrome (Chrome for Testing 156 observed)

- Type selectors and attribute names keep their case in `selectorText` (Chrome lowercases them in HTML documents): OneHtml's selector serializer.
- `calc()` is not simplified (Chrome gives `calc(3px)` for `calc(1px + 2PX)`), and `CSS.supports('width', 'calc(1px+2px)')` and `width: x` count as supported: OneHtml's `DeclarationSupport` only checks syntax for properties without a typed parser.
- `font`, `flex`, `background` and other shorthands keep their authored text; Chrome rebuilds them from longhands (`font: 12px / 1.5 Arial`, `flex: 1 1 0%`, `url("a.png") red`).
- The initial `font-family` computes to the empty string (Chrome: the platform default).
- Registered custom properties (`@property`, `CSS.registerProperty`) do not change computed values.
- The custom camel-cased and dashed property attributes of `CSSStyleProperties` (`style.backgroundColor`) are not in the IDL snapshot; C# reaches them through `GetPropertyValue`/`SetProperty`.
