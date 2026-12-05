using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

public sealed class EngineAdapterTests
{
    private sealed class Files : IResourceResolver
    {
        private readonly Dictionary<string, string> _files = [];

        public Files Add(string path, string body)
        {
            _files[path] = body;
            return this;
        }

        public ValueTask<ResourceResponse?> ResolveAsync(string pathAndQuery, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_files.TryGetValue(pathAndQuery, out var b)
                ? new ResourceResponse(200, pathAndQuery.EndsWith(".js", System.StringComparison.Ordinal) ? "text/javascript" : "text/html", Encoding.UTF8.GetBytes(b))
                : null);
    }

    private static async Task<IEnginePage> Open(Files files, params string[] init) =>
        await new OwrEngineAdapter().OpenPageAsync(new PageSpec(files, "/page.html", 800, 600, 1, init), CancellationToken.None);

    [Fact]
    public async Task Init_inline_and_external_scripts_run_in_document_order_then_deferred()
    {
        var files = new Files()
            .Add("/page.html", "<!doctype html><html><head><script>log.push('inline1')</script><script src=/a.js></script><script defer src=/d.js></script></head><body><script>log.push('inline2')</script></body></html>")
            .Add("/a.js", "log.push('external')")
            .Add("/d.js", "log.push('deferred')");
        await using var page = await Open(files, "var log = ['init'];");
        var log = await page.EvaluateAsync("log", CancellationToken.None);
        Assert.Equal("[\"init\",\"inline1\",\"external\",\"inline2\",\"deferred\"]", log!.ToJsonString());
    }

    [Fact]
    public async Task Evaluate_awaits_promises_and_timers_and_reports_throws()
    {
        var files = new Files().Add("/page.html", "<!doctype html><body></body>");
        await using var page = await Open(files);
        Assert.Equal(7, (await page.EvaluateAsync("Promise.resolve(3).then(x => x + 4)", CancellationToken.None))!.GetValue<int>());
        Assert.Equal("done", (await page.EvaluateAsync("new Promise(r => setTimeout(() => r('done'), 20))", CancellationToken.None))!.GetValue<string>());
        Assert.Null(await page.EvaluateAsync("undefined", CancellationToken.None));
        Assert.Equal("{\"a\":[1,2]}", (await page.EvaluateAsync("({a: [1, 2]})", CancellationToken.None))!.ToJsonString());
        await Assert.ThrowsAsync<PageScriptException>(() => page.EvaluateAsync("null.x", CancellationToken.None));
        await Assert.ThrowsAsync<PageScriptException>(() => page.EvaluateAsync("Promise.reject(new Error('no'))", CancellationToken.None));
    }

    [Fact]
    public async Task A_missing_page_and_unwired_input_are_reported()
    {
        await Assert.ThrowsAsync<PageScriptException>(() => Open(new Files()));
        await using var page = await Open(new Files().Add("/page.html", "<body></body>"));
        await Assert.ThrowsAsync<System.NotSupportedException>(() => page.CaptureAsync(CancellationToken.None));
    }
}
