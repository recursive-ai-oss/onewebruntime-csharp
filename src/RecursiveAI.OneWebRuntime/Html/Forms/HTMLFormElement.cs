using RecursiveAI.OneWebRuntime.Encoding;
using System;
using System.Collections.Generic;
using System.Text;
using RecursiveAI.OneHtml;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Document = RecursiveAI.OneWebRuntime.Dom.Document;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The <c>form</c> element (HTML §4.10.3): owned controls, validation, submission and reset.</summary>
public partial class HTMLFormElement
{
    private FormControlsCollection? _elements;
    private bool _firingSubmission;

    /// <summary>The controls whose form owner is this form, in tree order of the form's tree (HTML §4.10.3 "elements"). Image buttons are left out.</summary>
    internal List<HTMLElement> OwnedControls(bool includeImageButtons)
    {
        var list = new List<HTMLElement>();
        var root = MNode.GetRootNode();
        for (var n = root; !n.IsNull; n = DomHost.NextInTree(n, root))
        {
            if (n.Kind != NodeKind.Element || n.Namespace != ElementNamespace.Html || n == MNode)
            {
                continue;
            }
            if (Ctx.Wrap(n) is HTMLElement h && Forms.IsListed(h) && (includeImageButtons || !(h is HTMLInputElement { Type: "image" })) && Forms.FormOwner(h) is { } owner && ReferenceEquals(owner, this))
            {
                list.Add(h);
            }
        }
        return list;
    }

    /// <summary>Implements <c>action</c>: the resolved <c>action</c>, the document URL when absent or empty.</summary>
    protected virtual partial string ActionCore
    {
        get
        {
            var a = GetAttribute("action");
            return string.IsNullOrEmpty(a) ? NodeDocument.URL : Reflect.GetUrl(this, "action");
        }
        set => SetAttribute("action", value);
    }

    /// <summary>Implements <c>autocomplete</c>: <c>on</c> or <c>off</c>.</summary>
    protected virtual partial string AutocompleteCore
    {
        get => Reflect.AsciiEqualsIgnoreCase(GetAttribute("autocomplete") ?? string.Empty, "off") ? "off" : "on";
        set => SetAttribute("autocomplete", value);
    }

    /// <summary>Implements <c>encoding</c>: the alias of <c>enctype</c>.</summary>
    protected virtual partial string EncodingCore
    {
        get => Enctype;
        set => Enctype = value;
    }

    /// <summary>Implements <c>elements</c>: one live collection.</summary>
    public virtual partial HTMLFormControlsCollection Elements => _elements ??= new FormControlsCollection(Ctx, () =>
    {
        var list = new List<Element>();
        foreach (var c in OwnedControls(includeImageButtons: false))
        {
            list.Add(c);
        }
        return list;
    });

    /// <summary>Implements <c>length</c>: the number of listed controls.</summary>
    public virtual partial uint Length => Elements.Length;

    /// <summary>Implements the indexed getter: the control at <paramref name="index"/> in <c>elements</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The index is past the end (script sees <c>undefined</c>).</exception>
    public virtual partial Element this[uint index] => Elements.Item(index) ?? throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>
    /// Implements the named getter (HTML §4.10.3 "supported property names"): listed controls and <c>img</c> descendants by <c>id</c> or
    /// <c>name</c>; a <see cref="RadioNodeList"/> when several match.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Nothing matches (script sees <c>undefined</c>).</exception>
    public virtual partial Union<RadioNodeList, Element> this[string name]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(name);
            var named = new List<Element>();
            if (name.Length > 0)
            {
                foreach (var e in Elements is FormControlsCollection c ? c.Items : [])
                {
                    if (e.GetAttribute("id") == name || e.GetAttribute("name") == name)
                    {
                        named.Add(e);
                    }
                }
                for (var n = DomHost.NextInTree(MNode, MNode); !n.IsNull; n = DomHost.NextInTree(n, MNode))
                {
                    if (n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName == "img" && (n.GetAttribute("id") == name || n.GetAttribute("name") == name))
                    {
                        named.Add((Element)Ctx.Wrap(n)!);
                    }
                }
            }
            if (named.Count == 0)
            {
                throw new KeyNotFoundException(name);
            }
            if (named.Count == 1)
            {
                return new Union<RadioNodeList, Element>(named[0]);
            }
            return new Union<RadioNodeList, Element>(new RadioNodeListImpl(Ctx, (FormControlsCollection)Elements, name));
        }
    }

    // ---- constraint validation (HTML §4.10.21.? ) ----

    private List<HTMLElement> InvalidControls(out List<bool> canceled)
    {
        var invalid = new List<HTMLElement>();
        canceled = [];
        foreach (var c in OwnedControls(includeImageButtons: true))
        {
            if (!Forms.IsSubmittable(c))
            {
                continue;
            }
            if (!Validation.Check(c, out bool wasCanceled))
            {
                invalid.Add(c);
                canceled.Add(wasCanceled);
            }
        }
        return invalid;
    }

    /// <summary>Implements <c>checkValidity()</c>: fires <c>invalid</c> at every invalid submittable control; true when none is.</summary>
    public virtual partial bool CheckValidity() => InvalidControls(out _).Count == 0;

    /// <summary>Implements <c>reportValidity()</c>: as <see cref="CheckValidity"/>, then focuses the first invalid control whose event was not canceled.</summary>
    public virtual partial bool ReportValidity()
    {
        var invalid = InvalidControls(out var canceled);
        for (int i = 0; i < invalid.Count; i++)
        {
            if (!canceled[i])
            {
                invalid[i].FocusingSteps(preventScroll: false, focusVisible: null, autofocus: false);
                break;
            }
        }
        return invalid.Count == 0;
    }

    // ---- submission (HTML §4.10.21.3 "form submission algorithm") ----

    /// <summary>Implements <c>submit()</c>: submits without validation and without a <c>submit</c> event; the <c>formdata</c> event still fires.</summary>
    public virtual partial void Submit()
    {
        if (!IsConnected)
        {
            return;
        }
        SubmitCore(null, fromSubmitMethod: true, runValidation: false, fireSubmitEvent: false);
    }

    /// <summary>Implements <c>requestSubmit(submitter)</c>: validates (unless <c>novalidate</c>), fires <c>submit</c> and submits unless it is canceled.</summary>
    /// <exception cref="ArgumentException">The submitter is not a submit button (a script <c>TypeError</c>).</exception>
    /// <exception cref="DomException"><c>NotFoundError</c> when the submitter's form owner is another form.</exception>
    public virtual partial void RequestSubmit(HTMLElement? submitter)
    {
        if (submitter is not null)
        {
            if (!IsSubmitButton(submitter))
            {
                throw new ArgumentException("The specified element is not a submit button.", nameof(submitter));
            }
            if (!ReferenceEquals(Forms.FormOwner(submitter), this))
            {
                throw new DomException("The specified element is not owned by this form element.", "NotFoundError");
            }
        }
        if (!IsConnected)
        {
            return;
        }
        SubmitCore(submitter, fromSubmitMethod: false, runValidation: true, fireSubmitEvent: true);
    }

    /// <summary>Whether the element is a submit button: a <c>button</c> of type submit, or an <c>input</c> of type submit or image.</summary>
    internal static bool IsSubmitButton(HTMLElement e) => e switch
    {
        HTMLButtonElement b => b.Type == "submit",
        HTMLInputElement i => i.Type is "submit" or "image",
        _ => false,
    };

    /// <summary>
    /// A submit button was activated: the whole of the submission algorithm, as <c>requestSubmit</c> runs it. Validation and the <c>submit</c>
    /// event have to happen under one "firing submission events" flag, or a handler that calls <c>requestSubmit()</c> submits from inside it.
    /// </summary>
    internal void SubmitFromButton(HTMLElement? submitter)
    {
        if (IsConnected)
        {
            SubmitCore(submitter, fromSubmitMethod: false, runValidation: true, fireSubmitEvent: true);
        }
    }

    private void SubmitCore(HTMLElement? submitter, bool fromSubmitMethod, bool runValidation, bool fireSubmitEvent)
    {
        if (_firingSubmission)
        {
            return;
        }
        _firingSubmission = true;
        try
        {
            if (runValidation)
            {
                bool noValidate = HasAttribute("novalidate") || (submitter is not null && submitter.HasAttribute("formnovalidate"));
                if (!noValidate && !ReportValidity())
                {
                    return;
                }
            }
            if (fireSubmitEvent)
            {
                var e = new SubmitEvent("submit", new SubmitEventInit { Bubbles = true, Cancelable = true, Submitter = submitter });
                if (!Fire.Dispatch(this, e))
                {
                    return;
                }
            }
        }
        finally
        {
            _firingSubmission = false;
        }
        if (!IsConnected)
        {
            return;
        }
        var encoding = SubmissionEncoding();
        var entries = ConstructEntryList(submitter, encoding?.Name ?? "UTF-8");
        if (entries is null)
        {
            return;
        }
        string method = Pick(submitter, "formmethod", "method", ["get", "post", "dialog"], "get");
        if (method == "dialog")
        {
            SubmitDialog(submitter);
            return;
        }
        string enctype = Pick(submitter, "formenctype", "enctype", ["application/x-www-form-urlencoded", "multipart/form-data", "text/plain"], "application/x-www-form-urlencoded");
        string action = submitter?.GetAttribute("formaction") is { Length: > 0 } fa ? Reflect.GetUrl(submitter, "formaction") : Action;
        string target = submitter?.GetAttribute("formtarget") ?? GetAttribute("target") ?? NodeDocument.BaseTarget;
        if (Ctx.Scripting is { } sandboxed && (sandboxed.Sandbox & global::RecursiveAI.OneWebRuntime.Navigation.SandboxFlags.Forms) != 0)
        {
            return;
        }

        if (Ctx.Scripting is { } policed
            && global::RecursiveAI.OneWebRuntime.Url.UrlParser.Parse(action, global::RecursiveAI.OneWebRuntime.Url.UrlParser.Parse(NodeDocument.BaseUrl, null)) is { } record
            && Uri.TryCreate(record.Serialize(), UriKind.Absolute, out Uri? destination) && !policed.AllowsFormAction(destination))
        {
            return;
        }

        if (Ctx.Seams.FormSubmission is NoFormSubmission)
        {
            Navigate(method, action, enctype, target, entries, encoding);
        }
        else
        {
            Ctx.Seams.FormSubmission.Submit(new FormSubmission(this, submitter, method, action, enctype, target, entries.Snapshot()));
        }
    }

    // HTML "picking an encoding for the form": the first encoding accept-charset names, or the document's; null for UTF-8.
    private WebEncoding? SubmissionEncoding()
    {
        if (GetAttribute("accept-charset") is not { } accepted)
        {
            return NodeDocument.UrlEncoding;
        }

        foreach (string label in accepted.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (WebEncoding.ForLabel(label) is { } encoding)
            {
                return Encoders.Output(encoding);
            }
        }

        return null;
    }

    private string Pick(HTMLElement? submitter, string submitterAttr, string formAttr, string[] keywords, string fallback)
    {
        var v = submitter?.GetAttribute(submitterAttr) ?? GetAttribute(formAttr);
        if (v is null)
        {
            return fallback;
        }
        foreach (var k in keywords)
        {
            if (Reflect.AsciiEqualsIgnoreCase(k, v))
            {
                return k;
            }
        }
        return fallback;
    }

    // HTML §4.10.21.3 step "method is dialog": close the nearest ancestor dialog with the submitter's value.
    private void SubmitDialog(HTMLElement? submitter)
    {
        for (Element? e = ParentElement; e is not null; e = e.ParentElement)
        {
            if (e is HTMLDialogElement d)
            {
                // HTML §4.10.21.3, method dialog: an image button gives its click coordinates (0,0 without a pointer), any other submitter its
                // value content attribute, and no value attribute leaves the dialog's return value alone.
                string? result = submitter switch
                {
                    HTMLInputElement i when Reflect.AsciiEqualsIgnoreCase(i.GetAttribute("type") ?? string.Empty, "image") => "0,0",
                    not null => submitter.GetAttribute("value"),
                    _ => null,
                };
                d.Close(result);
                return;
            }
        }
    }

    private bool _constructingEntryList;

    /// <summary>
    /// HTML §4.10.21.4 "constructing the entry list": appends each submittable control's entries in tree order, fires <c>formdata</c> with a
    /// <c>FormData</c> over the same list so listeners can edit it, then normalizes newlines. Returns null when the list is already being
    /// constructed (step 1).
    /// </summary>
    internal Fetch.FormData? ConstructEntryList(HTMLElement? submitter, string encodingName = "UTF-8")
    {
        if (_constructingEntryList)
        {
            return null;
        }
        _constructingEntryList = true;
        var entries = new Fetch.FormData();
        try
        {
            foreach (var c in OwnedControls(includeImageButtons: true))
            {
                if (!Forms.IsSubmittable(c) || Forms.HasDatalistAncestor(c.MNode) || c.IsDisabledFormControl)
                {
                    continue;
                }
                switch (c)
                {
                    case HTMLInputElement i:
                        i.AppendEntries(entries, submitter, encodingName);
                        break;
                    case HTMLSelectElement s:
                        s.AppendEntries(entries);
                        break;
                    case HTMLTextAreaElement t:
                        t.AppendEntries(entries);
                        break;
                    case HTMLElement face when face.FaceInternals is { } internals:
                        // HTML §4.13.7 "form-associated custom element" entries: the submission value under the name attribute.
                        switch (internals.FormValue)
                        {
                            case string text when face.GetAttribute("name") is { Length: > 0 } faceName:
                                entries.AppendEntry(faceName, text);
                                break;
                            case Files.File file when face.GetAttribute("name") is { Length: > 0 } faceName:
                                entries.AppendEntry(faceName, file);
                                break;
                            case Fetch.FormData data:
                                // A FormData value contributes its own entries, under their own names.
                                foreach (var entry in data)
                                {
                                    if (entry.Value.Is1)
                                    {
                                        entries.AppendEntry(entry.Key, entry.Value.As1());
                                    }
                                    else
                                    {
                                        entries.AppendEntry(entry.Key, entry.Value.As2());
                                    }
                                }
                                break;
                        }
                        break;
                    case HTMLButtonElement b when ReferenceEquals(b, submitter) && b.GetAttribute("name") is { Length: > 0 } name:
                        entries.AppendEntry(name, b.Value);
                        break;
                }
            }
            Fire.Dispatch(this, new FormDataEvent("formdata", new FormDataEventInit { Bubbles = true, FormData = entries }));
        }
        finally
        {
            _constructingEntryList = false;
        }
        entries.MapStrings(Crlf);
        return entries;
    }

    private static string Crlf(string s)
    {
        if (s.IndexOfAny(['\r', '\n']) < 0)
        {
            return s;
        }
        var sb = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\r')
            {
                sb.Append("\r\n");
                if (i + 1 < s.Length && s[i + 1] == '\n')
                {
                    i++;
                }
            }
            else if (c == '\n')
            {
                sb.Append("\r\n");
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    // ---- reset (HTML §4.10.21.? ) ----

    /// <summary>Implements <c>reset()</c>: fires a cancelable <c>reset</c> event, then resets the controls unless it was canceled.</summary>
    protected virtual partial void ResetCore()
    {
        if (!IsConnected)
        {
            return;
        }
        if (Fire.Simple(this, "reset", bubbles: true, cancelable: true))
        {
            ResetControls();
        }
    }

    /// <summary>Runs the reset algorithm of every resettable control owned by the form.</summary>
    internal void ResetControls()
    {
        foreach (var c in OwnedControls(includeImageButtons: true))
        {
            switch (c)
            {
                case HTMLInputElement i:
                    i.ResetControl();
                    break;
                case HTMLSelectElement s:
                    s.ResetControl();
                    break;
                case HTMLTextAreaElement t:
                    t.ResetControl();
                    break;
                case HTMLOutputElement o:
                    o.ResetControl();
                    break;
            }
        }
        CustomElementsHost?.Core.ResetForm(MNode);
    }
}
