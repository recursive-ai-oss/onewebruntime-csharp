# JavaScript components in a OneApp app

`RecursiveAI.OneWebRuntime.OneApp` puts the web platform into OneApp windows. A OneUI template can use a custom element written in JavaScript (a Lit component, a library from npm) like any other element, with its attributes bound to state, its events handled in C# and `ref` giving a typed C# proxy. A OneUI component can be offered to script as a custom element. Script and C# see the same document, the same objects and the same event loop.

Nothing of the web platform loads until a window needs it: an app that references the package but whose templates use no custom element and that runs no script creates no script environment (`OneAppWebRuntime.HasScript` stays false).

## What a published app carries

NativeAOT and the trimmer keep whatever the app's code can reach, whether or not it runs. The adapter's window hooks reach the script environment (document, engine, realm, the bindings of every spec group), so an app that wires the adapter carries them even if no script ever runs; making construction lazy does not change that. Two build properties let an app say what it does not use:

```xml
<PropertyGroup>
  <OneWebRuntimeScript>false</OneWebRuntimeScript>   <!-- wired but never runs script: the script environment is removed; a window that tries to use script throws NotSupportedException -->
  <OneWebRuntimeExcludeGroups>Svg;IndexedDb;Crypto;Animations;Clipboard</OneWebRuntimeExcludeGroups>   <!-- script on, these groups' bindings removed -->
</PropertyGroup>
```

Both become feature switches (`RuntimeHostConfigurationOption`, `Trim="true"`), so a build that does not set them has everything on. An excluded group's globals are undefined in script. The C# types of an excluded group stay while `Window` and `Document` members name them (`window.Crypto`, `window.IndexedDB`), so the saving is the script bindings and what only they reach. `tools/size-check.sh` publishes the four shapes (no adapter, wired, wired with script off, script on with groups left out) and prints the sizes.

## Set up

One runtime serves one window. Wire it into the window's options and create the host:

```csharp
var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions
{
    Url = new Uri("https://app.local/"),      // the document's address and origin
    Assets = typeof(OwrCards.OwrCounterCard).Assembly,   // files and npm packages built into this assembly
});

using AppHost host = new AppOptions(new Shell()) { Title = "My app" }.CreateHost(web);
```

`CreateHost` is `AppHost.Create(options.UseWebRuntime(web)).UseWebRuntime(web)`. `options.UseWebRuntime(web)` returns a copy of the options with the runtime as the window's `ElementInterop` (OneUI templates may use custom elements and typed proxies) and as its `Setup` (a `Setup` the options had still runs first). `host.UseWebRuntime(web)` joins the runtime to the main window so the rendering steps run before each frame and what script changed is drawn; it is a separate call because the window does not exist until the host does.

For a second window use `host.OpenWindow(windowOptions.UseWebRuntime(runtime)).UseWebRuntime(runtime)` with its own `OneAppWebRuntime`: each window has its own realm, its own `document` and its own global object, and nothing crosses between them.

`OneAppWebRuntimeOptions`:

| Option | Meaning |
|---|---|
| `Url` | Address and origin of the document. Default `https://app.local/`. |
| `Assets` | An assembly built with `<JsPackage>` items and embedded files. Its files under `app/` and its npm packages are served from it, and the import map the build wrote is registered. |
| `Resolver` | Serves everything the assembly does not (the network, files the host allows). Default: denies every request. Every request, script load and `fetch` goes through it. |
| `Console`, `Clock`, `Scheduler` | Host seams for `console` output, time and timers. |
| `Components` | The OneUI `ComponentRegistry` offered to script. Default `ComponentRegistry.Default`. |

The runtime runs the HTML event loop on the window's `SynchronizationContext`, so C# continuations, promise jobs and timers interleave in the spec's order on the UI thread. The members of `runtime.Web` (a `WebPage`) are for that thread.

## A window made from HTML

`new AppOptions(html).CreateHost(web)` runs the scripts of the html. The window's document is parsed before script exists, so they are prepared as parser-inserted scripts in tree order, from a task on the window's thread: classic scripts in order (a fetched one without `async` or `defer` holds back what follows), then `defer` and module scripts, then `DOMContentLoaded` and `load`, and `async` scripts when they arrive (HTML "prepare the script element" and "the end"). Step or run the host for them to run. A window without a `script` element creates no script environment until `web.Web` is used.

Two things differ from a page parsed while it loads: a script sees the elements after it too, and `document.write` from these scripts is ignored (with a console warning).

`CreateHost` (and `host.UseWebRuntime`) steps the host once for such a window, so `web.Web` works as soon as it returns, and what the app runs there runs before the page's own scripts. A second window opened with `host.OpenWindow` has its document after the next `host.Step`.

## Use JavaScript elements in markup

Add the npm packages to a library project (the project that holds the elements, see below):

```xml
<ItemGroup>
  <JsPackage Include="lit" Version="3.3.3" ProxyGenerate="false" />
  <JsPackage Include="@github/tab-container-element" Version="4.9.0" ProxyNamespace="MyApp.TabContainer" />
</ItemGroup>
```

The build resolves them from the npm registry (no Node), writes the import map, embeds the files and generates C# proxies from the packages' `.d.ts` and `custom-elements.json` (see [js-packages.md](js-packages.md) and [proxies.md](proxies.md)). A OneUI template then uses the tag:

```html
<tab-container ref="{Tabs}" on:tab-container-changed="OnTabChanged">
  <button type="button" role="tab" aria-selected="true">Overview</button>
  <div role="tabpanel">First panel</div>
</tab-container>
<owr-counter-card ref="{Card}" heading="{Heading}" theme="{Theme}" step="2" on:count-change="OnCountChange"></owr-counter-card>
```

```csharp
public ElementRef<TabContainerElement> Tabs { get; } = new();
private void OnTabChanged(TabContainerChangeEvent e) => Status = "tab: " + e.TabIndex;
```

- **Properties.** An attribute that names a proxy property is set as the script property, typed: a string, a boolean, a number or `null` (OneUI's typed `SetProperty`). The runtime sets it on the element's wrapper, so script reads what the template wrote. An enum arrives as its member name and goes through the proxy's text conversion to the script value the declaration maps it to (`Dark` becomes `"dark"`). Properties and attributes are checked at build time against the proxy.
- **Events.** `on:name` on a typed element subscribes to the proxy's C# event, which is a DOM listener on the element: the handler runs in dispatch order with script's listeners, with the same event object script sees (`CustomEvent<T>` with a typed `Detail`).
- **Untyped elements.** A custom element with no proxy still works: its attributes are strings, and `on:ping` handlers get a plain `DomEvent` for an event script dispatches (a `CustomEvent`, whatever its `bubbles`). Standard events (`click`, `input`, `keydown`, ...) are delivered by the window itself, once, whether the user or script made them.
- **`ref`.** `ElementRef<T>.Proxy` is the document's element: the generated class where one is registered for the tag, else the plain `HTMLElement`. It is the same C# object `document.GetElementById` returns and the same wrapper script sees, so `ReferenceEquals` in C# and `===` in script agree. Read it from `OnMounted` or later.
- **Removed elements.** OneApp drops the proxy of an element that leaves the document and disposes it when it is `IDisposable`.
- **Slots.** Children with `slot="title"` fill the element's named slots; `JsSlot` on the proxy lets the compiler warn about names it does not have.

**The proxies live in a library project.** OneUI's markup compiler reads typed elements from referenced assemblies; it does not see classes that another generator writes into the project it is compiling. Put the `<JsPackage>` items, the packages' own scripts and the generator in a class library (the sample's `JsComponents.Elements`) and reference it from the app; point `Assets` at that library's assembly. The compiler writes a state property's type as written in your source, so the file that declares a component with enum state from a proxy needs `using` for the proxies' namespace.

## Offer OneUI components to script

Every component of the runtime's `ComponentRegistry` becomes a custom element of the document (HTML §4.13) when the script environment is created; components defined later come in with `DefineComponents()`. `Define` adds a component to the registry and maps attributes to its parameters:

```csharp
web.Define("owr-greeting", () => new Greeting(), o => o
    .StringParam("name", (c, v) => c.Name = v));
```

```js
const g = document.createElement('owr-greeting');
g.setAttribute('name', 'Ada');
document.body.append(g);
```

- When the element connects, a fresh component is made and mounted into an open shadow root (set `ShadowDom = false` for the light DOM). Its scoped styles go into the shadow root.
- The attribute is read when the element connects and observed afterwards (`Param`, `StringParam`, `BoolParam`, `Int32Param`, `DoubleParam`). A removed attribute passes null (`""`, `false` or `0` for the typed helpers).
- When the element disconnects the component is unmounted at the end of the task, unless the element was moved and is connected again by then: a moved element keeps its component and state.
- Handlers in the component's markup (`on:click`, `bind:value`, ...) work as in a window; the element is an `OneUiElement` with `Component`, `Context` and `Emit(type, detail)` (a bubbling, composed `CustomEvent`).
- Elements from markup in the page upgrade when their tag is defined, as for any custom element.

This is the native backend. The browser backend defines components with `BrowserApp.Define` from OneApp; feeding it from this package is not part of this release.

## Drawing and the frame

`UseWebRuntime` hooks `AppWindow.BeforeFrame`, where the runtime runs the HTML "update the rendering" steps (animation frame callbacks, resize, scroll and intersection observers). When script changes the document outside input handling (a timer, a promise, a module) the event loop's commit tells the window to draw (`AppWindow.Invalidate`). A window nobody invalidates sits idle.

## What to know

- OneApp mounts the window's component while it makes the window, before its page exists, and a template that uses a typed element asks for the proxy right then. The runtime therefore starts on the window's document and gets the page from `Setup`. Layout queries (`getBoundingClientRect` and the like) before the page exists throw `InvalidOperationException`; everything else works from the start.
- Hook members run while OneApp applies a change set: script they trigger must not edit the component tree synchronously through OneApp's own API; script editing the document through the DOM is fine and is drawn in the next frame.
- Canvas scripts run in a window (`OneAppWebRuntimeOptions.Canvas`, an OneImage host by default). `UseWebRuntime` gives the window `OneAppWebRuntime.ImageSource` (the bitmaps of the canvases and the pictures read through the resolver), so the window paints them, and repaints a canvas when script draws into it (`AppWindow.InvalidateImage`). It also gives `BaseUrl` and `StylesheetBytes` (a linked or imported style sheet is read through the resolver, synchronously on the UI thread), unless the options name their own.
- `Resolver` is the only way out: nothing opens a socket or reads a file by itself.
