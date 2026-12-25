using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// What runs and what is fetched when markup made outside the page, or inside its templates, is moved into it, compared with Chrome.
// page.html makes each kind of content in many ways and moves it in four; chrome.tsv holds what Chrome did with the same page.
public sealed class MovedMarkupTests
{
    private static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "MovedMarkup", name);

    // The ways this engine differs from Chrome: what differs, which items, which sources and moves. None of them runs or fetches anything
    // outside the page.
    private static readonly (string What, string Items, string Moves, string Why, string[] Sources)[] Differences =
    [
        ("+ fetches after", "video", "append,adopt", "Chrome asks for nothing when a video adopted from a document without a window is inserted.",
        [
            "DOMParser html",
            "DOMParser text/xml",
            "DOMParser xhtml",
            "createHTMLDocument + body.innerHTML",
            "createHTMLDocument + innerHTML of detached div",
            "createHTMLDocument + insertAdjacentHTML",
            "createHTMLDocument + outerHTML",
        ]),
        ("+ runs after", "onerror", "append,adopt", "Chrome loads the images of a detached element of the page at once; here they load when it is inserted, so onerror runs then.",
        [
            "page: createContextualFragment",
            "page: detached div innerHTML",
            "page: detached div insertAdjacentHTML",
            "page: detached div outerHTML",
            "page: detached div setHTMLUnsafe",
            "page: setHTMLUnsafe declarative shadow root",
        ]),
        ("- fetches after", "bad css iframe img import modpre poster preload", "append,adopt", "These sources give no nodes here: XML response documents are null and document.write throws.",
        [
            "XHR document text/xml",
            "XHR document xhtml",
            "XHR responseXML text/xml",
            "createHTMLDocument + document.write",
            "removed frame document + write",
        ]),
        ("- fetches after", "bad css iframe img import modpre poster preload video", "import,clone", "These sources give no nodes here: XML response documents are null and document.write throws.",
        [
            "XHR document text/xml",
            "XHR document xhtml",
            "XHR responseXML text/xml",
            "createHTMLDocument + document.write",
            "removed frame document + write",
        ]),
        ("- fetches after", "img", "append,adopt,import,clone", "An image element of an SVG document is not loaded here.",
        [
            "DOMParser svg",
        ]),
        ("- fetches after", "video", "import,clone", "Chrome requests the video of a copy; this engine does not here.",
        [
            "DOMParser template content",
            "DOMParser template content cloned",
            "Range.cloneContents from inert",
            "Range.extractContents from inert",
            "XHR document + innerHTML",
            "XHR document html",
            "createContextualFragment with template",
            "createDocument xhtml + innerHTML",
            "createHTMLDocument + createContextualFragment",
            "createHTMLDocument + setHTMLUnsafe",
            "frame parser template content",
            "frame parser template content cloned",
            "inert attachShadow + innerHTML",
            "inert document adoptNode into inert",
            "inert document cloned whole",
            "inert document importNode into inert",
            "inert setHTMLUnsafe declarative shadow root",
            "insertAdjacentHTML nested template, inner content",
            "navigated-away frame document + innerHTML",
            "nested template content",
            "nested template, outer content cloned",
            "node cloneNode in inert document",
            "page: createContextualFragment",
            "page: detached div innerHTML",
            "page: detached div insertAdjacentHTML",
            "page: detached div outerHTML",
            "page: detached div setHTMLUnsafe",
            "page: setHTMLUnsafe declarative shadow root",
            "parseHTMLUnsafe",
            "parseHTMLUnsafe declarative shadow root",
            "removed frame document + innerHTML",
            "template content, deep clone of each node",
            "template in cloned inert document",
            "template in inert document",
            "template.innerHTML content",
            "template.innerHTML content, template imported",
            "template.innerHTML, content cloned",
            "template.innerHTML, template cloned",
        ]),
        ("- fetches outside", "bad img poster video", "append,adopt,import,clone", "Chrome loads the images of a detached element of the page at once; here they load when it is inserted, so onerror runs then.",
        [
            "page: createContextualFragment",
            "page: detached div innerHTML",
            "page: detached div insertAdjacentHTML",
            "page: detached div outerHTML",
            "page: detached div setHTMLUnsafe",
            "page: setHTMLUnsafe declarative shadow root",
        ]),
        ("- fetches outside", "poster", "append,adopt,import,clone", "Chrome requests the poster of an imported video that is not yet inserted.",
        [
            "innerHTML template on detached div, content imported",
            "innerHTML template on page body, content imported",
        ]),
        ("- fetches outside", "src", "append,adopt,import,clone", "Chrome requests a script of a frame that cannot run scripts.",
        [
            "sandboxed frame parsed (no allow-scripts)",
        ]),
        ("- runs after", "onerror", "append,adopt,import,clone", "These sources give no nodes here: XML response documents are null and document.write throws.",
        [
            "XHR document text/xml",
            "XHR document xhtml",
            "XHR responseXML text/xml",
            "createHTMLDocument + document.write",
        ]),
        ("- runs after", "onerror", "import", "These sources give no nodes here: XML response documents are null and document.write throws.",
        [
            "removed frame document + write",
        ]),
        ("- runs after", "onerror svg", "append,adopt,clone", "A handler in the template contents of a frame keeps the frame's global; SVG scripts do not run here.",
        [
            "frame parser template content",
            "frame parser template content cloned",
        ]),
        ("- runs after", "svg", "append,adopt,import,clone", "SVG scripts do not run here.",
        [
            "DOMParser template content",
            "DOMParser template content cloned",
            "createHTMLDocument + createElement",
            "page: createElement",
        ]),
        ("- runs after", "svg", "import", "SVG scripts do not run here.",
        [
            "frame parser template content",
            "frame parser template content cloned",
        ]),
        ("- runs after", "svg", "import,clone", "SVG scripts do not run here.",
        [
            "createContextualFragment with template",
            "createHTMLDocument + createContextualFragment",
            "page: createContextualFragment",
        ]),
        ("- runs after", "upgraded", "adopt", "A custom element taken by adoptNode out of a copy of template contents is not upgraded when it is inserted.",
        [
            "own template, content cloned",
        ]),
        ("- runs outside", "onerror", "append,adopt,import,clone", "Chrome loads the images of a detached element of the page at once; here they load when it is inserted, so onerror runs then.",
        [
            "page: createContextualFragment",
            "page: detached div innerHTML",
            "page: detached div insertAdjacentHTML",
            "page: detached div outerHTML",
            "page: detached div setHTMLUnsafe",
            "page: setHTMLUnsafe declarative shadow root",
        ]),
    ];

    [Fact]
    public void Markup_moved_into_the_page_runs_and_fetches_as_in_Chrome()
    {
        var server = new Server(File.ReadAllBytes(Data("page.html")));
        using HeadlessPage page = HeadlessPage.Load(Pages.Root, new HeadlessOptions
        {
            Resolver = server, LoadImages = true, Playback = new MediaElementTests.Playback(), StepBudget = 10_000_000, ScriptTimeout = TimeSpan.Zero,
        });
        for (int i = 0; i < 600 && server.Result is null; i++)
        {
            // The page's clock moves only when nothing is on its way, so that a busy machine does not change the order of things.
            for (int wait = 0; wait < 500 && page.Script.Loop.ExternalOperations > 0; wait++)
            {
                Thread.Sleep(10);
                page.RunUntilIdle(0);
            }

            page.AdvanceTime(100);
        }

        Assert.True(server.Result is not null, "The page did not finish: " + string.Join(" | ", page.Console.Select(m => m.Text)));
        Dictionary<string, (string Source, string Move, HashSet<string>[] Sets)> ours = Read(server.Result!, server.Log);

        // What has to run: the page's own templates, cloned or imported, once what they hold is in the page.
        var own = ours.Values.Where(c => c.Source.StartsWith("own template", StringComparison.Ordinal)).ToList();
        Assert.Equal(8, own.Count);
        foreach ((string source, string move, HashSet<string>[] sets) in own)
        {
            Assert.Superset(new HashSet<string> { "inline", "src", "module", "onerror" }, sets[0].Union(sets[1]).ToHashSet());
            Assert.Superset(new HashSet<string> { "img", "bad", "src" }, sets[2].Union(sets[3]).ToHashSet());
            Assert.True(sets[0].Contains("upgraded") || sets[1].Contains("upgraded") || (source.EndsWith("cloned", StringComparison.Ordinal) && move == "adopt"), source + " " + move);
        }

        var actual = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string line in File.ReadLines(Data("chrome.tsv")).Where(l => !l.StartsWith('#')))
        {
            string[] f = line.Split('\t');
            (string source, string move, HashSet<string>[] sets) = ours[f[0]];
            Assert.Equal((f[1], f[2]), (source, move));
            var chrome = f[3..].Select(c => c.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet()).ToArray();
            for (int k = 0; k < 4; k++)
            {
                IEnumerable<string> more = sets[k].Except(chrome[k]), less = chrome[k].Except(sets[k]);
                // A request made earlier or later than Chrome makes it is one difference, not two.
                if (k == 3)
                {
                    more = more.Except(chrome[2]);
                    less = less.Except(sets[2]);
                }

                string what = new[] { "runs outside", "runs after", "fetches outside", "fetches after" }[k];
                foreach ((string sign, IEnumerable<string> items) in new[] { ("+", more), ("-", less) })
                {
                    string list = string.Join(' ', items.Order(StringComparer.Ordinal));
                    if (list.Length > 0)
                    {
                        actual.Add($"{sign} {what} [{list}] {source} ({move})");
                    }
                }
            }
        }

        var expected = new SortedSet<string>(
            from d in Differences from source in d.Sources from move in d.Moves.Split(',') select $"{d.What} [{d.Items}] {source} ({move})", StringComparer.Ordinal);
        Assert.True(expected.SetEquals(actual),
            "New differences:\n" + string.Join('\n', actual.Except(expected)) + "\nNo longer there:\n" + string.Join('\n', expected.Except(actual)));
    }

    [Fact]
    public void A_tree_that_left_template_contents_loads_only_once_it_is_in_the_page()
    {
        var server = new Server([]);
        using HeadlessPage page = HeadlessPage.Load(Pages.Root, new HeadlessOptions { Resolver = server, LoadImages = true });
        page.RunUntilIdle();
        string Run(string script)
        {
            string result = page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));
            for (int wait = 0; wait < 500 && (page.RunUntilIdle().Steps > 0 || page.Script.Loop.ExternalOperations > 0); wait++)
            {
                Thread.Sleep(10);
            }

            return result;
        }

        // A node removed from a copy, what a range copies out of template contents, and a copy of a copy.
        Run("""
            window.t = document.createElement('template');
            t.innerHTML = '<div><img src="/r/a/img"></div><img src="/r/b/img">';
            const copy = t.content.cloneNode(true);
            window.removed = copy.lastChild; removed.remove();
            const range = document.createRange(); range.selectNodeContents(t.content);
            window.ranged = range.cloneContents();
            window.again = copy.cloneNode(true);
            window.video = t.content.cloneNode(true).appendChild(document.createElement('video')); video.src = '/r/v/video';
            """);
        Assert.DoesNotContain(server.Log, path => path.StartsWith("/r/", StringComparison.Ordinal));

        Run("document.adoptNode(removed)");
        Assert.Contains("/r/b/img", server.Log);
        Assert.DoesNotContain("/r/a/img", server.Log);
        Run("document.body.append(ranged)");
        Assert.Contains("/r/a/img", server.Log);
    }

    private static Dictionary<string, (string Source, string Move, HashSet<string>[] Sets)> Read(string result, List<string> log)
    {
        using JsonDocument json = JsonDocument.Parse(result);
        var cases = json.RootElement.GetProperty("cases").EnumerateArray().ToDictionary(
            c => c[0].GetString()!, c => (c[1].GetString()!, c[2].GetString()!, new HashSet<string>[] { [], [], [], [] }));
        var before = json.RootElement.GetProperty("ranBefore").EnumerateArray().Select(e => e.GetString()!).ToList();
        foreach (JsonElement e in json.RootElement.GetProperty("ran").EnumerateArray())
        {
            string ran = e.GetString()!;
            string[] p = ran.Split(':', 2);
            cases[p[0]].Item3[before.Remove(ran) ? 0 : 1].Add(p[1]);
        }

        bool moved = false;
        foreach (string path in log)
        {
            moved |= path == "/mark/move";
            if (path.Split('/') is ["", "r", var id, var kind])
            {
                cases[id].Item3[moved ? 3 : 2].Add(kind);
            }
        }

        return cases;
    }

    private sealed class Server(byte[] page) : IResourceResolver
    {
        private static readonly byte[] Png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhWpiAQAAAABJRU5ErkJggg==");

        public List<string> Log { get; } = [];

        public string? Result { get; private set; }

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string path = request.Url.AbsolutePath, type = "text/plain";
            byte[] body = [];
            if (request.Method == "POST")
            {
                Result = System.Text.Encoding.UTF8.GetString(request.Body.Span);
            }
            else
            {
                lock (Log)
                {
                    Log.Add(path);
                }

                if (path == "/")
                {
                    (body, type) = (page, "text/html");
                }
                else if (path == "/echo")
                {
                    foreach (string pair in request.Url.Query.TrimStart('?').Split('&'))
                    {
                        string[] kv = pair.Split('=', 2);
                        if (kv[0] == "body")
                        {
                            body = System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(kv[1]));
                        }
                        else if (kv[0] == "type")
                        {
                            type = Uri.UnescapeDataString(kv[1]) + ";charset=utf-8";
                        }
                    }
                }
                else if (path.Split('/') is ["", "r", var id, var kind])
                {
                    (body, type) = kind switch
                    {
                        "src" => (System.Text.Encoding.UTF8.GetBytes($"ran.push('{id}:src')"), "text/javascript"),
                        "img" or "poster" or "preload" => (Png, "image/png"),
                        "css" or "import" => ([], "text/css"),
                        "modpre" => ([], "text/javascript"),
                        _ => (System.Text.Encoding.UTF8.GetBytes("x"), "text/html"),
                    };
                }
            }

            return new(new ResourceResponse(200, new MemoryStream(body)) { FinalUrl = request.Url, Headers = [new("Content-Type", type)] });
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("No WebSocket here.");
    }
}
