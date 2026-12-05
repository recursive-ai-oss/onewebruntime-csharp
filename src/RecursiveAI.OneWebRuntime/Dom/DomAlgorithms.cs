using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>Tree algorithms of the DOM Standard on mutable nodes: lengths, indexes, ancestry, tree order.</summary>
internal static class DomAlgorithms
{
    /// <summary>The "length" of a node (DOM §4.4): data length for character data, 0 for a doctype, otherwise the child count.</summary>
    public static int Length(MutableNode n)
    {
        switch (n.Kind)
        {
            case NodeKind.DocumentType:
                return 0;
            case NodeKind.Text or NodeKind.Comment or NodeKind.ProcessingInstruction:
                return n.Data.Length;
            default:
                int count = 0;
                for (var c = n.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    count++;
                }
                return count;
        }
    }

    /// <summary>The "index" of a node: the number of its preceding siblings.</summary>
    public static int Index(MutableNode n)
    {
        int i = 0;
        for (var s = n.PreviousSibling; !s.IsNull; s = s.PreviousSibling)
        {
            i++;
        }
        return i;
    }

    public static bool IsCharacterData(MutableNode n) => n.Kind is NodeKind.Text or NodeKind.Comment or NodeKind.ProcessingInstruction;

    /// <summary>True when <paramref name="ancestor"/> is <paramref name="node"/> or one of its ancestors (DOM "inclusive ancestor").</summary>
    public static bool IsInclusiveAncestor(MutableNode ancestor, MutableNode node)
    {
        for (var n = node; !n.IsNull; n = n.Parent)
        {
            if (n == ancestor)
            {
                return true;
            }
        }
        return false;
    }

    public static MutableNode Root(MutableNode n)
    {
        while (!n.Parent.IsNull)
        {
            n = n.Parent;
        }
        return n;
    }

    /// <summary>Compares two nodes of one tree in tree order: negative when <paramref name="a"/> comes first, 0 when they are the same node.</summary>
    public static int CompareTreeOrder(MutableNode a, MutableNode b)
    {
        if (a == b)
        {
            return 0;
        }
        var pa = new List<MutableNode>();
        var pb = new List<MutableNode>();
        for (var n = a; !n.IsNull; n = n.Parent)
        {
            pa.Add(n);
        }
        for (var n = b; !n.IsNull; n = n.Parent)
        {
            pb.Add(n);
        }
        int i = pa.Count - 1, j = pb.Count - 1;
        while (i >= 0 && j >= 0 && pa[i] == pb[j])
        {
            i--;
            j--;
        }
        if (i < 0)
        {
            return -1; // a is an ancestor of b
        }
        if (j < 0)
        {
            return 1;
        }
        for (var s = pa[i].NextSibling; !s.IsNull; s = s.NextSibling)
        {
            if (s == pb[j])
            {
                return -1;
            }
        }
        return 1;
    }

    /// <summary>The next node in tree order within <paramref name="root"/> (DOM "following"); null node at the end.</summary>
    public static MutableNode Following(MutableNode n, MutableNode root)
    {
        if (!n.FirstChild.IsNull)
        {
            return n.FirstChild;
        }
        for (var t = n; !t.IsNull && t != root; t = t.Parent)
        {
            if (!t.NextSibling.IsNull)
            {
                return t.NextSibling;
            }
        }
        return default;
    }

    /// <summary>The previous node in tree order within <paramref name="root"/> (DOM "preceding"); null node at the root.</summary>
    public static MutableNode Preceding(MutableNode n, MutableNode root)
    {
        if (n == root)
        {
            return default;
        }
        if (!n.PreviousSibling.IsNull)
        {
            return LastInclusiveDescendant(n.PreviousSibling);
        }
        return n.Parent;
    }

    public static MutableNode LastInclusiveDescendant(MutableNode n)
    {
        while (!n.LastChild.IsNull)
        {
            n = n.LastChild;
        }
        return n;
    }
}
