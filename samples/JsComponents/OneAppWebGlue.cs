using OneRender.Interaction;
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
    /// <param name="page">The window's page; it must have been made over a document the web platform can wrap.</param>
    /// <param name="baseUrl">The origin the page claims.</param>
    /// <param name="resolver">Serves the page's scripts, modules and assets.</param>
    /// <param name="invalidate">Asks the host to present a frame (script changed the document).</param>
    /// <param name="console">Where <c>console</c> output goes.</param>
    public static WebPage Attach(InteractivePage page, Uri baseUrl, IResourceResolver resolver, Action invalidate, IConsoleSink console) =>
        WebPage.Attach(page, new WebPageOptions
        {
            Url = baseUrl,
            Resolver = resolver,
            Changed = invalidate,
            Console = console,
        });
}
