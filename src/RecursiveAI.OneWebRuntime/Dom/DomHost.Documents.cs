using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Dom;

// Documents beyond the page's own (DOM DOMImplementation, cloned documents) and attribute node objects.
internal sealed partial class DomHost
{
    private Dictionary<ulong, WeakReference<AttrImpl>>? _attrObjects;

    /// <summary>The document a platform constructor (<c>new Text()</c>) makes its node in: the ambient one, else the one whose loop is running.</summary>
    internal static DomHost ForConstructor() =>
        Current ?? ScriptingContext.Current?.Dom ?? throw new InvalidOperationException("No document is active on this thread. Create the object inside a task of the page's event loop, or call ScriptingContext.MakeCurrent().");

    /// <summary>
    /// Moves the object of <paramref name="oldNode"/> (in <paramref name="oldHost"/>'s document) to <paramref name="newNode"/>, its copy in this
    /// document, so one node keeps one object across an adoption (DOM §4.5 "adopt"). The adoption hook uses it, and so does an operation that
    /// adopts before this document's hooks exist (<c>createDocument</c> with a doctype).
    /// </summary>
    internal void MoveObjectFrom(DomHost oldHost, MutableNode oldNode, MutableNode newNode)
    {
        var owner = this;
        if (!oldHost._table.TryGet(oldNode, out var obj) || obj is null)
        {
            return;
        }
        oldHost._table.Forget(oldNode);
        Unlink(obj);
        obj.KeptChildren = null;
        obj.Attach(owner, newNode);
        owner._table.Add(newNode, obj);
        var parent = newNode.Parent;
        if (!parent.IsNull && !newNode.IsConnected)
        {
            Link(owner.Wrap(parent)!, obj);
        }
        else if (!newNode.IsConnected)
        {
            owner.Candidate(newNode);
        }
    }

    /// <summary>The parser driver of the document, for <c>document.write</c>; null for a document that has no script environment.</summary>
    internal Func<Html.DocumentParser>? ParserSource { get; set; }

    /// <summary>Where <c>document.currentScript</c> comes from: the script element whose classic script is running; set by the script environment.</summary>
    internal Func<MutableNode>? CurrentScriptSource { get; set; }

    /// <summary>
    /// Makes the behaviour of another document that shares this one's host seams and event loop: the document of
    /// <c>implementation.createHTMLDocument()</c> or <c>cloneNode()</c> of a document. It has no browsing context, so no window and no
    /// scripts run in it, but its nodes can be adopted and its events and mutation observers run on the same loop.
    /// </summary>
    internal DomHost CreateSibling(MutableDocument document, Node? existing = null)
    {
        var sibling = new DomHost(document, Seams) { DocumentUrl = new Uri("about:blank") };
        if (existing is not null)
        {
            sibling.Register(existing, document.Root);
        }
        sibling.MakeWindowless();
        if (_loop is { } loop)
        {
            sibling.AttachLoop(loop, _scriptStackIsEmpty);
            document.MutationObserverMicrotaskRequested = () => loop.QueueMicrotask(document.NotifyMutationObservers);
            document.MutationObserverExceptionReporter = e => loop.ReportException(ErrorReport.FromException(e));
            loop.AddCommitParticipant(new CommitParticipant(document));
            // DOM adopt step 4: a custom element adopted into this document gets its adoptedCallback from this document's reaction queue, whose
            // backup microtask needs the machinery to exist before the first adoption.
            _ = sibling.CustomElements;
        }
        return sibling;
    }

    // This document never had a browsing context: no script runs in it and its markup fetches nothing.
    internal void MakeWindowless()
    {
        IsUnshown = true;
        _windowless = true;
        PrepareParsedScripts(Document.Root);
    }

    private sealed class CommitParticipant(MutableDocument document) : ICommitParticipant
    {
        public void Commit() => document.Commit();
    }

    /// <summary>Binds a platform object made by a constructor (<c>new Text()</c>) to a node of this document.</summary>
    internal void BindNew(Node created, MutableNode node) => Register(created, node);

    /// <summary>The one attribute object of an attribute node, made on first use.</summary>
    internal AttrImpl WrapAttr(MutableAttrNode node)
    {
        _attrObjects ??= [];
        if (_attrObjects.TryGetValue(node.Key, out var weak) && weak.TryGetTarget(out var existing))
        {
            return existing;
        }
        var created = new AttrImpl(this, node);
        _attrObjects[node.Key] = new WeakReference<AttrImpl>(created);
        return created;
    }

    internal AttrImpl? TakeAttrObject(MutableAttrNode node)
    {
        if (_attrObjects is not null && _attrObjects.Remove(node.Key, out var weak) && weak.TryGetTarget(out var attr))
        {
            return attr;
        }
        return null;
    }

    internal void PutAttrObject(MutableAttrNode node, AttrImpl attr)
    {
        _attrObjects ??= [];
        _attrObjects[node.Key] = new WeakReference<AttrImpl>(attr);
    }

    // ---- live ranges and node iterators (DOM §5.5, §6.1) ----
    // The mutable layer holds registered ranges and iterators until they are unregistered, so the objects here are tracked weakly and
    // unregistered after they are collected.
    private List<(WeakReference<Range> Range, LiveRange Live)>? _ranges;
    private List<(WeakReference<NodeIteratorImpl> Iterator, LiveNodeIterator Live)>? _iterators;

    internal void TrackRange(Range range, LiveRange live)
    {
        PruneLive();
        (_ranges ??= []).Add((new WeakReference<Range>(range), live));
    }

    internal void ForgetRange(Range range)
    {
        _ranges?.RemoveAll(e => e.Range.TryGetTarget(out var r) && ReferenceEquals(r, range));
    }

    internal void TrackIterator(NodeIteratorImpl iterator, LiveNodeIterator live)
    {
        PruneLive();
        (_iterators ??= []).Add((new WeakReference<NodeIteratorImpl>(iterator), live));
    }

    // Registration is bounded by the document's limit; collected objects are dropped once the lists have doubled since the last pass.
    private int _pruneAt = 256;

    private void PruneLive()
    {
        int count = (_ranges?.Count ?? 0) + (_iterators?.Count ?? 0);
        if (count < _pruneAt)
        {
            return;
        }
        SweepLive(keep: false);
        _pruneAt = Math.Max(256, ((_ranges?.Count ?? 0) + (_iterators?.Count ?? 0)) * 2);
    }

    private void SweepLive(bool keep)
    {
        _ranges?.RemoveAll(e =>
        {
            if (e.Range.TryGetTarget(out var r))
            {
                if (keep)
                {
                    r.KeepContainers();
                }
                return false;
            }
            e.Live.Unregister();
            return true;
        });
        _iterators?.RemoveAll(e =>
        {
            if (e.Iterator.TryGetTarget(out var it))
            {
                if (keep)
                {
                    it.KeepReference();
                }
                return false;
            }
            e.Live.Unregister();
            return true;
        });
    }

    // Frees the attribute entries of detached attribute nodes whose objects were collected (MutableDocument.ReleaseAttribute).
    private void SweepAttrs()
    {
        if (_attrObjects is not { Count: > 0 })
        {
            return;
        }
        List<ulong>? dead = null;
        foreach (var kv in _attrObjects)
        {
            if (!kv.Value.TryGetTarget(out _))
            {
                (dead ??= []).Add(kv.Key);
            }
        }
        if (dead is null)
        {
            return;
        }
        foreach (ulong key in dead)
        {
            _attrObjects.Remove(key);
        }
    }
}
