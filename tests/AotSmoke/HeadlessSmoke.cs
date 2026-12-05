using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Headless;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.AotSmoke;

/// <summary>Loads a page through the headless host, runs it on the manual clock and paints it, so the publish checks that path.</summary>
internal static class HeadlessSmoke
{
    private sealed class Pages : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string html = "<!doctype html><body style='margin:0'><div style='width:50px;height:20px;background:#0a0'></div><script>setTimeout(() => console.log('t'), 40); requestAnimationFrame(() => console.log('raf'));</script>";
            return ValueTask.FromResult(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)))
            {
                Headers = [new KeyValuePair<string, string>("Content-Type", "text/html")],
            });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    public static string? Run()
    {
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://smoke.test/index.html"), new HeadlessOptions { Resolver = new Pages(), Width = 100, Height = 50 });
        RunResult result = page.RunUntilIdle();
        if (result.Reason != StopReason.Idle || page.Console.Count != 2 || page.Console[0].Text != "raf" || page.Console[1].Text != "t")
        {
            return "run: " + result.Reason;
        }
        OneRender.Image.RgbaImage image = page.Capture();
        return image.Width == 100 && image.Height == 50 ? null : "capture size";
    }
}
