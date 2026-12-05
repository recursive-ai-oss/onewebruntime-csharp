using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

public partial class HTMLSlotElement
{
    /// <summary>Implements <c>name</c>.</summary>
    protected virtual partial string NameCore
    {
        get => MNode.GetAttribute("name") ?? string.Empty;
        set => SetAttribute("name", value);
    }

    /// <summary>Implements <c>assignedNodes(options)</c>.</summary>
    public virtual partial IReadOnlyList<Node> AssignedNodes(AssignedNodesOptions? options) =>
        WrapAll(MNode.GetAssignedNodes(options?.Flatten ?? false));

    /// <summary>Implements <c>assignedElements(options)</c>.</summary>
    public virtual partial IReadOnlyList<Element> AssignedElements(AssignedNodesOptions? options)
    {
        var nodes = MNode.GetAssignedElements(options?.Flatten ?? false);
        var list = new List<Element>(nodes.Count);
        foreach (var n in nodes)
        {
            list.Add((Element)Ctx.Wrap(n)!);
        }
        return list;
    }

    /// <summary>Implements <c>assign(...nodes)</c> (manual slot assignment).</summary>
    public virtual partial void Assign(params IReadOnlyList<Union<Element, Text>> nodes)
    {
        var list = new MutableNode[nodes.Count];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = nodes[i].Is1 ? nodes[i].As1().MNode : nodes[i].As2().MNode;
        }
        Run(() => MNode.Assign(list));
    }

    private List<Node> WrapAll(IReadOnlyList<MutableNode> nodes)
    {
        var list = new List<Node>(nodes.Count);
        foreach (var n in nodes)
        {
            list.Add(Ctx.Wrap(n)!);
        }
        return list;
    }
}

public partial class HTMLTemplateElement
{
    /// <summary>Implements <c>content</c>: the template contents owner's fragment.</summary>
    public virtual partial DocumentFragment Content => (DocumentFragment)Ctx.Wrap(MNode.TemplateContent)!;
}

public partial class HTMLElement
{
    private DomStringMapImpl? _dataset;

    /// <summary>Implements <c>dataset</c>: one map per element.</summary>
    public virtual partial DOMStringMap Dataset => _dataset ??= new DomStringMapImpl(this);
}
