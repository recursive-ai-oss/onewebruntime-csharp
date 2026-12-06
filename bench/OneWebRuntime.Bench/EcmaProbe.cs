using AngleSharp;
using AngleSharp.Dom;
using System;
using System.Diagnostics;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bench;

/// <summary>
/// <c>--ecma</c>: the cost of the script engine's host operations alone, called from C# the way the bindings call them: reading a property of a script
/// object, calling a script function, and calling it with a script-side wrapper. Time and allocation per operation, indicative.
/// </summary>
internal static class EcmaProbe
{
    public static int Run()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var host = new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = new ManualSynchronizationContext() };
        var page = new ScriptingContext(host, new Uri("https://bench.test/"), MutableDocument.Parse("<html><body></body></html>"));
        JsRealm js = page.Realm.Js;
        JsObject obj = page.Engine.Evaluate("globalThis.o = ({bubbles:true, cancelable:false, composed:false}); o").AsObject!;
        JsValue fn = page.Engine.Evaluate("globalThis.f = function(){ return 1; }; f");
        JsValue ctor = page.Engine.Evaluate("globalThis.C = function(){}; C");
        Console.WriteLine("replayable: " + page.Engine.RecordLog.IsReplayable + " " + page.Engine.RecordLog.NotReplayableReason);
        Measure("Get of a data property", 200_000, () => js.Get(obj, "bubbles"));
        Measure("Call of an empty script function", 200_000, () => js.Call(fn, JsValue.Undefined));
        Measure("Construct of an empty script function", 200_000, () => js.Construct(ctor));
        Measure("NewObject", 200_000, () => js.NewObject());
        JsValue evCtor = page.Engine.Evaluate("Event");
        JsValue initObj = page.Engine.Evaluate("({ bubbles: true })");
        JsValue typeName = JsValue.FromString("ping");
        Measure("new Event(type) from C# through the engine", 100_000, () => js.Construct(evCtor, typeName));
        Measure("new Event(type, init) through the engine", 100_000, () => js.Construct(evCtor, typeName, initObj));
        Dom(page);
        OneHtmlAlone();
        InnerHtmlRepro();
        return 0;
    }

    private static void InnerHtmlRepro()
    {
        // The InnerHtml row's work with no script and no bindings, on OneHtml's mutable document and on AngleSharp's DOM, called from C#.
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 500; i++) { sb.Append("<p class=\"r").Append(i % 5).Append("\" data-i=\"").Append(i).Append("\">row <b>").Append(i).Append("</b></p>"); }
        string html = sb.ToString();
        var md = MutableDocument.Parse("<html><body><div id=c></div></body></html>");
        MutableNode div = md.Root.FirstChild.LastChild.FirstChild;
        var ctx = AngleSharp.BrowsingContext.New(AngleSharp.Configuration.Default);
        var ad = ctx.OpenAsync(r => r.Content("<html><body><div id=c></div></body></html>")).GetAwaiter().GetResult();
        var adiv = ad.GetElementById("c")!;
        int len = 0;
        for (int rep = 0; rep < 3; rep++)
        {
            Time("OneHtml  innerHTML set x10 (SetInnerHtml, one Commit)", () => { for (int k = 0; k < 10; k++) { div.SetInnerHtml(html); } md.Commit(); });
            Time("OneHtml  innerHTML get x10 (SerializeChildren)", () => { for (int k = 0; k < 10; k++) { len += md.SerializeChildren(div).Length; } });
            Time("AngleSharp innerHTML set x10", () => { for (int k = 0; k < 10; k++) { adiv.InnerHtml = html; } });
            Time("AngleSharp innerHTML get x10", () => { for (int k = 0; k < 10; k++) { len += adiv.InnerHtml.Length; } });
            Console.WriteLine();
        }

        GC.KeepAlive(len.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void Time(string name, Action op)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        op();
        Console.WriteLine($"{name,-56} {watch.Elapsed.TotalMilliseconds,7:0.0} ms {(GC.GetAllocatedBytesForCurrentThread() - before) / 1024,7} KB");
    }

    private static void OneHtmlAlone()
    {
        // OneHtml's mutable document with no bindings and no script: what the mutation costs by itself.
        for (int rep = 0; rep < 3; rep++)
        {
            var md = MutableDocument.Parse("<html><body></body></html>");
            var root = md.CreateElement("div");
            md.Root.FirstChild.LastChild.AppendChild(root);
            var nodes = new MutableNode[10_000];
            RecursiveAI.OneHtml.Events.DomEvent? ev = null;
            Measure("OneHtml CreateElement(span)", 10_000, i => nodes[i] = md.CreateElement("span"));
            Measure("OneHtml SetTextContent", 10_000, i => nodes[i].SetTextContent("x" + i));
            Measure("OneHtml AppendChild", 10_000, i => root.AppendChild(nodes[i]));
            Measure("OneHtml SetTextContent again (text node replaced)", 10_000, i => nodes[i].SetTextContent("y" + i));
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            var w = Stopwatch.StartNew();
            md.Commit();
            Console.WriteLine($"OneHtml Commit of 10k elements: {w.Elapsed.TotalMilliseconds:0.0} ms, {(GC.GetAllocatedBytesForCurrentThread() - b0) / 10_000} B per element");
            Measure("OneHtml new DomEvent(type)", 10_000, i => ev = new RecursiveAI.OneHtml.Events.DomEvent("p", true, false, false));
            GC.KeepAlive(ev);
            Console.WriteLine();
        }
    }

    private static int Dom(ScriptingContext page)
    {
        var doc = page.DocumentObject!;
        var root = doc.CreateElement("div");
        doc.Body!.AppendChild(root);
        var es = new Dom.Element[10_000];
        var wr = page.Realm;
        var again = new Dom.Element[10_000];
        Measure("C# createElement(span) + commit", 10_000, i => es[i] = doc.CreateElement("span"));
        Measure("Wrap(element) first time (JS wrapper)", 10_000, i => wr.Wrap(es[i]));
        Measure("Wrap(element) again (cache hit)", 10_000, i => wr.Wrap(es[i]));
        _ = again;
        int k = 0;
        Dom.Event? sink = null;
        Measure("C# textContent set", 10_000, i => { es[i].TextContent = "x" + i; });
        Measure("C# appendChild", 10_000, i => root.AppendChild(es[i]));
        Measure("C# new Event(type)", 10_000, i => sink = new Dom.Event("p"));
        Measure("C# new Event(type, init)", 10_000, i => sink = new Dom.Event("p", new Dom.EventInit { Bubbles = true }));
        _ = k; GC.KeepAlive(sink);
        return 0;
    }

    private static void Measure(string name, int n, Action<int> op)
    {
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < n; i++) { op(i); }
        double ns = watch.Elapsed.TotalMilliseconds * 1e6 / n;
        Console.WriteLine($"{name,-40} {ns,8:0} ns  {(GC.GetAllocatedBytesForCurrentThread() - before) / (double)n,7:0} B  (cold, single pass)");
    }

    private static void Measure(string name, int n, Func<object> op)
    {
        for (int i = 0; i < 20_000; i++) { op(); }
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < n; i++) { op(); }
        double ns = watch.Elapsed.TotalMilliseconds * 1e6 / n;
        Console.WriteLine($"{name,-40} {ns,8:0} ns  {(GC.GetAllocatedBytesForCurrentThread() - before) / (double)n,7:0} B");
    }
}
