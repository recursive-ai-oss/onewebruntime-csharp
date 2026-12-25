using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Dom;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

internal enum ChangeKind : byte
{
    Inserted,
    Removed,
    Moved,
    Attribute,
}

/// <summary>One change that can alter the members of a live list: a node that came, left or moved, or an attribute that can decide membership.</summary>
internal readonly record struct Change(ChangeKind Kind, MutableNode Node, bool IsElement, string LocalName, string? Attribute, string? OldValue, string? NewValue);

/// <summary>
/// The recent changes of a document's trees, as far as live lists care. A list notes where the log ended when it was made and, at its next read,
/// asks only about the changes since, so that changes of text, of other attributes and of other parts of the tree cause no new walk. Nothing is
/// recorded until the first list of the document is read, and a change costs one entry, however many lists there are.
/// </summary>
/// <remarks>
/// It is registered before every other hook of the runtime, so that a list read while a change is still running its steps (a frame's unload
/// script) already finds the change here. Threading: event-loop thread only.
/// </remarks>
internal sealed class ChangeLog : MutationHooks
{
    /// <summary>How many changes are kept; a list that has not been read for longer is made again.</summary>
    internal const int Capacity = 1024;

    private Change[]? _entries;
    private long _end;
    private long _start;

    /// <summary>The number of changes recorded so far.</summary>
    internal long End => _end;

    /// <summary>Starts recording, if nothing has yet.</summary>
    internal void Activate() => _entries ??= new Change[Capacity];

    /// <summary>Whether every change since <paramref name="seen"/> is still here.</summary>
    internal bool Holds(long seen) => seen >= _start && _end - seen <= Capacity;

    internal ref readonly Change this[long sequence] => ref _entries![sequence % Capacity];

    /// <summary>For an edit the hooks are not told about: every list is made again.</summary>
    internal void Reset() => _start = ++_end;

    private void Add(in Change change) => _entries![_end++ % Capacity] = change;

    private void Add(ChangeKind kind, MutableNode node)
    {
        bool element = node.Kind == NodeKind.Element;
        Add(new Change(kind, node, element, element ? node.LocalName : string.Empty, null, null, null));
    }

    public override void InsertionSteps(MutableNode inserted)
    {
        if (_entries is not null)
        {
            Add(ChangeKind.Inserted, inserted);
        }
    }

    public override void RemovingSteps(MutableNode removed, MutableNode oldParent)
    {
        // The whole subtree is recorded at the call for its root (the one with a parent), before the steps of any node in it run.
        if (_entries is null || oldParent.IsNull)
        {
            return;
        }

        for (var n = removed; !n.IsNull; n = DomHost.NextInTree(n, removed))
        {
            Add(ChangeKind.Removed, n);
        }
    }

    public override void MovingSteps(MutableNode moved, MutableNode oldParent)
    {
        if (_entries is not null)
        {
            Add(ChangeKind.Moved, moved);
        }
    }

    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        // The attributes that decide the membership of any list; a list may name no other.
        if (_entries is null || localName is not ("class" or "id" or "name" or "href" or "form" or "type"))
        {
            return;
        }

        bool id = localName == "id";
        Add(new Change(ChangeKind.Attribute, element, true, element.LocalName, localName, id ? oldValue : null, id ? value : null));
    }
}

/// <summary>What a live list knows about its members, to tell whether a change can alter them.</summary>
internal interface ILiveMembers
{
    bool Affects(in Change change);
}

/// <summary>Whether what a live list made of the tree is still right.</summary>
internal struct Freshness
{
    // Each document counts its own changes, and a list's root may move to another one.
    private MutableDocument? _document;
    private QuirksMode _mode;
    private long _version;
    private long _seen;
    private int _cost;

    /// <summary>Notes that the list is about to be made from the tree as it is now.</summary>
    internal void Begin(DomHost ctx)
    {
        ctx.Changes.Activate();
        _document = ctx.Document;
        _mode = _document.Mode;
        _version = _document.TreeVersion;
        _seen = ctx.Changes.End;
        _cost = 0;
    }

    /// <summary>Notes how many nodes making the list visited: past as many changes, walking again is cheaper than looking at them.</summary>
    internal void Made(int visited) => _cost = visited;

    /// <summary>Whether no change since the list was made or last asked can have altered it.</summary>
    internal bool IsCurrent<T>(DomHost ctx, T members)
        where T : class, ILiveMembers
    {
        var document = ctx.Document;
        if (_document != document || _mode != document.Mode)
        {
            return false;
        }

        var log = ctx.Changes;
        long version = document.TreeVersion;
        long end = log.End;
        if (version == _version && end == _seen)
        {
            return true;
        }

        if (!log.Holds(_seen) || end - _seen > Math.Max(_cost, 64))
        {
            return false;
        }

        for (long i = _seen; i < end; i++)
        {
            if (members.Affects(log[i]))
            {
                return false;
            }
        }

        _version = version;
        _seen = end;
        return true;
    }

    /// <summary>The coarse test, for lists whose members can change without a change the log records: any change of the tree makes them again.</summary>
    internal readonly bool IsSameTree(DomHost ctx) => _document == ctx.Document && _version == ctx.Document.TreeVersion;
}

/// <summary>Finds a node among the members of a list, without a search of a long one each time.</summary>
internal struct MemberKeys
{
    private HashSet<ulong>? _keys;
    private bool _filled;

    internal void Clear() => _filled = false;

    internal bool Contains(List<MutableNode> members, MutableNode node)
    {
        ulong key = node.Key;
        if (members.Count <= 8)
        {
            foreach (var m in members)
            {
                if (m.Key == key)
                {
                    return true;
                }
            }

            return false;
        }

        if (!_filled)
        {
            (_keys ??= []).Clear();
            foreach (var m in members)
            {
                _keys.Add(m.Key);
            }

            _filled = true;
        }

        return _keys!.Contains(key);
    }
}
