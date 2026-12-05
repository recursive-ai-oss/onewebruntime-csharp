# RecursiveAI.OneWebRuntime.Browser.OneApp

Part of [OneWebRuntime](https://github.com/recursive-ai-oss/onewebruntime-csharp), the web platform for .NET with C# and JavaScript as equals.

The OneWebRuntime web API inside OneApp's browser host: script custom elements from npm used in OneUI markup through typed proxies. Call `await BrowserWeb.InitializeAsync()` before `BrowserApp.Define`, and set `o.WithWebProxies()` on the components that use them.

See the [repository](https://github.com/recursive-ai-oss/onewebruntime-csharp) for documentation.

Licensed under either of MIT or Apache-2.0 at your option. Copyright (c) Recursive AI, LLC.
