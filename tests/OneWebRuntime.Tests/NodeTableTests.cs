using System;
using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class NodeTableTests
{
    private sealed class Obj : PlatformObject
    {
    }

    [Fact]
    public void Connected_nodes_are_held_strongly_and_detached_ones_weakly()
    {
        var doc = MutableDocument.Parse("<html><body><div id=a></div></body></html>");
        var table = new NodeTable<Obj>(doc);
        var a = doc.Root.FirstChild;
        MutableNode attached = default;
        for (var n = doc.DocumentElement; !n.IsNull; n = n.FirstChild)
        {
            attached = n;
        }
        Assert.True(attached.IsConnected);

        var kept = new Obj();
        table.Add(attached, kept);
        Assert.True(table.TryGet(attached, out var found));
        Assert.Same(kept, found);
        Assert.Throws<InvalidOperationException>(() => table.Add(attached, new Obj()));

        WeakReference weak = AddDetached(doc, table, out var detached);
        for (int i = 0; i < 3 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(weak.IsAlive);
        Assert.False(table.TryGet(detached, out _));
        Assert.Equal(1, table.Compact());
        Assert.True(table.TryGet(attached, out _));
        GC.KeepAlive(kept);
        GC.KeepAlive(a);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AddDetached(MutableDocument doc, NodeTable<Obj> table, out MutableNode node)
    {
        node = doc.CreateElement("span");
        Assert.False(node.IsConnected);
        var o = new Obj();
        table.Add(node, o);
        return new WeakReference(o);
    }

    [Fact]
    public void Connectedness_changes_switch_between_strong_and_weak_and_release_forgets_the_tree()
    {
        var doc = MutableDocument.Parse("<html><body></body></html>");
        var table = new NodeTable<Obj>(doc);
        var root = doc.CreateElement("div");
        var child = doc.CreateElement("p");
        root.AppendChild(child);
        var o1 = new Obj();
        var o2 = new Obj();
        table.Add(root, o1);
        table.Add(child, o2);
        table.NodeConnected(root);
        table.NodeDisconnected(root);
        Assert.True(table.TryGet(root, out _));
        Assert.Equal(2, table.Release(root));
        Assert.False(table.TryGet(root, out _));
        Assert.True(root.IsStale);
        GC.KeepAlive(o1);
        GC.KeepAlive(o2);
    }
}
