using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

public sealed class HeadlessAdapterTests
{
    private sealed class Files(string html) : IResourceResolver
    {
        public ValueTask<ResourceResponse?> ResolveAsync(string pathAndQuery, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ResourceResponse?>(pathAndQuery == "/page.html" ? new ResourceResponse(200, "text/html", System.Text.Encoding.UTF8.GetBytes(html)) : null);
    }

    private static async Task<IEnginePage> Open(string html) =>
        await new HeadlessEngineAdapter().OpenPageAsync(new PageSpec(new Files(html), "/page.html", 200, 120, 1, []), CancellationToken.None);

    [Fact]
    public async Task A_global_set_by_a_timer_is_waited_for_on_virtual_time()
    {
        await using IEnginePage page = await Open("<script>setTimeout(() => { globalThis.__done = { n: 1 }; }, 9000);</script>");
        var virtualPage = (IVirtualTimePage)page;
        Assert.True(virtualPage.RunUntilGlobal("__done", TimeSpan.FromSeconds(20), out _));
        Assert.Equal(1, (await page.EvaluateAsync("__done.n", CancellationToken.None))!.GetValue<int>());
    }

    [Fact]
    public async Task A_global_that_never_comes_ends_on_idle_with_a_reason()
    {
        await using IEnginePage page = await Open("<script>setTimeout(() => {}, 5);</script>");
        Assert.False(((IVirtualTimePage)page).RunUntilGlobal("__done", TimeSpan.FromSeconds(20), out string reason));
        Assert.Contains("idle", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_global_after_the_limit_ends_on_the_limit()
    {
        await using IEnginePage page = await Open("<script>setTimeout(() => { globalThis.__done = 1; }, 30000);</script>");
        Assert.False(((IVirtualTimePage)page).RunUntilGlobal("__done", TimeSpan.FromSeconds(20), out string reason));
        Assert.Contains("limit", reason, StringComparison.Ordinal);
    }
}
