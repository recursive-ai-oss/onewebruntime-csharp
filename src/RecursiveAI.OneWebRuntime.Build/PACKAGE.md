# RecursiveAI.OneWebRuntime.Build

Part of [OneWebRuntime](https://github.com/recursive-ai-oss/onewebruntime-csharp), the web platform for .NET written in C#: JavaScript libraries from npm run inside a .NET app with no browser, WebView or Node.js, and C# works on the same objects through a typed API.

MSBuild integration: `<JsPackage Include="lit" Version="3.3.3" />` items are resolved from the npm registry at build time with integrity checks, CommonJS is converted to ES modules, an import map is generated and the files are embedded in the assembly, with no Node.js at build or run time. See [docs/js-packages.md](https://github.com/recursive-ai-oss/onewebruntime-csharp/blob/main/docs/js-packages.md).

See the [repository](https://github.com/recursive-ai-oss/onewebruntime-csharp) for documentation.

Licensed under either of MIT or Apache-2.0 at your option. Copyright (c) Recursive AI, LLC.
