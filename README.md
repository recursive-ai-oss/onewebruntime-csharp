# OneWebRuntime

[Website](https://recursiveai.org/onewebruntime/) · [Docs](https://recursiveai.org/onewebruntime/docs/) · [Cookbook](https://recursiveai.org/onewebruntime/cookbook/)

**The web platform for .NET, written in C#: JavaScript libraries from npm run
inside a .NET app with no browser, WebView or Node.js, and C# works on the
same DOM objects through a typed API.** The DOM, events, scripts and modules,
Fetch, storage, canvas and workers are implemented once and shown to both
languages. React, Vue, Svelte, Lit, Shoelace, Chart.js, D3 and CodeMirror run
in [OneApp](https://www.nuget.org/packages/RecursiveAI.OneApp) (a .NET desktop
app framework with an HTML and CSS UI) windows, each checked against Chrome on
the same recorded steps.

[![NuGet](https://img.shields.io/nuget/v/RecursiveAI.OneWebRuntime)](https://www.nuget.org/packages/RecursiveAI.OneWebRuntime)
[![CI](https://github.com/recursive-ai-oss/onewebruntime-csharp/actions/workflows/ci.yml/badge.svg)](https://github.com/recursive-ai-oss/onewebruntime-csharp/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)](#install)
[![License](https://img.shields.io/badge/license-MIT%20OR%20Apache--2.0-blue)](#license)

## Install

```sh
dotnet add package RecursiveAI.OneWebRuntime
```

## Quick start

Script and C# share one document: what JavaScript builds, C# reads and edits,
and an event script raises reaches a C# handler.

```csharp
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

var html = MutableDocument.Parse("<ul id=names></ul><button>Add</button>");
// The page's event loop runs on a synchronization context; a UI app passes its UI thread's.
var page = new ScriptingContext(new WebHost { SynchronizationContext = new ManualSynchronizationContext() },
    new Uri("https://app.local/"), html);

// JavaScript builds the list with the standard DOM API.
page.RunClassicScript("""
    for (const name of ['Ada', 'Grace']) {
      const li = document.createElement('li');
      li.textContent = name;
      document.getElementById('names').append(li);
    }
    """, "names.js");

// C# works on the same objects, through a typed API generated from the same specifications.
var document = page.DocumentObject!;
var names = document.GetElementById("names")!;
document.Click += e =>
{
    var li = document.CreateElement("li");
    li.TextContent = "Katherine";
    names.Append(li);
};

page.RunClassicScript("document.querySelector('button').click();", "click.js");   // script clicks, C# handles it
Console.WriteLine(names.OuterHTML);   // <ul id="names"><li>Ada</li><li>Grace</li><li>Katherine</li></ul>
```

In a OneApp window the same happens on the window's own document: an npm web
component goes into OneUI markup like any element, with its properties,
events and methods typed in C# ([JavaScript components in OneApp](docs/oneapp.md)).

## Why OneWebRuntime

- **A web platform, not just a language.** A JavaScript engine alone (Jint,
  ClearScript) runs the language, but browser libraries need `document`,
  events, `fetch`, timers and custom elements; this provides them, on the
  OneEcma engine.
- **No browser to ship.** WebView2, CefSharp and Electron embed a browser
  engine; this is managed code, rendered by OneRender (also C#), so a
  JavaScript-using app is one .NET process that publishes with NativeAOT.
- **One object model, two languages.** The public C# API and the JavaScript
  bindings are both generated from the specifications' Web IDL over the same
  C# objects, so an element is the same object in both (`===` in script,
  `ReferenceEquals` in C#), and C# continuations, promises and timers run in
  the spec's order on one event loop.
- **npm at build time, typed in C#.** `<JsPackage Include="lit" Version="..." />`
  resolves a package from the npm registry when you build, with no Node.js
  at build or run time; its `.d.ts` and `custom-elements.json` become typed C#
  proxies ([npm packages](docs/js-packages.md), [proxies](docs/proxies.md)).
- **The host decides what leaves the process.** Every request, storage
  location, clock and permission goes through a host seam that denies by
  default. The [headless host](docs/headless.md) runs a page on a virtual
  clock, so tests are deterministic.
- **Pay for what you use.** No script engine starts until a document has
  script, and build switches remove the API groups an app does not use from
  a trimmed or NativeAOT build.

## Packages

Code that only needs a document and script installs the core package. npm
packages add `.Build` and `.Generators` (in the project that holds them), and
a OneApp app adds `.OneApp` ([how the pieces fit](docs/oneapp.md)).

| Package | What |
|---|---|
| `RecursiveAI.OneWebRuntime` | The engine and the C# web API: DOM, HTML, events, the event loop, scripts and modules, CSSOM, Fetch, storage, canvas and workers. |
| `RecursiveAI.OneWebRuntime.OneApp` | JavaScript custom elements and npm packages in OneApp windows, through typed proxies. |
| `RecursiveAI.OneWebRuntime.Build` | npm resolution, CommonJS to ES modules, import maps and asset embedding for MSBuild. |
| `RecursiveAI.OneWebRuntime.Generators` | Typed C# proxies from `.d.ts` and `custom-elements.json`. |
| `RecursiveAI.OneWebRuntime.Layout` | Layout on OneRender: geometry queries, scrolling, hit testing, resize and intersection observers. |
| `RecursiveAI.OneWebRuntime.Headless` | A deterministic headless host: loads a page and runs it on a clock the caller drives. |
| `RecursiveAI.OneWebRuntime.Browser` | The same C# API over the real DOM in `browser-wasm`. |
| `RecursiveAI.OneWebRuntime.Browser.OneApp` | The OneApp integration for the browser backend. |

## Known issue

In versions 1.0.0 and 1.0.1, saved IndexedDB data can be damaged if the process
is killed, or a write fails (on a full disk, for example), while a transaction
of more than about 2 MB is being saved. Version 1.1.0 will fix this.

## Where to go

- **JavaScript in a OneApp app:** [components in OneApp](docs/oneapp.md),
  [npm packages](docs/js-packages.md), [typed proxies](docs/proxies.md).
- **Libraries that run, with their samples and Chrome comparisons:**
  [React](docs/react.md), [Vue](docs/vue.md), [Svelte](docs/svelte.md),
  [Solid](docs/solid.md), [Shoelace](docs/shoelace.md),
  [Material Web](docs/material.md), [Chart.js](docs/chartjs.md),
  [D3](docs/d3.md), [CodeMirror](docs/codemirror.md),
  [a router](docs/router.md), [utilities](docs/utilities.md).
- **The platform:** [architecture](docs/architecture.md),
  [C# names for web APIs](docs/naming.md), [event loop](docs/event-loop.md),
  [scripts and modules](docs/scripts-and-modules.md),
  [networking](docs/networking.md), [storage](docs/storage.md),
  [canvas](docs/canvas.md), [workers](docs/workers.md),
  [embedding in a host](docs/embedding.md),
  [isolated worlds](docs/isolated-worlds.md),
  [script dialogs](docs/dialogs.md),
  [in the browser](docs/browser.md).
- **Testing pages:** [the headless host](docs/headless.md),
  [web-platform-tests status](docs/wpt-status.md).
- **Apps not published with NativeAOT:** [a JIT setting the package applies](docs/jit-setting.md).
- **What changed:** [CHANGELOG.md](CHANGELOG.md).

## License

Licensed under either of [MIT](LICENSE-MIT) or [Apache-2.0](LICENSE-APACHE)
at your option.

Copyright (c) Recursive AI, LLC.
