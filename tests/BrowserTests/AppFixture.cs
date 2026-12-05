using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.BrowserTests;

/// <summary>
/// Mounts a corpus app's page into the test page: its markup goes into <c>#root</c>, its entry modules are imported through the page's import map,
/// and the page's loop is let run so the app has rendered when the call returns. The app's C# test then reads and drives the page through the typed
/// proxies, as the native test drives the app's window. One fixture serves every corpus entry; an entry brings its markup and module list.
/// </summary>
internal static class AppFixture
{
    /// <summary>Puts <paramref name="markup"/> into the page's root and imports <paramref name="modules"/> in order.</summary>
    /// <param name="document">The page's document.</param>
    /// <param name="markup">The app's stage markup.</param>
    /// <param name="modules">Specifiers or page paths of the entry modules.</param>
    /// <returns>The root element the markup went into.</returns>
    public static async Task<Element> MountAsync(Document document, string markup, params string[] modules)
    {
        Element root = document.GetElementById("root")!;
        foreach (string module in modules)
        {
            await BrowserWeb.ImportModuleAsync(module);
        }
        root.InnerHTML = markup;
        await BrowserWeb.SettleAsync();
        return root;
    }
}
