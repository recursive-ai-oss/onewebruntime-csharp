# Clipboard and drag and drop

The Clipboard API (`navigator.clipboard`, `ClipboardItem`, the `copy`, `cut` and `paste` events), `DataTransfer` and the drag-and-drop processing model are implemented over host seams. Nothing reaches the system clipboard or a file except through them.

## Seams

- **`WebHost.Clipboard`** (`IClipboardHost`, null by default): `ReadAsync` returns the items on the clipboard, each a list of `ClipboardRepresentation(MimeType, Data)`; `WriteAsync` replaces them. `InMemoryClipboard` keeps them in memory (tests, headless hosts; its `Text` property reads and writes the first `text/plain`). With no clipboard every call of `navigator.clipboard` rejects with `NotAllowedError`.
- **`WebHost.Permissions`** (`IPermissionPrompt`): `clipboard-read` and `clipboard-write`. `PermissionStore` is a settable in-memory implementation (`HeadlessPage.PermissionStore`, set by `test_driver.set_permission`).
- **Host input.** A host that feeds input some way other than the renderer calls `ScriptingContext.NotifyUserActivation()` for activation triggering input, `CopySelection(cut)` and `PasteClipboard()` for the clipboard shortcuts, and `DropFiles(x, y, files)` for files dropped from outside (`HostDroppedFile(Name, MimeType, Data, LastModified)`). Pointer and key input that arrives through the renderer needs none of these.

## Rules

- `readText()`/`read()`: `clipboard-read` must be granted (a prompt answer is asked through the seam). `read()` of an unsanitized format other than `text/html` is `NotAllowedError`.
- `writeText()`/`write()`: `clipboard-write` granted, or `prompt` with transient activation (HTML §6.4.3: a mouse button press or a key other than Escape, for five seconds); `denied` always rejects. `write()` takes one item, types that are `text/plain`, `text/html`, `image/png`, `image/svg+xml` or `web <type>`; a blob of another type, a string for an image, malformed PNG data (`DataError`), more than 100 custom formats are `NotAllowedError`. `new ClipboardItem({})` and a type that is not a MIME type are `TypeError`.
- `copy`/`cut`: fired at the focused element (else the body) with a read/write `clipboardData`; not canceled, the selection (a text control's, else the document's) is written; canceled, what the page put in `clipboardData` is. `cut` also removes a text control's selection (`input` event with `inputType` `deleteByCut`). `paste` carries the clipboard's text read-only; not canceled, the text goes into a focused text control (`insertFromPaste`). `execCommand("copy"|"cut")` works with transient activation, `paste` is refused.
- `DataTransfer`: stores by type (`text` and `url` are the legacy names), `types` with `Files` last, `items`, `files`, `effectAllowed` (read/write mode only), `dropEffect`; modes are read/write (`dragstart`, `copy`, `cut`), read-only (`drop`, `paste`), protected (the other drag events) and disabled after the event.
- Drag and drop starts when the primary button is pressed on a `draggable` element (images and links by default) and moves 4 CSS pixels; text controls, selects and editable content take the press themselves. Events: `dragstart` (cancel to stop), then at each move `drag` at the source, `dragenter` and `dragleave` as the element under the pointer changes, `dragover`; at release `drop` when the last `dragover` was canceled and the target's `dropEffect` is allowed by the source's `effectAllowed`, else `dragleave`; `dragend` with the effect done. Escape ends it. Files from the host: `dragenter`, `dragover`, then `drop` or `dragleave`.

Not done: periodic `drag`/`dragover` while the pointer is still, `pointercancel` at the start of a drag, suppressing the `click` after a drag, the drag image, `dropzone`, `clipboardchange`, `getType()` on a stale item, text and image drags (selections, canvas), drags between documents (iframes), `webkitGetAsEntry`.

## Conformance

`clipboard-apis` and `html/editing/dnd` on web-platform-tests `ffc4686d` (floors in `tests/wpt/floors.json`; before this work every member threw not-implemented): `clipboard-apis` 24 of 33 files fully passing, 101 of 160 subtests; `html/editing/dnd` 135 of 195 files, 268 of 322 subtests. The failures that remain: tests that use iframes or `window.open` (website tier), `clipboardchange`, `clipboard-copy-selection-line-break` (selection serialization), stale `ClipboardItem`, text selection and canvas drags, the image drag tests that load images through iframes, and tests that need a drag image or a real dropzone.
