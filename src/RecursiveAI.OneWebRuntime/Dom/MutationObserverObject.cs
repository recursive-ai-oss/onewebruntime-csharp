using OneMutationObserverInit = RecursiveAI.OneHtml.Mutation.MutationObserverInit;
using OneMutationRecord = RecursiveAI.OneHtml.Mutation.MutationRecord;
using OneMutationObserver = RecursiveAI.OneHtml.Mutation.MutationObserver;
using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>One record of a <c>OneMutationObserver</c> (DOM §4.3.3) with its nodes as platform objects.</summary>
internal sealed class MutationRecordObject : PlatformObject
{
    internal MutationRecordObject(DomHost host, OneMutationRecord record)
    {
        Type = record.TypeName;
        Target = host.Wrap(record.Target)!;
        AddedNodes = WrapAll(host, record.AddedNodes);
        RemovedNodes = WrapAll(host, record.RemovedNodes);
        PreviousSibling = host.Wrap(record.PreviousSibling);
        NextSibling = host.Wrap(record.NextSibling);
        AttributeName = record.AttributeName;
        AttributeNamespace = record.AttributeNamespace;
        OldValue = record.OldValue;
    }

    /// <summary><c>type</c>: <c>attributes</c>, <c>characterData</c> or <c>childList</c>.</summary>
    public string Type { get; }

    /// <summary><c>target</c>.</summary>
    public NodeObject Target { get; }

    /// <summary><c>addedNodes</c>.</summary>
    public IReadOnlyList<NodeObject> AddedNodes { get; }

    /// <summary><c>removedNodes</c>.</summary>
    public IReadOnlyList<NodeObject> RemovedNodes { get; }

    /// <summary><c>previousSibling</c>.</summary>
    public NodeObject? PreviousSibling { get; }

    /// <summary><c>nextSibling</c>.</summary>
    public NodeObject? NextSibling { get; }

    /// <summary><c>attributeName</c>.</summary>
    public string? AttributeName { get; }

    /// <summary><c>attributeNamespace</c>.</summary>
    public string? AttributeNamespace { get; }

    /// <summary><c>oldValue</c>.</summary>
    public string? OldValue { get; }

    private static List<NodeObject> WrapAll(DomHost host, IReadOnlyList<MutableNode> nodes)
    {
        var list = new List<NodeObject>(nodes.Count);
        foreach (var n in nodes)
        {
            list.Add(host.Wrap(n)!);
        }
        return list;
    }
}

/// <summary>
/// A <c>OneMutationObserver</c> (DOM §4.3.2) over the mutable layer's. The callback runs when the host calls
/// <c>MutableDocument.NotifyMutationObservers</c>, which the event loop does at each microtask checkpoint.
/// </summary>
internal sealed class MutationObserverObject : PlatformObject
{
    private readonly DomHost _host;
    private readonly OneMutationObserver _inner;

    /// <summary><c>new OneMutationObserver(callback)</c>.</summary>
    public MutationObserverObject(DomHost host, Action<IReadOnlyList<MutationRecordObject>, MutationObserverObject> callback)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(callback);
        _host = host;
        _inner = new OneMutationObserver((records, _) => callback(Convert(records), this));
    }

    /// <summary><c>observe(target, options)</c>.</summary>
    /// <exception cref="ArgumentException">The platform's TypeError for options that watch nothing.</exception>
    public void Observe(NodeObject target, OneMutationObserverInit options)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        NodeObject.Run(() => _inner.Observe(target.Node, options));
    }

    /// <summary><c>disconnect()</c>.</summary>
    public void Disconnect() => _inner.Disconnect();

    /// <summary><c>takeRecords()</c>.</summary>
    public IReadOnlyList<MutationRecordObject> TakeRecords() => Convert(_inner.TakeRecords());

    private List<MutationRecordObject> Convert(IReadOnlyList<OneMutationRecord> records)
    {
        var list = new List<MutationRecordObject>(records.Count);
        foreach (var r in records)
        {
            list.Add(new MutationRecordObject(_host, r));
        }
        return list;
    }
}
