using System;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Node = RecursiveAI.OneWebRuntime.Dom.Node;
using Document = RecursiveAI.OneWebRuntime.Dom.Document;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The <c>select</c> element (HTML §4.10.7): its list of options, selectedness and constraint validation.</summary>
public partial class HTMLSelectElement
{
    private string _customValidity = string.Empty;
    private bool _needsNormalize = true;
    private HTMLOptionsCollection? _options;
    private HTMLCollection? _selectedOptions;

    private LiveHtmlCollection? _optionList;

    /// <summary>The list of options (HTML §4.10.7): <c>option</c> children and <c>option</c> children of <c>optgroup</c> children, in tree order.</summary>
    internal List<HTMLOptionElement> OptionList()
    {
        // Walked each time: the selectedness algorithm asks while an insertion is still running its steps.
        var members = WalkOptions();
        var list = new List<HTMLOptionElement>(members.Count);
        foreach (var n in members)
        {
            list.Add((HTMLOptionElement)Ctx.Wrap(n)!);
        }
        return list;
    }

    // For script, which asks a select for its length and items again and again: kept until a change can alter it.
    internal LiveHtmlCollection OptionNodes => _optionList ??= LiveHtmlCollection.ForComputed(this, WalkOptions, IsOption);

    private List<MutableNode> WalkOptions()
    {
        var list = new List<MutableNode>();
        for (var c = MNode.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsHtmlNamed(c, "option"))
            {
                list.Add(c);
            }
            else if (IsHtmlNamed(c, "optgroup"))
            {
                for (var g = c.FirstChild; !g.IsNull; g = g.NextSibling)
                {
                    if (IsHtmlNamed(g, "option"))
                    {
                        list.Add(g);
                    }
                }
            }
        }
        return list;
    }

    private bool IsOption(MutableNode n)
    {
        var parent = n.Parent;
        return IsHtmlNamed(n, "option") && (parent == MNode || (!parent.IsNull && parent.Parent == MNode && IsHtmlNamed(parent, "optgroup")));
    }

    private static bool IsHtmlNamed(MutableNode n, string name) => n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName == name;

    private int DisplaySize
    {
        get
        {
            long? size = Reflect.ParseInteger(GetAttribute("size"));
            return size is > 0 and <= int.MaxValue ? (int)size : HasAttribute("multiple") ? 4 : 1;
        }
    }

    /// <summary>HTML §4.10.7 "selectedness setting algorithm": keeps one option selected in a drop-down and one at most.</summary>
    internal void NormalizeSelectedness()
    {
        if (!_needsNormalize)
        {
            return;
        }
        _needsNormalize = false;
        if (HasAttribute("multiple") || DisplaySize != 1)
        {
            return;
        }
        var options = OptionList();
        int last = -1;
        for (int i = 0; i < options.Count; i++)
        {
            if (options[i].RawSelected)
            {
                last = i;
            }
        }
        if (last >= 0)
        {
            for (int i = 0; i < last; i++)
            {
                if (options[i].RawSelected)
                {
                    options[i].SelectednessOverride = false;
                }
            }
            return;
        }
        foreach (var o in options)
        {
            if (!o.IsOptionDisabled)
            {
                o.SelectednessOverride = true;
                return;
            }
        }
    }

    /// <summary>Called when options came or went or an attribute that decides the selectedness setting algorithm changed: it runs again at the next read.</summary>
    internal void SelectednessChanged() => _needsNormalize = true;

    // Takes the options the user chose in the renderer into the element, before the page's listeners see `input` and `change`.
    internal void PullSelectedness()
    {
        if (Ctx.CreatedInputLayout is not { } layout)
        {
            return;
        }
        foreach (HTMLOptionElement o in OptionList())
        {
            if (layout.IsOptionSelected(o.MNode) is bool selected && selected != o.RawSelected)
            {
                o.SelectednessOverride = selected;
                o.DirtySelectedness = true;
            }
        }
        MirrorSelectedness();
    }

    // What script set on an option before it joined a list could not reach the renderer then: it goes now. Without this the renderer goes by
    // the `selected` attribute, and the user's next choice in the list takes the option's selectedness away. A renderer that does not exist
    // yet reads the document's form state instead.
    internal void PushInsertedSelectedness(HTMLOptionElement inserted)
    {
        if (HasAttribute("multiple") && inserted.SelectednessOverride is { } selected)
        {
            var node = inserted.MNode;
            Run(() => node.Checked = selected);
            Ctx.CreatedInputLayout?.SetOptionSelected(node, selected);
        }
    }

    // What script set is part of how the control is drawn: tell the renderer's page (HTML §4.10.7), if one draws this document yet. A multiple
    // select has no single index to give, so each option's selectedness goes by itself.
    internal void PushSelectedIndex()
    {
        MirrorSelectedness();
        if (Ctx.CreatedInputLayout is not { } layout)
        {
            return;
        }

        if (!HasAttribute("multiple"))
        {
            layout.SetSelectedIndex(MNode, SelectedIndexCore);
            return;
        }

        foreach (HTMLOptionElement o in OptionList())
        {
            layout.SetOptionSelected(o.MNode, o.RawSelected);
        }
    }

    // HTML §4.10.10 selectedness is one fact: selectors (:checked, Selectors §14) and the accessibility tree read OneHtml's form state, so what script
    // set here is mirrored there. Deselections go first so selecting one option does not undo the others' mirror in a different order.
    private void MirrorSelectedness()
    {
        var options = OptionList();
        NormalizeSelectedness();
        foreach (var o in options)
        {
            if (!o.RawSelected && o.MNode.Checked)
            {
                var node = o.MNode;
                Run(() => node.Checked = false);
            }
        }
        foreach (var o in options)
        {
            if (o.RawSelected && !o.MNode.Checked)
            {
                var node = o.MNode;
                Run(() => node.Checked = true);
            }
        }
    }

    /// <summary>Implements <c>type</c>: <c>select-one</c> or <c>select-multiple</c>.</summary>
    public virtual partial string Type => HasAttribute("multiple") ? "select-multiple" : "select-one";

    /// <summary>Implements <c>form</c>.</summary>
    public virtual partial HTMLFormElement? Form => Forms.FormOwner(this);

    /// <summary>Implements <c>options</c>: one live collection.</summary>
    public virtual partial HTMLOptionsCollection Options => _options ??= new OptionsCollection(this);

    /// <summary>Implements <c>length</c>: the number of options; setting grows with empty options or shrinks from the end.</summary>
    protected virtual partial uint LengthCore
    {
        get => (uint)OptionNodes.Items.Count;
        set
        {
            var options = OptionList();
            if (value > 100_000)
            {
                return;
            }
            if (value > options.Count)
            {
                for (int i = options.Count; i < value; i++)
                {
                    AppendChild(NodeDocument.CreateElement("option", null));
                }
            }
            else
            {
                for (int i = options.Count - 1; i >= (int)value; i--)
                {
                    options[i].Remove();
                }
            }
        }
    }

    /// <summary>Implements <c>item(index)</c>.</summary>
    public virtual partial HTMLOptionElement? Item(uint index)
    {
        var o = OptionNodes.Items;
        return index < (uint)o.Count ? (HTMLOptionElement)Ctx.Wrap(o[(int)index])! : null;
    }

    /// <summary>Implements <c>namedItem(name)</c>.</summary>
    public virtual partial HTMLOptionElement? NamedItem(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0)
        {
            return null;
        }
        foreach (var o in OptionNodes.Items)
        {
            if (o.GetAttribute("id") == name || o.GetAttribute("name") == name)
            {
                return (HTMLOptionElement)Ctx.Wrap(o)!;
            }
        }
        return null;
    }

    /// <summary>Implements <c>add(element, before)</c> (HTML §4.10.7).</summary>
    /// <exception cref="DomException"><c>HierarchyRequestError</c> when the element contains the select; <c>NotFoundError</c> when <paramref name="before"/> is not a descendant.</exception>
    protected virtual partial void AddCore(Union<HTMLOptionElement, HTMLOptGroupElement> element, Union<HTMLElement, int>? before)
    {
        Element el = element.Is1 ? element.As1() : element.As2();
        if (el.Contains(this))
        {
            throw new DomException("The new child element contains the parent.", "HierarchyRequestError");
        }
        Node? reference = null;
        if (before is { } b)
        {
            if (b.Is1)
            {
                reference = b.As1();
                if (!Contains(reference))
                {
                    throw new DomException("The node before which the new node is to be inserted is not a child of this node.", "NotFoundError");
                }
            }
            else
            {
                reference = b.As2() >= 0 ? Item((uint)b.As2()) : null;
            }
        }
        if (ReferenceEquals(reference, el))
        {
            return;
        }
        var parent = reference?.ParentNode ?? this;
        parent.InsertBefore(el, reference);
    }

    /// <summary>Implements <c>remove(index)</c>: removes that option; a negative or too large index does nothing.</summary>
    protected virtual partial void RemoveCore(int index)
    {
        if (index < 0)
        {
            return;
        }
        Item((uint)index)?.Remove();
    }

    /// <summary>Implements <c>selectedOptions</c>: a live collection of the selected options.</summary>
    public virtual partial HTMLCollection SelectedOptions => _selectedOptions ??= new ComputedHtmlCollection(Ctx, () =>
    {
        NormalizeSelectedness();
        var list = new List<Element>();
        foreach (var o in OptionList())
        {
            if (o.RawSelected)
            {
                list.Add(o);
            }
        }
        return list;
    });

    /// <summary>Implements <c>selectedIndex</c>: the index of the first selected option, or -1.</summary>
    protected virtual partial int SelectedIndexCore
    {
        get
        {
            NormalizeSelectedness();
            var o = OptionList();
            for (int i = 0; i < o.Count; i++)
            {
                if (o[i].RawSelected)
                {
                    return i;
                }
            }
            return -1;
        }
        set
        {
            // A run of the selectedness setting algorithm still owed happens before this, not at the next read: it would undo "none".
            NormalizeSelectedness();
            var o = OptionList();
            foreach (var opt in o)
            {
                opt.ListedIn = this;
                opt.SelectednessOverride = false;
                opt.DirtySelectedness = true;
            }
            if (value >= 0 && value < o.Count)
            {
                o[value].SelectednessOverride = true;
            }
            PushSelectedIndex();
        }
    }

    /// <summary>Implements <c>value</c>: the value of the first selected option; setting selects the first option with that value.</summary>
    protected virtual partial string ValueCore
    {
        get
        {
            NormalizeSelectedness();
            foreach (var o in OptionList())
            {
                if (o.RawSelected)
                {
                    return o.Value;
                }
            }
            return string.Empty;
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            NormalizeSelectedness();
            bool found = false;
            foreach (var o in OptionList())
            {
                o.ListedIn = this;
                if (!found && o.Value == value)
                {
                    o.SelectednessOverride = true;
                    found = true;
                }
                else
                {
                    o.SelectednessOverride = false;
                }
                o.DirtySelectedness = true;
            }
            PushSelectedIndex();
        }
    }

    /// <summary>Implements <c>autocomplete</c>.</summary>
    protected virtual partial string AutocompleteCore
    {
        get => (GetAttribute("autocomplete") ?? string.Empty).Trim(' ', '\t', '\n', '\f', '\r').ToLowerInvariant();
        set => SetAttribute("autocomplete", value);
    }

    /// <summary>Implements <c>showPicker()</c>: needs a user gesture and a picker, so it throws <c>NotAllowedError</c>.</summary>
    public virtual partial void ShowPicker() => throw new DomException("showPicker() requires a user gesture and a picker the host provides.", "NotAllowedError");

    /// <summary>Implements <c>willValidate</c>.</summary>
    public virtual partial bool WillValidate => Validation.WillValidate(this);

    /// <summary>Implements <c>validity</c>.</summary>
    public virtual partial ValidityState Validity => Validation.StateOf(this);

    /// <summary>Implements <c>validationMessage</c>.</summary>
    public virtual partial string ValidationMessage => Validation.Message(this);

    /// <summary>Implements <c>labels</c>.</summary>
    public virtual partial NodeList Labels => Forms.Labels(this);

    /// <summary>Implements <c>checkValidity()</c>.</summary>
    public virtual partial bool CheckValidity() => Validation.Check(this);

    /// <summary>Implements <c>reportValidity()</c>.</summary>
    public virtual partial bool ReportValidity() => Validation.Report(this);

    /// <summary>Implements <c>setCustomValidity(error)</c>.</summary>
    public virtual partial void SetCustomValidity(string error)
    {
        ArgumentNullException.ThrowIfNull(error);
        _customValidity = error;
    }

    internal override string CustomValidityMessage => _customValidity;

    internal override bool IsDisabledFormControl => HasAttribute("disabled") || Forms.IsDisabledByFieldset(MNode);

    internal override bool IsBarredFromValidation => IsDisabledFormControl || Forms.HasDatalistAncestor(MNode);

    internal override ValidationProblems ValidationProblemFlags()
    {
        var flags = _customValidity.Length > 0 ? ValidationProblems.CustomError : ValidationProblems.None;
        if (HasAttribute("required"))
        {
            NormalizeSelectedness();
            var options = OptionList();
            bool anySelected = false;
            for (int i = 0; i < options.Count; i++)
            {
                if (options[i].RawSelected && !(i == 0 && !HasAttribute("multiple") && DisplaySize == 1 && options[i].Value.Length == 0 && ReferenceEquals(options[i].ParentNode, this)))
                {
                    anySelected = true;
                    break;
                }
            }
            if (!anySelected)
            {
                flags |= ValidationProblems.ValueMissing;
            }
        }
        return flags;
    }

    // HTML §4.10.18.? "reset algorithm" for select.
    internal void ResetControl()
    {
        foreach (var o in OptionList())
        {
            o.SelectednessOverride = null;
            o.DirtySelectedness = false;
        }
        _needsNormalize = true;
        NormalizeSelectedness();
        PushSelectedIndex();
    }

    internal void AppendEntries(Fetch.FormData entries)
    {
        var name = GetAttribute("name") ?? string.Empty;
        if (name.Length == 0)
        {
            return;
        }
        NormalizeSelectedness();
        foreach (var o in OptionList())
        {
            if (o.RawSelected && !o.IsOptionDisabled)
            {
                entries.AppendEntry(name, o.Value);
            }
        }
    }
}

/// <summary>The <c>option</c> element (HTML §4.10.10).</summary>
public partial class HTMLOptionElement
{
    internal bool? SelectednessOverride;
    internal bool DirtySelectedness;

    // The select this option was last inserted into (HTML "option insertion steps": only a change of it asks for a reset).
    internal HTMLSelectElement? ListedIn;

    /// <summary>The selectedness: the stored one, else the <c>selected</c> attribute.</summary>
    internal bool RawSelected => SelectednessOverride ?? HasAttribute("selected");

    internal bool IsOptionDisabled => HasAttribute("disabled") || (ParentNode is HTMLOptGroupElement g && g.HasAttribute("disabled"));

    internal HTMLSelectElement? OwnerSelect => ParentNode switch
    {
        HTMLSelectElement s => s,
        HTMLOptGroupElement { ParentNode: HTMLSelectElement s2 } => s2,
        _ => null,
    };

    /// <summary>
    /// The behaviour of <c>new Option(text, value, defaultSelected, selected)</c> (HTML §4.10.10 "named constructor"): an <c>option</c> in
    /// <paramref name="document"/> with the text, optional <c>value</c> attribute and <c>selected</c> state.
    /// </summary>
    /// <param name="document">The document to create it in.</param>
    /// <param name="text">The text content.</param>
    /// <param name="value">The <c>value</c> attribute, or null for none.</param>
    /// <param name="defaultSelected">Sets the <c>selected</c> attribute.</param>
    /// <param name="selected">The selectedness.</param>
    public static HTMLOptionElement Create(Document document, string text = "", string? value = null, bool defaultSelected = false, bool selected = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        var option = (HTMLOptionElement)document.CreateElement("option", null);
        if (text.Length > 0)
        {
            option.AppendChild(document.CreateTextNode(text));
        }
        if (value is not null)
        {
            option.SetAttribute("value", value);
        }
        if (defaultSelected)
        {
            option.SetAttribute("selected", string.Empty);
        }
        option.SelectednessOverride = selected;
        return option;
    }

    /// <summary>Implements <c>form</c>: the form owner of the select the option is in.</summary>
    public virtual partial HTMLFormElement? Form => OwnerSelect?.Form;

    /// <summary>Implements <c>label</c>: the attribute, else the text.</summary>
    protected virtual partial string LabelCore
    {
        get => GetAttribute("label") is { Length: > 0 } l ? l : Text;
        set => SetAttribute("label", value);
    }

    /// <summary>Implements <c>selected</c>: selectedness; setting sets the dirty flag and, in a single-selection select, deselects the others.</summary>
    protected virtual partial bool SelectedCore
    {
        get
        {
            OwnerSelect?.NormalizeSelectedness();
            return RawSelected;
        }
        set
        {
            var s = OwnerSelect;
            s?.NormalizeSelectedness();
            bool was = RawSelected;
            DirtySelectedness = true;
            SelectednessOverride = value;
            if (s is not null)
            {
                ListedIn = s;
                if (value && !s.HasAttribute("multiple"))
                {
                    foreach (var o in s.OptionList())
                    {
                        if (!ReferenceEquals(o, this))
                        {
                            o.SelectednessOverride = false;
                        }
                    }
                }
                // HTML has every assignment ask for a reset; browsers ask only when the selectedness changed, so that unselecting an
                // option that was not selected leaves a select with none as it is.
                if (was != value)
                {
                    s.SelectednessChanged();
                    s.NormalizeSelectedness();
                }

                s.PushSelectedIndex();
            }
        }
    }

    /// <summary>Implements <c>value</c>: the attribute, else the text.</summary>
    protected virtual partial string ValueCore
    {
        get => GetAttribute("value") ?? Text;
        set => SetAttribute("value", value);
    }

    /// <summary>Implements <c>text</c> (HTML §4.10.10): the descendant text outside <c>script</c> elements, white space stripped and collapsed.</summary>
    protected virtual partial string TextCore
    {
        get
        {
            var sb = new StringBuilder();
            Collect(MNode, sb);
            return StripAndCollapse(sb.ToString());
        }
        set => TextContent = value;
    }

    private static void Collect(MutableNode parent, StringBuilder sb)
    {
        for (var c = parent.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Text)
            {
                sb.Append(c.Data);
            }
            else if (c.Kind == NodeKind.Element && !(c.LocalName == "script" && (c.Namespace == ElementNamespace.Html || c.Namespace == ElementNamespace.Svg)))
            {
                Collect(c, sb);
            }
        }
    }

    private static string StripAndCollapse(string s)
    {
        var sb = new StringBuilder();
        bool pending = false;
        foreach (char c in s)
        {
            if (c is ' ' or '\t' or '\n' or '\f' or '\r')
            {
                pending = sb.Length > 0;
            }
            else
            {
                if (pending)
                {
                    sb.Append(' ');
                    pending = false;
                }
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>Implements <c>index</c>: the position in the select's options, 0 without a select.</summary>
    public virtual partial int Index => OwnerSelect is { } s ? Math.Max(0, s.OptionList().IndexOf(this)) : 0;
}

/// <summary>The <c>datalist</c> element (HTML §4.10.9).</summary>
public partial class HTMLDataListElement
{
    private HTMLCollection? _options;

    /// <summary>Implements <c>options</c>: the descendant <c>option</c> elements.</summary>
    public virtual partial HTMLCollection Options => _options ??= LiveHtmlCollection.ForFilter(this, static n => n.Namespace == ElementNamespace.Html && n.LocalName == "option");
}

/// <summary>The live <c>HTMLOptionsCollection</c> of a select.</summary>
internal sealed class OptionsCollection(HTMLSelectElement select) : HTMLOptionsCollection
{
    /// <summary>Implements <c>length</c>.</summary>
    public override uint Length => select.Length;

    /// <summary>Implements <c>item(index)</c>.</summary>
    public override Element? Item(uint index) => select.Item(index);

    /// <summary>Implements <c>namedItem(name)</c>.</summary>
    public override Element? NamedItem(string name) => select.NamedItem(name);

    /// <summary>Implements <c>selectedIndex</c>.</summary>
    protected override int SelectedIndexCore
    {
        get => select.SelectedIndex;
        set => select.SelectedIndex = value;
    }

    /// <summary>Implements <c>add(element, before)</c>.</summary>
    protected override void AddCore(Union<HTMLOptionElement, HTMLOptGroupElement> element, Union<HTMLElement, int>? before) => select.Add(element, before);

    /// <summary>Implements <c>remove(index)</c>.</summary>
    protected override void RemoveCore(int index) => select.Remove(index);
}
