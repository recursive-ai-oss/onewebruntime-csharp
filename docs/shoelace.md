# Shoelace and Web Awesome in a OneApp window

`samples/ShoelaceApp` runs two component libraries from npm, Shoelace 2.20.1 and Web Awesome 3.15.0, in a OneApp window. Their elements are written in OneUI markup (`Shell.html`) through typed proxies generated from each package's `custom-elements.json`, driven with the window's own input, and driven from C# without `JsValue`. It follows the Vue, React and Solid samples (`docs/vue.md`).

## The pieces

- **`samples/ShoelaceApp.Elements`**: a library with two `<JsPackage>` items (proxy namespaces `ShoelaceApp.Shoelace` and `ShoelaceApp.WebAwesome`), `js/app/main.js` (imports the components, sets Shoelace's icon base path) and `js/app/facts.js` (what a user can see of the page, as one object).
- **`samples/ShoelaceApp`**: the window. About fifteen components per library: inputs, select, checkbox, switch, radio group, textarea, range, button, dialog, drawer, dropdown and menu, tab group, tooltip, tree, details, icon, alert (Shoelace) and the form controls, tab group, details and callout (Web Awesome).

## From C#

```csharp
SlInput name = shell.Name.Proxy;
name.Value = "Grace";
bool valid = name.CheckValidity();           // form-associated element, validity through ElementInternals
await shell.Dialog.Proxy.Show();             // completes when the library's animations finish
await shell.Dialog.Proxy.Hide();
shell.Tabs.Proxy.Show("two");
```

## Running it

```
ShoelaceApp --headless --tour [--capture <dir>]   mount, drive the page with the window's input, print the facts after every step
```

`tests/OneWebRuntime.Samples.Tests` runs the tour and the C# test. `testdata/oracle/shoelace` has the Chrome trace of the same steps (`trace.json`, `make-fixture.sh`, `compare-facts.py`, `run.sh`); pixels are compared at the mounted page, the open dialog and the open tooltip.

## Limits of the sample

- A OneApp window paints the document's `<style>` elements and adopted sheets, but it has no way to fetch a `<link rel=stylesheet>` for painting (the window's page is made without a stylesheet resolver). The libraries' themes are plain style sheets, so `main.js` fetches their text through the resolver and puts it in a `<style>`. This is a workaround and goes when OneApp can supply a stylesheet resolver; the CSSOM and `getComputedStyle` already see linked sheets.
- Union-typed attributes (`value` of a select or a radio group) cannot be set from OneUI markup; the sample sets them from C#.
- Web Awesome's default icon library loads from a CDN, so the sample uses no Web Awesome icons.

## What the libraries needed from the platform

Found by running them, each with a test:

- `CloseWatcher` (HTML "Close requests and close watchers"): Shoelace's dialog, drawer and select use it for the Escape key. A watcher joins the one stack of things that answer a close request, with open dialogs and showing popovers, ordered by when each was created or shown; the newest is asked first.
- A running animation asks for the next frame, and the scheduler keeps the timers it starts referenced until they fire, so a host that draws only when something changed still finishes the open and close animations the dialog waits for.

## Accessibility tree with scripts running

`Oracle component-dom --site <site> --captures <captures> --out <dir>` loads each component page that Chrome captured (`ax`, `snapshot` and serialized `dom` per page) in our engine with its scripts running, writes its DOM the way the capture did (shadow roots as declarative templates, adopted sheets as `<style data-adopted>`, form state and `ElementInternals` roles as attributes), and compares that markup with Chrome's token by token. A page whose markup is identical gives a reader of markup the same accessibility tree as the one Chrome reported. The captures written to `--out` are Chrome's with `dom.json.gz` replaced by ours, so a reader that compares a capture's tree with its DOM can run on them.
