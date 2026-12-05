using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Html;
using System.Linq;
using System.Runtime.CompilerServices;
using NodeKind = RecursiveAI.OneHtml.NodeKind;
using MutableDocument = RecursiveAI.OneHtml.Mutation.MutableDocument;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;
using static RecursiveAI.OneWebRuntime.Tests.DomFixture;

namespace RecursiveAI.OneWebRuntime.Tests;

internal static class DomFixture
{
    public const string Page = "<!doctype html><html><head><title> A  B </title></head><body><div id=a class='x y'><p id=p1>one</p><p id=p2>two</p></div></body></html>";

    public static (DomHost Host, Document Document, ManualClock Clock, RecordingConsole Console) Make(string html = Page)
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var console = new RecordingConsole();
        var seams = new WebHost { Clock = clock, Scheduler = clock, Console = console };
        var host = new DomHost(MutableDocument.Parse(html), seams);
        // The newest document is the ambient context for static members and constructors such as new AbortController().
        host.MakeCurrent();
        return (host, (Document)host.Wrap(host.Document.Root)!, clock, console);
    }

    public static Union<Node, string> N(Node n) => new(n);

    public static Union<Node, string> N(string t) => new(t);

    public static Element Id(this Document document, string id) => document.GetElementById(id)!;

    private sealed class Listener(Action<Event> handler) : EventListener
    {
        public void HandleEvent(Event e) => handler(e);
    }

    public static EventListener L(Action<Event> handler) => new Listener(handler);

    public static void On(this EventTarget target, string type, Action<Event> handler, AddEventListenerOptions? options = null) =>
        target.AddEventListener(type, L(handler), options is null ? default(Union<AddEventListenerOptions, bool>?) : new Union<AddEventListenerOptions, bool>(options));

    public static EventListener Listen(this EventTarget target, string type, Action<Event> handler)
    {
        var l = L(handler);
        target.AddEventListener(type, l);
        return l;
    }

    public static string Name(this Action a)
    {
        try
        {
            a();
        }
        catch (DomException e)
        {
            return e.Name;
        }
        return "none";
    }
}

public sealed class DomTreeTests
{
    [Fact]
    public void Tree_mutation_reports_every_dom_exception_with_name_and_code()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        var p1 = doc.Id("p1");

        // HierarchyRequestError (3): an ancestor into its descendant; a text node under the document.
        Assert.Equal("HierarchyRequestError", new Action(() => p1.AppendChild(a)).Name());
        Assert.Equal("HierarchyRequestError", new Action(() => doc.AppendChild(doc.CreateTextNode("x"))).Name());
        // NotFoundError (8): a reference child that is not a child.
        Assert.Equal("NotFoundError", new Action(() => a.InsertBefore(doc.CreateElement("i"), doc.Id("p1").FirstChild)).Name());
        Assert.Equal("NotFoundError", new Action(() => a.RemoveChild(doc.CreateElement("i"))).Name());
        // InvalidCharacterError (5)
        Assert.Equal("InvalidCharacterError", new Action(() => doc.CreateElement("a b")).Name());
        Assert.Equal("InvalidCharacterError", new Action(() => a.SetAttribute("a b", "")).Name());
        // IndexSizeError (1)
        var text = (Text)p1.FirstChild!;
        Assert.Equal("IndexSizeError", new Action(() => text.SubstringData(9, 1)).Name());
        Assert.Equal("IndexSizeError", new Action(() => text.SplitText(9)).Name());
        // NotSupportedError (9): a second attachShadow
        a.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        Assert.Equal("NotSupportedError", new Action(() => a.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open })).Name());
        // SyntaxError (12)
        Assert.Equal("SyntaxError", new Action(() => doc.QuerySelector("div[")).Name());
        Assert.Equal("SyntaxError", new Action(() => a.ClassList.Add([""])).Name());
        Assert.Equal("InvalidCharacterError", new Action(() => a.ClassList.Add(["a b"])).Name());

        try
        {
            p1.AppendChild(a);
        }
        catch (DomException e)
        {
            Assert.Equal(3, e.Code);
        }
        Assert.Equal(8, DomException.CodeOf("NotFoundError"));
        Assert.Equal(25, DomException.CodeOf("DataCloneError"));
        Assert.Equal(0, DomException.CodeOf("AbortSomething"));
    }

    [Fact]
    public void Failed_insertions_leave_the_tree_unchanged()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        string before = a.OuterHTML;
        Assert.Throws<DomException>(() => doc.Id("p1").AppendChild(a));
        Assert.Equal(before, a.OuterHTML);
    }

    [Fact]
    public void Node_basics_follow_the_dom()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        Assert.Equal((ushort)1, a.NodeType);
        Assert.Equal("DIV", a.NodeName);
        Assert.Equal((ushort)9, doc.NodeType);
        Assert.Same(a.ChildNodes, a.ChildNodes);
        Assert.Same(a, a.FirstChild!.ParentNode);
        Assert.Same(doc, a.OwnerDocument);
        Assert.Null(doc.OwnerDocument);
        Assert.Equal("onetwo", a.TextContent);
        a.TextContent = "z";
        Assert.Equal(1u, a.ChildNodes.Length);
        Assert.Equal("A B", doc.Title);
        Assert.True(doc.Body!.Contains(a));
        Assert.False(a.Contains(doc.Body));
        Assert.Same(a, a.FirstChild!.ParentElement);
    }

    [Fact]
    public void Parent_and_child_node_mixins_follow_the_viable_sibling_rules()
    {
        var (_, doc, _, _) = DomFixture.Make("<body><div id=d><b id=b></b><i id=i></i><u id=u></u></div>");
        var d = doc.Id("d");
        var b = doc.Id("b");
        var i = doc.Id("i");
        var u = doc.Id("u");
        i.Before(N(i), N("txt"));
        Assert.Equal("<b id=\"b\"></b><i id=\"i\"></i>txt<u id=\"u\"></u>", d.InnerHTML);
        b.After(N(u), N(b));
        Assert.Equal("<u id=\"u\"></u><b id=\"b\"></b><i id=\"i\"></i>txt", d.InnerHTML);
        i.ReplaceWith(N("x"), N("y"));
        Assert.DoesNotContain("<i", d.InnerHTML, StringComparison.Ordinal);
        d.Prepend(N("p"));
        Assert.Equal("p", ((CharacterData)d.FirstChild!).Data);
        d.ReplaceChildren();
        Assert.False(d.HasChildNodes());
        d.Append(N("a"), N(doc.CreateElement("hr")), N("b"));
        Assert.Equal(3u, d.ChildNodes.Length);
        Assert.Equal(1u, d.ChildElementCount);
        Assert.Same(d.LastChild!.PreviousSibling, d.FirstElementChild);
    }

    [Fact]
    public void Attributes_dataset_and_token_lists()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        Assert.Equal("x y", a.ClassName);
        Assert.Same(a.ClassList, a.ClassList);
        a.ClassList.Add(["z", "x"]);
        Assert.Equal("x y z", a.ClassName);
        Assert.False(a.ClassList.Toggle("z"));
        Assert.True(a.ClassList.Toggle("w", true));
        Assert.True(a.ClassList.Replace("w", "y"));
        Assert.Equal("x y", a.ClassName);
        Assert.Equal(2u, a.ClassList.Length);
        var dataset = ((HTMLElement)a).Dataset;
        dataset["fooBar"] = "1";
        Assert.Equal("1", a.GetAttribute("data-foo-bar"));
        Assert.Contains("fooBar", ((DomStringMapImpl)dataset).Names);
        Assert.Equal("SyntaxError", new Action(() => dataset["foo-bar"] = "1").Name());
        dataset.DeleteNamed("fooBar");
        Assert.Null(a.GetAttribute("data-foo-bar"));

        a.SetAttribute("DATA-X", "v");
        Assert.Equal("v", a.GetAttribute("data-x"));
        var attr = a.GetAttributeNode("data-x")!;
        Assert.Same(attr, a.Attributes.GetNamedItem("DATA-X"));
        Assert.Same(a, attr.OwnerElement);
        Assert.Equal("v", attr.Value);
        attr.Value = "w";
        Assert.Equal("w", a.GetAttribute("data-x"));
        a.Attributes.RemoveNamedItem("data-x");
        Assert.Null(attr.OwnerElement);
        Assert.Equal("NotFoundError", new Action(() => a.Attributes.RemoveNamedItem("data-x")).Name());
        Assert.Contains("id", a.GetAttributeNames());

        // A removed attribute's Attr object keeps the value it had.
        a.SetAttribute("data-y", "kept");
        var removed = a.GetAttributeNode("data-y")!;
        a.RemoveAttribute("data-y");
        Assert.Null(removed.OwnerElement);
        Assert.Equal("kept", removed.Value);
    }

    [Fact]
    public void Live_collections_follow_the_tree_and_static_lists_do_not()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        var ps = doc.GetElementsByTagName("P");
        var byClass = doc.GetElementsByClassName("x");
        var kids = a.Children;
        var childNodes = a.ChildNodes;
        var all = doc.QuerySelectorAll("p");
        Assert.Equal(2u, ps.Length);
        Assert.Equal(2u, kids.Length);
        Assert.Equal(1u, byClass.Length);
        Assert.Same(a, byClass.Item(0));
        Assert.Same(doc.Id("p2"), ps.NamedItem("p2"));
        var added = doc.CreateElement("p");
        added.Id = "p3";
        a.AppendChild(added);
        Assert.Equal(3u, ps.Length);
        Assert.Equal(3u, kids.Length);
        Assert.Equal(3u, childNodes.Length);
        Assert.Same(added, ps.NamedItem("p3"));
        Assert.Equal(2u, all.Length);
        a.ClassName = "other";
        Assert.Equal(0u, byClass.Length);
        added.Remove();
        Assert.Equal(2u, ps.Length);
        Assert.Null(ps.Item(5));
    }

    [Fact]
    public void Selectors_run_against_pending_edits()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        var n = doc.CreateElement("section");
        n.SetAttribute("class", "fresh");
        a.AppendChild(n);
        Assert.Same(n, doc.QuerySelector("div > .fresh"));
        Assert.True(n.Matches("section.fresh"));
        Assert.Same(a, n.Closest("div"));
        Assert.Equal(3u, a.QuerySelectorAll("*").Length);
        // A detached tree can be queried: the matcher runs on the mutable tree, not on a snapshot.
        var detached = doc.CreateElement("q");
        detached.InnerHTML = "<b class=x>1</b><i>2</i>";
        Assert.Equal("b", detached.QuerySelector(".x")!.LocalName);
        Assert.Equal(2u, detached.QuerySelectorAll("q > *").Length);
    }

    [Fact]
    public void Parsing_and_serialization_apis()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        a.InnerHTML = "<i>x</i>";
        Assert.Equal("<i>x</i>", a.InnerHTML);
        a.InsertAdjacentHTML("beforeend", "<b>y</b>");
        a.InsertAdjacentHTML("AfterBegin", "<u>z</u>");
        Assert.Equal("<u>z</u><i>x</i><b>y</b>", a.InnerHTML);
        Assert.Equal("SyntaxError", new Action(() => a.InsertAdjacentHTML("middle", "")).Name());
        ((Element)a.FirstChild!).OuterHTML = "<s>q</s><s>r</s>";
        Assert.Equal("<s>q</s><s>r</s><i>x</i><b>y</b>", a.InnerHTML);
        Assert.Equal("NoModificationAllowedError", new Action(() => doc.DocumentElement!.OuterHTML = "<p>").Name());
        var clone = a.CloneNode(true);
        Assert.NotSame(a, clone);
        Assert.True(a.IsEqualNode(clone));
        Assert.False(a.IsSameNode(clone));
        Assert.True((a.CompareDocumentPosition(clone) & Node.DocumentPositionDisconnected) != 0);
        Assert.Equal(Node.DocumentPositionContains | Node.DocumentPositionPreceding, a.CompareDocumentPosition(doc.Body!));
        Assert.Equal(Node.DocumentPositionContainedBy | Node.DocumentPositionFollowing, doc.Body!.CompareDocumentPosition(a));
    }

    [Fact]
    public void Mutation_observer_records_arrive_when_the_host_notifies()
    {
        var (host, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        var batches = new List<IReadOnlyList<MutationRecord>>();
        var observer = new MutationObserver((records, _) => batches.Add(records));
        observer.Observe(a, new MutationObserverInit { ChildList = true, Attributes = true, AttributeOldValue = true, Subtree = true });
        a.SetAttribute("title", "t");
        a.SetAttribute("title", "u");
        var span = doc.CreateElement("span");
        a.AppendChild(span);
        doc.Id("p1").Remove();
        Assert.Empty(batches);
        host.Document.NotifyMutationObservers();
        var records = Assert.Single(batches);
        Assert.Equal(["attributes", "attributes", "childList", "childList"], records.Select(r => r.Type));
        Assert.Equal("t", records[1].OldValue);
        Assert.Same(span, records[2].AddedNodes.Item(0));
        Assert.Equal("P", records[3].RemovedNodes.Item(0)!.NodeName);
        Assert.Same(a, records[2].Target);
        Assert.Throws<ArgumentException>(() => observer.Observe(a, new MutationObserverInit()));
    }
}
