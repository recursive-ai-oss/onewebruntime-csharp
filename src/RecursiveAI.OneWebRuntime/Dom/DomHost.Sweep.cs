using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Dom;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;
using OneHtmlDomException = RecursiveAI.OneHtml.Mutation.DomException;

namespace RecursiveAI.OneWebRuntime.Dom;

// Giving back the nodes a page dropped (see the class remarks of DomHost).
internal sealed partial class DomHost
{
    /// <summary>How many nodes one slice of the sweep looks at, unless one tree alone is larger: a tree is released in one step.</summary>
    internal const int SweepSliceNodes = 4000;

    // Detached roots not looked at yet, and roots found still in use. Each carries the collection count of its wait: a weakly held object
    // can only have gone after a collection, so a new root waits for any collection and a root that was in use for an older generation's.
    private readonly Queue<(MutableNode Root, int Collections)> _young = new();
    private readonly Queue<(MutableNode Root, int Collections)> _old = new();

    // By slot, the key of the root that waits in one of the queues, so a root is queued once.
    private ulong[] _queued = [];

    private readonly List<MutableNode> _sweepWalk = [];
    private int _attrCollections;

    /// <summary>
    /// Set when a host builds the document and goes on editing it by handle: a node script removes is still the host's to change, so
    /// nothing of this document is released.
    /// </summary>
    internal bool HostKeepsNodes { get; set; }

    /// <summary>Notes a subtree root that the platform detached or made, to be released once nothing reaches it.</summary>
    internal void Candidate(MutableNode detachedRoot)
    {
        if (HostKeepsNodes)
        {
            return;
        }

        int slot = detachedRoot.Slot;
        if (slot >= _queued.Length)
        {
            Array.Resize(ref _queued, Math.Max(Math.Max(64, _queued.Length * 2), slot + 1));
        }

        ulong key = detachedRoot.Key;
        if (_queued[slot] != key)
        {
            _queued[slot] = key;
            _young.Enqueue((detachedRoot, GC.CollectionCount(0)));
        }
    }

    /// <summary>Looks at every waiting root now, whatever was collected since it was queued. Returns the number of trees released.</summary>
    public int Sweep()
    {
        if (!BeginSweep())
        {
            return 0;
        }

        int budget = int.MaxValue;
        int released = 0;
        int old = _old.Count;
        for (int i = _young.Count; i > 0; i--)
        {
            released += SweepOne(_young.Dequeue().Root, ref budget);
        }

        for (; old > 0; old--)
        {
            released += SweepOne(_old.Dequeue().Root, ref budget);
        }

        return released;
    }

    /// <summary>
    /// One bounded step of the sweep: looks at roots a collection has passed since they were queued, up to about
    /// <see cref="SweepSliceNodes"/> nodes. The event loop calls it when it has no task waiting.
    /// </summary>
    /// <returns>True when roots that are due remain.</returns>
    internal bool SweepSlice()
    {
        // A parser that is still at work holds nodes by handle (its open elements), and nothing tells which.
        if (DocumentObject.ReadyState == DocumentReadyState.Loading)
        {
            return false;
        }

        int young = GC.CollectionCount(0);
        int old = GC.CollectionCount(1);
        bool youngDue = _young.TryPeek(out var y) && y.Collections != young;
        bool oldDue = _old.TryPeek(out var o) && o.Collections != old;
        if (!youngDue && !oldDue || !BeginSweep())
        {
            return false;
        }

        int budget = SweepSliceNodes;
        while (budget > 0 && _young.TryPeek(out y) && y.Collections != young)
        {
            SweepOne(_young.Dequeue().Root, ref budget);
        }

        while (budget > 0 && _old.TryPeek(out o) && o.Collections != old)
        {
            SweepOne(_old.Dequeue().Root, ref budget);
        }

        return _young.TryPeek(out y) && y.Collections != young || _old.TryPeek(out o) && o.Collections != old;
    }

    private bool BeginSweep()
    {
        // Attribute entries are looked through whole, so only after a collection, which alone can have emptied one.
        int collections = GC.CollectionCount(0);
        if (collections != _attrCollections)
        {
            _attrCollections = collections;
            SweepAttrs();
        }

        if (_young.Count == 0 && _old.Count == 0)
        {
            return false;
        }

        // A range or iterator inside a detached tree keeps the tree: make sure the objects it names are alive before looking for dead trees.
        SweepLive(keep: true);
        return true;
    }

    private int SweepOne(MutableNode root, ref int budget)
    {
        budget--;
        int slot = root.Slot;
        if (slot < _queued.Length && _queued[slot] == root.Key)
        {
            _queued[slot] = 0;
        }

        // Gone already (released by its owner, adopted), or put back into a tree: the removal that detaches it again queues it again.
        // Another document's node is that document's to release.
        if (root.IsStale || !ReferenceEquals(root.Document, Document) || !root.Parent.IsNull || root.IsConnected || root == Document.Root || root.Kind == NodeKind.ShadowRoot)
        {
            return 0;
        }

        if (AnyLiveObject(root, ref budget))
        {
            _queued[slot] = root.Key;
            _old.Enqueue((root, GC.CollectionCount(1)));
            return 0;
        }

        // The contents of a template are released with their template, not alone.
        if (root.Kind == NodeKind.DocumentFragment && !ReferenceEquals(Document.NodeDocumentOf(root), Document))
        {
            return 0;
        }

        foreach (MutableNode node in _sweepWalk)
        {
            Forget(node);
        }

        try
        {
            _table.Release(root);
            return 1;
        }
        catch (OneHtmlDomException)
        {
            // A tree with an owner is released with its owner.
            return 0;
        }
        finally
        {
            _sweepWalk.Clear();
        }
    }

    // Whether any node of the tree, shadow trees and template contents included, has an object that is still alive. When none has,
    // _sweepWalk holds every node of the tree.
    private bool AnyLiveObject(MutableNode root, ref int budget)
    {
        List<MutableNode> nodes = _sweepWalk;
        nodes.Clear();
        nodes.Add(root);
        for (int i = 0; i < nodes.Count; i++)
        {
            MutableNode n = nodes[i];
            budget--;
            if (_table.TryGet(n, out _))
            {
                nodes.Clear();
                return true;
            }

            for (var c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                nodes.Add(c);
            }

            if (n.Kind == NodeKind.Element)
            {
                var shadow = n.ShadowRoot;
                if (!shadow.IsNull)
                {
                    nodes.Add(shadow);
                }

                var content = n.TemplateContent;
                if (!content.IsNull)
                {
                    nodes.Add(content);
                }
            }
        }

        return false;
    }

    // What the platform keeps about a node by its handle, dropped before the node goes.
    private void Forget(MutableNode node)
    {
        if (node.Kind == NodeKind.Element)
        {
            switch (node.LocalName)
            {
                case "a" or "area" or "button" or "input":
                    // The mutable layer keeps activation behaviours by node and does not drop them with the node.
                    node.SetActivationBehavior(null);
                    break;
                case "img":
                    Images?.Forget(node.Key);
                    break;
                case "script":
                    _startedScripts?.Remove(node.Key);
                    Scripting?.Scripts?.Forget(node.Key);
                    break;
            }
        }
        else if (node.Kind != NodeKind.ShadowRoot)
        {
            return;
        }

        _styles?.Forget(node);
        Scripting?.ForgetRendered(node.Key);
    }
}
