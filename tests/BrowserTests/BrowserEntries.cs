using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Corpus.Entries;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.BrowserTests;

/// <summary>One corpus entry in the browser: its shared tests and how its app is mounted in a fresh page.</summary>
/// <param name="Key">The name the page's address gives (<c>?sample=react</c>).</param>
/// <param name="Cases">The shared tests, the same objects the native suite runs.</param>
/// <param name="StartAsync">Mounts the sample's component and its modules, as the OneApp window's host does for the native test.</param>
internal sealed record BrowserEntry(string Key, IReadOnlyList<CorpusCase> Cases, Func<Task<IAppDriver>> StartAsync);

/// <summary>
/// The corpus entries run in the browser. Each start mirrors the native host's <c>Start</c> and <c>Mount</c> (the sample's own sources), with the page
/// as the window: the component is defined as a custom element and mounted into the document, the app's own module is named in an import map, its entry
/// module is imported, and the modules the generated proxies reach are imported so their module-level members can be read synchronously.
/// </summary>
internal static class BrowserEntries
{
    public static IReadOnlyList<BrowserEntry> All { get; } =
    [
        new("react", ReactCorpus.Cases, StartReact),
        new("vue", VueCorpus.Cases, StartVue),
        new("svelte", SvelteCorpus.Cases, StartSvelte),
        new("router", RouterCorpus.Cases, StartRouter),
        new("shoelace", ShoelaceCorpus.Cases, StartShoelace),
        new("material", MaterialCorpus.Cases, StartMaterial),
        new("chart", ChartCorpus.Cases, StartChart),
        new("d3", D3Corpus.Cases, StartD3),
        new("utilities", UtilitiesCorpus.Cases, StartUtilities),
        new("editor", EditorCorpus.Cases, StartEditor),
        new("solid", SolidCorpus.Cases, StartSolid),
    ];

    private const string QuietExpression = "window.__idle()";

    private static async Task<IAppDriver> StartReact()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(ReactApp.React.AppModule).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-react-shell", () => new ReactApp.Shell());
        await BrowserAppDriver.ImportAsync("{\"imports\":{\"owr-react-app\":\"/app/components.js\"}}", "/app/main.js", "react", "react-dom", "react-dom/client", "owr-react-app");
        await BrowserAppDriver.LoadFactsAsync();
        await app.SettleAsync();
        await app.PumpAsync(() => app.Document.QuerySelector("#todo-list li.loading") is null);
        await app.SettleAsync();
        return app;
    }

    private static async Task<IAppDriver> StartVue()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(VueApp.Vue.AppModule).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-vue-shell", () => new VueApp.Shell());
        await BrowserAppDriver.ImportAsync("{\"imports\":{\"owr-vue-app\":\"/app/components.js\"}}", "/app/main.js", "vue", "owr-vue-app");
        await BrowserAppDriver.LoadFactsAsync();
        await app.SettleAsync();
        await app.PumpAsync(() => app.Document.QuerySelector("#fetched")?.TextContent?.Contains("one", StringComparison.Ordinal) == true);
        await app.SettleAsync();
        return app;
    }

    private static async Task<IAppDriver> StartSvelte()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(SvelteApp.Svelte.AppModule).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-svelte-shell", () => new SvelteApp.Shell());
        await BrowserAppDriver.ImportAsync("{\"imports\":{\"owr-svelte-app\":\"/app/exports.js\"}}", "/app/main.js", "svelte", "owr-svelte-app");
        await BrowserAppDriver.LoadFactsAsync();
        await app.SettleAsync();
        await app.PumpAsync(() => app.Document.QuerySelector("#todo-list li.loading") is null);
        await app.SettleAsync();
        return app;
    }

    private static async Task<IAppDriver> StartSolid()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(SolidApp.Solid.AppModule).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-solid-shell", () => new SolidApp.Shell());
        await BrowserAppDriver.ImportAsync("{\"imports\":{\"owr-solid-app\":\"/app/components.js\"}}", "/app/main.js", "solid-js", "@solidjs/web", "owr-solid-app");
        await BrowserAppDriver.LoadFactsAsync();
        await app.SettleAsync();
        await app.PumpAsync(() => app.Document.QuerySelector("#remote-list li") is not null);
        await app.SettleAsync();
        return app;
    }

    private static async Task<IAppDriver> StartRouter()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(RouterApp.Router.AppModule).Module.ModuleHandle);
        // The page is served as /index.html?...; the router matches paths from the root, as in the window.
        BrowserWeb.Evaluate("history.replaceState(null, '', '/')");
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-router-shell", () => new RouterApp.Shell());
        await BrowserAppDriver.ImportAsync("{\"imports\":{\"owr-router-app\":\"/app/router.js\"}}", "/app/main.js", "react", "owr-router-app");
        await BrowserAppDriver.LoadFactsAsync();
        await app.SettleAsync();
        await app.WaitIdleAsync("window.__router.state.initialized && window.__router.state.navigation.state === 'idle'");
        return app;
    }

    private static async Task<IAppDriver> StartShoelace()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(ShoelaceApp.Shoelace.SlInput).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-shoelace-shell", () => new ShoelaceApp.Shell(), s => s.Log);
        await BrowserAppDriver.ImportAsync(null, "/app/main.js", "@shoelace-style/shoelace", "@awesome.me/webawesome");
        await BrowserAppDriver.LoadFactsAsync();
        await app.SettleAsync();
        return app;
    }

    private static async Task<IAppDriver> StartMaterial()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(MaterialApp.Material.MdFilledButton).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-material-shell", () => new MaterialApp.Shell());
        await BrowserAppDriver.ImportAsync(null, "/app/main.js");
        await BrowserAppDriver.LoadFactsAsync();
        // `closed` is dispatched by the component itself, so it is not one of the proxy's typed events.
        var shell = (MaterialApp.Shell)app.Shell!;
        shell.Dialog.Proxy!.On("closed", shell.OnDialogClosed);
        await app.SettleAsync();
        return app;
    }

    private static async Task<IAppDriver> StartChart()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(ChartApp.ChartJs.AppModule).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-chart-shell", () => new ChartApp.Shell());
        await BrowserAppDriver.ImportAsync("{\"imports\":{\"owr-chart-app\":\"/app/charts.js\"}}", "/app/main.js", "chart.js", "owr-chart-app");
        await BrowserAppDriver.LoadFactsAsync();
        await app.SettleAsync();
        await app.WaitIdleAsync(QuietExpression);
        return app;
    }

    private static async Task<IAppDriver> StartD3()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(D3App.D3.AppModule).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-d3-shell", () => new D3App.Shell());
        await BrowserAppDriver.ImportAsync("{\"imports\":{\"owr-d3-app\":\"/app/exports.js\"}}", "/app/main.js", "d3", "owr-d3-app");
        await BrowserAppDriver.LoadFactsAsync();
        await app.PumpAsync(() => app.Evaluate("String(window.__d3Ready === true)") == "true");
        await app.SettleAsync();
        await D3App.Tour.SettledAsync(app);
        return app;
    }

    private static async Task<IAppDriver> StartUtilities()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(UtilitiesApp.Js.AppModule).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-utilities-shell", () => new UtilitiesApp.Shell());
        // The page's style sheet is a linked file, as in the window (the component's own CSS does not reach the form the script builds).
        var link = app.Document.CreateElement("link");
        link.SetAttribute("rel", "stylesheet");
        link.SetAttribute("href", "/app/shell.css");
        app.Document.Head!.AppendChild(link);
        await BrowserAppDriver.ImportAsync("{\"imports\":{\"owr-utilities-app\":\"/app/schemas.js\"}}", "/app/main.js", "date-fns", "date-fns/locale", "zod", "owr-utilities-app");
        await BrowserAppDriver.LoadFactsAsync();
        await app.SettleAsync();
        return app;
    }

    private static async Task<IAppDriver> StartEditor()
    {
        // The sample's generated element classes register themselves when their assembly is first used; the component's markup makes those elements at mount.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(EditorApp.CodeMirror.AppModule).Module.ModuleHandle);
        BrowserAppDriver app = await BrowserAppDriver.StartAsync("owr-editor-shell", () => new EditorApp.Shell());
        await BrowserAppDriver.ImportAsync("{\"imports\":{\"owr-editor-app\":\"/app/editor.js\"}}", "/app/main.js", "codemirror", "@codemirror/state", "@codemirror/view", "@codemirror/autocomplete", "owr-editor-app");
        await app.SettleAsync();
        await app.WaitIdleAsync(QuietExpression);
        return app;
    }
}
