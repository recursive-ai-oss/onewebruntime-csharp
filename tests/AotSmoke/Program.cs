using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime;

namespace RecursiveAI.OneWebRuntime.AotSmoke;

/// <summary>A platform object with a hand-written binding, standing in for a generated one.</summary>
internal sealed class SmokeNode : PlatformObject
{
    public string Name { get; } = "smoke";
}

/// <summary>
/// Exercises what the engine's first layer does at run time (a realm, a binding group, the wrapper cache, a brand check, the node table
/// and a host seam) so a NativeAOT publish checks those paths for trim and AOT problems and a run proves them.
/// </summary>
internal static class Program
{
    private static int Main()
    {
        var node = new SmokeNode();
        var binding = new InterfaceBinding(typeof(SmokeNode), "SmokeNode", null, Exposure.Window, (realm, parentPrototype) =>
        {
            var js = realm.Js;
            var ctor = js.NewConstructor("SmokeNode", 0, (_, _) => throw new JsException(js.NewError("TypeError", "Illegal constructor")), out var proto, parentPrototype);
            js.DefineAccessor(proto, "name",
                js.NewFunction("get name", 0, (self, _) => JsValue.FromString(realm.Unwrap<SmokeNode>(self, "SmokeNode.Name").Name)),
                setter: null, JsAttributes.Configurable);
            js.DefineData(js.Global, "SmokeNode", JsValue.FromObject(ctor), JsAttributes.Method);
            return proto;
        });
        var group = new BindingGroup("Smoke", [binding], installGlobals: realm =>
        {
            var js = realm.Js;
            js.DefineData(js.Global, "smoke", JsValue.FromObject(js.NewFunction("smoke", 0, (_, _) => realm.Wrap(node))), JsAttributes.Method);
        });

        var registry = new BindingRegistry().Add(group);
        var realms = new RealmHost<object>(new WebHost(), registry);
        var document = new object();
        if (realms.EngineCreated || realms.HasRealm(document))
        {
            Console.Error.WriteLine("a realm exists before script runs");
            return 1;
        }
        var web = realms.GetOrCreate(document);
        string result = web.Js.Engine.ToDisplayString(web.Js.Evaluate("smoke() === smoke() && smoke().name === 'smoke' ? 'ok' : 'wrong'"));
        if (result != "ok")
        {
            Console.Error.WriteLine("script result: " + result);
            return 1;
        }

        var doc = MutableDocument.Parse("<p>x</p>");
        var table = new NodeTable<SmokeNode>(doc);
        var created = doc.CreateElement("span");
        table.Add(created, node);
        if (!table.TryGet(created, out var back) || !ReferenceEquals(back, node))
        {
            Console.Error.WriteLine("node table lost the object");
            return 1;
        }

        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        int ticks = 0;
        clock.Schedule(TimeSpan.FromMilliseconds(1), () => ticks++);
        clock.Advance(TimeSpan.FromMilliseconds(2));
        if (ticks != 1)
        {
            Console.Error.WriteLine("clock did not run the timer");
            return 1;
        }

        if (Css() is { } problem)
        {
            Console.Error.WriteLine("cssom: " + problem);
            return 1;
        }

        if (NetSmoke.Run() is { } netProblem)
        {
            Console.Error.WriteLine("net: " + netProblem);
            return 1;
        }

        string? failure = WebApiSmoke.Run();
        if (failure is not null)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }

        // The HTML behaviour layer: forms, validation, tables, popover invokers and focus on a parsed document.
        var html = new DomHost(MutableDocument.Parse("<form id=f><input id=i name=n required><select name=s><option>a</option><option selected>b</option></select></form><table id=t><tr><td>1</td></tr></table><button id=b popovertarget=p></button><div id=p popover></div>"), new WebHost());
        html.MakeCurrent();
        var page = html.DocumentObject;
        var form = (RecursiveAI.OneWebRuntime.Html.HTMLFormElement)page.GetElementById("f")!;
        var input = (RecursiveAI.OneWebRuntime.Html.HTMLInputElement)page.GetElementById("i")!;
        var tableElement = (RecursiveAI.OneWebRuntime.Html.HTMLTableElement)page.GetElementById("t")!;
        tableElement.InsertRow(-1).InsertCell(-1);
        ((RecursiveAI.OneWebRuntime.Html.HTMLElement)page.GetElementById("b")!).Click_();
        input.Focus_();
        if (form.Length != 2 || form.CheckValidity() || tableElement.Rows.Length != 2 || !ReferenceEquals(page.ActiveElement, input) || ((RecursiveAI.OneWebRuntime.Html.HTMLElement)page.GetElementById("p")!).TogglePopover(default(Union<RecursiveAI.OneWebRuntime.Html.TogglePopoverOptions, bool>?)))
        {
            Console.Error.WriteLine("html behaviour check failed");
            return 1;
        }

        if (HeadlessSmoke.Run() is { } headless)
        {
            Console.Error.WriteLine("headless: " + headless);
            return 1;
        }

        if (WindowSmoke.Run() is { } window)
        {
            Console.Error.WriteLine("window: " + window);
            return 1;
        }

        Console.WriteLine("ok");
        return 0;
    }

    /// <summary>A synchronization context that queues what is posted to it, so the smoke app can run the event loop by hand.</summary>
    private sealed class QueueContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback, object?)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public void Drain()
        {
            while (_queue.TryDequeue(out var item))
            {
                item.Item1(item.Item2);
            }
        }
    }

    /// <summary>Walks the CSS object model: sheets, rules, adopted sheets, computed style, media queries, the CSS namespace and descriptors.</summary>
    private static string? Css()
    {
        var context = new QueueContext();
        var page = new ScriptingContext(new WebHost { SynchronizationContext = context }, new Uri("https://app.test/index.html"),
            MutableDocument.Parse("<!doctype html><html><head><style id=s>p { color: red } @font-face { font-family: F; src: url(a.woff) }</style></head><body><p id=p>x</p></body></html>"));
        var dom = page.Dom!;
        dom.MakeCurrent();
        var document = (Document)dom.Wrap(dom.Document.Root)!;
        var sheet = ((HTMLStyleElement)document.GetElementById("s")!).Sheet!;
        var p = (HTMLElement)document.GetElementById("p")!;
        if (page.WindowObject.GetComputedStyle(p).GetPropertyValue("color") != "rgb(255, 0, 0)")
        {
            return "computed color";
        }

        sheet.InsertRule("p { margin-top: 2px }", 0);
        if (sheet.CssRules.Length != 3 || sheet.CssRules[0]!.CssText != "p { margin-top: 2px; }")
        {
            return "insertRule";
        }

        if (((CSSFontFaceRule)sheet.CssRules[2]!).Style.FontFamily != "F")
        {
            return "descriptors";
        }

        var adopted = new CSSStyleSheet();
        adopted.ReplaceSync("p { padding-top: 5px }");
        document.AdoptedStyleSheets.Add(adopted);
        context.Drain();
        if (page.WindowObject.GetComputedStyle(p).GetPropertyValue("padding-top") != "5px")
        {
            return "adopted sheet";
        }

        p.Style.TrySetPropertyAttribute("backgroundColor", "red");
        if (p.Style.CssText != "background-color: red;")
        {
            return "property attribute";
        }

        if (!CSS.Supports("display", "grid") || CSS.Supports("display", "nonsense-value-here") || CSS.Escape("a b") != "a\\ b")
        {
            return "CSS namespace";
        }

        if (!page.WindowObject.MatchMedia("(min-width: 1px)").Matches)
        {
            return "matchMedia";
        }

        return null;
    }
}
