using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>An element object of a node nothing customized.</summary>
internal sealed class PlainElement : HTMLElement
{
    public PlainElement()
    {
    }
}

/// <summary>A <c>form</c> element object.</summary>
internal sealed class TestForm : HTMLFormElement
{
    public TestForm()
    {
    }
}

/// <summary>A shadow root object.</summary>
internal sealed class TestShadowRoot : ShadowRoot
{
    public TestShadowRoot()
    {
    }
}

/// <summary>A static node list.</summary>
internal sealed class TestNodeList : NodeList
{
    public TestNodeList(IReadOnlyList<MutableNode> nodes) => Nodes = nodes;

    public IReadOnlyList<MutableNode> Nodes { get; }
}

/// <summary>A microtask queue that runs on demand.</summary>
internal sealed class TestMicrotasks : IMicrotasks
{
    private readonly Queue<Action> _queue = new();

    public bool IsEmpty => _queue.Count == 0;

    public bool IsPerformingCheckpoint { get; private set; }

    public int Count => _queue.Count;

    public void Enqueue(Action steps) => _queue.Enqueue(steps);

    public void PerformCheckpoint()
    {
        if (IsPerformingCheckpoint)
        {
            return;
        }

        IsPerformingCheckpoint = true;
        try
        {
            while (_queue.Count > 0)
            {
                _queue.Dequeue()();
            }
        }
        finally
        {
            IsPerformingCheckpoint = false;
        }
    }
}

/// <summary>
/// The DOM behaviour custom elements need, reduced to what the tests exercise: one object per element node, a shared event log, and
/// nothing else of the DOM.
/// </summary>
internal sealed class TestDom : IDomBridge
{
    private readonly Dictionary<ulong, HTMLElement> _objects = [];
    private readonly ConditionalWeakTable<HTMLElement, object> _nodes = new();

    public TestDom(string html)
    {
        Document = MutableDocument.Parse(html);
        Microtasks = new TestMicrotasks();
        Reported = [];
        Host = new CustomElementsHost(Document, this, Microtasks, new WebHost { Console = Console });
        Host.ExceptionReporter = Reported.Add;
    }

    public MutableDocument Document { get; }

    public TestMicrotasks Microtasks { get; }

    public CustomElementsHost Host { get; }

    public RecordingConsole Console { get; } = new();

    public List<Exception> Reported { get; }

    public List<string> Fired { get; } = [];

    public bool CancelEvents { get; set; }

    public RecursiveAI.OneWebRuntime.Html.CustomElementRegistry Registry => Host.Registry;

    public MutableNode Find(string id) => Document.Root.GetElementById(id);

    public HTMLElement? TryGetElement(MutableNode node) => _objects.GetValueOrDefault(node.Key);

    public HTMLElement GetElement(MutableNode node)
    {
        if (_objects.TryGetValue(node.Key, out var existing))
        {
            return existing;
        }

        HTMLElement created = node.LocalName == "form" ? new TestForm() : new PlainElement();
        created.CustomElementsHost = Host;
        Bind(created, node);
        return created;
    }

    public void Bind(HTMLElement element, MutableNode node)
    {
        _objects[node.Key] = element;
        _nodes.AddOrUpdate(element, node);
    }

    public MutableNode NodeOf(RecursiveAI.OneWebRuntime.Dom.Node node) =>
        node is HTMLElement e && _nodes.TryGetValue(e, out var n) ? (MutableNode)n : throw new InvalidOperationException("No node for " + node);

    public RecursiveAI.OneWebRuntime.Dom.Node? Wrap(MutableNode node)
    {
        if (node.IsNull)
        {
            return null;
        }

        if (node.Kind == NodeKind.ShadowRoot)
        {
            var shadow = new TestShadowRoot();
            return shadow;
        }

        return GetElement(node);
    }

    public NodeList CreateNodeList(IReadOnlyList<MutableNode> nodes) => new TestNodeList(nodes);

    public bool FireEvent(RecursiveAI.OneWebRuntime.Dom.Node target, string type, bool bubbles, bool cancelable)
    {
        Fired.Add(type + "@" + NodeOf(target).GetAttribute("id"));
        return !(CancelEvents && cancelable);
    }

    /// <summary>Runs <paramref name="action"/> in the <c>[CEReactions]</c> bracket, as a generated binding would.</summary>
    public void Reactions(Action action)
    {
        using (Host.EnterReactions())
        {
            action();
        }
    }
}
