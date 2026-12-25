# Input events: UI Events, Pointer Events, Input Events, composition

User input reaches script and C# listeners as one set of typed platform objects: `UIEvent`, `MouseEvent`, `PointerEvent`,
`WheelEvent`, `KeyboardEvent`, `FocusEvent`, `InputEvent`, `CompositionEvent` (UI Events, Pointer Events, Input Events). They are
generated from the published IDL like every other event; `Events/UIEvents.cs` holds the behaviour (init dictionaries, the legacy
`init*Event` methods, `getModifierState`, `which`/`keyCode`/`charCode`, `offsetX/Y`, `pageX/Y`, movement, tilt/altitude/azimuth).

## Where input comes from

The renderer (`OneRender`'s `InteractivePage`) hit-tests, tracks hover, focus, click counts and text editing, and dispatches the
events through the document's own dispatcher. What it hands over is a plain OneHtml event payload; `Event.For` wraps it in the typed
object the first time a listener sees it, so there is one object per event for the whole dispatch, in C# and in script
(`e === e`, expandos on the wrapper). The renderer reuses one payload object per kind of input, so a trusted event keeps a snapshot
of its fields: a listener that stores an event and reads it later sees what happened, not the next move.

`Events/InputBridge.cs` is the one place that adds to the renderer's dispatch (it exists only when the layout provider implements
`IInputLayout`): movement deltas, a fresh event object per dispatch, touch events (below), and pulling the value the renderer's text
editing produced into the control (and pushing script-set value and selection back, `Html/Forms/TextControlSync.cs`). Pointer capture,
click counts, `keypress`, `contextmenu`/`auxclick` order, boundary grouping and screen coordinates are the renderer's; the platform only
exposes them.

## Driving input from C#

`RecursiveAI.OneWebRuntime.Layout.PageInput` is a verb-first driver over the renderer: `MoveTo`, `Click`/`ClickAt`, `PressButton`,
`ReleaseButton`, `CancelPointer`, `Wheel`, `PressKey`, `KeyDown`, `KeyUp`, `TypeText`, `InsertText`, `BeginComposition`,
`UpdateComposition`, `CommitComposition`. Time stamps and the double-click interval come from the host clock. Call it on the event
loop: `HeadlessPage.Input` / `HeadlessPage.Interact(i => i.Click(button))` queue a user-interaction task and run it, and what it
queued, to quiet (see `headless.md`). A double click is two clicks on the clock: `Click`, advance the clock a few milliseconds, `Click`.

## Compared with Chrome for Testing

`testdata/oracle/input-events` and `testdata/oracle/pointer-capture` run through `oracle trace` on Chrome and on our engine; the
page logs every event with script, so the comparison covers the JS face too. Chrome 156, viewport 400x260, DPR 1. The unit test
`InputEventTests.Dump_fixture_trace_for_comparison` writes our side of the input fixture (`OWR_INPUT_LOG=<file>`) with the window placed
at the screen offset Chrome's headless window had (10, 210), so even `screenX/Y` can be diffed line by line.

Same as Chrome: types, targets, phases, bubbles/cancelable/composed, `detail` (click counts), `which`, coordinates (client, page, offset,
screen), movement, buttons, modifiers, related targets, `PointerEvent` fields, wheel deltas, key/code/location/`keyCode`/`charCode`,
`keypress` between `keydown` and `beforeinput`, `contextmenu` at the secondary press and `auxclick` at its release, boundary events
grouped pointer-then-mouse and including `#document`, `beforeinput` and `input` data and `inputType`, the focus order and the composition
events. Of the 98 lines of the fixture only three kinds differ, all from how Chrome was driven:

- **`pressure`.** A pressed mouse button reports 0.5 as Pointer Events specifies; Chrome's capture reports 0 for the synthesized input its driver sends (the driver passes no pressure).
- **Click count in the trace runner.** The trace op `click` with `count: 2` sends one press with a click count of 2 to Chrome; our run is two `Click` calls on the clock, which count 1 and 2 and fire `dblclick` as a browser does (the lines after the first click of the double click differ by that one extra click).
- **A move before the secondary click.** The runner's `click` moves first; Chrome reports a `pointermove` even when the pointer is already there, our `PageInput.MoveTo` sends nothing for a pointer that has not moved.

`offsetX` and `offsetY` are relative to the padding edge of the target; read after dispatch (a library that keeps the event for the next animation frame, as Chart.js does) they are still relative to the target, measured at the first read and kept, which was observed in Chrome 156 (CSSOM View's text says the page position then). `testdata/oracle/mouse-offset` is the trace; both engines report the same values.

Coordinates follow what Chrome does for events of every origin (probed with a trace on Chrome 156): pointer events keep the fractions of the
device position, except `click`, `auxclick` and `contextmenu`; `MouseEvent`, `WheelEvent` and `DragEvent` report whole CSS pixels rounded
down (`-0.5` is `-1`), and so do `pageX`, `offsetX` and the like derived from them. The coordinate members are `double` for that reason;
the pinned IDL still says `long`, so the generator carries one type override for them (`MouseEvent` and `MouseEventInit`, `IdlModel.ApplyTypeOverrides`).

**Pointer capture** is onerender's (Pointer Events §10): `Element.setPointerCapture`, `releasePointerCapture` and `hasPointerCapture` go
through `IInputLayout`. A pointer that does not exist is a `NotFoundError`, a disconnected element an `InvalidStateError`, a pointer with no
button down takes no capture and that is not an error. Capture is pending until the pointer's next event (`gotpointercapture` before
it); release is implicit after `pointerup` and its compatibility mouse events (`lostpointercapture` follows `mouseup`, then the boundary
events to what is under the pointer, then `click` at the captor), and a touch press is captured by the element it lands on. Chrome driven
through DevTools input does not honour capture, so the checks are the tests in `InputFidelityTests` and the pointer events WPT files.

**Screen position.** `OneRenderLayoutFactory.ScreenOffsetX/Y` (and the same properties on the provider, `IInputLayout.ScreenOffsetX/Y`) is the
window's place on the screen in CSS pixels; `screenX/Y` of events and `window.screenX/screenY/screenLeft/screenTop` add it. Default 0.

## Pen and touch

`PageInput` drives them with a `PointerDevice` per pen or finger (`MoveTo(device, x, y)`, `Press`, `Release`, `Cancel`, `Leave`); pen
reports width, height, pressure, tilt, twist and tangential pressure on its `PointerEvent`s and hovers like a mouse. A touch cannot hover
(Pointer Events §11.3): a move without contact only places the finger. Pointer ids are the caller's (1 is the mouse; `PageTestDriver`
gives each pen or finger of an action sequence the next id).

**Touch events** (Touch Events §7) are the renderer's: it fires `touchstart`, `touchmove`, `touchend` and `touchcancel` after the pointer event
of the contact, and the compatibility mouse events of a tap after `touchend`, as Chrome does; a canceled `touchstart` or `touchend` suppresses
them. `InputBridge` only makes the platform `TouchEvent` of each one before any page listener runs, with `touches`, `targetTouches` and
`changedTouches` built from the event's touch points (the identifier counts from 0 within a touch sequence and is not the pointer id; the bridge numbers the contacts the same way to find the size, pressure and twist on the pointer event before). Page and screen positions follow from the viewport scroll and the window's place on
the screen; `radiusX/Y`, `force` and `rotationAngle` (the twist modulo 90) come from the pointer event just before, because the renderer's touch points carry only an identifier and a
position. `touch-action`, native touch order and `pointerrawupdate` are the renderer's. `Touch`, `TouchList` and `TouchEvent` exist in every
document. The `ontouch*` handler properties and `createEvent('TouchEvent')` are there only when the host reports a touch screen
(`NavigatorInfo.MaxTouchPoints` above 0 when the document's scripting starts), as in Chrome.

**Difference from CSSOM View, as Chrome has it.** `pageX`/`pageY` of a mouse or touch event are fixed when the event is made (the standard adds the scroll offset at the time of reading), because pages rely on it and reading them then needs no layout.

**Known differences from Chrome.** The order of `compositionupdate` and `beforeinput` in an IME update is the renderer's
(UI Events §5.7); it has not been compared with a Chrome trace.

**Passive listeners** (DOM §2.7): `wheel`, `touchstart` and `touchmove` listeners on the window, document or body are passive unless the page
passes `{ passive: false }`; OneHtml keeps the flag three-valued (`ListenerOptions.Passive` is a nullable), so the renderer holds a wheel or touch
gesture for scrolling only while a non-passive listener is on the path. The bridge's own listeners are passive.

**IME composition.** The renderer fires `compositionupdate` and then `beforeinput` and `input` of each update. `value` of the composing control reads the committed text with the preedit in place, as in Chrome (`IInputLayout.GetValueWithPreedit`); the element keeps the committed text (what a form submits) until the commit, because writing the displayed text into the document would make the renderer take it as committed. In an editing host the preedit is text in the document, as in Chrome.

**Editing hosts.** The renderer edits `contenteditable` content and fires `beforeinput` and `input` itself; see `docs/codemirror.md` for how the platform's `Selection` and the renderer's caret are kept equal.

Drag and drop runs on these mouse events (`docs/clipboard.md`). Not done: `touch-action`, `pointerrawupdate`, pointer lock.

## web-platform-tests

`oracle wpt run --engine owr` serves `test_driver.Actions()` (mouse, pen and touch pointer sources, key and wheel sources) through
`PageTestDriver` into `PageInput`. Run on revision `ffc4686d` (see `tests/wpt/floors.json`):

| Directory (with subdirectories) | files | harness OK | fully passing | subtests | passed | failed | other |
|---|---|---|---|---|---|---|---|
| pointerevents | 262 | 200 | 98 | 1501 | 1207 | 252 | 42 |
| touch-events | 14 | 12 | 6 | 649 | 618 | 31 | 0 |
| uievents | 73 | 61 | 37 | 556 | 111 | 124 | 321 |
| html/user-activation | 18 | 12 | 1 | 26 | 4 | 18 | 4 |

(Most of `uievents`'s "other" is one 313-subtest file, `layout_change_should_fire_mouseover`, that never finishes.) What the failures are:

- **Frames.** Tests that load an `iframe` (`pointerevent_attributes`, `pointerevent_click_is_a_pointerevent`, the `touch-action` iframe files, `html/user-activation` cross-frame files) wait on `contentWindow`, which needs child browsing contexts.
- **`touch-action`.** The renderer exposes no `touch-action`; the property is not parsed (`parsing/touch-action-*` also need `css/support`, which the fetch script does not take) and scrolling by touch is not driven.
- **`click()` and keyboard clicks.** The synthetic `click` of `HTMLElement.click()` is OneHtml's synthetic `PointerEvent` (`pointerId` -1, empty `pointerType`, not trusted). Keyboard activation is the renderer's and gives the same event, trusted.
- **Boundary events after removing or re-appending the last-over target** (`pointerevent_after_target_*`, `mouse_boundary_events_after_*`): the renderer does not yet fire the boundary events a removal implies at the next move.
- **`pointerrawupdate`**, `pointerlock`, `TextEvent` and the `textInput` files, image maps, `SVG` elements made by `createElementNS` (they are plain `Element`s, so `onpointerdown` is `undefined`).
- **Timing.** `mousemove-action-interpolation` needs intermediate pointer positions during an action with a duration; the driver moves in one step.

Floors only rise (`oracle wpt floors check`).
