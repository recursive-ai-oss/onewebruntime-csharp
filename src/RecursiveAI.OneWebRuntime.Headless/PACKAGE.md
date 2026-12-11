# RecursiveAI.OneWebRuntime.Headless

Part of [OneWebRuntime](https://github.com/recursive-ai-oss/onewebruntime-csharp), the web platform for .NET written in C#: JavaScript libraries from npm run inside a .NET app with no browser, WebView or Node.js, and C# works on the same objects through a typed API.

A deterministic headless host: `HeadlessPage.Load` reads a document through your resolver, runs its scripts on the HTML event loop and a clock you drive, keeps a live OneRender page beside it, and tells you why `RunUntilIdle` stopped. See the repository's `docs/headless.md`.

Licensed under either of MIT or Apache-2.0 at your option. Copyright (c) Recursive AI, LLC.
