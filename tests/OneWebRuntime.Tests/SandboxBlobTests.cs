using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// The blob: URLs of documents without an origin. The expected values are what Chrome 156 does with the same pages.
public sealed partial class NavigationTests
{
    private static readonly KeyValuePair<string, string> SandboxPolicy = new("Content-Security-Policy", "sandbox allow-scripts");

    private static Rig Sandboxed(string script)
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Page("/secret", "secret", "text/plain").Start();
        r.Resolver.Headers("https://app.test/a.html", SandboxPolicy);
        r.Go("/a.html");
        r.Script(script);
        r.Settle();
        return r;
    }

    [Fact]
    public void A_blob_URL_of_a_page_its_policy_sandboxes_does_not_name_the_sites_origin()
    {
        Rig r = Sandboxed("globalThis.u = URL.createObjectURL(new Blob(['x']))");
        Assert.StartsWith("blob:null/", r.Eval("u"));
    }

    [Fact]
    public void A_worker_from_a_blob_URL_of_a_sandboxed_page_is_not_of_the_sites_origin()
    {
        Rig r = Sandboxed(
            "globalThis.got = ''; new Worker(URL.createObjectURL(new Blob([\"fetch('https://app.test/secret').then(() => postMessage('read'), () => postMessage('refused'))\"], { type: 'text/javascript' })))"
            + ".onmessage = e => got = e.data");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (r.Eval("got").Length == 0 && clock.Elapsed < System.TimeSpan.FromSeconds(10))
        {
            System.Threading.Thread.Sleep(5);
            r.Settle();
        }

        Assert.Equal("refused", r.Eval("got"));
    }

    [Fact]
    public void A_sandboxed_page_still_imports_from_its_own_blob_URLs()
    {
        Rig r = Sandboxed(
            "globalThis.got = []; const u = (t, type) => URL.createObjectURL(new Blob([t], { type }));"
            + "import(u('export default 1', 'text/javascript')).then(() => got.push('import'), () => got.push('no import'));");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (r.Eval("got.length") != "1" && clock.Elapsed < System.TimeSpan.FromSeconds(10))
        {
            System.Threading.Thread.Sleep(5);
            r.Settle();
        }

        Assert.Equal("import", r.Eval("got.join()"));
    }

    [Fact]
    public void A_page_that_is_not_sandboxed_keeps_its_origin_in_blob_URLs_and_their_workers()
    {
        Rig r = new Rig().Page("/a.html", "<p>a</p>").Page("/secret", "secret", "text/plain").Start();
        r.Go("/a.html");
        r.Script(
            "globalThis.got = ''; globalThis.own = ''; globalThis.u = URL.createObjectURL(new Blob([\"fetch('https://app.test/secret').then(r => r.text()).then(t => postMessage(t), () => postMessage('refused'))\"], { type: 'text/javascript' }));"
            + "new Worker(u).onmessage = e => got = e.data;"
            + "fetch(u).then(() => own = 'fetched', () => own = 'refused')");
        r.Settle();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while ((r.Eval("got").Length == 0 || r.Eval("own").Length == 0) && clock.Elapsed < System.TimeSpan.FromSeconds(10))
        {
            System.Threading.Thread.Sleep(5);
            r.Settle();
        }

        Assert.Equal("fetched", r.Eval("own"));
        Assert.StartsWith("blob:https://app.test/", r.Eval("u"));
        Assert.Equal("secret", r.Eval("got"));
    }
}
