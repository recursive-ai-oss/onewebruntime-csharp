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

- **Typing into `contenteditable`** (Input Events §5, HTML §6.8). CodeMirror lets the browser insert typed text and reads the change back through a `MutationObserver`. The renderer edits text controls only, so the platform does the default action of a printable key's `keypress` in an editing host (`Events/ContentEditableInput.cs`): a cancelable `beforeinput` (`insertText`, `data`, the range as `getTargetRanges()`), the selection's contents replaced by the text in the host's text node (or a new one between children; a placeholder `<br>` is dropped), the caret collapsed after it, then `input`. Not done: Backspace, Delete and Enter as defaults (an editor handles them itself), `insertFromPaste`, composition in an editing host, white-space rewriting of inserted spaces. Marked `// Workaround: onerender` because a renderer that edits editing hosts would own it.
- **Rectangles of text** (CSSOM View §10). `Range.getClientRects()` and `getBoundingClientRect()` had no text fragments, so `coordsAtPos` was null, no caret or selection could be drawn at a position, and scrolling a match into view did nothing. `ILayoutProvider.GetTextRects` gives the line fragments of a character range; the OneRender provider finds the text's fragments under its parent's, takes each glyph cluster's x from the fragment's run and shifts them to the viewport by the parent's own client rect (so text directly inside a scroll container that has scrolled is off by that scroll). Marked `// Workaround: onerender` (a text-range rectangle query on `LayoutQueries`).
- **`select()` focuses** a field that is not focused (observed in Chrome 156 through CodeMirror's search panel, which calls `select()` on first open and expects the field to take the typing).
- Already there and used: `document.caretPositionFromPoint`, `MutationObserver`, `requestAnimationFrame` measure cycles, `ResizeObserver`, `IntersectionObserver`, focus and blur, selection API, `getComputedStyle`.

## Window input

Typing into the editor is one key press per character through the window's injector, sent to its queue at once and run afterwards (the editor groups a burst of keystrokes into one undo step by time, as it does for a fast typist). Into a text field (the search panel) the host sends the key and then the character as text, as a keyboard does. The wheel is 48 CSS pixels a notch; the injector counts notches the other way round, which the sample's `Wheel` helper hides.

## Comparison with Chrome

`testdata/oracle/codemirror/run-compare.sh <work>` runs `trace.json` (a click into the third line, a typed line, Shift+arrows, undo and redo, the search panel and a find, completion and picking it, a 40-notch wheel scroll, a click far down) on Chrome for Testing and on the sample window, compares the facts of every step (`compare-facts.py`) and diffs captures at three steps. `run-timing.sh <work>` prints the time to make the 2,000-line editor and to type 100 characters on both, from the page's own clock; indicative, not a gate.

## Known differences and open items

- **Scroll offset after the search panel closes.** In a OneApp window the editor's scroll offset goes back to 0 at the first time focus leaves the search field after it was typed in (so the field's `change` fires), for example when Escape closes the panel and CodeMirror focuses the editor again; Chrome keeps it. Narrowed down: the offset is intact at the `change`, `blur`, `focusout`, `focus` and `focusin` events and is 0 when the renderer's `focus()` returns; stopping every one of those events before CodeMirror sees them does not change it, so the page's script does not write it (no `scrollTop`, `scrollTo`, `scrollBy` or `scrollIntoView` call, no page rebuild: `MutationRebuildCount` is unchanged). Leaving the field a second time (no `change`) keeps the offset, and so do scrollers without CodeMirror in them (`ScrollKeptTests`, and the same steps in the window on plain elements). Reported to the renderer's team with the repro `EditorApp --headless --eval 1 --click 200,70 --keys 'ctrl+f,type:item7,Enter' --then "var s=__views['main-editor'].scrollDOM; var o=document.createElement('input'); document.body.appendChild(o); var b=s.scrollTop; o.focus(); b+'->'+s.scrollTop"` (prints `1108->0`). The run is also timing dependent: in about one run in three the find has not scrolled yet at that point, so the offset is 0 before and after.
- **Caret position of a click.** The click into the third line puts the caret at offset 70 where Chrome puts it at 64 (the same pixel): the editor measures `defaultCharacterWidth` from the monospace font the renderer picks, 7 px here; the facts now carry the measured character width, line height and text start so the next comparison shows whether the font is the whole difference.
- **Scroll events of a rebuilt page.** A scroll event queued for an element before edits rebuilt the page cannot be dispatched by the renderer (it throws that the target belongs to another document); the provider drops that batch (`// Workaround: onerender`) so the animation frame callbacks of the same rendering update still run.
- **Text rectangles** are the renderer's fragments with glyph positions of the fonts it has; widths follow its text shaping, so an editor that measures `defaultCharacterWidth` and positions by rectangles agrees with Chrome only as far as the fonts do.
- **Not done in an editing host**: Backspace, Delete and Enter as default actions, paste, drag and drop, and IME composition (the renderer composes in text controls only).
