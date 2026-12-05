using System;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The side table from a document's mutable nodes to their platform objects: one C# object per node, found by the node's slot, with
/// the slot's key checked so a reused slot never returns the previous node's object.
/// </summary>
/// <typeparam name="T">The platform object type (the generated <c>Node</c> class).</typeparam>
/// <remarks>
/// <para><b>Lifetime.</b> An entry is held strongly while its node is connected to the document, because script may reach the node
/// through the tree at any time and must find the same object with its expandos. Once the node is detached the table holds it weakly:
/// a detached tree that nothing references can be collected. <see cref="Release"/> then returns the tree's slots to the mutable
/// document, as its <c>MutableDocument.Release</c> contract asks.</para>
/// <para><b>Seam.</b> The table does not watch the document. The code that applies tree changes calls <see cref="NodeConnected"/> and
/// <see cref="NodeDisconnected"/> for each node whose connectedness changed, and <see cref="Release"/> when a detached tree is known to
/// be unreachable. When the mutable layer reports these itself, only the call sites change.</para>
/// <para><b>Known limit.</b> A detached tree is weak node by node: if script holds only a detached child, its parent's object may be
/// collected and recreated on the next access, which loses expandos on the parent. Holding a detached tree as a unit (so any
/// reachable member keeps the others) needs a tree-level owner and is the lifetime work this seam is for.</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
public sealed class NodeTable<T>
    where T : PlatformObject
{
    private readonly MutableDocument _document;
    private Entry[] _entries = new Entry[64];

    /// <summary>Creates a table for a document.</summary>
    public NodeTable(MutableDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;
    }

    /// <summary>The document the table belongs to.</summary>
    public MutableDocument Document => _document;

    /// <summary>Finds the object for a node, or false when there is none (never created, collected, or the node was released).</summary>
    public bool TryGet(MutableNode node, out T? value)
    {
        value = null;
        if (node.IsNull || node.Slot >= _entries.Length)
        {
            return false;
        }
        ref var e = ref _entries[node.Slot];
        if (e.Key != node.Key)
        {
            return false;
        }
        value = e.Strong ?? (e.Weak is { } w && w.TryGetTarget(out var t) ? t : null);
        return value is not null;
    }

    /// <summary>Records the object for a node. Strong when the node is connected, weak otherwise. Replaces any entry for a reused slot.</summary>
    /// <exception cref="InvalidOperationException">The node already has a live object.</exception>
    public void Add(MutableNode node, T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (node.IsNull)
        {
            throw new ArgumentException("The node is null.", nameof(node));
        }
        if (TryGet(node, out _))
        {
            throw new InvalidOperationException("The node already has a platform object.");
        }
        if (node.Slot >= _entries.Length)
        {
            Array.Resize(ref _entries, Math.Max(_entries.Length * 2, node.Slot + 1));
        }
        ref var e = ref _entries[node.Slot];
        e.Key = node.Key;
        if (node.IsConnected)
        {
            e.Strong = value;
            e.Weak = null;
        }
        else
        {
            e.Strong = null;
            e.Weak = new WeakReference<T>(value);
        }
    }

    /// <summary>Drops the entry of a node without releasing its slot: the object moves to another document (adoption).</summary>
    public void Forget(MutableNode node)
    {
        if (!node.IsNull && node.Slot < _entries.Length && _entries[node.Slot].Key == node.Key)
        {
            _entries[node.Slot] = default;
        }
    }

    /// <summary>The node became connected: hold its object strongly.</summary>
    public void NodeConnected(MutableNode node)
    {
        if (TryGet(node, out var value))
        {
            ref var e = ref _entries[node.Slot];
            e.Strong = value;
            e.Weak = null;
        }
    }

    /// <summary>The node became disconnected: hold its object weakly.</summary>
    public void NodeDisconnected(MutableNode node)
    {
        if (TryGet(node, out var value))
        {
            ref var e = ref _entries[node.Slot];
            e.Strong = null;
            e.Weak = new WeakReference<T>(value!);
        }
    }

    /// <summary>
    /// Forgets the objects of a detached tree and returns its slots to the document (<c>MutableDocument.Release</c>). Call it only when
    /// nothing can reach the tree any more; the tree's nodes are stale afterwards.
    /// </summary>
    /// <returns>The number of objects forgotten.</returns>
    public int Release(MutableNode detachedRoot)
    {
        int forgotten = 0;
        var stack = new System.Collections.Generic.Stack<MutableNode>();
        stack.Push(detachedRoot);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (!n.IsNull && n.Slot < _entries.Length && _entries[n.Slot].Key == n.Key)
            {
                if (_entries[n.Slot].Strong is not null || _entries[n.Slot].Weak is not null)
                {
                    forgotten++;
                }
                _entries[n.Slot] = default;
            }
            for (var c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }
        _document.Release(detachedRoot);
        return forgotten;
    }

    /// <summary>Drops entries whose weakly held object was collected. Cheap; call it after a burst of detached nodes.</summary>
    public int Compact()
    {
        int dropped = 0;
        for (int i = 0; i < _entries.Length; i++)
        {
            ref var e = ref _entries[i];
            if (e.Weak is { } w && !w.TryGetTarget(out _))
            {
                e = default;
                dropped++;
            }
        }
        return dropped;
    }

    private struct Entry
    {
        public ulong Key;
        public T? Strong;
        public WeakReference<T>? Weak;
    }
}
