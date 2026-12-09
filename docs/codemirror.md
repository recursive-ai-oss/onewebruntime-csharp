# CodeMirror 6 in a OneApp window

`samples/EditorApp` runs CodeMirror 6 from npm in a OneApp window: the basic setup with the JavaScript language (line numbers, history, search, completion, bracket matching, active line) over a 2,000-line document that the window's own keys, pointer and wheel edit, a read-only editor beside it, and an editor that C# makes through the typed proxies generated from CodeMirror's own declarations. It follows the other framework samples (`docs/react.md`): packages resolved by the npm step with integrity checks, an import map, proxies generated from the package's declarations.

## The pieces

- **`samples/EditorApp.Elements`**: a library with the `<JsPackage>` items (`codemirror`, `@codemirror/state`, `view`, `autocomplete` and `lang-javascript`; their other dependencies come with them), the page's own module under `js/app/` and the generated proxies. `onewebruntime.lock.json` holds the resolved versions and integrity values.
- **`samples/EditorApp`**: the window. `Shell.html` has the three boxes; `Tour.cs` is the scripted session; `CSharpEditor.cs` is the editor made from C#.
- **`js/app/editor.js`**: the editors (a steady caret, `cursorBlinkRate: 0`, so captures are repeatable), `makeDoc`, and `facts()`: the document's length, line count and hash, the head line, selection ranges and the selected text, the lines in view (from `lineBlockAtHeight` at the scroll position), `scrollTop`, the completion status and options, focus, the search panel and its matches, and the rendered line count.

## From C#

```csharp
var listener = EditorView.UpdateListener.Of(update => updates.Add(update.DocChanged + " " + update.State.Doc.Length));   // a C# delegate
var view = new EditorView(new EditorViewConfig
{
    Parent = box,
    State = EditorState.Create(new EditorStateConfig
    {
        Doc = "first line\nsecond line",
        Extensions = JsBridge.ToValue(new object?[] { CodeMirrorExports.BasicSetup, listener }),
    }),
});
view.Dispatch(new TransactionSpec { Changes = JsBridge.ToValue(new Dictionary<string, object?> { ["from"] = 5, ["insert"] = "!" }) });
view.Dispatch(new TransactionSpec { Selection = new TransactionSpecSelection { Anchor = 0, Head = 5 } });
string text = view.State.Doc.ToString();
```

`Extension` is CodeMirror's recursive alias (`{ extension: Extension } | readonly Extension[]`), so an extension or a list of them is an opaque script value (`JsValue`); everything else here is typed: the state, view, transactions, selection, the `Text` document and the `ViewUpdate` the listener receives.

What the generator learned from CodeMirror's declarations (`docs/proxies.md`): a class that one package declares and another only imports (`EditorState` in `@codemirror/view`'s signatures) takes its constructor and statics from the package that exports it; an abstract class (`Text`) is a proxy that wraps the instances script returns; a class named in a callback's parameters (`ViewUpdate`) is registered before script calls the callback; and a C# delegate given where a generic parameter stands (`Facet<Input>.of(value)`) is wrapped when a member that names its type registered it.

## Running it

```
EditorApp                                 the window
EditorApp --headless --tour               no window system: mount, run the session with the window's input, print the page's facts after every step
EditorApp --headless --capture <dir>      the same, with PNGs at mounted, typed and search found
EditorApp --headless --csharp             the editor C# makes: a transaction, a selection and what the update listener saw
EditorApp --headless --timing             when the editors were ready and how long 100 typed characters took, on the page's clock
EditorApp --headless --geometry           where the editors are (where a trace points)
EditorApp --headless --eval <js> [--then <js>]   run a script after mounting, wait for quiet, print the result of the second
```

## What CodeMirror needed from the platform

Found by running it; each has a test (`ContentEditableInputTests`, `RangeRectTests`, `ImportedClassTests`, `EditorAppTests`):

- **Typing into `contenteditable`** (Input Events §5, HTML §6.8). CodeMirror lets the browser insert typed text and reads the change back through a `MutationObserver`. The renderer edits editing hosts itself (typing, Backspace, Delete, Enter, Ctrl+V and X, composition): it fires the cancelable `beforeinput`, changes the DOM, and fires `input`. The platform keeps the renderer's caret and `Selection` the same: `Selection` tells the renderer about a change script made before the renderer interprets trusted input (`InputBridge`, `IInputLayout.SetDocumentSelection`), and reads the renderer's selection back after it moved it (`TryGetDocumentSelection`), without firing a second `selectionchange`. `getTargetRanges()` on a `beforeinput` in a host is the selection the edit replaces (none for a delete with a collapsed selection). `Ctrl+V` reads `Page.Clipboard` (an `ITextClipboard` the host sets); the host's async clipboard seam is not wired to it. Tests: `ContentEditableInputTests`.
- **Rectangles of text** (CSSOM View §10.1). `Range.getClientRects()` and `getBoundingClientRect()` need the line fragments of a range's characters (CodeMirror's `coordsAtPos`, caret and selection drawing and scrolling a match into view depend on them). `ILayoutProvider.TryGetRangeClientRects` carries the query; the OneRender provider answers it with `LayoutQueries.GetRangeClientRects`, and a provider that cannot measure text gives the selected elements' boxes only.
- **`select()` focuses** a field that is not focused (observed in Chrome 156 through CodeMirror's search panel, which calls `select()` on first open and expects the field to take the typing).
- Already there and used: `document.caretPositionFromPoint`, `MutationObserver`, `requestAnimationFrame` measure cycles, `ResizeObserver`, `IntersectionObserver`, focus and blur, selection API, `getComputedStyle`.

## Window input

Typing into the editor is one key press per character through the window's injector, sent to its queue at once and run afterwards (the editor groups a burst of keystrokes into one undo step by time, as it does for a fast typist). Into a text field (the search panel) the host sends the key and then the character as text, as a keyboard does. The wheel is 48 CSS pixels a notch; the injector counts notches the other way round, which the sample's `Wheel` helper hides.

## Comparison with Chrome

`testdata/oracle/codemirror/run-compare.sh <work>` runs `trace.json` (a click into the third line, a typed line, Shift+arrows, undo and redo, the search panel and a find, completion and picking it, a 40-notch wheel scroll, a click far down) on Chrome for Testing and on the sample window, compares the facts of every step (`compare-facts.py`) and diffs captures at three steps. `run-timing.sh <work>` prints the time to make the 2,000-line editor and to type 100 characters on both, from the page's own clock; indicative, not a gate.

Method notes: the window hides scrollbars like headless Chrome. The editors' `metrics` (character width, line height, text start) compare to within 0.01 px (`compare-facts.py`): the engines shape the same face with slightly different advance rounding. Steps wait on state, not time: after the find and after the wheel, the trace and the tour wait for the scroll offset to change, then for the editors to go quiet.

## Known differences and open items

- **Scroll offset after the search panel closes.** With OneRender 1.7.0-preview.10 the editor keeps the offset the find scrolled it to when focus leaves the search field and the panel closes, as Chrome does. With earlier previews it went back to 0 at the first focus change after the field's `change` event; the repro was `EditorApp --headless --eval 1 --click 200,70 --keys 'ctrl+f,type:item7,Enter' --then "<focus another input; print scrollTop before and after>"` (printed `1108->0`).
- **Character width.** OneApp's window catalog has no family aliases, so `monospace` (and Arial, Courier New, ...) fell to the first packaged face, a proportional one: the editor measured 4.7 px per character where Chrome measures 8.4, and a click landed at offset 70 instead of 64. The OneApp adapter now gives the catalog the packaged aliases and maps `monospace` to the packaged monospace face when it receives the page (`// Workaround: OneApp`). The editor now measures 8.401 px (Chrome 8.406, the same face; the small difference is the shaped advance) and the click lands at 64.
- **Text rectangles** are the renderer's fragments with glyph positions of the fonts it has; widths follow its text shaping, so an editor that measures `defaultCharacterWidth` and positions by rectangles agrees with Chrome only as far as the fonts do.
- **`execCommand`** runs `insertText`, `delete`, `forwardDelete`, `insertParagraph`, `insertLineBreak`, `selectAll`, `undo` and `redo` in the editing host that holds the selection (`undo` and `redo` fire `historyUndo` and `historyRedo`); the inline formatting commands such as `bold` run through the renderer, and a command it does not support answers false.
- **Not done in an editing host**: drag and drop of text, and `input` events for edits scripts make.
