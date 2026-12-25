using System;
using System.IO;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// The entry point of the web platform in the browser: starts the backend over the page the program runs in and reaches its window and
/// document. The same <see cref="Window"/>, <see cref="Document"/> and every other web API type are used as on a native host.
/// </summary>
/// <remarks>
/// Threading: the browser runs managed code and script on one thread. Continuations of <see cref="Task"/>s the page completes run on that thread
/// in the browser's own task order, so C# and script interleave the way they do in the page.
/// </remarks>
public static class BrowserWeb
{
    private static bool s_ready;
    private static Window? s_window;

    /// <summary>
    /// Loads the bridge into the page and registers the web API. Call it once, first, before any other member of the package; calling it again
    /// does nothing. Registers every group. It makes no request and reads nothing from the page beyond what the first <see cref="Window"/> access asks.
    /// </summary>
    /// <returns>A task that completes when the backend is ready.</returns>
    public static Task InitializeAsync() => InitializeAsync(WebGroups.All);

    /// <summary>
    /// Loads the bridge and registers the web API of the given spec groups only. A group left out is not reachable from the program; the trimmer still
    /// keeps what its registration needs, since the groups are chosen at run time.
    /// <see cref="WebGroups.Dom"/>, <see cref="WebGroups.Events"/> and <see cref="WebGroups.Html"/> are what a document needs. A page object of a group that was left out cannot be wrapped and throws <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <param name="groups">The groups to register.</param>
    /// <returns>A task that completes when the backend is ready.</returns>
    public static async Task InitializeAsync(WebGroups groups)
    {
        if (s_ready)
        {
            return;
        }
        string source;
        using (Stream? stream = typeof(BrowserWeb).Assembly.GetManifestResourceStream("RecursiveAI.OneWebRuntime.Browser.owr-bridge.js"))
        {
            if (stream is null)
            {
                throw new InvalidOperationException("The bridge script is missing from the assembly.");
            }
            using var reader = new StreamReader(stream);
            source = await reader.ReadToEndAsync().ConfigureAwait(true);
        }
        // A data: URL keeps the bridge self-contained; the page needs no extra file served beside the program.
        await JSHost.ImportAsync("owr", "data:text/javascript;charset=utf-8," + Uri.EscapeDataString(source)).ConfigureAwait(true);
        Registry.Register(groups);
        Js.AnnounceInterfaces();
        Callbacks.Install();
        // Typed proxies (docs/proxies.md) run over the page through this host; an element whose tag a generated class registered is that class.
        Proxies.JsBridge.Host = Proxies.BrowserProxyHost.Instance;
        Js.ElementFactory = static tag => Proxies.JsElementRegistry.TryCreate(tag, out var element) ? element : null;
        s_ready = true;
    }

    /// <summary>The page's <c>window</c>.</summary>
    /// <exception cref="InvalidOperationException"><see cref="InitializeAsync()"/> has not completed.</exception>
    public static Window Window
    {
        get
        {
            Ensure();
            return s_window ??= Js.ToObjectNotNull<Window>(Interop.Global("window"));
        }
    }

    /// <summary>The page's <c>document</c>.</summary>
    /// <exception cref="InvalidOperationException"><see cref="InitializeAsync()"/> has not completed.</exception>
    public static Document Document => Window.Document;

    /// <summary>The page object a C# object stands for, for code that talks to the page directly through <c>[JSImport]</c>.</summary>
    /// <param name="value">A platform object of this package.</param>
    /// <returns>The page's own object.</returns>
    public static JSObject ToJSObject(PlatformObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        // The handle the package keeps is the bridge's box around the page object; the caller gets the page object itself.
        return Interop.Unbox(value.Handle);
    }

    /// <summary>The C# object for a page object, the same instance every time while it is reachable.</summary>
    /// <param name="value">A page object whose interface this package has.</param>
    /// <returns>The platform object.</returns>
    public static PlatformObject FromJSObject(JSObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Ensure();
        return Js.Wrap(value);
    }

    /// <summary>Adds an import map (HTML §8.1.5.4) to the page. It applies to module scripts that start loading after it, so add it before them.</summary>
    /// <param name="json">The import map's JSON text.</param>
    public static void AddImportMap(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        Ensure();
        Interop.AddImportMap(json);
    }

    /// <summary>Loads a module with <c>import()</c> (HTML §8.1.6) and returns its namespace object.</summary>
    /// <param name="specifier">The module specifier, resolved through the page's import map.</param>
    /// <returns>The module namespace object.</returns>
    public static async Task<JSObject> ImportModuleAsync(string specifier)
    {
        ArgumentNullException.ThrowIfNull(specifier);
        Ensure();
        JSObject module = await Interop.ImportModule(specifier).ConfigureAwait(true);
        // Typed proxies reach a module's exports through the namespace object kept here (their calls are synchronous, an import is not).
        Proxies.BrowserProxyHost.Instance.AddModule(specifier, module);
        return module;
    }

    /// <summary>Adds a <c>script</c> element for a URL to the page and completes when it has run.</summary>
    /// <param name="url">The script's URL.</param>
    /// <param name="isModule">True for <c>type="module"</c>.</param>
    /// <returns>A task that faults when the script fails to load.</returns>
    public static Task LoadScriptAsync(string url, bool isModule = false)
    {
        ArgumentNullException.ThrowIfNull(url);
        Ensure();
        return Interop.AddScript(url, isModule, true);
    }

    /// <summary>Adds an inline <c>script</c> element to the page and completes after it ran.</summary>
    /// <param name="source">The script text.</param>
    /// <param name="isModule">True for <c>type="module"</c>.</param>
    /// <returns>A task that completes after the script's task.</returns>
    public static Task RunScriptAsync(string source, bool isModule = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        Ensure();
        return Interop.AddScript(source, isModule, false);
    }

    /// <summary>Runs a classic script in the page's global scope now (ECMA-262 19.2.1.1 indirect <c>eval</c>), and returns its completion value as text.</summary>
    /// <param name="source">The script text; an expression gives its value, a statement list its last value.</param>
    /// <returns>The completion value converted with <c>String()</c> (<c>undefined</c> for none).</returns>
    /// <exception cref="ArgumentException">The script throws a <c>TypeError</c> (a <c>DOMException</c> is a <see cref="DomException"/>; other errors are <see cref="JSException"/>).</exception>
    public static string Evaluate(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Ensure();
        try
        {
            return Interop.Evaluate(source);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } mapped)
        {
            throw mapped;
        }
    }

    /// <summary>
    /// Completes after the page's microtasks and its next task (HTML §8.1.7 event loop), which is when a framework's scheduled update has
    /// happened. Use it where native code would pump the loop.
    /// </summary>
    /// <returns>A task that completes on the next page task.</returns>
    public static Task SettleAsync()
    {
        Ensure();
        return Interop.WhenSettled();
    }

    private static void Ensure()
    {
        if (!s_ready)
        {
            throw new InvalidOperationException("Call BrowserWeb.InitializeAsync() first.");
        }
    }
}
