using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Dropped nodes give their slots back while the page lives, and nothing that can still be reached is given back.</summary>
public sealed class NodeSweepTests
{
    private static void Collect()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    // A collection, then tasks for the loop to find itself idle after.
    private static void Idle(Env env)
    {
        for (int i = 0; i < 2; i++)
        {
            Collect();
            env.Script("");
        }
    }

    private static Env NewEnv(string html = "<body></body>") => new(MutableDocument.Parse(html));

    [Theory]
    [InlineData("for (let i = 0; i < 500; i++) { const d = document.createElement('div'); d.append(document.createElement('span'), 'text ' + i); document.body.append(d); d.remove(); }")]
    [InlineData("for (let i = 0; i < 500; i++) { const d = document.createElement('div'); d.append(document.createElement('span'), 'text ' + i); }")]
    [InlineData("document.body.innerHTML = '<div class=row><span>text</span></div>'.repeat(500);")]
    [InlineData("document.body.innerHTML = '<div><a href=x>l</a><input value=1><style>.a{}</style><template><p>t</p></template></div>'.repeat(100);")]
    [InlineData("for (let i = 0; i < 20; i++) { const d = new DOMParser().parseFromString('<div><b>x</b></div>'.repeat(20), 'text/html'); d.body.firstChild.remove(); }")]
    public void A_page_that_keeps_dropping_nodes_does_not_grow(string round)
    {
        Env env = NewEnv();
        void Rounds(int count)
        {
            for (int i = 0; i < count; i++)
            {
                env.Script("{" + round + "}");
                Idle(env);
            }
        }

        Rounds(3);
        int slots = env.Document!.SlotCapacity;
        int nodes = env.Document.NodeCount;
        Rounds(10);
        Assert.InRange(env.Document.SlotCapacity, 0, slots + (slots / 4) + 16);
        Assert.InRange(env.Document.NodeCount, 0, nodes + (nodes / 4) + 16);
        Assert.Empty(env.Console.Messages);
    }

    [Fact]
    public void A_laid_out_page_that_keeps_replacing_its_content_does_not_grow()
    {
        var env = new Env(
            MutableDocument.Parse("<body></body>"),
            layout: new OneRenderLayoutFactory { ViewportWidth = 640, Fonts = OneRender.Image.FontProviders.CreateDefault() });
        void Rounds(int count)
        {
            for (int i = 0; i < count; i++)
            {
                env.Script("{document.body.innerHTML = '<div><a href=x>l</a><input value=1><input type=range value=3><select><option>a</option></select></div>'.repeat(30);"
                    + "document.querySelector('input').focus(); document.body.offsetHeight; document.querySelector('input[type=range]').value = 5;"
                    + "document.querySelector('select').selectedIndex = 0; const t = document.createElement('p'); document.body.append(t); t.offsetTop; t.remove();}");
                Idle(env);
            }
        }

        Rounds(3);
        int slots = env.Document!.SlotCapacity;
        Rounds(8);
        env.Script("log(document.body.offsetHeight > 0)");
        Assert.InRange(env.Document.SlotCapacity, 0, slots + (slots / 4) + 16);
        Assert.Equal(["true"], env.Log);
        Assert.Empty(env.Console.Messages);
    }

    private const string Tree =
        "<section id=s class=c data-k=v style=\"color: red\" title=T><p>one<b>two</b></p><input value=7><template><i>tc</i></template>"
        + "<table><tbody><tr><td>c</td></tr></tbody></table><form><input name=q value=fv></form><select><option>o</option></select></section>";

    // What a script can keep of a detached tree, and what it then reads through it.
    [Theory]
    [InlineData("root.querySelector('b')", "h.parentNode.parentNode.parentNode.id + h.textContent")]
    [InlineData("root.querySelector('p').firstChild", "h.data + h.parentNode.parentNode.title")]
    [InlineData("root", "h.querySelector('b').textContent + h.querySelector('template').content.textContent")]
    [InlineData("root.firstChild.getAttributeNode('title')", "h.ownerElement.id + h.value")]
    [InlineData("root.firstChild.attributes", "h.length + h[0].ownerElement.querySelector('b').textContent")]
    [InlineData("(() => { const a = document.createAttribute('z'); a.value = '1'; root.firstChild.setAttributeNode(a); return a })()", "h.ownerElement.id + h.value")]
    [InlineData("root.firstChild.classList", "h.value")]
    [InlineData("root.firstChild.style", "h.color")]
    [InlineData("root.firstChild.dataset", "h.k")]
    [InlineData("root.querySelector('p').childNodes", "h.length + h[0].data + h[1].textContent")]
    [InlineData("root.querySelector('p').children", "h.length + h[0].textContent")]
    [InlineData("root.getElementsByTagName('b')", "h.length + h[0].textContent")]
    [InlineData("root.querySelectorAll('b')", "h[0].parentNode.parentNode.id")]
    [InlineData("root.querySelector('form').elements", "h.length + h.q.value")]
    [InlineData("root.querySelector('select').options", "h.length + h[0].textContent")]
    [InlineData("root.querySelector('table').rows", "h.length + h[0].cells[0].textContent")]
    [InlineData("root.querySelector('input')", "h.value + h.parentNode.id")]
    [InlineData("(() => { const r = new Range(); r.selectNodeContents(root.querySelector('p')); return r })()", "h.toString() + h.startContainer.parentNode.id")]
    [InlineData("new StaticRange({ startContainer: root.querySelector('b'), startOffset: 0, endContainer: root.querySelector('b'), endOffset: 0 })", "h.startContainer.parentNode.parentNode.id")]
    [InlineData("(() => { const i = document.createNodeIterator(root.querySelector('p')); i.nextNode(); i.nextNode(); return i })()", "h.referenceNode.data + h.root.parentNode.id")]
    [InlineData("(() => { const w = document.createTreeWalker(document.body); w.currentNode = root.querySelector('b'); return w })()", "h.currentNode.parentNode.parentNode.id")]
    [InlineData("(() => { const e = new Event('x'); root.querySelector('b').dispatchEvent(e); return e })()", "h.target.parentNode.parentNode.id")]
    [InlineData("(() => { let kept; const b = root.querySelector('b'); const f = e => { kept = e }; root.addEventListener('x', f); b.dispatchEvent(new Event('x', { bubbles: true })); root.removeEventListener('x', f); return kept })()", "h.target.parentNode.parentNode.id")]
    [InlineData("(() => { const e = new MouseEvent('x', { relatedTarget: root.querySelector('b') }); document.body.dispatchEvent(e); return e })()", "h.relatedTarget.parentNode.parentNode.id")]
    [InlineData("(() => { const o = new MutationObserver(() => {}); o.observe(root, { childList: true, subtree: true }); const p = root.querySelector('p'); p.remove(); return o.takeRecords() })()", "h[0].removedNodes[0].textContent + h[0].target.id")]
    [InlineData("root.querySelector('template').content", "h.textContent")]
    [InlineData("root.querySelector('template').content.firstChild", "h.textContent + h.parentNode.childNodes.length")]
    [InlineData("root.querySelector('template')", "h.content.textContent")]
    [InlineData("(() => { const d = document.createElement('div'); root.firstChild.append(d); d.attachShadow({ mode: 'open' }).innerHTML = '<em>sh</em>'; return d.shadowRoot.firstChild })()", "h.textContent + h.getRootNode().host.parentNode.id")]
    [InlineData("(() => { const d = document.createElement('div'); root.firstChild.append(d); d.attachShadow({ mode: 'open' }).innerHTML = '<em>sh</em>'; return d })()", "h.shadowRoot.textContent + h.parentNode.id")]
    [InlineData("new KeyframeEffect(root.firstChild, null, 10)", "h.target.querySelector('b').textContent")]
    [InlineData("(() => { const p = root.querySelector('p'); document.implementation.createHTMLDocument().adoptNode(p); return p })()", "h.textContent + (h.ownerDocument === document)")]
    [InlineData("(() => { const d = document.createElement('template').content.ownerDocument; const s = root.querySelector('section'); d.adoptNode(s); return s.querySelector('b') })()", "h.parentNode.parentNode.id + h.textContent")]
    [InlineData("getComputedStyle(root.firstChild)", "typeof h.color")]
    public void What_a_script_keeps_of_a_dropped_tree_stays_whole(string keep, string read)
    {
        Env env = NewEnv();
        env.Script("window.h = (() => { const root = document.createElement('div'); root.innerHTML = '" + Tree + "'; return " + keep + " })(); window.read = () => String(" + read + "); log(read())");
        Assert.Empty(env.Console.Messages);
        string before = Assert.Single(env.Log);

        Idle(env);
        env.Page.Dom!.Sweep();
        Collect();
        env.Page.Dom.Sweep();
        // Churn over any slot that was wrongly given back.
        env.Script("document.body.innerHTML = '<u>x</u>'.repeat(200); document.body.innerHTML = ''");
        env.Script("log(read())");

        Assert.Empty(env.Console.Messages);
        Assert.Equal([before, before], env.Log);
    }

    // A live list remembers what it found until the tree changes. The count of changes is each document's own, so a node that moves to
    // a document which has had as many must not be answered from what was remembered: those places are given back.
    [Theory]
    [InlineData("childNodes")]
    [InlineData("children")]
    [InlineData("getElementsByTagName('b')")]
    public void A_live_list_of_a_node_that_moved_to_another_document_lists_its_nodes_there(string list)
    {
        Env env = NewEnv();
        env.Script("const parse = () => new DOMParser().parseFromString('', 'text/html');"
            + "for (let i = 0; i < 100; i++) { const a = parse(), b = parse(); for (let j = 0; j < 40; j++) a.body.append(a.createElement('p'));"
            + "const n = a.createElement('div'); n.append(a.createElement('b')); const kept = n." + list + "; kept.length;"
            + "for (let j = 0; j < i; j++) b.body.append(b.createElement('p')); b.adoptNode(n);"
            + "if (kept.item(0).ownerDocument !== b) throw new Error('old ' + i); }");
        Assert.Empty(env.Console.Messages);
    }

    [Fact]
    public void A_signal_that_aborts_after_the_node_went_is_harmless()
    {
        Env env = NewEnv();
        env.Script("window.c = new AbortController(); document.createElement('div').addEventListener('x', () => {}, { signal: c.signal });");
        Idle(env);
        env.Page.Dom!.Sweep();
        env.Script("c.abort(); log('ok')");
        Assert.Empty(env.Console.Messages);
        Assert.Equal(["ok"], env.Log);
    }

    [Fact]
    public void The_nodes_a_host_removes_from_the_document_stay_the_hosts()
    {
        Env env = NewEnv("<body><div id=kept><b>x</b></div></body>");
        MutableNode body = env.Document!.DocumentElement.LastChild;
        MutableNode kept = body.FirstChild;
        env.Page.Loop.QueueTask(RecursiveAI.OneWebRuntime.Hosting.TaskSource.DomManipulation, () => kept.Remove());
        env.Run();
        Idle(env);
        env.Page.Dom!.Sweep();
        Assert.False(kept.IsStale);
        body.AppendChild(kept);
        Assert.Equal("x", kept.TextContent);
    }

    [Theory]
    [InlineData("const i = new Image(); i.onload = i.onerror = () => log('done'); i.src = 'held';")]
    [InlineData("const s = document.createElement('script'); s.onload = () => log('done'); s.src = 'held'; document.head.append(s);")]
    [InlineData("const s = document.createElement('script'); s.type = 'module'; s.onload = () => log('done'); s.src = 'held'; document.head.append(s);")]
    [InlineData("const l = document.createElement('link'); l.rel = 'stylesheet'; l.onload = () => log('done'); l.href = 'held'; document.head.append(l);")]
    [InlineData("const l = document.createElement('link'); l.rel = 'preload'; l.as = 'fetch'; l.onload = () => log('done'); l.href = 'held'; document.head.append(l);")]
    [InlineData("const l = document.createElement('link'); l.rel = 'modulepreload'; l.onload = () => log('done'); l.href = 'held'; document.head.append(l);")]
    public void A_dropped_element_that_is_still_loading_hears_how_it_went(string start)
    {
        var resolver = new TestResolver();
        string url = new Uri(new Uri(Env.PageUrl), "held").AbsoluteUri;
        resolver.Add(url, "", start.Contains("'stylesheet'", StringComparison.Ordinal) ? "text/css" : "text/javascript");
        var gate = resolver.Hold(url);
        var env = new Env(MutableDocument.Parse("<head></head><body></body>"), resolver, images: new NoPictures());
        env.Script("{" + start + "}");
        env.Script("document.head.innerHTML = ''");
        Idle(env);
        env.Page.Dom!.Sweep();
        Assert.Empty(env.Log);
        gate.SetResult();
        env.RunUntil(() => env.Log.Count > 0, 20);
        Assert.Equal(["done"], env.Log);
    }

    private sealed class NoPictures : IImageDecoder
    {
        public bool TryDecode(Uri url, ReadOnlyMemory<byte> bytes, out DecodedImage image)
        {
            image = default;
            return false;
        }
    }

    // ---- random operations against a plain model ----

    private sealed class Model(string name)
    {
        public readonly string Name = name;   // tag, or "#text"
        public string Value = "";             // data, or the id attribute
        public Model? Parent;
        public readonly List<Model> Children = [];
        public Model? Shadow;
        public Model? Host;
        public Model? Content;

        public void Write(StringBuilder into)
        {
            if (Name == "#text")
            {
                into.Append('"').Append(Value).Append('"');
                return;
            }

            into.Append(Name).Append('#').Append(Value).Append('(');
            foreach (Model c in Content?.Children ?? Children)
            {
                c.Write(into);
            }

            into.Append(')');
            if (Shadow is not null)
            {
                into.Append('[');
                Shadow.Write(into);
                into.Append(']');
            }
        }
    }

    private static void Write(Node node, StringBuilder into)
    {
        if (node is Text text)
        {
            into.Append('"').Append(text.Data).Append('"');
            return;
        }

        if (node is Element element)
        {
            into.Append(element.LocalName).Append('#').Append(element.Id);
        }
        else
        {
            into.Append(node is ShadowRoot ? "#shadow#" : "#content#");
        }

        into.Append('(');
        Node from = node is Html.HTMLTemplateElement template ? template.Content : node;
        for (Node? c = from.FirstChild; c is not null; c = c.NextSibling)
        {
            Write(c, into);
        }

        into.Append(')');
        if (node is Element { ShadowRoot: { } shadow })
        {
            into.Append('[');
            Write(shadow, into);
            into.Append(']');
        }
    }

    private sealed class Run(Func<Document> doc, int seed, Func<Document>? frame = null)
    {
        private readonly Random _random = new(seed);
        private readonly List<(Node Node, Model Model)> _held = [];
        private int _ids;

        public int Made => _ids;

        private Document Doc => doc();

        // The body of a frame's document: nodes made in it, and nodes moved between the two documents.
        private readonly Model _frameBody = new("body");

        private (Node Node, Model Model) Body => (Doc.Body!, _body);

        private readonly Model _body = new("body");

        private (Node Node, Model Model) Pick() => _held.Count == 0 || _random.Next(8) == 0
            ? frame is not null && _random.Next(2) == 0 ? (frame().Body!, _frameBody) : Body
            : _held[_random.Next(_held.Count)];

        private static bool CanHaveChildren(Model m) => m.Name != "#text";

        private static (Node, Model) Inside((Node Node, Model Model) p) =>
            p.Model.Content is { } content ? (((Html.HTMLTemplateElement)p.Node).Content, content) : p;

        private static bool Contains(Model ancestor, Model node)
        {
            for (Model? n = node; n is not null; n = n.Parent ?? n.Host)
            {
                if (ReferenceEquals(n, ancestor))
                {
                    return true;
                }
            }

            return false;
        }

        private (Node, Model) Make()
        {
            Document owner = frame is not null && _random.Next(2) == 0 ? frame() : Doc;
            int what = _random.Next(10);
            string id = (++_ids).ToString(CultureInfo.InvariantCulture);
            if (what == 0)
            {
                return (owner.CreateTextNode(id), new Model("#text") { Value = id });
            }

            string tag = what switch { 1 => "template", 2 => "a", 3 => "input", _ => "div" };
            Element element = owner.CreateElement(tag);
            element.Id = id;
            var model = new Model(tag) { Value = id };
            if (tag == "template")
            {
                model.Content = new Model("#content") { Host = model };
            }

            return (element, model);
        }

        private static void Detach(Model m)
        {
            m.Parent?.Children.Remove(m);
            m.Parent = null;
        }

        private static void Append(Model parent, Model child, int at)
        {
            Detach(child);
            parent.Children.Insert(Math.Min(at, parent.Children.Count), child);
            child.Parent = parent;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Step()
        {
            switch (_random.Next(12))
            {
                case 0 or 1:
                    {
                        var (parent, model) = Inside(Pick());
                        var made = Make();
                        if (_random.Next(2) == 0)
                        {
                            _held.Add(made);
                        }

                        if (CanHaveChildren(model) && model.Name != "input" && _random.Next(4) != 0)
                        {
                            parent.AppendChild(made.Item1);
                            Append(model, made.Item2, int.MaxValue);
                        }

                        break;
                    }

                case 2:
                    {
                        // Move a held node under another, before one of its children.
                        var child = Pick();
                        var (parent, model) = Inside(Pick());
                        if (!CanHaveChildren(model) || child.Model.Name is "body" or "#shadow" or "#content" || Contains(child.Model, model))
                        {
                            break;
                        }

                        int at = _random.Next(model.Children.Count + 1);
                        Node? before = at < model.Children.Count ? parent.ChildNodes.Item((uint)at) : null;
                        if (ReferenceEquals(before, child.Node))
                        {
                            break;
                        }

                        parent.InsertBefore(child.Node, before);
                        Detach(child.Model);
                        // Where the tree now has it.
                        int real = 0;
                        for (Node? n = parent.FirstChild; n is not null && !ReferenceEquals(n, child.Node); n = n.NextSibling)
                        {
                            real++;
                        }

                        Append(model, child.Model, real);
                        break;
                    }

                case 3:
                    {
                        var (node, model) = Pick();
                        if (model.Name is not ("body" or "#shadow" or "#content") && model.Parent is not null)
                        {
                            node.ParentNode!.RemoveChild(node);
                            Detach(model);
                        }

                        break;
                    }

                case 4:
                    {
                        var p = Inside(Pick());
                        if (CanHaveChildren(p.Item2) && p.Item2.Name != "input")
                        {
                            string id = (++_ids).ToString(CultureInfo.InvariantCulture);
                            p.Item1.TextContent = id;
                            foreach (Model c in p.Item2.Children)
                            {
                                c.Parent = null;
                            }

                            p.Item2.Children.Clear();
                            Append(p.Item2, new Model("#text") { Value = id }, 0);
                        }

                        break;
                    }

                case 5:
                    {
                        var (node, model) = Pick();
                        if (node is Element element && model.Name == "div" && model.Shadow is null)
                        {
                            ShadowRoot shadow = element.AttachShadow(new RecursiveAI.OneWebRuntime.Dom.ShadowRootInit { Mode = ShadowRootMode.Open });
                            model.Shadow = new Model("#shadow") { Host = model };
                            var made = Make();
                            shadow.AppendChild(made.Item1);
                            Append(model.Shadow, made.Item2, 0);
                            if (_random.Next(2) == 0)
                            {
                                _held.Add(made);
                            }
                        }

                        break;
                    }

                case 6 or 7:
                    {
                        // Take hold of a neighbour of something held.
                        var (node, model) = Inside(Pick());
                        if (model.Children.Count > 0)
                        {
                            int at = _random.Next(model.Children.Count);
                            _held.Add((node.ChildNodes.Item((uint)at)!, model.Children[at]));
                        }
                        else if (model.Parent is { Name: not ("#shadow" or "#content") } parent)
                        {
                            _held.Add((node.ParentNode!, parent));
                        }

                        break;
                    }

                default:
                    if (_held.Count > 0)
                    {
                        _held.RemoveAt(_random.Next(_held.Count));
                    }

                    break;
            }

            while (_held.Count > 40)
            {
                _held.RemoveAt(_random.Next(_held.Count));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Check()
        {
            IEnumerable<(Node, Model)> all = _held.Append(Body);
            if (frame is not null)
            {
                all = all.Append((frame().Body!, _frameBody));
            }

            foreach (var (node, model) in all)
            {
                Node top = node;
                Model expected = model;
                while (expected.Parent is not null)
                {
                    Assert.NotNull(top.ParentNode);
                    top = top.ParentNode!;
                    expected = expected.Parent;
                }

                // The body has the document above it.
                if (!ReferenceEquals(expected, _body) && !ReferenceEquals(expected, _frameBody))
                {
                    Assert.Null(top.ParentNode);
                }

                var want = new StringBuilder();
                var got = new StringBuilder();
                if (expected.Name is "#shadow" or "#content")
                {
                    want.Append(expected.Name).Append('#').Append('(');
                    expected.Children.ForEach(c => c.Write(want));
                    want.Append(')');
                }
                else if (ReferenceEquals(expected, _body) || ReferenceEquals(expected, _frameBody))
                {
                    expected.Value = "";
                    expected.Write(want);
                }
                else
                {
                    expected.Write(want);
                }

                Write(top, got);
                Assert.Equal(want.ToString(), got.ToString());
            }
        }
    }

    [Fact]
    public void Random_making_moving_and_dropping_leaves_every_reachable_tree_as_it_was()
    {
        // NODE_SWEEP_SECONDS runs it longer, on new seeds.
        _ = int.TryParse(Environment.GetEnvironmentVariable("NODE_SWEEP_SECONDS"), out int seconds);
        var clock = Stopwatch.StartNew();
        int seed = 1;
        do
        {
            Env env = NewEnv();
            var run = new Run(() => env.Page.Dom!.DocumentObject, seed);
            for (int round = 0; round < 60; round++)
            {
                env.Page.Loop.QueueTask(RecursiveAI.OneWebRuntime.Hosting.TaskSource.DomManipulation, () =>
                {
                    for (int i = 0; i < 50; i++)
                    {
                        run.Step();
                    }
                });
                env.Run();
                if (round % 5 == 4)
                {
                    Collect();
                    env.Script("");
                    env.Run();
                }

                if (round % 17 == 16)
                {
                    env.Page.Dom!.Sweep();
                }

                run.Check();
                Assert.True(env.Console.Messages.Count == 0, "seed " + seed + ": " + string.Join("; ", env.Console.Messages.Select(m => m.Text)));
            }

            // Far fewer nodes are left than were made: the sweep did release while the run went on.
            Assert.InRange(env.Document!.NodeCount, 1, run.Made * 3 / 4);
            seed++;
        }
        while (clock.Elapsed.TotalSeconds < seconds);

        TestContext.Current.TestOutputHelper?.WriteLine("seeds " + (seed - 1));
    }

    [Fact]
    public void Random_work_over_a_frame_and_a_page_kept_for_going_back_leaves_every_reachable_tree_as_it_was()
    {
        _ = int.TryParse(Environment.GetEnvironmentVariable("NODE_SWEEP_SECONDS"), out int seconds);
        var clock = Stopwatch.StartNew();
        int seed = 1;
        do
        {
            KeptPageRun(seed++);
        }
        while (clock.Elapsed.TotalSeconds < seconds);

        TestContext.Current.TestOutputHelper?.WriteLine("seeds " + (seed - 1));
    }

    private static void KeptPageRun(int seed)
    {
        NavigationTests.Rig rig = new NavigationTests.Rig { KeepsDocuments = true }
            .Page("/a.html", "<!doctype html><body></body>")
            .Page("/f.html", "<!doctype html><body></body>")
            .Page("/b.html", "<p>b</p>").Start();
        rig.Go("/a.html");
        rig.Settle();
        rig.Script("const f = document.createElement('iframe'); f.src = 'f.html'; document.documentElement.append(f);");
        RecursiveAI.OneWebRuntime.Hosting.ScriptingContext page = rig.Active;
        RecursiveAI.OneWebRuntime.Hosting.ScriptingContext frame = rig.Navigable.Children[0].ActiveContext;
        var run = new Run(() => page.Dom!.DocumentObject, seed, () => frame.Dom!.DocumentObject);

        void Task(RecursiveAI.OneWebRuntime.Hosting.ScriptingContext on, Action steps)
        {
            on.Loop.QueueTask(RecursiveAI.OneWebRuntime.Hosting.TaskSource.DomManipulation, steps);
            rig.Settle();
        }

        for (int round = 0; round < 60; round++)
        {
            Task(round % 2 == 0 ? page : frame, () =>
            {
                for (int i = 0; i < 50; i++)
                {
                    run.Step();
                }
            });
            if (round % 5 == 4)
            {
                Collect();
                Task(page, static () => { });
                Task(frame, static () => { });
            }

            if (round % 23 == 22)
            {
                Assert.Equal(RecursiveAI.OneWebRuntime.Navigation.NavigationOutcome.Completed, rig.Go("/b.html").Outcome);
                rig.Settle();
                Collect();
                rig.Script("");
                Assert.Equal(RecursiveAI.OneWebRuntime.Navigation.NavigationOutcome.Completed, rig.Run(rig.Navigable.TraverseAsync(-1)).Outcome);
                rig.Settle();
                Assert.Same(page, rig.Active);
            }

            run.Check();
            Assert.True(rig.Console.Messages.Count == 0, "seed " + seed + ": " + string.Join("; ", rig.Console.Messages.Select(m => m.Text)));
        }

        int left = page.Document!.NodeCount + frame.Document!.NodeCount;
        Assert.InRange(left, 1, run.Made * 3 / 4);
    }
}
