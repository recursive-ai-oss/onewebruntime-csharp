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
`IInputLayout`): movement deltas, a fresh event object per dispatch, pointer capture, and pulling the value the renderer's text
editing produced into the control (and pushing script-set value and selection back, `Html/Forms/TextControlSync.cs`).

## Driving input from C#

`RecursiveAI.OneWebRuntime.Layout.PageInput` is a verb-first driver over the renderer: `MoveTo`, `Click`/`ClickAt`, `PressButton`,
`ReleaseButton`, `CancelPointer`, `Wheel`, `PressKey`, `KeyDown`, `KeyUp`, `TypeText`, `InsertText`, `BeginComposition`,
`UpdateComposition`, `CommitComposition`. Time stamps and the double-click interval come from the host clock. Call it on the event
loop: `HeadlessPage.Input` / `HeadlessPage.Interact(i => i.Click(button))` queue a user-interaction task and run it, and what it
queued, to quiet (see `headless.md`). A double click is two clicks on the clock: `Click`, advance the clock a few milliseconds, `Click`.

## Compared with Chrome for Testing

`testdata/oracle/input-events` and `testdata/oracle/pointer-capture` run through `oracle trace` on Chrome and on our engine; the
page logs every event with script, so the comparison covers the JS face too. Chrome 156, viewport 400x260, DPR 1.

Same as Chrome: types, targets, phases, bubbles/cancelable/composed, `detail`, `which`, coordinates (client, page, offset),
movement, buttons, modifiers, related targets, `PointerEvent` fields, wheel deltas, key/code/location/`keyCode`, `beforeinput` and
`input` data and `inputType`, the focus order and the composition events.

Known differences (each is a request to the renderer, or comes from how Chrome was driven):

- **Document enter events.** Chrome fires `pointerenter`/`mouseenter` at `#document` (phase 2) before `html`, `body`, target; the renderer starts at `html`.
- **Boundary grouping.** Chrome fires all pointer boundary events (over, enter x n) and then all mouse ones; the renderer pairs them per element.
- **`keypress`.** Chrome fires it for character keys between `keydown` and `beforeinput`; the renderer does not.
- **`contextmenu`.** Chrome fires it at the right-button press (`buttons=2`) and then `auxclick` at release; the renderer fires it at release.
- **`change`.** The renderer's `change` on blur is not trusted (`isTrusted` false) and bubbles.
- **`screenX/Y`.** Chrome adds the window's screen offset; here screen equals client coordinates until a host screen seam exists.
- **`pressure`.** A pressed mouse button reports 0.5 as Pointer Events specifies; Chrome's capture reports 0 for the synthesized input its driver sends (the driver passes no pressure).
- **Click count in the trace runner.** The trace op `click` with `count: 2` sends one press with a click count of 2 to Chrome. The renderer counts clicks from host time and position and takes no count from the host, so the same step is one single click there. Two `Click` calls on the clock give `detail` 1 and 2 and `dblclick`, as in a browser.
- **`view`.** Script sees `e.view` as the Window platform object, which is not yet identical to `globalThis`.

**Pointer capture** follows Pointer Events 3 (`setPointerCapture`, `releasePointerCapture`, `hasPointerCapture`, `gotpointercapture`, `lostpointercapture`, implicit release at `pointerup`/`pointercancel`, target override, boundary events deferred until release). It is unconfirmed against Chrome: Chrome driven through DevTools input reports `hasPointerCapture` true after `setPointerCapture` yet never fires `gotpointercapture` and keeps targeting the element under the pointer, so that capture is not a usable reference. The checks are the unit tests and, once the runner can drive `test_driver.Actions`, the pointer capture WPT files below. Until the renderer supports capture the override is applied by the bridge (marked as a workaround in `InputBridge.cs`).

Not done: pen and touch pointers (`PageInput` is a mouse), `touch-action`, implicit touch capture, `TouchEvent`, `DragEvent` input.

## web-platform-tests

The files to run once `test_driver` input actions are served by the runner (floors set from the first run, with every failure listed
here): `uievents/` (mouse, keyboard, order-of-events, legacy), `pointerevents/` (non-manual `pointerevent_*` files, capture,
attributes), `input-events/`, `html/semantics/interaction/focus/`, and from `editing/` the `beforeinput` and composition files.
None has been run yet: the runner has no input driver for them.
