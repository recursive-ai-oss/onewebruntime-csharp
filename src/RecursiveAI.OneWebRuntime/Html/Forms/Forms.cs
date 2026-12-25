using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
            // The first element of the label's tree with that id. A document and a shadow root keep a table of ids; an element at the root of
            // a detached tree is a candidate itself.
            var target = root.Kind == NodeKind.Element && root.GetAttribute("id") == forAttr && forAttr.Length > 0 ? root : root.GetElementById(forAttr);
            return !target.IsNull && label.Ctx.Wrap(target) is HTMLElement found && IsLabelable(found) ? found : null;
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
    public static NodeList Labels(HTMLElement control) => s_labelLists.GetValue(control, static c => LabelsList((HTMLElement)c));

    // HTML gives each element one list, the same object on every read.
    private static readonly ConditionalWeakTable<Node, NodeList> s_labelLists = [];

    private static ComputedNodeList LabelsList(HTMLElement control) => new(control, () =>
    {
        var list = new List<Node>();
        foreach (MutableNode n in LabelElements(control.Ctx, control.MNode.GetRootNode()))
        {
            if (control.Ctx.Wrap(n) is HTMLLabelElement l && ReferenceEquals(LabeledControl(l), control))
            {
                list.Add(l);
            }
        }
        return list;
    });

    // One live collection for each tree that has been asked about, gone with the tree's root.
    private static readonly ConditionalWeakTable<Node, LiveElementCollection> s_labels = [];

    /// <summary>
    /// The HTML <c>label</c> elements of the tree under <paramref name="root"/>, the root included, in tree order. The list is the document's
    /// live collection, which walks the tree again only after nodes were inserted or removed.
    /// </summary>
    public static IEnumerable<MutableNode> LabelElements(DomHost ctx, MutableNode root)
    {
        if (IsHtml(root) && root.LocalName == "label")
        {
            yield return root;
        }

        Node key = ctx.Wrap(root)!;
        // A root that moved to another document keeps its object but is another node there.
        if (!s_labels.TryGetValue(key, out LiveElementCollection? labels) || !labels.Root.Equals(root))
        {
            labels = root.GetElementsByTagNameNS("http://www.w3.org/1999/xhtml", "label");
            s_labels.AddOrUpdate(key, labels);
        }

        for (int i = 0; i < labels.Count; i++)
        {
            yield return labels[i];
        }
    }
}

/// <summary>
/// A live <c>NodeList</c> computed from the tree, recomputed when the tree version of the owner's document changes or the owner moves to
/// another document.
/// </summary>
internal sealed class ComputedNodeList(Node owner, Func<List<Node>> compute) : NodeList
{
    private List<Node> _items = [];
    private MutableDocument? _document;
    private long _version;

    private List<Node> Items
    {
        get
        {
            MutableDocument document = owner.Ctx.Document;
            if (_document != document || _version != document.TreeVersion)
            {
                _items = compute();
                _document = document;
                _version = document.TreeVersion;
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
    internal virtual List<Element> Items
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

/// <summary>
/// Which changes can alter the controls of a form (HTML §4.10.18.3): a listed element or a form coming, leaving or moving, a change of a
/// <c>form</c> or <c>type</c> attribute of a listed element, and anything that gives or takes the form's id, which <c>form</c> attributes name.
/// </summary>
internal sealed class FormMembers(HTMLFormElement form, bool images) : ILiveMembers
{
    private Freshness _freshness;

    /// <summary>Whether what was made of the form's controls still holds; if not, it must be made again now.</summary>
    internal bool IsCurrent()
    {
        var ctx = form.Ctx;
        // In a shadow or detached tree the controls' owners can change with the shadow host, which is outside the tree; and a custom element
        // can become a listed one without the tree changing. Any change counts then.
        bool coarse = ctx.FormAssociatedDefined || form.MNode.GetRootNode() != ctx.Document.Root;
        if (coarse ? _freshness.IsSameTree(ctx) : _freshness.IsCurrent(ctx, this))
        {
            return true;
        }
        _freshness.Begin(ctx);
        _freshness.Made(int.MaxValue);
        return false;
    }

    bool ILiveMembers.Affects(in Change change)
    {
        if (!change.IsElement)
        {
            return false;
        }
        var self = form.MNode;
        if (change.Kind == ChangeKind.Attribute)
        {
            return change.Attribute switch
            {
                "id" => change.Node == self || (self.GetAttribute("id") is { Length: > 0 } own && (change.OldValue == own || change.NewValue == own)),
                "form" or "type" => Forms.IsListedName(change.LocalName),
                _ => false,
            };
        }
        return Forms.IsListedName(change.LocalName) || change.LocalName == "form" || (images && change.LocalName == "img")
            || (self.GetAttribute("id") is { Length: > 0 } id && (change.Node.IsStale || change.Node.GetAttribute("id") == id));
    }
}

internal sealed class FormElementList(HTMLFormElement form, Func<List<Element>> compute) : ComputedHtmlCollection(form.Ctx, compute)
{
    private readonly Func<List<Element>> _compute = compute;
    private readonly FormMembers _members = new(form, images: false);
    private List<Element> _controls = [];

    internal int Walks { get; private set; }

    internal override List<Element> Items
    {
        get
        {
            if (!_members.IsCurrent())
            {
                _controls = _compute();
                Walks++;
            }
            return _controls;
        }
    }
}

/// <summary>The form's <c>elements</c> collection (HTML §4.10.3 <c>HTMLFormControlsCollection</c>).</summary>
internal sealed class FormControlsCollection : HTMLFormControlsCollection
{
    private readonly FormElementList _inner;

    internal FormControlsCollection(HTMLFormElement form, Func<List<Element>> compute) => _inner = new FormElementList(form, compute);

    /// <summary>How many times the tree was walked; for tests.</summary>
    internal int Walks => _inner.Walks;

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
            _ => new Union<RadioNodeList, Element>(new RadioNodeListImpl(() => Items.FindAll(e => e.GetAttribute("id") == name || e.GetAttribute("name") == name))),
        };
    }
}

/// <summary>A <c>RadioNodeList</c> (HTML §4.10.3): the controls with one name, with a <c>value</c> over the checked radio button.</summary>
internal sealed class RadioNodeListImpl(Func<List<Element>> matches) : RadioNodeList
{
    private List<Node> Matches() => [.. matches()];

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
