using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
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
                ? new ResourceResponse(200, pathAndQuery.EndsWith(".js", System.StringComparison.Ordinal) ? "text/javascript" : "text/html", System.Text.Encoding.UTF8.GetBytes(b))
                : null);
    }

    private static async Task<IEnginePage> Open(Files files, params string[] init) =>
        await new OwrEngineAdapter().OpenPageAsync(new PageSpec(files, "/page.html", 200, 120, 1, init), CancellationToken.None);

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

    private const string Boxes = "<!doctype html><html><head><style>html,body{margin:0}#r{width:100px;height:50px;background:#f00}#g{width:100px;height:50px;background:#0a0}</style></head><body><div id=r></div><div id=g></div></body></html>";

    private static MutableNode ById(OwrEnginePage page, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(page.Context.Document!.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }
            for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }
        return default;
    }

    private static byte[] Px(PixelBuffer b, int x, int y) => b.Rgba[(((y * b.Width) + x) * 4)..(((y * b.Width) + x) * 4 + 4)];

    [Fact]
    public async Task A_capture_shows_the_laid_out_page_at_the_viewport_size()
    {
        await using var page = await Open(new Files().Add("/page.html", Boxes));
        PixelBuffer shot = await page.CaptureAsync(CancellationToken.None);
        Assert.Equal((200, 120), (shot.Width, shot.Height));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Px(shot, 10, 10));
        Assert.Equal(new byte[] { 0, 170, 0, 255 }, Px(shot, 10, 70));
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, Px(shot, 150, 10));
    }

    [Fact]
    public async Task Pointer_input_hits_the_element_under_it_and_reaches_its_listeners_in_ui_events_order()
    {
        await using var raw = await Open(new Files().Add("/page.html", Boxes));
        var page = (OwrEnginePage)raw;
        var log = new List<string>();
        MutableNode red = ById(page, "r");
        MutableNode green = ById(page, "g");
        foreach (string type in new[] { "pointermove", "mousemove", "pointerdown", "mousedown", "pointerup", "mouseup", "click" })
        {
            string t = type;
            red.AddEventListener(t, _ => log.Add("red:" + t));
            green.AddEventListener(t, _ => log.Add("green:" + t));
        }
        await page.DispatchAsync(new MouseInput(MouseKind.Move, 10, 10, 0, 0, 0, Modifiers.None), CancellationToken.None);
        await page.DispatchAsync(new MouseInput(MouseKind.Down, 10, 10, 0, 1, 1, Modifiers.None), CancellationToken.None);
        await page.DispatchAsync(new MouseInput(MouseKind.Up, 10, 10, 0, 0, 1, Modifiers.None), CancellationToken.None);
        await page.DispatchAsync(new MouseInput(MouseKind.Down, 10, 70, 0, 1, 1, Modifiers.None), CancellationToken.None);
        Assert.Equal(["red:pointermove", "red:mousemove", "red:pointerdown", "red:mousedown", "red:pointerup", "red:mouseup", "red:click", "green:pointerdown", "green:mousedown"], log);
    }

    private const string ShadowPage = "<!doctype html><html><head><style>html,body{margin:0}click-counter{display:block}</style></head><body><click-counter id=h><template shadowrootmode=open><style>button{display:block;width:100px;height:40px}</style><button>go</button></template></click-counter></body></html>";

    [Fact]
    public async Task A_click_inside_a_shadow_root_is_retargeted_for_listeners_outside_it()
    {
        await using var raw = await Open(new Files().Add("/page.html", ShadowPage));
        var page = (OwrEnginePage)raw;
        MutableNode host = ById(page, "h");
        MutableNode button = default;
        for (MutableNode c = host.ShadowRoot.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element && c.LocalName == "button")
            {
                button = c;
            }
        }
        var seen = new List<string>();
        host.AddEventListener("click", e => seen.Add("host sees " + (e.Target.Node == host ? "host" : "inner")));
        button.AddEventListener("click", e => seen.Add("button sees " + (e.Target.Node == button ? "button" : "other")));
        await page.DispatchAsync(new MouseInput(MouseKind.Down, 20, 20, 0, 1, 1, Modifiers.None), CancellationToken.None);
        await page.DispatchAsync(new MouseInput(MouseKind.Up, 20, 20, 0, 0, 1, Modifiers.None), CancellationToken.None);
        Assert.Equal(["button sees button", "host sees host"], seen);
    }

    [Fact]
    public async Task A_missing_page_is_reported()
    {
        await Assert.ThrowsAsync<PageScriptException>(() => Open(new Files()));
    }
}
