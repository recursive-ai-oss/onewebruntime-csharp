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

- **Pseudo-elements.** `pseudoElement` of `animate()`, `KeyframeEffect` and `getAnimations()` is `::before` or `::after` (one colon accepted and
  normalized); a CSS animation or transition on a generated box has its owner as `target` and the box as `pseudoElement`. Other pseudo-elements are
  valid selectors the renderer does not animate (`NotSupportedError`); text that is no pseudo-element is a `SyntaxError`.
- **Replacing parts of a running animation.** Setting `effect` hands the new effect's keyframes, timing, composite operation and target to the model
  animation; the old effect keeps what it held and belongs to no animation. Setting `timeline` moves the animation to a document timeline (start
  time kept, so the current time can jump). Setting `effect.target` or `effect.pseudoElement` moves the animation. CSS animations and transitions
  refuse a new target or timeline (`NotSupportedError`).
- **`commitStyles()`** writes the values the renderer computes for the effect stack into the target's inline style; a pseudo-element target is a
  `NoModificationAllowedError`, a target that is not rendered an `InvalidStateError`.
- **Computed values.** `getComputedStyle()` asks the renderer for the animated value of every property first, so a running animation, a held
  currentTime and a transition show up (`getAnimatedValue`); resolved insets come from the renderer's resolved value.
- `getTiming()` has no `playbackRate` member: Web Animations 2's addition to the timing dictionaries is not in Web Animations 1 or in Chrome 156,
  so the interface generator leaves it out of `EffectTiming` and `OptionalEffectTiming` (the one table of overrides in the IDL model).

### Not supported yet

Keyframe `offset` as an array in an options object is processed here but the renderer's keyframes take scalars; `iterationComposite`; scroll and
view timelines; `GroupEffect`/`SequenceEffect` (Web Animations 2, generated but not implemented); `animationstart`/`animationend`-family DOM events
are the renderer's to send, not this layer's.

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

Floors (files fully passing / subtests passed, in `tests/wpt/floors.json`), run locally one directory at a time:

| Area | Files (fully passing / total) | Subtests (passed / total) |
|---|---|---|
| `web-animations/interfaces` | 14 / 45 | 626 / 878 |
| `web-animations/timing-model` | 7 / 28 | 323 / 394 |
| `css/css-font-loading` | 11 / 23 | 39 / 75 |
| `css/css-animations` | 21 / 128 | 93 / 406 |
| `css/css-transitions` | 36 / 125 | 996 / 2402 |

Known failures and why: scroll and view timelines, `TimelineTrigger` and `GroupEffect`/`SequenceEffect` are not implemented; tests that need
iframes (`animate-no-browsing-context`, `getAnimations-iframe`) wait for browsing contexts; tests of `iterationComposite` and keyframe offset arrays
wait for the renderer; many `css-animations` and `css-transitions` tests are reftests or read the DOM animation events, which this layer does not
send. The rest of the failures have not been sorted per subtest.

## Chrome comparison

`testdata/oracle/web-animations`: play, pause, seek, reverse, `updatePlaybackRate`, finish, cancel, replace and persist, logging states, computed
timing and the order of promise reactions and events. Run with `oracle trace run --trace testdata/oracle/web-animations/trace.json` on Chrome for
Testing and with `--engine owr`, then `oracle trace compare`.
