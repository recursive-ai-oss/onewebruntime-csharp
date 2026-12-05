using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Dom;

// Documents beyond the page's own (DOM DOMImplementation, cloned documents) and attribute node objects.
internal sealed partial class DomHost
{
    private Dictionary<ulong, WeakReference<AttrImpl>>? _attrObjects;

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
        if (_loop is { } loop)
        {
            sibling.AttachLoop(loop, _scriptStackIsEmpty);
            document.MutationObserverMicrotaskRequested = () => loop.QueueMicrotask(document.NotifyMutationObservers);
            document.MutationObserverExceptionReporter = e => loop.ReportException(ErrorReport.FromException(e));
            loop.AddCommitParticipant(new CommitParticipant(document));
        }
        return sibling;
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
