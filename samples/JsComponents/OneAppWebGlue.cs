using OneApp;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;

namespace JsComponents;

/// <summary>
/// The only place the sample joins OneApp to the web platform: given the window's page (from <c>AppOptions.Setup</c>) it attaches one
/// <see cref="WebPage"/> over the page's own document. Kept apart from the rest of the sample on purpose; it is the code an adapter package
/// for OneApp would own.
/// </summary>
internal static class OneAppWebGlue
{
    /// <summary>Attaches the web platform to the host's page; no script environment exists until script is first needed.</summary>
    /// <param name="window">The window; its page is made over a document the web platform wraps.</param>
    /// <param name="baseUrl">The origin the page claims.</param>
    /// <param name="resolver">Serves the page's scripts, modules and assets.</param>
    /// <param name="console">Where <c>console</c> output goes.</param>
    public static WebPage Attach(AppWindow window, Uri baseUrl, IResourceResolver resolver, IConsoleSink console)
    {
        var web = WebPage.Attach(window.Page ?? throw new InvalidOperationException("The window has not made its page yet."), new WebPageOptions
        {
            Url = baseUrl,
            Resolver = resolver,
            // Script changed the document outside input handling: re-sync the page and draw.
            Changed = window.Invalidate,
            Console = console,
        });
        // HTML §8.1.7.3 "update the rendering": once per frame the window draws, before it paints (animation frames, observers, style).
        window.BeforeFrame += () => web.RenderingOpportunity();
        return web;
    }
}
