using System;
using System.IO;
using System.Reflection;
using RecursiveAI.OneWebRuntime.Assets;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// Runs a real npm package through the build step's output. The assembly <c>tests/NpmSample</c> builds embeds the archive for
/// <c>lit</c> and friends; point <c>OWR_NPM_SAMPLE</c> at its <c>NpmSample.dll</c> to run these (they are skipped otherwise, since
/// building the sample needs the npm registry or a warm cache).
/// </summary>
public sealed class EmbeddedPackageTests
{
    // The minimum a browser gives a module that is only imported: lit reads these at load time and defines classes over them.
    private const string Prelude = """
        for (const n of ["Document", "DocumentFragment", "Text", "Comment", "Event", "EventTarget", "HTMLTemplateElement", "Node"]) globalThis[n] = class {};
        globalThis.NodeFilter = { SHOW_ELEMENT: 1, SHOW_COMMENT: 128, SHOW_TEXT: 4 };
        globalThis.HTMLElement = class HTMLElement { constructor() {} };
        globalThis.Element = class Element {};
        globalThis.ShadowRoot = class ShadowRoot {};
        globalThis.CSSStyleSheet = class CSSStyleSheet { replaceSync() {} };
        globalThis.customElements = { define() {}, get() {} };
        globalThis.document = {
          createComment: () => ({}),
          createTreeWalker: () => ({}),
          createElement: () => ({ content: {} }),
          adoptedStyleSheets: [],
        };
        globalThis.navigator = { userAgent: 'test' };
        globalThis.MutationObserver = class MutationObserver {};
        """;

    private static EmbeddedAssetArchive? Archive()
    {
        string? path = Environment.GetEnvironmentVariable("OWR_NPM_SAMPLE");
        return path is not null && File.Exists(path) ? EmbeddedAssetArchive.FromAssembly(Assembly.LoadFrom(path)) : null;
    }

    [Fact]
    public void Import_lit_through_the_generated_import_map_from_the_embedded_archive()
    {
        EmbeddedAssetArchive? archive = Archive();
        Assert.SkipUnless(archive is not null, "OWR_NPM_SAMPLE does not name a built NpmSample.dll.");
        var origin = new Uri(Env.PageUrl);
        var env = new Env(resolver: new EmbeddedAssetResolver(archive!, origin: origin));
        env.Page.Modules.RegisterImportMap(archive!.ImportMapJson, origin);
        env.Script(Prelude);
        env.Script("""
            import('lit').then(m => {
              const t = m.html`<p>${1}</p>`;
              log(typeof m.html, typeof m.LitElement, typeof m.css, t.strings.join('|'), t.values.length);
            }, e => log('failed', e.message));
            """);
        env.Run();
        Assert.Equal(["function function function <p>|</p> 1"], env.Log);
        // Lit announces its development build with one warning; nothing else may reach the console.
        Assert.DoesNotContain(env.Console.Messages, m => m.Level != ConsoleLevel.Warn);
    }

    [Fact]
    public async System.Threading.Tasks.Task The_resolver_serves_only_get_inside_its_origin_and_answers_404_inside_the_base_path()
    {
        EmbeddedAssetArchive? archive = Archive();
        Assert.SkipUnless(archive is not null, "OWR_NPM_SAMPLE does not name a built NpmSample.dll.");
        var inner = new TestResolver().Add("https://other.test/_npm/x.js", "forwarded");
        var resolver = new EmbeddedAssetResolver(archive!, inner, new Uri("https://app.test/"));
        using ResourceResponse missing = await resolver.FetchAsync(new ResourceRequest(new Uri("https://app.test/_npm/none.js"), ResourceKind.Script), TestContext.Current.CancellationToken);
        Assert.Equal(404, missing.Status);
        using ResourceResponse other = await resolver.FetchAsync(new ResourceRequest(new Uri("https://other.test/_npm/x.js"), ResourceKind.Script), TestContext.Current.CancellationToken);
        Assert.Equal(200, other.Status);
        Assert.Single(inner.Requests);
        Assert.Equal("https://other.test/_npm/x.js", inner.Requests[0]);
    }
}
