using OneMutationObserverInit = RecursiveAI.OneHtml.Mutation.MutationObserverInit;
using OneShadowRootInit = RecursiveAI.OneHtml.Mutation.ShadowRootInit;
using OneShadowRootMode = RecursiveAI.OneHtml.ShadowRootMode;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

internal static class DomFixture
{
    public const string Page = "<!doctype html><html><head><title> A  B </title></head><body><div id=a class='x y'><p id=p1>one</p><p id=p2>two</p></div></body></html>";

    public static (DomHost Host, NodeObject Document, ManualClock Clock, RecordingConsole Console) Make(string html = Page)
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var console = new RecordingConsole();
        var seams = new WebHost { Clock = clock, Scheduler = clock, Console = console };
        var host = new DomHost(MutableDocument.Parse(html), seams);
        return (host, host.Wrap(host.Document.Root)!, clock, console);
    }

    public static NodeObject Id(this NodeObject document, string id) => document.GetElementById(id)!;

    public static string Name(this Action a)
    {
        try
        {
            a();
        }
        catch (WebDomException e)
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
        var text = (NodeObject)p1.FirstChild!;
        Assert.Equal("IndexSizeError", new Action(() => text.SubstringData(9, 1)).Name());
        Assert.Equal("IndexSizeError", new Action(() => text.SplitText(9)).Name());
        // NotSupportedError (9): a second attachShadow
        a.AttachShadow(new OneShadowRootInit(OneShadowRootMode.Open));
        Assert.Equal("NotSupportedError", new Action(() => a.AttachShadow(new OneShadowRootInit(OneShadowRootMode.Open))).Name());
        // SyntaxError (12)
        Assert.Equal("SyntaxError", new Action(() => doc.QuerySelector("div[")).Name());
        Assert.Equal("SyntaxError", new Action(() => a.ClassList.Add("")).Name());
        Assert.Equal("InvalidCharacterError", new Action(() => a.ClassList.Add("a b")).Name());

        try
        {
            p1.AppendChild(a);
        }
        catch (WebDomException e)
        {
            Assert.Equal(3, e.Code);
        }
        Assert.Equal(8, WebDomException.CodeOf("NotFoundError"));
        Assert.Equal(25, WebDomException.CodeOf("DataCloneError"));
        Assert.Equal(0, WebDomException.CodeOf("AbortSomething"));
    }

    [Fact]
    public void Failed_insertions_leave_the_tree_unchanged()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        string before = a.OuterHtml;
        Assert.Throws<WebDomException>(() => doc.Id("p1").AppendChild(a));
        Assert.Equal(before, a.OuterHtml);
    }

    [Fact]
    public void Node_basics_follow_the_dom()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        Assert.Equal(1, a.NodeType);
        Assert.Equal("DIV", a.NodeName);
        Assert.Equal(9, doc.NodeType);
        Assert.Same(a.ChildNodes, a.ChildNodes);
        Assert.Same(a, a.FirstChild!.ParentNode);
        Assert.Same(doc, a.OwnerDocument);
        Assert.Null(doc.OwnerDocument);
        Assert.Equal("onetwo", a.TextContent);
        a.TextContent = "z";
        Assert.Single(a.ChildNodes);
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
        i.Before(i, "txt");
        Assert.Equal("<b id=\"b\"></b><i id=\"i\"></i>txt<u id=\"u\"></u>", d.InnerHtml);
        b.After(u, b);
        Assert.Equal("<u id=\"u\"></u><b id=\"b\"></b><i id=\"i\"></i>txt", d.InnerHtml);
        i.ReplaceWith("x", "y");
        Assert.DoesNotContain("<i", d.InnerHtml, StringComparison.Ordinal);
        d.Prepend("p");
        Assert.Equal("p", d.FirstChild!.Data);
        d.ReplaceChildren();
        Assert.False(d.HasChildNodes());
        d.Append("a", doc.CreateElement("hr"), "b");
        Assert.Equal(3, d.ChildNodes.Count);
        Assert.Equal(1, d.ChildElementCount);
        Assert.Same(d.LastChild!.PreviousSibling, d.FirstElementChild);
    }

    [Fact]
    public void Attributes_dataset_and_token_lists()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        Assert.Equal("x y", a.ClassName);
        Assert.Same(a.ClassList, a.ClassList);
        a.ClassList.Add("z", "x");
        Assert.Equal("x y z", a.ClassName);
        Assert.False(a.ClassList.Toggle("z"));
        Assert.True(a.ClassList.Toggle("w", true));
        Assert.True(a.ClassList.Replace("w", "y"));
        Assert.Equal("x y", a.ClassName);
        Assert.Equal(2, a.ClassList.Length);
        a.Dataset.Set("fooBar", "1");
        Assert.Equal("1", a.GetAttribute("data-foo-bar"));
        Assert.Contains("fooBar", a.Dataset.Names);
        Assert.Equal("SyntaxError", new Action(() => a.Dataset.Set("foo-bar", "1")).Name());
        Assert.True(a.Dataset.Delete("fooBar"));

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
        Assert.Equal(2, ps.Count);
        Assert.Equal(2, kids.Count);
        Assert.Single(byClass);
        Assert.Same(a, byClass.Item(0));
        Assert.Same(doc.Id("p2"), ps.NamedItem("p2"));
        var added = doc.CreateElement("p");
        added.Id = "p3";
        a.AppendChild(added);
        Assert.Equal(3, ps.Count);
        Assert.Equal(3, kids.Count);
        Assert.Equal(3, childNodes.Count);
        Assert.Same(added, ps.NamedItem("p3"));
        Assert.Equal(2, all.Count);
        a.ClassName = "other";
        Assert.Empty(byClass);
        added.Remove();
        Assert.Equal(2, ps.Count);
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
        Assert.Equal(3, a.QuerySelectorAll("*").Count);
        Assert.Equal("NotSupportedError", new Action(() => doc.CreateElement("q").QuerySelector("b")).Name());
    }

    [Fact]
    public void Parsing_and_serialization_apis()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        a.InnerHtml = "<i>x</i>";
        Assert.Equal("<i>x</i>", a.InnerHtml);
        a.InsertAdjacentHtml("beforeend", "<b>y</b>");
        a.InsertAdjacentHtml("AfterBegin", "<u>z</u>");
        Assert.Equal("<u>z</u><i>x</i><b>y</b>", a.InnerHtml);
        Assert.Equal("SyntaxError", new Action(() => a.InsertAdjacentHtml("middle", "")).Name());
        ((NodeObject)a.FirstChild!).OuterHtml = "<s>q</s><s>r</s>";
        Assert.Equal("<s>q</s><s>r</s><i>x</i><b>y</b>", a.InnerHtml);
        Assert.Equal("NoModificationAllowedError", new Action(() => doc.DocumentElement!.OuterHtml = "<p>").Name());
        var clone = a.CloneNode(true);
        Assert.NotSame(a, clone);
        Assert.True(a.IsEqualNode(clone));
        Assert.False(a.IsSameNode(clone));
        Assert.True((a.CompareDocumentPosition(clone) & NodeObject.DocumentPositionDisconnected) != 0);
        Assert.Equal(NodeObject.DocumentPositionContains | NodeObject.DocumentPositionPreceding, a.CompareDocumentPosition(doc.Body!));
        Assert.Equal(NodeObject.DocumentPositionContainedBy | NodeObject.DocumentPositionFollowing, doc.Body!.CompareDocumentPosition(a));
    }

    [Fact]
    public void Mutation_observer_records_arrive_when_the_host_notifies()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        var batches = new List<IReadOnlyList<MutationRecordObject>>();
        var observer = new MutationObserverObject(doc.Host, (records, _) => batches.Add(records));
        observer.Observe(a, new OneMutationObserverInit { ChildList = true, Attributes = true, AttributeOldValue = true, Subtree = true });
        a.SetAttribute("title", "t");
        a.SetAttribute("title", "u");
        var span = doc.CreateElement("span");
        a.AppendChild(span);
        doc.Id("p1").Remove();
        Assert.Empty(batches);
        doc.Host.Document.NotifyMutationObservers();
        var records = Assert.Single(batches);
        Assert.Equal(["attributes", "attributes", "childList", "childList"], records.Select(r => r.Type));
        Assert.Equal("t", records[1].OldValue);
        Assert.Same(span, records[2].AddedNodes[0]);
        Assert.Equal("P", records[3].RemovedNodes[0].NodeName);
        Assert.Same(a, records[2].Target);
        Assert.Throws<ArgumentException>(() => observer.Observe(a, new OneMutationObserverInit()));
    }
}
