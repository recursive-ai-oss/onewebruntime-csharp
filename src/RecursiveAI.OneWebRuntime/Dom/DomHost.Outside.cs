using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

// Which nodes of the page's arena are outside the page's document. Template contents belong to a document without a browsing context
// (HTML §4.12.3), and a copy of them belongs to that document too until it is inserted or adopted into the page (DOM §4.4, §4.5): nothing
// there loads or fires. The mutable layer knows this for the nodes inside template contents only, so the roots of the trees that have
// left them, as copies or by removal, are kept here.
internal sealed partial class DomHost
{
    private Dictionary<ulong, MutableNode>? _outside;
    private int _outsidePruneAt = 1024;
    private int _copyingOutside;

    internal bool IsOutsidePage(MutableNode node)
    {
        if (node.IsNull || node.IsConnected)
        {
            return false;
        }

        while (true)
        {
            if (!node.Parent.IsNull)
            {
                node = node.Parent;
            }
            else if (node.Kind == NodeKind.ShadowRoot)
            {
                node = node.Host;
            }
            else
            {
                return !ReferenceEquals(Document.NodeDocumentOf(node), Document) || _outside?.ContainsKey(node.Key) == true;
            }
        }
    }

    private void MarkOutside(MutableNode root)
    {
        _outside ??= [];
        if (_outside.Count >= _outsidePruneAt)
        {
            List<ulong> stale = [];
            foreach ((ulong key, MutableNode node) in _outside)
            {
                if (node.IsStale)
                {
                    stale.Add(key);
                }
            }

            foreach (ulong key in stale)
            {
                _outside.Remove(key);
            }

            _outsidePruneAt = System.Math.Max(1024, _outside.Count * 2);
        }

        _outside[root.Key] = root;
    }

    // The fragment a range of an outside tree fills is in the same document as that tree.
    internal void StayWith(MutableNode node, MutableNode created)
    {
        if (IsOutsidePage(node))
        {
            MarkOutside(created);
        }
    }

    // DOM "clone": the copy is in the source's document. The mutable layer's cloning steps run before the copy can be marked, so nothing
    // loads while an outside tree is copied.
    internal MutableNode CloneNode(MutableNode node, bool subtree)
    {
        if (!IsOutsidePage(node))
        {
            return Document.CloneNode(node, subtree);
        }

        _copyingOutside++;
        try
        {
            MutableNode copy = Document.CloneNode(node, subtree);
            MarkOutside(copy);
            return copy;
        }
        finally
        {
            _copyingOutside--;
        }
    }

    // DOM "adopt" within the arena: a tree adopted from outside is the page's, and its images load although it is not inserted.
    internal MutableNode AdoptNode(MutableNode node)
    {
        bool outside = ReferenceEquals(node.Document, Document) && IsOutsidePage(node);
        MutableNode adopted = Document.AdoptNode(node);
        if (outside)
        {
            _outside?.Remove(adopted.Key);
            if (Images is { } images)
            {
                for (MutableNode n = adopted; !n.IsNull; n = NextInTree(n, adopted))
                {
                    images.AdoptingSteps(n, Document);
                }
            }
        }

        return adopted;
    }
}
