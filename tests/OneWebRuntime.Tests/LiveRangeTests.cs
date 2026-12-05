using System;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;
using static RecursiveAI.OneWebRuntime.Tests.DomFixture;

namespace RecursiveAI.OneWebRuntime.Tests;

// DOM §5.5 (live ranges) and §6.1 (NodeIterator pre-removing steps) on the mutable layer's registries.
public sealed class LiveRangeTests
{
    [Fact]
    public void Range_follows_inserts_removes_and_character_data_edits()
    {
        var (_, doc, _, _) = Make();
        var a = doc.Id("a");
        var p1 = doc.Id("p1");
        var p2 = doc.Id("p2");
        var range = doc.CreateRange();
        range.SetStart(a, 1);
        range.SetEnd(a, 2);
        a.InsertBefore(doc.CreateElement("hr"), p1);
        Assert.Equal((2u, 3u), (range.StartOffset, range.EndOffset));
        p1.Remove();
        Assert.Equal((1u, 2u), (range.StartOffset, range.EndOffset));
        Assert.Same(a, range.StartContainer);

        var text = (Text)p2.FirstChild!;
        range.SetStart(text, 1);
        range.SetEnd(text, 3);
        text.InsertData(0, "ab");
        Assert.Equal((3u, 5u), (range.StartOffset, range.EndOffset));
        text.DeleteData(0, 4);
        Assert.Equal((0u, 1u), (range.StartOffset, range.EndOffset));
        text.Data = "zz";
        Assert.Equal((0u, 0u), (range.StartOffset, range.EndOffset));

        // A removed container moves the points to where it was.
        range.SetStart(text, 1);
        range.SetEnd(text, 2);
        p2.Remove();
        Assert.Null(p2.ParentNode);
        Assert.Same(a, range.StartContainer);
        a.AppendChild(p2);
        range.SelectNodeContents(a);
        a.RemoveChild(p2);
        Assert.Same(a, range.EndContainer);
        Assert.Equal(1u, range.EndOffset); // a holds only the hr now
    }

    [Fact]
    public void Range_follows_splitText_and_normalize()
    {
        var (_, doc, _, _) = Make();
        var p1 = doc.Id("p1");
        var text = (Text)p1.FirstChild!; // "one"
        var range = doc.CreateRange();
        range.SetStart(text, 2);
        range.SetEnd(p1, 1);
        var tail = text.SplitText(1);
        Assert.Same(tail, range.StartContainer);
        Assert.Equal(1u, range.StartOffset);
        Assert.Same(p1, range.EndContainer);
        Assert.Equal(2u, range.EndOffset);
        p1.Normalize();
        Assert.Same(p1.FirstChild, range.StartContainer);
        Assert.Equal(2u, range.StartOffset);
        Assert.Equal(1u, range.EndOffset);
    }

    [Fact]
    public void Ranges_in_detached_trees_and_cloneRange_stay_live()
    {
        var (_, doc, _, _) = Make();
        var tree = doc.CreateElement("div");
        tree.InnerHTML = "<b>x</b><i>y</i>";
        var range = doc.CreateRange();
        range.SetStart(tree, 1);
        range.SetEnd(tree, 2);
        var clone = range.CloneRange();
        ((Element)tree.FirstChild!).Remove();
        Assert.Equal((0u, 1u), (range.StartOffset, range.EndOffset));
        Assert.Equal((0u, 1u), (clone.StartOffset, clone.EndOffset));
        GC.KeepAlive(range);
    }

    [Fact]
    public void NodeIterator_applies_pre_removing_steps()
    {
        var (_, doc, _, _) = Make();
        var a = doc.Id("a");
        var it = doc.CreateNodeIterator(a, 0xFFFFFFFF, null);
        Assert.Same(a, it.NextNode());
        Assert.Same(doc.Id("p1"), it.NextNode());
        Assert.Same(doc.Id("p1").FirstChild, it.NextNode());
        doc.Id("p1").Remove();
        // The reference was inside the removed subtree and the pointer is after it: it moves to the removed node's previous position.
        Assert.Same(a, it.ReferenceNode);
        Assert.False(it.PointerBeforeReferenceNode);
        Assert.Same(doc.Id("p2"), it.NextNode());
        var back = doc.CreateNodeIterator(a, 0xFFFFFFFF, null);
        Assert.Same(a, back.NextNode());
        Assert.Same(doc.Id("p2"), back.NextNode());
        Assert.Same(doc.Id("p2"), back.PreviousNode()); // the pointer is after the reference, so it is the reference
        Assert.True(back.PointerBeforeReferenceNode);
        doc.Id("p2").Remove();
        Assert.Same(a, back.ReferenceNode);
        Assert.False(back.PointerBeforeReferenceNode);
    }
}
