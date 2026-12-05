using OneMutationObserverInit = RecursiveAI.OneHtml.Mutation.MutationObserverInit;
using OneMutationObserver = RecursiveAI.OneHtml.Mutation.MutationObserver;
using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// Keeps live ranges and node iterators in step with tree changes (DOM §4.2.3 insert and remove steps, §5.5, §6.1). The mutable layer
/// reports a change after it happened, through hooks that carry no sibling or index; the tracker watches the roots of live objects
/// with a private mutation observer instead and drains its records from the children-changed hook, so each insertion and removal is
/// applied right after it happens, in order, with the previous and next sibling the record carries.
/// </summary>
/// <remarks>
/// Costs nothing until the first range or iterator exists. Character-data changes are not tracked: a record gives the old and new
/// data but not the offset and counts of the replace-data steps that §5.5 needs, so live ranges do not follow text edits yet.
/// Threading: event-loop thread only.
/// </remarks>
internal sealed class LiveTracker
{
    private readonly OneMutationObserver _observer = new((_, _) => { });
    private readonly HashSet<ulong> _roots = [];
    private readonly List<WeakReference<RangeObject>> _ranges = [];
    private readonly List<WeakReference<NodeIteratorObject>> _iterators = [];
    private readonly DomHost _host;
    private bool _draining;

    internal LiveTracker(DomHost host) => _host = host;

    /// <summary>Starts watching the tree that <paramref name="node"/> is in.</summary>
    public void Track(MutableNode node)
    {
        var root = DomAlgorithms.Root(node);
        if (_roots.Add(root.Key))
        {
            _observer.Observe(root, new OneMutationObserverInit { ChildList = true, Subtree = true });
        }
    }

    public void Add(RangeObject range) => _ranges.Add(new WeakReference<RangeObject>(range));

    public void Add(NodeIteratorObject iterator) => _iterators.Add(new WeakReference<NodeIteratorObject>(iterator));

    /// <summary>Applies the queued tree changes to every live range and iterator.</summary>
    public void Drain()
    {
        if (_draining)
        {
            return;
        }
        _draining = true;
        try
        {
            var records = _observer.TakeRecords();
            if (records.Count == 0)
            {
                return;
            }
            var ranges = Alive(_ranges);
            var iterators = Alive(_iterators);
            foreach (var r in records)
            {
                if (r.Type != MutationRecordType.ChildList)
                {
                    continue;
                }
                var parent = r.Target;
                var previous = r.PreviousSibling;
                int index = previous.IsNull ? 0 : DomAlgorithms.Index(previous) + 1;
                for (int k = 0; k < r.RemovedNodes.Count; k++)
                {
                    var removed = r.RemovedNodes[k];
                    var next = k + 1 < r.RemovedNodes.Count ? r.RemovedNodes[k + 1] : r.NextSibling;
                    foreach (var range in ranges)
                    {
                        range.OnRemove(removed, parent, index);
                    }
                    foreach (var it in iterators)
                    {
                        it.PreRemove(removed, parent, next, previous);
                    }
                }
                if (r.AddedNodes.Count > 0)
                {
                    foreach (var range in ranges)
                    {
                        range.OnInsert(parent, index, r.AddedNodes.Count);
                    }
                }
            }
        }
        finally
        {
            _draining = false;
        }
    }

    private static List<T> Alive<T>(List<WeakReference<T>> list)
        where T : class
    {
        var alive = new List<T>(list.Count);
        list.RemoveAll(w =>
        {
            if (w.TryGetTarget(out var t))
            {
                alive.Add(t);
                return false;
            }
            return true;
        });
        return alive;
    }
}
