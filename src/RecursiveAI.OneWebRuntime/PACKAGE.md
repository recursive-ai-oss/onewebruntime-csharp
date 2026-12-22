# RecursiveAI.OneWebRuntime

**The web platform for .NET, written in C#: JavaScript libraries from npm run inside a .NET app with no browser, WebView or Node.js, and C# works on the same DOM objects through a typed API.** The DOM, events, scripts and modules, Fetch, storage, canvas and workers are implemented once and shown to both languages. React, Vue, Svelte, Lit, Shoelace, Chart.js, D3 and CodeMirror run in [OneApp](https://www.nuget.org/packages/RecursiveAI.OneApp) (a .NET desktop app framework with an HTML and CSS UI) windows, each checked against Chrome on the same recorded steps.

```sh
dotnet add package RecursiveAI.OneWebRuntime
```

Script and C# share one document: what JavaScript builds, C# reads and edits, and an event script raises reaches a C# handler.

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

The other packages, the guides and the source: <https://github.com/recursive-ai-oss/onewebruntime-csharp>.

Licensed under either of MIT or Apache-2.0 at your option. Copyright (c) Recursive AI, LLC.
