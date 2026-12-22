# RecursiveAI.OneWebRuntime.Browser

Part of [OneWebRuntime](https://github.com/recursive-ai-oss/onewebruntime-csharp), the web platform for .NET written in C#: JavaScript libraries from npm run inside a .NET app with no browser, WebView or Node.js, and C# works on the same objects through a typed API.

The web API of `RecursiveAI.OneWebRuntime` running in `browser-wasm` over the real DOM of the page: the same C# types and members, implemented as calls into the page. Call `await BrowserWeb.InitializeAsync()` once, then use `BrowserWeb.Document` and `BrowserWeb.Window`. Reference this package instead of `RecursiveAI.OneWebRuntime` in an app that runs in the browser, not both.

See the [repository](https://github.com/recursive-ai-oss/onewebruntime-csharp) for documentation.

Licensed under either of MIT or Apache-2.0 at your option. Copyright (c) Recursive AI, LLC.
