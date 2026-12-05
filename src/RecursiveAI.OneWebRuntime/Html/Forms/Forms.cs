using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Node = RecursiveAI.OneWebRuntime.Dom.Node;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Shared algorithms of HTML §4.10: which elements are form-associated, labelable or submittable, the form owner, disabled state and labels.</summary>
internal static class Forms
{
    /// <summary>Whether the element's local name is one of the listed form-associated elements (HTML §4.10.? "listed elements").</summary>
    public static bool IsListedName(string local) => local is "button" or "fieldset" or "input" or "object" or "output" or "select" or "textarea";

    private static bool IsHtml(MutableNode n) => n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html;

    /// <summary>Listed elements: the built-in ones and form-associated custom elements.</summary>
    public static bool IsListed(HTMLElement e) => IsListedName(e.LocalName) || e.IsFormAssociatedCustomElement;

    /// <summary>Submittable elements (HTML §4.10.? "submittable elements").</summary>
    public static bool IsSubmittable(HTMLElement e) => e.LocalName is "button" or "input" or "select" or "textarea" || e.IsFormAssociatedCustomElement;

    /// <summary>Labelable elements (HTML §4.10.? "labelable elements").</summary>
    public static bool IsLabelable(HTMLElement e) => e.LocalName switch
    {
        "button" or "meter" or "output" or "progress" or "select" or "textarea" => true,
        "input" => !string.Equals(e.GetAttribute("type"), "hidden", StringComparison.OrdinalIgnoreCase),
        _ => e.IsFormAssociatedCustomElement,
    };

    /// <summary>The form owner of a form-associated element (HTML §4.10.18.3): the <c>form</c> attribute's target in its tree, else the nearest form ancestor.</summary>
    public static HTMLFormElement? FormOwner(HTMLElement e)
    {
        if (!IsListed(e) && e.LocalName is not ("label" or "img"))
        {
            return null;
        }
        var n = e.MNode;
        // Built-in listed elements: the library implements HTML §4.10.18.3 (connected-only form attribute, reference targets).
        if (IsListedName(e.LocalName) && IsHtml(n))
        {
            var owner = n.FormOwner;
            return owner.IsNull ? null : e.Ctx.Wrap(owner) as HTMLFormElement;
        }
        var attr = n.GetAttribute("form");
        // HTML §4.10.18.3 "reset the form owner": the form attribute counts only while the element is connected; otherwise the nearest ancestor form.
        if (attr is not null && n.IsConnected)
        {
            if (attr.Length == 0)
            {
                return null;
            }
            var root = n.GetRootNode();
            for (var c = root; !c.IsNull; c = DomHost.NextInTree(c, root))
            {
                if (c.Kind == NodeKind.Element && c.GetAttribute("id") == attr)
                {
                    return IsHtml(c) && c.LocalName == "form" ? e.Ctx.Wrap(c) as HTMLFormElement : null;
                }
            }
            return null;
        }
        for (var p = n.Parent; !p.IsNull; p = p.Parent)
        {
            if (IsHtml(p) && p.LocalName == "form")
            {
                return e.Ctx.Wrap(p) as HTMLFormElement;
            }
        }
        return null;
    }

    /// <summary>Whether a fieldset ancestor disables the node: a disabled fieldset disables its descendants except those in its first legend.</summary>
    public static bool IsDisabledByFieldset(MutableNode n)
    {
        var child = n;
        for (var p = n.Parent; !p.IsNull; child = p, p = p.Parent)
        {
            if (IsHtml(p) && p.LocalName == "fieldset" && p.HasAttribute("disabled"))
            {
                var firstLegend = default(MutableNode);
                for (var c = p.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    if (IsHtml(c) && c.LocalName == "legend")
                    {
                        firstLegend = c;
                        break;
                    }
                }
                if (firstLegend.IsNull || firstLegend != child)
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>The <c>datalist</c> ancestor test of "barred from constraint validation".</summary>
    public static bool HasDatalistAncestor(MutableNode n)
    {
        for (var p = n.Parent; !p.IsNull; p = p.Parent)
        {
            if (IsHtml(p) && p.LocalName == "datalist")
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The labeled control of a label (HTML §4.10.4): the <c>for</c> target if labelable, else the first labelable descendant.</summary>
    public static HTMLElement? LabeledControl(HTMLLabelElement label)
    {
        var forAttr = label.GetAttribute("for");
        if (forAttr is not null)
        {
            var root = label.MNode.GetRootNode();
            for (var n = root; !n.IsNull; n = DomHost.NextInTree(n, root))
            {
                if (n.Kind == NodeKind.Element && forAttr.Length > 0 && n.GetAttribute("id") == forAttr)
                {
                    return label.Ctx.Wrap(n) is HTMLElement h && IsLabelable(h) ? h : null;
                }
            }
            return null;
        }
        for (var n = DomHost.NextInTree(label.MNode, label.MNode); !n.IsNull; n = DomHost.NextInTree(n, label.MNode))
        {
            if (IsHtml(n) && label.Ctx.Wrap(n) is HTMLElement h && IsLabelable(h))
            {
                return h;
            }
        }
        return null;
    }

    /// <summary>The <c>labels</c> list of a labelable element: the label elements in its tree whose labeled control it is, in tree order.</summary>
    public static NodeList Labels(HTMLElement control) => new ComputedNodeList(control.Ctx, () =>
    {
        var list = new List<Node>();
        var root = control.MNode.GetRootNode();
        for (var n = root; !n.IsNull; n = DomHost.NextInTree(n, root))
        {
            if (IsHtml(n) && n.LocalName == "label" && control.Ctx.Wrap(n) is HTMLLabelElement l && ReferenceEquals(LabeledControl(l), control))
            {
                list.Add(l);
            }
        }
        return list;
    });
}

/// <summary>A live <c>NodeList</c> computed from the tree, recomputed when the document's tree version changes.</summary>
internal sealed class ComputedNodeList(DomHost ctx, Func<List<Node>> compute) : NodeList
{
    private List<Node> _items = [];
    private long _version = -1;

    private List<Node> Items
    {
        get
        {
            if (_version != ctx.Document.TreeVersion)
            {
                _items = compute();
                _version = ctx.Document.TreeVersion;
            }
            return _items;
        }
    }

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)Items.Count;

    /// <summary>Implements <c>item(index)</c>.</summary>
    public override Node? Item(uint index) => index < (uint)Items.Count ? Items[(int)index] : null;

    /// <inheritdoc/>
    public override IEnumerator<Node> GetEnumerator() => Items.GetEnumerator();
}

/// <summary>A live <c>HTMLCollection</c> computed from the tree (the form's <c>elements</c>, a select's <c>selectedOptions</c>, a datalist's <c>options</c>).</summary>
internal class ComputedHtmlCollection(DomHost ctx, Func<List<Element>> compute) : HTMLCollection
{
    private List<Element> _items = [];
    private long _version = -1;

    /// <summary>The current items, recomputed after a tree change.</summary>
    internal List<Element> Items
    {
        get
        {
            if (_version != ctx.Document.TreeVersion)
            {
                _items = compute();
                _version = ctx.Document.TreeVersion;
            }
            return _items;
        }
    }

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)Items.Count;

    /// <summary>Implements <c>item(index)</c>.</summary>
    public override Element? Item(uint index) => index < (uint)Items.Count ? Items[(int)index] : null;

    /// <summary>Implements <c>namedItem(name)</c>: the first element with that <c>id</c>, or <c>name</c> if it is an HTML element.</summary>
    public override Element? NamedItem(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0)
        {
            return null;
        }
        foreach (var e in Items)
        {
            if (e.GetAttribute("id") == name || e.GetAttribute("name") == name)
            {
                return e;
            }
        }
        return null;
    }
}

/// <summary>The form's <c>elements</c> collection (HTML §4.10.3 <c>HTMLFormControlsCollection</c>).</summary>
internal sealed class FormControlsCollection : HTMLFormControlsCollection
{
    private readonly ComputedHtmlCollection _inner;
    private readonly DomHost _ctx;

    internal FormControlsCollection(DomHost ctx, Func<List<Element>> compute)
    {
        _ctx = ctx;
        _inner = new ComputedHtmlCollection(ctx, compute);
    }

    /// <summary>The current items.</summary>
    internal List<Element> Items => _inner.Items;

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => _inner.Length;

    /// <summary>Implements <c>item(index)</c>.</summary>
    public override Element? Item(uint index) => _inner.Item(index);

    /// <summary>Implements <c>namedItem(name)</c> for the first match; use <see cref="GetNamed"/> for the radio list case.</summary>
    public override Element? NamedItem(string name) => _inner.NamedItem(name);

    /// <summary>
    /// The named getter of <c>HTMLFormControlsCollection</c>: null for no match, the element for one, a <see cref="RadioNodeList"/> for several
    /// (HTML §4.10.3).
    /// </summary>
    /// <param name="name">The id or name.</param>
    public Union<RadioNodeList, Element>? GetNamed(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0)
        {
            return null;
        }
        int count = 0;
        Element? first = null;
        foreach (var e in Items)
        {
            if (e.GetAttribute("id") == name || e.GetAttribute("name") == name)
            {
                first ??= e;
                count++;
            }
        }
        return count switch
        {
            0 => default(Union<RadioNodeList, Element>?),
            1 => new Union<RadioNodeList, Element>(first!),
            _ => new Union<RadioNodeList, Element>(new RadioNodeListImpl(_ctx, this, name)),
        };
    }
}

/// <summary>A <c>RadioNodeList</c> (HTML §4.10.3): the controls with one name, with a <c>value</c> over the checked radio button.</summary>
internal sealed class RadioNodeListImpl(DomHost ctx, FormControlsCollection source, string name) : RadioNodeList
{
    private List<Node> Matches()
    {
        _ = ctx;
        var list = new List<Node>();
        foreach (var e in source.Items)
        {
            if (e.GetAttribute("id") == name || e.GetAttribute("name") == name)
            {
                list.Add(e);
            }
        }
        return list;
    }

    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => (uint)Matches().Count;

    /// <summary>Implements <c>item(index)</c>.</summary>
    public override Node? Item(uint index)
    {
        var m = Matches();
        return index < (uint)m.Count ? m[(int)index] : null;
    }

    /// <inheritdoc/>
    public override IEnumerator<Node> GetEnumerator() => Matches().GetEnumerator();

    /// <summary>Implements <c>value</c> getter: the value of the first checked radio button, or the empty string.</summary>
    public override string Value
    {
        get
        {
            foreach (var n in Matches())
            {
                if (n is HTMLInputElement { Type: "radio", Checked: true } r)
                {
                    return r.Value;
                }
            }
            return string.Empty;
        }
        set
        {
            foreach (var n in Matches())
            {
                if (n is HTMLInputElement { Type: "radio" } r && r.Value == value)
                {
                    r.Checked = true;
                    return;
                }
            }
        }
    }
}
