# RecursiveAI.OneWebRuntime.OneApp

Part of [OneWebRuntime](https://github.com/recursive-ai-oss/onewebruntime-csharp), the web platform for .NET with C# and JavaScript as equals.

The adapter that puts the web platform into [OneApp](https://www.nuget.org/packages/RecursiveAI.OneApp) windows. JavaScript custom elements and npm libraries are used in OneUI markup through generated typed proxies; OneUI components are defined as custom elements for script; the HTML event loop runs on the window's thread and the window draws what script changes. Nothing of the engine loads until a document has script.

```csharp
var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Url = new Uri("https://app.local/"), Resolver = resolver });
using AppHost host = AppHost.Create(new AppOptions(new Shell()) { ElementInterop = web, Setup = web.Setup }).UseWebRuntime(web);
```

See [docs/oneapp.md](https://github.com/recursive-ai-oss/onewebruntime-csharp/blob/main/docs/oneapp.md) for the full guide.

Licensed under either of MIT or Apache-2.0 at your option. Copyright (c) Recursive AI, LLC.
