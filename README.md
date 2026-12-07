# OneWebRuntime

The web platform for .NET, with C# and JavaScript as equals.

OneWebRuntime implements the web platform APIs (DOM, HTML, events, the event loop, scripts and modules, CSSOM, Fetch, storage, canvas, workers) once, in C#. The public C# API is generated from the specifications' Web IDL, and JavaScript sees the same objects through bindings generated from the same IDL. Third-party JavaScript packages get typed C# proxies generated from their TypeScript declarations and custom elements manifests, and npm packages are resolved at build time, with no Node.js at build or run time.

It depends only on the .NET base class library and Recursive AI libraries, and it is NativeAOT- and trim-compatible.

## Install

```
dotnet add package RecursiveAI.OneWebRuntime
```

## Packages

| Package | What |
|---|---|
| `RecursiveAI.OneWebRuntime` | The engine and the C# web API: DOM, HTML, events, the event loop, scripts and modules, CSSOM, Fetch, storage, canvas and workers. |
| `RecursiveAI.OneWebRuntime.Layout` | Layout for documents on OneRender: geometry queries, scrolling, hit testing and the geometry behind the resize and intersection observers. |
| `RecursiveAI.OneWebRuntime.Headless` | A deterministic headless host: loads a document through a resolver onto a live OneRender page and runs its event loop on a clock the caller drives. |
| `RecursiveAI.OneWebRuntime.OneApp` | Puts the web platform into OneApp windows: JavaScript custom elements and npm packages in OneUI markup through typed proxies. |
| `RecursiveAI.OneWebRuntime.Browser` | The same C# API over the real DOM in `browser-wasm`. |
| `RecursiveAI.OneWebRuntime.Browser.OneApp` | The OneApp integration for the browser backend. |
| `RecursiveAI.OneWebRuntime.Generators` | Typed C# proxies from `.d.ts` and `custom-elements.json`. |
| `RecursiveAI.OneWebRuntime.Build` | npm resolution, CommonJS to ES modules, import maps and asset embedding for MSBuild. |

## JIT setting for apps

A .NET runtime fault in the on-stack-replacement helper ([dotnet/runtime#138846](https://github.com/dotnet/runtime/issues/138846)) can be reached during long, loop-heavy script runs under tiered JIT. An app that references `RecursiveAI.OneWebRuntime` therefore gets `TieredCompilationQuickJitForLoops` set to `false` by default (the package's `buildTransitive` props file), so methods with loops are compiled fully optimized from their first call. NativeAOT apps have no JIT and are unaffected. To opt out, set the property in the project file; a value the project sets is kept:

```xml
<PropertyGroup>
  <TieredCompilationQuickJitForLoops>true</TieredCompilationQuickJitForLoops>
</PropertyGroup>
```

## License

Licensed under either of [MIT](LICENSE-MIT) or [Apache-2.0](LICENSE-APACHE) at your option.

Copyright (c) Recursive AI, LLC.
