# HTML elements, forms and focus

How the HTML Standard's element interfaces behave in OneWebRuntime. The generated classes (`Generated/Html/`) carry the IDL surface; the hand-written partials in `src/RecursiveAI.OneWebRuntime/Html/` carry the behaviour. See `generator.md` for how the two meet.

## Reflection

Content-attribute reflection is generated from the IDL's `[Reflect*]` extended attributes (the HTML IDL uses them for what the spec describes as "reflect"):

- `[Reflect]`, `[ReflectURL]`, `[ReflectNonNegative]`, `[ReflectPositive]`, `[ReflectPositiveWithFallback]`, `[ReflectDefault]` and `[ReflectRange]` map to `Reflect.GetString/SetString`, `GetBool`, `GetInt`/`GetUInt`, `GetUrl` (resolved against the document base URL) and `GetElement`/`SetElement` (an element reference, with the explicit-reference rules of HTML §2.6.4).
- Enumerated attributes (`dir`, `type` of a button, `formmethod`, `crossorigin`, …) come from one table in `tools/IdlGen/Reflection.cs`: valid keywords, missing-value default and invalid-value default, each transcribed from the attribute's definition. `[ReflectSetter]` attributes are not generated; a setter with side effects stays hand-written.
- Limits that only the prose states (not the IDL) live in the `ProseRules` table in the same file, each with its section. One today: `input.size` is a positive number with fallback 20.
- Numbers: a clamped range clamps on both get and set; an unsigned value above 2^31−1 reads as the default.

## Form model

Form-control state (value, dirty flags, checkedness, selectedness, selection range, custom validity) lives in C# on the element objects, not in the mutable layer. The mutable layer keeps the markup, focus and activation behaviour; the objects keep everything the platform defines on top.

- **Form owner** (HTML §4.10.18.3) is computed on demand: the `form` attribute's target in the same tree, else the nearest `form` ancestor. Nothing is cached, so moves and id changes need no bookkeeping.
- **Listed elements**: `button`, `fieldset`, `input`, `object`, `output`, `select`, `textarea` and form-associated custom elements. `form.elements` is a live collection of them; `form[name]` follows the named-getter rules.
- **Disabled**: the `disabled` attribute, or a disabled `fieldset` ancestor (except inside its first `legend`).
- **Sanitization** per input type, `valueAsNumber`/`valueAsDate`, `stepUp`/`stepDown`, selection APIs, the select/option model (selectedness re-run lazily after tree or attribute changes), and `datalist`, `meter`, `progress`, `output`, `label` follow their sections of §4.10.
- **Constraint validation**: `ValidityState` is a live view over the control's current problems. `checkValidity()` fires a cancelable `invalid` event; `reportValidity()` also moves focus to the control when the event is not canceled (there is no validation bubble). Elements barred from validation (disabled, read-only where it applies, `datalist` descendants, `object`, `fieldset`, buttons that are not submit) report valid.
- **Form-associated custom elements** take part through the internals the class attached: `willValidate`, validity flags and message come from `ElementInternals.SetValidity`, the submission value from `SetFormValue` (string values; `File` and `FormData` values arrive with the File API), and disabled state from the `disabled` attribute and fieldsets. They are listed in `form.elements` and contribute `name=value` to the entry list.
- **Submission**: `requestSubmit`/`submit`/button activation construct the entry list (`formdata` event included) and hand a `FormSubmission` to the host's `IFormSubmissionHandler`. With none set, a `Navigable` submits it (see [navigation](navigation.md)).

### Seam deviations and workarounds

- **Checkedness.** OneHtml's activation toggles checkboxes and radio groups through the `checked` attribute. The input's `checked` property is separate state, so an attribute change made outside script writes (script depth zero) is treated as a user toggle. Observable deviation: `getAttribute("checked")` changes after a user click. Marked in `HTMLInputElement.CheckedAttributeChanged`.
- **Button submission.** The whole submission runs from the mutable layer's before-submit hook (`HTMLFormElement.SubmitFromButton`), which then stops the mutable layer firing `submit` itself, so a click and `requestSubmit()` share one reentrancy guard. A `button` with `command` or `commandfor` and no `type` is not a submit button; in a form its activation does nothing. A built-in `command` fires only on an element it applies to (popover commands on HTML elements, dialog commands on dialogs).
- **Select drawing.** Script changing which option of a `select` is selected reaches the renderer through `ILayoutProvider.SetSelectedIndex` (drop-down) or `SetOptionSelected` per option (`multiple`), so the label and the list box repaint with the new state (HTML §4.10.7).
- **`:popover-open` and `:modal`** are fed to the mutable layer as form-state kinds when a popover shows or hides and when a dialog becomes modal, so selectors and the renderer's `[popover]:not(:popover-open)` rule see them. **`:valid`, `:invalid`, `:user-valid` and `:user-invalid`** are not fed: the state is readable from the objects (`ValidityState`).

## Dialog and popover

`dialog` follows §4.11.4: `show`, `showModal`, `close`, `requestClose`, the `cancel`, `close` and `beforetoggle`/`toggle` events, modal dialogs in the top layer, focus restoration, inertness of the rest of the document while a modal dialog is open.

Popovers follow §6.12: `popover` states `auto`, `hint` and `manual`, `showPopover`/`hidePopover`/`togglePopover`, the showing-auto stack, light dismiss (`Document.LightDismissPopovers`), `beforetoggle` and `toggle` with `source`. Toggle events are queued as tasks on the event loop; without a loop they run synchronously.

**Invokers** (`Invokers.cs`): a `button`, or an `input` of type button, submit or reset, that is not disabled runs, after a click no listener canceled and after the built-in form behaviour:

- with `commandfor`, the command steps: fire a cancelable, composed `command` event at the target (`source` is the button, `command` the attribute value as written); unless canceled, the built-ins `toggle-popover`, `show-popover`, `hide-popover`, `show-modal`, `close` and `request-close` run on a matching target; `--`-prefixed custom commands only fire the event; unknown commands do nothing;
- otherwise with `popovertarget`, the popover target activation: `popovertargetaction` `show`, `hide` or `toggle`, with the button as `source`.

The behaviour is registered on buttons, inputs (but checkboxes, radio buttons, colour and file controls), labels and summaries when they are inserted (and when an input's `type` changes), through the mutable layer's per-node activation behaviour.

### A click inside a link

The standard gives a click one activation behaviour, that of the innermost element that has one, so a `button` inside `<a href>` would swallow the click. Browsers follow the link instead whenever the element has nothing of its own to do, and so does this engine, once, with the link's `target`, `download` and `rel`:

- a button (also `input` of type button, submit, reset or image) that submits or resets no form, after its popover or command action if it has one;
- any other input but a checkbox, radio button, colour or file control;
- a label with no labeled control (a label with one passes the click on, and the link is followed if the control is inside it and follows it by these rules);
- a `summary` that does not open or close a `details`.

A canceled click, and one that does not bubble, follows nothing. A button disabled by a listener of the click still passes it on. The link is the one around the element when the click set out, through slots and shadow roots, even if a listener then moves the element.

Differences from browsers:

- With a layout provider, a pointer click on the text of a label replaces the labeled control's behaviour, so a button or text field there neither follows the link nor runs a popover or command action until it is inserted again.
- A pointer click on the controls of a `video` or `audio` element follows a link around it.
- Ctrl-click and middle click do not open the link in a new window; that is left to the host.

## Focus

Focus follows §6.6 on OneHtml's focus helpers: `focus()`/`blur()` with the `focus`, `focusin`, `blur`, `focusout` order, `tabindex`, `delegatesFocus`, `activeElement` retargeted through shadow roots, `hasFocus()` from the host's page seam, inert subtrees and top-layer exclusion for focusability. Moving focus with real input is the renderer's job; the host fills `IPageHost`. `autofocus` is applied by a rendering step that scans the tree in tree order when it runs (`Document.FlushAutofocusCandidates`).

## Tables

`HTMLTableElement`, the section, row and cell interfaces follow §4.9: `rows` is ordered head, body (with direct `tr` children), foot; `insertRow`/`deleteRow`/`insertCell`/`deleteCell` take `-1` for "last" and throw `IndexSizeError` outside the range; `createTHead` and friends place the section as the spec says. `HTMLObjectElement` is listed and barred from validation; with no nested browsing contexts yet its content document and window are null.

## Not covered yet

A file picker (a file input has the files that script or the host puts in `files`), the `Option()` and `Image()` factory functions as bindings (the behaviour exists), `nonce` hiding, a validation bubble.
