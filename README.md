# OneWebRuntime

The web platform for .NET, with C# and JavaScript as equals.

OneWebRuntime implements the web platform APIs (DOM, HTML, events, the event loop, scripts and modules, CSSOM, Fetch, storage, canvas, workers) once, in C#. The public C# API is generated from the specifications' Web IDL, and JavaScript sees the same objects through bindings generated from the same IDL. Third-party JavaScript packages get typed C# proxies generated from their TypeScript declarations and custom elements manifests, and npm packages are resolved at build time, with no Node.js at build or run time.

It depends only on the .NET base class library and Recursive AI libraries, and it is NativeAOT- and trim-compatible.

## Packages

| Package | What |
|---|---|
| `RecursiveAI.OneWebRuntime` | The engine and the C# web API. |
| `RecursiveAI.OneWebRuntime.Browser` | The same C# API over the real DOM in `browser-wasm`. |
| `RecursiveAI.OneWebRuntime.Generators` | Typed C# proxies from `.d.ts` and `custom-elements.json`. |
| `RecursiveAI.OneWebRuntime.Build` | npm resolution, CommonJS to ES modules, import maps and asset embedding for MSBuild. |

## License

Licensed under either of [MIT](LICENSE-MIT) or [Apache-2.0](LICENSE-APACHE) at your option.

Copyright (c) Recursive AI, LLC.
