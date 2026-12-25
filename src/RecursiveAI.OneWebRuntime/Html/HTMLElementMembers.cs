using System;
using System.Collections.Generic;
using System.Globalization;
using RecursiveAI.OneHtml;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Document = RecursiveAI.OneWebRuntime.Dom.Document;
using Node = RecursiveAI.OneWebRuntime.Dom.Node;
using RecursiveAI.OneHtml.Events;
using OneFocus = RecursiveAI.OneHtml.Events.Focus;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Behaviour of <c>HTMLElement</c> (HTML §3.2.6 and §6): the attributes that need more than reflection, <c>click()</c>, focus and <c>innerText</c>.</summary>
public partial class HTMLElement
{
    /// <summary>The forms that have this element in their past names map (HTML §4.10.3).</summary>
    internal List<WeakReference<HTMLFormElement>>? PastNameOf { get; set; }

    private string? _nonce;
    private string? _nonceAttribute;

    /// <summary>Implements <c>translate</c> (HTML §3.2.6.? ): <c>yes</c> or <c>no</c> on the element or inherited; yes by default.</summary>
    protected virtual partial bool TranslateCore
    {
        get
        {
            for (Element? e = this; e is not null; e = e.ParentElement)
            {
                var v = e.GetAttribute("translate");
                if (v is not null)
                {
                    if (v.Length == 0 || Reflect.AsciiEqualsIgnoreCase(v, "yes"))
                    {
                        return true;
                    }
                    if (Reflect.AsciiEqualsIgnoreCase(v, "no"))
                    {
                        return false;
                    }
                }
            }
            return true;
        }
        set => SetAttribute("translate", value ? "yes" : "no");
    }

    /// <summary>Implements <c>hidden</c> (HTML §6.1): <c>"until-found"</c> as a string, otherwise whether the attribute is present.</summary>
    protected virtual partial Union<bool, double, string>? HiddenCore
    {
        get
        {
            var v = GetAttribute("hidden");
            if (v is not null && Reflect.AsciiEqualsIgnoreCase(v, "until-found"))
            {
                return new Union<bool, double, string>("until-found");
            }
            return new Union<bool, double, string>(v is not null);
        }
        set
        {
            if (value is not { } u)
            {
                RemoveAttribute("hidden");
            }
            else if (u.Is1)
            {
                Reflect.SetBool(this, "hidden", u.As1());
            }
            else if (u.Is2)
            {
                double d = u.As2();
                Reflect.SetBool(this, "hidden", !(d == 0 || double.IsNaN(d)));
            }
            else
            {
                string s = u.As3();
                if (Reflect.AsciiEqualsIgnoreCase(s, "until-found"))
                {
                    SetAttribute("hidden", "until-found");
                }
                else
                {
                    Reflect.SetBool(this, "hidden", s.Length != 0);
                }
            }
        }
    }

    /// <summary>Implements <c>accessKeyLabel</c>: no access key is assigned a label without a keyboard layout, so the empty string.</summary>
    public virtual partial string AccessKeyLabel => string.Empty;

    /// <summary>Implements <c>draggable</c> (HTML §7.11.? ): <c>true</c>/<c>false</c>, else true for <c>img</c> and <c>a</c> with an <c>href</c>.</summary>
    protected virtual partial bool DraggableCore
    {
        get
        {
            var v = GetAttribute("draggable");
            if (v is not null && Reflect.AsciiEqualsIgnoreCase(v, "true"))
            {
                return true;
            }
            if (v is not null && Reflect.AsciiEqualsIgnoreCase(v, "false"))
            {
                return false;
            }
            return this is HTMLImageElement || (this is HTMLAnchorElement && HasAttribute("href"));
        }
        set => SetAttribute("draggable", value ? "true" : "false");
    }

    /// <summary>Implements <c>spellcheck</c>: <c>true</c>/<c>false</c>/empty, else inherited, true by default.</summary>
    protected virtual partial bool SpellcheckCore
    {
        get
        {
            for (Element? e = this; e is not null; e = e.ParentElement)
            {
                var v = e.GetAttribute("spellcheck");
                if (v is not null)
                {
                    if (v.Length == 0 || Reflect.AsciiEqualsIgnoreCase(v, "true"))
                    {
                        return true;
                    }
                    if (Reflect.AsciiEqualsIgnoreCase(v, "false"))
                    {
                        return false;
                    }
                }
            }
            return true;
        }
        set => SetAttribute("spellcheck", value ? "true" : "false");
    }

    /// <summary>Implements <c>autocorrect</c>: on unless the attribute is <c>off</c>.</summary>
    protected virtual partial bool AutocorrectCore
    {
        get => !(GetAttribute("autocorrect") is { } v && Reflect.AsciiEqualsIgnoreCase(v, "off"));
        set => SetAttribute("autocorrect", value ? "on" : "off");
    }

    /// <summary>
    /// Implements <c>nonce</c> (HTML §2.5.? cryptographic nonce, with nonce hiding): the getter returns the element's cryptographic nonce, which
    /// is the <c>nonce</c> content attribute as it was last changed, or the value the setter stored since. The setter never writes the attribute, so
    /// script cannot read a nonce back from the markup after setting it.
    /// </summary>
    public virtual partial string Nonce
    {
        get => _nonce is { } n && string.Equals(_nonceAttribute, GetAttribute("nonce"), StringComparison.Ordinal) ? n : GetAttribute("nonce") ?? string.Empty;
        set
        {
            _nonce = value;
            _nonceAttribute = GetAttribute("nonce");
        }
    }

    internal void HideNonce()
    {
        string nonce = Nonce;
        SetAttribute("nonce", string.Empty);
        _nonce = nonce;
        _nonceAttribute = string.Empty;
    }

    /// <summary>Implements <c>contentEditable</c>: <c>true</c>, <c>false</c>, <c>plaintext-only</c> or <c>inherit</c>.</summary>
    protected virtual partial string ContentEditableCore
    {
        get => EditableState(this) ?? "inherit";
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Reflect.AsciiEqualsIgnoreCase(value, "inherit"))
            {
                RemoveAttribute("contenteditable");
            }
            else if (Reflect.AsciiEqualsIgnoreCase(value, "true") || Reflect.AsciiEqualsIgnoreCase(value, "false") || Reflect.AsciiEqualsIgnoreCase(value, "plaintext-only"))
            {
                SetAttribute("contenteditable", value.ToLowerInvariant());
            }
            else
            {
                throw new DomException("The value provided ('" + value + "') is not one of 'true', 'false', 'plaintext-only', or 'inherit'.", "SyntaxError");
            }
        }
    }

    private static string? EditableState(Element e)
    {
        var v = e.GetAttribute("contenteditable");
        if (v is null)
        {
            return null;
        }
        if (v.Length == 0 || Reflect.AsciiEqualsIgnoreCase(v, "true"))
        {
            return "true";
        }
        if (Reflect.AsciiEqualsIgnoreCase(v, "plaintext-only"))
        {
            return "plaintext-only";
        }
        return Reflect.AsciiEqualsIgnoreCase(v, "false") ? "false" : null;
    }

    /// <summary>Implements <c>isContentEditable</c>: the element's own state, else the parent's, else the document's <c>designMode</c>.</summary>
    public virtual partial bool IsContentEditable
    {
        get
        {
            for (Element? e = this; e is not null; e = e.ParentElement)
            {
                var s = EditableState(e);
                if (s is not null)
                {
                    return s != "false";
                }
            }
            return NodeDocument.DesignMode == "on";
        }
    }

    /// <summary>Implements <c>tabIndex</c> (HTML §6.6.3): the parsed attribute, else 0 for elements that are focusable by default and -1 for the rest.</summary>
    protected virtual partial int TabIndexCore
    {
        get
        {
            var parsed = Reflect.ParseInteger(GetAttribute("tabindex"));
            if (parsed is { } p && p >= int.MinValue && p <= int.MaxValue)
            {
                return (int)p;
            }
            return DefaultTabIndex;
        }
        set => SetAttribute("tabindex", value.ToString(CultureInfo.InvariantCulture));
    }

    private int DefaultTabIndex => this switch
    {
        HTMLAnchorElement or HTMLAreaElement or HTMLButtonElement or HTMLFrameElement or HTMLIFrameElement or HTMLInputElement or HTMLObjectElement or HTMLSelectElement or HTMLTextAreaElement => 0,
        // HTML 6.6.3: only the summary that is the summary of its parent details is focusable by default; a shadow host that delegates
        // focus is not (its tabIndex is -1).
        _ when TogglesDetails => 0,
        _ => -1,
    };

    /// <summary>Whether this is the summary that opens and closes its parent <c>details</c>.</summary>
    internal bool TogglesDetails => LocalName == "summary" && IsSummaryOfParentDetails();

    private bool IsSummaryOfParentDetails()
    {
        if (ParentElement is not HTMLDetailsElement)
        {
            return false;
        }

        for (Node? n = ParentElement.FirstChild; n is not null; n = n.NextSibling)
        {
            if (n is Element e && e.LocalName == "summary" && e.NamespaceURI == "http://www.w3.org/1999/xhtml")
            {
                return ReferenceEquals(e, this);
            }
        }

        return false;
    }

    // ---- innerText and outerText (HTML §3.2.7) ----

    /// <summary>
    /// Implements <c>innerText</c> getter. With a renderer the page host supplies the rendered text; without one the element is "not being
    /// rendered" and the text content is returned, as the specification says for that case.
    /// </summary>
    protected virtual partial string InnerTextCore
    {
        get => Ctx.Seams.Page.RenderedText(this) ?? InnerTextCollection.Collect(this) ?? TextContent ?? string.Empty;
        set => ReplaceWithTextAndBreaks(this, value);
    }

    /// <summary>Implements <c>outerText</c>: as <see cref="InnerText"/> for reading; setting replaces the element.</summary>
    /// <exception cref="DomException"><c>NoModificationAllowedError</c> when the element has no parent.</exception>
    protected virtual partial string OuterTextCore
    {
        get => InnerText;
        set
        {
            var parent = ParentNode ?? throw new DomException("The element has no parent.", "NoModificationAllowedError");
            var next = NextSibling;
            var prev = PreviousSibling;
            var nodes = TextAndBreaks(NodeDocument, value ?? string.Empty);
            if (nodes.Count == 0)
            {
                nodes.Add(NodeDocument.CreateTextNode(string.Empty));
            }
            var fragment = NodeDocument.CreateDocumentFragment();
            foreach (var n in nodes)
            {
                fragment.AppendChild(n);
            }
            parent.ReplaceChild(fragment, this);
            // HTML §3.2.7 outerText setter, steps 7-8: merge the new text with a text sibling on either side.
            MergeText(next?.PreviousSibling);
            MergeText(prev);
        }
    }

    private static void MergeText(Node? node)
    {
        if (node is Text t && t.NextSibling is Text n)
        {
            t.AppendData(n.Data);
            n.ParentNode?.RemoveChild(n);
        }
    }

    private static void ReplaceWithTextAndBreaks(HTMLElement e, string? value)
    {
        var nodes = TextAndBreaks(e.NodeDocument, value ?? string.Empty);
        var list = new List<Union<Node, string>>(nodes.Count);
        foreach (var n in nodes)
        {
            list.Add(new Union<Node, string>(n));
        }
        e.ReplaceChildren(list);
    }

    // HTML §3.2.7 "rules for replacing with ... text": line breaks become br elements, the text between them text nodes.
    private static List<Node> TextAndBreaks(Document doc, string value)
    {
        var result = new List<Node>();
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < value.Length && value[i + 1] == '\n')
                {
                    i++;
                }
                if (text.Length > 0)
                {
                    result.Add(doc.CreateTextNode(text.ToString()));
                    text.Clear();
                }
                result.Add(doc.CreateElement("br", null));
            }
            else
            {
                text.Append(c);
            }
        }
        if (text.Length > 0)
        {
            result.Add(doc.CreateTextNode(text.ToString()));
        }
        return result;
    }

    // ---- click, focus, blur ----

    private bool _clickInProgress;

    /// <summary>
    /// Implements <c>click()</c> (HTML §3.2.6.? ): does nothing for a disabled form control or while a <c>click()</c> of this element is
    /// running; otherwise fires a synthetic <c>click</c> (not trusted) whose activation behaviour runs.
    /// </summary>
    public virtual partial void Click()
    {
        if (_clickInProgress || IsDisabledFormControl)
        {
            return;
        }
        _clickInProgress = true;
        try
        {
            MNode.Click(Ctx.EventHooks);
        }
        finally
        {
            _clickInProgress = false;
        }
    }

    /// <summary>Whether this is a form control that is disabled (including by a disabled fieldset ancestor).</summary>
    internal virtual bool IsDisabledFormControl => IsFormAssociatedCustomElement && (HasAttribute("disabled") || Forms.IsDisabledByFieldset(MNode));

    /// <summary>Implements <c>focus(options)</c> (HTML §6.6.4 "focusing steps" for the element, then the page host moves real focus).</summary>
    public virtual partial void Focus(FocusOptions? options) =>
        FocusingSteps(options?.PreventScroll ?? false, options?.FocusVisible, autofocus: false);

    /// <summary>Implements <c>blur()</c> (HTML §6.6.4 "unfocusing steps").</summary>
    public virtual partial void Blur()
    {
        var before = OneFocus.FocusedElement(Ctx.Document);
        if ((before == MNode || DelegatesTo(before)) && Ctx.InputLayout is { } input)
        {
            // The renderer keeps the editing state of the focused control, so it takes focus away.
            input.Blur();
        }
        else
        {
            OneFocus.Unfocus(MNode, Ctx.HighResNow, Ctx.EventHooks);
        }
        if (!before.IsNull && OneFocus.FocusedElement(Ctx.Document).IsNull)
        {
            Ctx.Seams.Page.FocusChanged(null, true, false);
        }
    }

    // HTML "unfocusing steps": blur() on a shadow host that delegates focus applies to the focused element inside its shadow tree.
    private bool DelegatesTo(MutableNode focused)
    {
        if (!MNode.IsShadowHost || !MNode.ShadowRoot.DelegatesFocus)
        {
            return false;
        }
        MutableNode root = MNode.ShadowRoot;
        for (MutableNode n = focused; !n.IsNull; n = n.Parent.IsNull ? n.Host : n.Parent)
        {
            if (n == root)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The focusing steps: resolves a delegating shadow host to its focus delegate, fires the blur and focus events in the order
    /// UI Events gives, and tells the page host. Returns false when nothing took focus (not focusable, inert, not rendered).
    /// </summary>
    internal bool FocusingSteps(bool preventScroll, bool? focusVisible, bool autofocus)
    {
        var trigger = FocusTrigger.Other;
        if (Ctx.InputLayout is { } input)
        {
            // The renderer owns focus and the caret of the text control that takes it, so focus moves through it; it fires the same events.
            var before = OneFocus.FocusedElement(Ctx.Document);
            if (focusVisible is null && !autofocus && !before.IsNull && Ctx.Wrap(before) is Element previous)
            {
                // Selectors 4 §:focus-visible heuristics: script focus shows the ring when the element that had focus showed it or the new one takes
                // text input; a press that focused a button (no ring) followed by script focus shows none. The renderer alone cannot know what script did.
                focusVisible = this is HTMLInputElement or HTMLTextAreaElement || this is HTMLElement { IsContentEditable: true } || previous.Matches(":focus-visible");
            }
            input.Focus(MNode, preventScroll, focusVisible);
            var after = OneFocus.FocusedElement(Ctx.Document);
            if (after.IsNull && MNode.IsShadowHost && MNode.ShadowRoot.DelegatesFocus
                && OneFocus.FocusDelegate(MNode, trigger, Ctx.EventHooks) is { IsNull: false } delegated)
            {
                // HTML §6.6.3 "focus delegate": the renderer found nothing to focus on the host, so the focus algorithm's delegate is tried.
                input.Focus(delegated, preventScroll, focusVisible);
                after = OneFocus.FocusedElement(Ctx.Document);
            }
            if (after.IsNull || (after == before && after != MNode))
            {
                return false;
            }
        }
        else if (!OneFocus.FocusElement(MNode, trigger, Ctx.HighResNow, Ctx.EventHooks))
        {
            return false;
        }
        var now = (Element?)Ctx.Wrap(OneFocus.FocusedElement(Ctx.Document));
        // HTML §6.6.? "focus-visible": script focus shows the ring when the previously focused element showed it or the new one is a text control.
        bool visible = focusVisible ?? (autofocus || now is HTMLInputElement or HTMLTextAreaElement || now is HTMLElement { IsContentEditable: true } || NodeDocument.LastFocusVisible);
        NodeDocument.LastFocusVisible = visible;
        Ctx.Seams.Page.FocusChanged(now, preventScroll, visible);
        return true;
    }
}
