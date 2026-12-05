using Range = RecursiveAI.OneWebRuntime.Dom.Range;
using System;
using System.Collections.Generic;
using System.Linq;
using NodeKind = RecursiveAI.OneHtml.NodeKind;
using RecursiveAI.OneWebRuntime.Dom;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class DomTraversalTests
{
    private const string Page = "<body><div id=a><p id=p1>one</p><p id=p2>two</p><!--c--></div></body>";

    private static string Describe(Node? n) => n is null ? "null" : n.NodeName + (n is Element e ? "#" + e.Id : string.Empty);

    private static List<string> Walk(Func<Node?> step)
    {
        var list = new List<string>();
        for (var n = step(); n is not null; n = step())
        {
            list.Add(Describe(n));
        }
        return list;
    }

    [Fact]
    public void Node_iterator_visits_in_tree_order_both_ways_and_filters()
    {
        var (_, doc, _, _) = DomFixture.Make(Page);
        var a = doc.Id("a");
        var all = doc.CreateNodeIterator(a);
        Assert.Equal(["DIV#a", "P#p1", "#text", "P#p2", "#text", "#comment"], Walk(all.NextNode));
        Assert.Equal(["#comment", "#text", "P#p2", "#text", "P#p1", "DIV#a"], Walk(all.PreviousNode));

        var elements = doc.CreateNodeIterator(a, 1);
        Assert.Equal(["DIV#a", "P#p1", "P#p2"], Walk(elements.NextNode));
        var skipP1 = doc.CreateNodeIterator(a, 1, new DelegateNodeFilter(n => ((Element)n).Id == "p1" ? NodeFilter.FilterSkip : NodeFilter.FilterAccept));
        Assert.Equal(["DIV#a", "P#p2"], Walk(skipP1.NextNode));

        NodeIterator? reentrant = null;
        reentrant = doc.CreateNodeIterator(a, NodeFilter.ShowAll, new DelegateNodeFilter(_ => { reentrant!.NextNode(); return 1; }));
        Assert.Equal("InvalidStateError", new Action(() => reentrant.NextNode()).Name());
    }

    [Fact]
    public void Node_iterator_reference_follows_removals()
    {
        var (_, doc, _, _) = DomFixture.Make(Page);
        var a = doc.Id("a");
        var it = doc.CreateNodeIterator(a);
        it.NextNode();
        it.NextNode();
        it.NextNode(); // the text "one"; pointer after it
        Assert.False(it.PointerBeforeReferenceNode);
        doc.Id("p1").Remove();
        Assert.Same(a, it.ReferenceNode);
        Assert.False(it.PointerBeforeReferenceNode);
        Assert.Equal("P#p2", Describe(it.NextNode()));

        var (_, doc2, _, _) = DomFixture.Make(Page);
        var it2 = doc2.CreateNodeIterator(doc2.Id("a"));
        it2.NextNode();
        it2.NextNode();
        it2.NextNode();
        Assert.Equal("#text", Describe(it2.PreviousNode()));
        Assert.True(it2.PointerBeforeReferenceNode);
        doc2.Id("p1").Remove();
        Assert.Same(doc2.Id("p2"), it2.ReferenceNode);
        Assert.True(it2.PointerBeforeReferenceNode);
        Assert.Equal("P#p2", Describe(it2.NextNode()));
    }

    [Fact]
    public void Tree_walker_moves_by_parent_child_sibling_and_document_order()
    {
        var (_, doc, _, _) = DomFixture.Make(Page);
        var a = doc.Id("a");
        var w = doc.CreateTreeWalker(a, 1);
        Assert.Same(a, w.CurrentNode);
        Assert.Equal("P#p1", Describe(w.FirstChild()));
        Assert.Equal("P#p2", Describe(w.NextSibling()));
        Assert.Null(w.NextSibling());
        Assert.Equal("P#p1", Describe(w.PreviousSibling()));
        Assert.Equal("DIV#a", Describe(w.ParentNode()));
        Assert.Null(w.ParentNode());
        Assert.Equal("P#p2", Describe(w.LastChild()));
        Assert.Equal("P#p1", Describe(w.PreviousNode()));
        Assert.Equal("P#p2", Describe(w.NextNode()));
        Assert.Null(w.NextNode());

        var rejecting = doc.CreateTreeWalker(a, NodeFilter.ShowAll, new DelegateNodeFilter(n => n is Element x && x.Id == "p1" ? NodeFilter.FilterReject : NodeFilter.FilterAccept));
        Assert.Equal("P#p2", Describe(rejecting.NextNode()));
        var skipping = doc.CreateTreeWalker(a, NodeFilter.ShowAll, new DelegateNodeFilter(n => n is Element x && x.Id == "p1" ? NodeFilter.FilterSkip : NodeFilter.FilterAccept));
        Assert.Equal("#text", Describe(skipping.NextNode()));
    }
}

public sealed class DomRangeTests
{
    private const string Page = "<body><div id=a>Hello <b id=b>bold</b> world</div></body>";

    private static string Html(Node fragment, Document doc)
    {
        var holder = doc.CreateElement("div");
        holder.AppendChild(fragment);
        return holder.InnerHTML;
    }

    private static (Document Doc, Element A, Node T0, Element B, Node T2, Range R) Setup()
    {
        var (_, doc, _, _) = DomFixture.Make(Page);
        var a = doc.Id("a");
        var r = doc.CreateRange();
        return (doc, a, a.FirstChild!, doc.Id("b"), a.LastChild!, r);
    }

    [Fact]
    public void Boundaries_text_and_comparisons()
    {
        var (doc, a, t0, b, t2, r) = Setup();
        Assert.True(r.Collapsed);
        r.SelectNodeContents(a);
        Assert.Equal("Hello bold world", r.ToString());
        Assert.Equal((a, 0u, a, 3u), (r.StartContainer, r.StartOffset, r.EndContainer, r.EndOffset));
        r.SetStart(t0, 2);
        r.SetEnd(t2, 3);
        Assert.Equal("llo bold wo", r.ToString());
        Assert.Same(a, r.CommonAncestorContainer);
        Assert.True(r.IsPointInRange(b, 0));
        Assert.False(r.IsPointInRange(t0, 1));
        Assert.Equal(-1, r.ComparePoint(t0, 0));
        Assert.Equal(0, r.ComparePoint(b.FirstChild!, 2));
        Assert.Equal(1, r.ComparePoint(t2, 5));
        Assert.True(r.IntersectsNode(b));
        Assert.True(r.IntersectsNode(t0));
        var other = doc.CreateRange();
        other.SelectNode(b);
        Assert.Equal(-1, r.CompareBoundaryPoints(Range.StartToStart, other));
        Assert.Equal(1, r.CompareBoundaryPoints(Range.EndToEnd, other));
        Assert.Equal("NotSupportedError", new Action(() => r.CompareBoundaryPoints(9, other)).Name());
        Assert.Equal("IndexSizeError", new Action(() => r.SetStart(t0, 99)).Name());
        // Setting the start after the end moves the end too.
        r.SetStart(t2, 4);
        Assert.True(r.Collapsed || r.EndOffset >= 4);
        r.SetEndBefore(b);
        Assert.Same(a, r.EndContainer);
        Assert.Equal(1u, r.EndOffset);
        Assert.Equal("InvalidNodeTypeError", new Action(() => r.SetStartBefore(a.OwnerDocument!.DocumentElement!.ParentNode!)).Name());
    }

    [Fact]
    public void Clone_extract_and_delete_follow_the_dom()
    {
        var (doc, a, t0, _, t2, r) = Setup();
        r.SetStart(t0, 2);
        r.SetEnd(t2, 3);
        Assert.Equal("llo <b id=\"b\">bold</b> wo", Html(r.CloneContents(), doc));
        Assert.Equal("Hello <b id=\"b\">bold</b> world", a.InnerHTML);

        var extracted = r.ExtractContents();
        Assert.Equal("llo <b id=\"b\">bold</b> wo", Html(extracted, doc));
        Assert.Equal("Herld", a.InnerHTML);
        Assert.True(r.Collapsed);
        Assert.Same(a, r.StartContainer);
        Assert.Equal(1u, r.StartOffset);

        var (doc2, a2, t02, _, t22, r2) = Setup();
        r2.SetStart(t02, 2);
        r2.SetEnd(t22, 3);
        r2.DeleteContents();
        Assert.Equal("Herld", a2.InnerHTML);
        Assert.True(r2.Collapsed);
        Assert.NotNull(doc2);
    }

    [Fact]
    public void A_failed_insert_node_leaves_the_start_text_unsplit()
    {
        var (_, a, t0, _, _, r) = Setup();
        r.SetStart(t0, 3);
        r.Collapse(true);
        Assert.Equal("HierarchyRequestError", new Action(() => r.InsertNode(a)).Name());
        Assert.Equal(3u, a.ChildNodes.Length);
        Assert.Equal("Hello ", ((Text)a.FirstChild!).Data);
    }

    [Fact]
    public void Insert_and_surround()
    {
        var (doc, a, t0, _, _, r) = Setup();
        r.SetStart(t0, 3);
        r.Collapse(true);
        r.InsertNode(doc.CreateElement("i"));
        Assert.Equal("Hel<i></i>lo <b id=\"b\">bold</b> world", a.InnerHTML);
        Assert.Same(a, r.EndContainer);
        Assert.Equal(2u, r.EndOffset);

        var (doc2, a2, t02, b2, _, r2) = Setup();
        r2.SetStart(t02, 0);
        r2.SetEnd(t02, 5);
        r2.SurroundContents(doc2.CreateElement("u"));
        Assert.Equal("<u>Hello</u> <b id=\"b\">bold</b> world", a2.InnerHTML);

        r2.SetStart(a2.FirstChild!, 0);
        r2.SetEnd(b2.FirstChild!, 1);
        Assert.Equal("InvalidStateError", new Action(() => r2.SurroundContents(doc2.CreateElement("s"))).Name());
        r2.SelectNodeContents(a2);
        Assert.Equal("InvalidNodeTypeError", new Action(() => r2.SurroundContents(doc2.CreateDocumentFragment())).Name());
    }

    [Fact]
    public void Live_ranges_follow_insertions_and_removals()
    {
        var (doc, a, _, b, _, r) = Setup();
        r.SelectNodeContents(a);
        b.Remove();
        Assert.Equal((0u, 2u), (r.StartOffset, r.EndOffset));
        a.InsertBefore(doc.CreateElement("hr"), a.FirstChild);
        Assert.Equal((0u, 3u), (r.StartOffset, r.EndOffset));
        a.Append(DomFixture.N(doc.CreateElement("br")));
        Assert.Equal(3u, r.EndOffset);

        // A boundary inside a removed subtree moves to the removal point.
        var (_, a2, _, b2, _, r2) = Setup();
        r2.SetStart(b2.FirstChild!, 1);
        r2.SetEnd(a2.LastChild!, 2);
        b2.Remove();
        Assert.Same(a2, r2.StartContainer);
        Assert.Equal(1u, r2.StartOffset);
        Assert.Equal(2u, r2.EndOffset);
    }

    [Fact]
    public void Static_ranges_keep_their_values()
    {
        var (_, a, t0, _, _, _) = Setup();
        var s = new StaticRange(new StaticRangeInit { StartContainer = t0, StartOffset = 99, EndContainer = a, EndOffset = 0 });
        Assert.False(s.Collapsed);
        Assert.Equal(99u, s.StartOffset);
        a.RemoveChild(t0);
        Assert.Equal(99u, s.StartOffset);
        Assert.True(new StaticRange(new StaticRangeInit { StartContainer = a, StartOffset = 1, EndContainer = a, EndOffset = 1 }).Collapsed);
    }
}
