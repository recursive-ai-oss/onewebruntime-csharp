using System;
using System.Collections.Generic;
using OneMutationObserver = RecursiveAI.OneHtml.Mutation.MutationObserver;
using OneMutationObserverInit = RecursiveAI.OneHtml.Mutation.MutationObserverInit;
using OneMutationRecord = RecursiveAI.OneHtml.Mutation.MutationRecord;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>
/// The behaviour of <c>MutationObserver</c> (DOM §4.3.2) over the mutable layer's. The callback runs when the host calls
/// <c>MutableDocument.NotifyMutationObservers</c>, which the event loop does at each microtask checkpoint.
/// </summary>
public partial class MutationObserver
{
    private MutationCallback _callback = null!;
    private OneMutationObserver? _inner;
    private DomHost? _host;

    private partial void Construct(MutationCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _callback = callback;
    }

    // The inner observer is made on the first observe, when the document is known.
    private OneMutationObserver Inner(DomHost host)
    {
        _host ??= host;
        return _inner ??= new OneMutationObserver((records, _) => _callback(Convert(records), this));
    }

    /// <summary>Implements <c>observe(target, options)</c>.</summary>
    /// <exception cref="ArgumentException">The platform's TypeError for options that watch nothing.</exception>
    public virtual partial void Observe(Node target, MutationObserverInit? options)
    {
        ArgumentNullException.ThrowIfNull(target);
        var o = options ?? new MutationObserverInit();
        var init = new OneMutationObserverInit
        {
            ChildList = o.ChildList,
            Attributes = o.Attributes,
            CharacterData = o.CharacterData,
            Subtree = o.Subtree,
            AttributeOldValue = o.AttributeOldValue,
            CharacterDataOldValue = o.CharacterDataOldValue,
            AttributeFilter = o.AttributeFilter,
        };
        var inner = Inner(target.Ctx);
        Node.Run(() => inner.Observe(target.MNode, init));
    }

    /// <summary>Implements <c>disconnect()</c>.</summary>
    public virtual partial void Disconnect() => _inner?.Disconnect();

    /// <summary>Implements <c>takeRecords()</c>.</summary>
    public virtual partial IReadOnlyList<MutationRecord> TakeRecords() => _inner is null ? [] : Convert(_inner.TakeRecords());

    private List<MutationRecord> Convert(IReadOnlyList<OneMutationRecord> records)
    {
        var list = new List<MutationRecord>(records.Count);
        foreach (var r in records)
        {
            list.Add(new MutationRecordImpl(_host!, r));
        }
        return list;
    }
}

/// <summary>One record of a <c>MutationObserver</c> (DOM §4.3.3) with its nodes as platform objects.</summary>
internal sealed class MutationRecordImpl : MutationRecord
{
    private readonly NodeList _added;
    private readonly NodeList _removed;

    internal MutationRecordImpl(DomHost host, OneMutationRecord record)
    {
        Type = record.TypeName;
        Target = host.Wrap(record.Target)!;
        _added = Wrap(host, record.AddedNodes);
        _removed = Wrap(host, record.RemovedNodes);
        PreviousSibling = host.Wrap(record.PreviousSibling);
        NextSibling = host.Wrap(record.NextSibling);
        AttributeName = record.AttributeName;
        AttributeNamespace = record.AttributeNamespace;
        OldValue = record.OldValue;
    }

    private static StaticNodeList Wrap(DomHost host, IReadOnlyList<MutableNode> nodes)
    {
        var list = new List<Node>(nodes.Count);
        foreach (var n in nodes)
        {
            list.Add(host.Wrap(n)!);
        }
        return new StaticNodeList(list);
    }

    /// <summary>Implements <c>type</c>: <c>attributes</c>, <c>characterData</c> or <c>childList</c>.</summary>
    public override string Type { get; }

    /// <summary>Implements <c>target</c>.</summary>
    public override Node Target { get; }

    /// <summary>Implements <c>addedNodes</c>.</summary>
    public override NodeList AddedNodes => _added;

    /// <summary>Implements <c>removedNodes</c>.</summary>
    public override NodeList RemovedNodes => _removed;

    /// <summary>Implements <c>previousSibling</c>.</summary>
    public override Node? PreviousSibling { get; }

    /// <summary>Implements <c>nextSibling</c>.</summary>
    public override Node? NextSibling { get; }

    /// <summary>Implements <c>attributeName</c>.</summary>
    public override string? AttributeName { get; }

    /// <summary>Implements <c>attributeNamespace</c>.</summary>
    public override string? AttributeNamespace { get; }

    /// <summary>Implements <c>oldValue</c>.</summary>
    public override string? OldValue { get; }
}
