# Web Animations and CSS Font Loading

Two spec groups over the layout seam: **Web Animations 1** (`Animations`, plus `CSSAnimation` and `CSSTransition` in `Cssom`) and **CSS Font Loading 3** (`Fonts`).
The animation model and the font faces live in the renderer (the `InteractivePage` behind `RecursiveAI.OneWebRuntime.Layout`); this library
implements the web API above them. A document whose host supplies no layout has no model: `document.timeline.currentTime` is `null` (an inactive
timeline), `getAnimations()` is empty, `animate()` throws `NotSupportedError`, and `document.fonts.ready` is resolved.

## Seams

`Host/Animations.cs` holds `IAnimationLayout` and `IFontLayout`, implemented by `OneRenderLayoutProvider` (`.Layout`), plus the data they exchange
(`AnimationHandle`, `KeyframeData`, `TimingData`, `PageFontFaceData`). The provider's `Advance` runs in the **Animations** rendering step; the
fonts checkpoint runs in the **Paint** step (last), both added with the other layout steps.

## Animations

- One `Animation` object per model animation (`AnimationHandle` is stable; the object is cached against it), so `el.getAnimations()[0] === el.getAnimations()[0]`.
  CSS animations and transitions come back as `CSSAnimation` / `CSSTransition` over the same handles.
- The timing procedures of Web Animations 1 §4.4 (play, pause, reverse, finish, cancel, seeking, pending tasks, replace) run in the renderer, literally.
  The API turns its `AnimationStateException` into `DOMException` `InvalidStateError` and bad keyframes or timing into `TypeError`.
- **Promises.** `ready` and `finished` are tasks that complete when the model's notification for them is taken: in the Animations step of a
  rendering update, and in a microtask queued after an operation (`finish()`, `cancel()`, `play()` of an animation with nothing to wait for).
  Rejections are `DOMException` `AbortError`s and are marked observed, so an unhandled `finished` after `cancel()` does not report.
- **Events.** `finish`, `cancel` and `remove` are dispatched in the Animations step, ordered by scheduled time (§4.4.18.1).
- **Keyframes.** `Animations/Keyframes.cs` is "process a keyframes argument" (§6.5.4, §6.5.5) for script values (array/iterable of objects, or one
  object of lists) and for C# (sequence of dictionaries, dictionary of lists, `KeyframeData`). At most 1,024 keyframes.
- `CSSNumberish` and `CSSNumericValue` are plain numbers in milliseconds (the generator drops `CSSNumericValue` from those unions).

### Not supported yet (each is a `NotSupportedError`)

`commitStyles()`; `pseudoElement` targets (keyframe effect option, `getAnimations({pseudoElement})` returns empty); keyframe `offset` as an array in
an options object is processed here but the renderer's keyframes take scalars; `iterationComposite`; changing the target, effect or timeline of an
animation the model already holds; scroll and view timelines; `GroupEffect`/`SequenceEffect` (Web Animations 2, generated but not implemented).

## Fonts

- `document.fonts` is a `FontFaceSet`: first the faces of the page's `@font-face` rules (one `FontFace` per rule, identified by descriptors and
  sources so a rebuild of the page keeps the objects), then the faces script added.
- **Synchronous loads.** The renderer loads a page face on the thread that lays out the text, through the host resolver, the first time text needs
  it. A CSS-connected face therefore goes `unloaded` → `loaded`/`error` inside one operation; it is never observed as `loading`. For each batch
  the set fires `loading`, then `loadingdone` and/or `loadingerror`, back to back, and `status` stays `loaded`. A face script made from font data
  does load as a loop task and is observable as `loading`; so is one with a `url()` source loaded through `load()` (resolver, 32 MiB limit).
- `ready` resolves at the end of the first rendering update (after layout asked for its fonts) and after each later batch of loads; for a
  document that has rendered already it is resolved at once. A face nothing uses stays `unloaded` and does not hold `ready` back.
- `check()` loads nothing; it throws `NetworkError` when a matching face failed and `SyntaxError` for a font shorthand that does not parse.
- Faces from page rules are read-only (`NoModificationAllowedError`). Script faces from data become available to text when loaded and in the set;
  the renderer cannot unregister a face, so `delete()` does not remove it from text already using it.
- Data URLs inside `@font-face` are not listed by the renderer at the moment; serve fonts through the resolver.

## WPT

Floors (files fully passing / subtests passed, in `tests/wpt/floors.json`): `web-animations/interfaces` 14 / 607 of 45 files and 878
subtests, `web-animations/timing-model` 6 / 295 of 28 files and 394, `css/css-font-loading` 11 / 32 of 23 files and 75. See `wpt-runner.md`.

Known failures and why:

- Pseudo-element targets (`pseudoElement`, `::before` animations) and `commitStyles()`: the renderer's animation model does not offer them yet.
- Replacing the effect or timeline of a running animation: the renderer's animation handle has no replace.
- Animated values in `getComputedStyle`: computed style does not include running animations yet.
- Descriptor text of faces that come from CSS (`weight` as a keyword, the metric overrides) comes normalized from the renderer.
- Scroll and view timelines, `TimelineTrigger`, `GroupEffect`/`SequenceEffect`: not implemented (scroll-driven animations and the group effect level are outside the app tier).

## Chrome comparison

`testdata/oracle/web-animations`: play, pause, seek, reverse, `updatePlaybackRate`, finish, cancel, replace and persist, logging states, computed
timing and the order of promise reactions and events. Run with `oracle trace run --trace testdata/oracle/web-animations/trace.json` on Chrome for
Testing and with `--engine owr`, then `oracle trace compare`.
