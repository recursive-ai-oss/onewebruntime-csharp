using JsComponents;
using OneApp.Browser;
using RecursiveAI.OneWebRuntime.OneApp;

namespace RecursiveAI.OneWebRuntime.BrowserTests;

/// <summary>Defines the OneUI components the tests mount, and keeps the last <see cref="Shell"/> an element made so a test can drive it.</summary>
internal static class ShellHost
{
    public static Shell? Last { get; private set; }

    public static void Define()
    {
        // The web runtime is initialised before the first Define: mounting happens in connectedCallback, during Define, for elements already in the page.
        BrowserApp.Define("owr-shell", _ => Last = new Shell(), o => o.WithWebProxies());
        BrowserApp.Define("owr-greeting", _ => new Greeting(), o => o.StringParam("name", (c, v) => c.Name = v));
    }
}
