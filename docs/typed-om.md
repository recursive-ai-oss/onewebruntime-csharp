# CSS Typed OM

CSS Typed OM Level 1 on the same objects as CSSOM, for JavaScript and C#. The IDL surface is generated (`Generated/Cssom`); behaviour is hand-written in
`src/RecursiveAI.OneWebRuntime/Cssom/TypedOm/`.

## Model

- **A second view over CSSOM text.** Typed OM has no store of its own. `StylePropertyMap.set`/`append` validate the typed values, serialize them to
  declaration text and write that through the element's or rule's declaration; `get`/`getAll` read the text and reify it (§5.6). Everything CSSOM does
  to the text (mutation records, style invalidation) therefore happens for typed writes too.
- **Entry points.** `HTMLElement`/`SVGElement.attributeStyleMap`, `CSSStyleRule.styleMap` and `Element.computedStyleMap()`. Each is cached per owner, so
  `el.attributeStyleMap === el.attributeStyleMap` in JavaScript and `ReferenceEquals` in C#.
- **Computed maps** read computed values, not resolved or used values (`StyleHost.ResolvedValue(computedOnly)`): lengths in `px`, angles in `deg`, and so on
  per canonical unit; a calc() whose terms fold to one unit becomes a unit value.
- **Numeric values.** `CSSNumericValue` implements `add`/`sub`/`mul`/`div`/`min`/`max`/`equals`/`to`/`toSum` and `type()` over the type algebra of §4.4 (`NumericTypes.cs`).
  Adding incompatible types throws `TypeError`; `CSS.px(1).add(CSS.em(1))` is a `CSSMathSum`. Units are stored lower-case, numbers serialize shortest round-trip.
- **Which numeric kinds a property takes** comes from its grammar in OneHtml's property table (`SyntaxTypes.cs`); setting a value of a kind the grammar
  cannot hold throws `TypeError`.
- **Unsupported values.** Anything without a typed class (shape functions, colours in level 1 contexts, ...) is a plain `CSSStyleValue`; var() references are
  `CSSUnparsedValue`. `CSSColorValue` classes and `CSSColorValue.parse` are in the pinned Typed OM IDL.
- **Transforms.** All `CSSTransformComponent` classes with `toMatrix()` through `DOMMatrix`.

## Computed-value rules added here

OneHtml reports computed text; Typed OM adds the per-property processing the Typed OM tests expect: non-negative grammars clamp negatives to 0, the
`*-opacity` properties and `shape-image-threshold` take percentages as numbers clamped to [0,1], and `order`, `z-index`, `orphans`, `widows` and `column-count` round
(the last three to at least 1). The table is `ClampComputed` in `TypedValues.cs`.

## Known failures (WPT `css/css-typed-om`, revision ffc4686d)

The numbers are in `tests/wpt/floors.json`. Remaining failures, by reason:

- **`Memory<double>` results.** `DOMMatrix.toFloat64Array` and similar return "FloatNArray results are not supported" (26 subtests); they wait on OneEcma's buffer API adoption.
- **Computed values the style engine does not produce:** animation longhands when specified, `border-image-*` and `border-*-radius` not expanded, `all` and
  `border-block` shorthands empty, border widths of `thin`/`medium`/`thick` on a border with style `none`. For these the computed map answers a plain
  `CSSStyleValue` (documented deviation).
- **Grammar differences in OneHtml's table:** `column-span` accepts integers, `shape-image-threshold` accepts percentages, `container-name` accepts `and`/`not`/`or`.
- **`cssHSL` with an undefined hue:** the spec and the test disagree; left failing.
- **Shorthand set with a numeric or transform subclass** (`margin`, `border-block*`) should throw `TypeError`; `append` of a value that is only valid once joined
  should throw; `step-start`/`step-end` serialization; `stroke-dasharray`/`line-height` kinds. Open.
- `background-position`/`object-position` files end in a harness error (their `<position>` syntax example).
