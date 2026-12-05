using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using Mut = RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// Implements <c>ElementInternals</c> (HTML 4.13.7): what a custom element's class holds to take part in forms, constraint validation and
/// custom states, over the mutable layer's internals. Obtained once per element from <see cref="HTMLElement.AttachInternals"/>.
/// </summary>
/// <remarks>
/// The form members (<see cref="Form"/>, <see cref="WillValidate"/>, <see cref="Validity"/>, <see cref="ValidationMessage"/>,
/// <see cref="Labels"/>, <see cref="SetValidity(ValidityStateFlags?, string?, HTMLElement?)"/>, <see cref="CheckValidity"/>,
/// <see cref="ReportValidity"/>, <see cref="SetFormValue(string?, string?)"/>) throw <c>NotSupportedError</c> unless the element's class is
/// form-associated. Threading: event-loop thread only.
/// </remarks>
public partial class ElementInternals
{
    private readonly CustomElementsHost _host = null!;
    private readonly Mut.ElementInternals _inner = null!;
    private readonly HTMLElement _element = null!;
    private CustomStateSet? _states;
    private ValidityState? _validity;

    internal ElementInternals(CustomElementsHost host, Mut.ElementInternals inner, HTMLElement element)
        : this()
    {
        _host = host;
        _inner = inner;
        _element = element;
    }

    private MutableNode Node => _host.Bridge.NodeOf(_element);

    private static T Translate<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Mut.DomException e)
        {
            throw RecursiveAI.OneWebRuntime.Dom.DomException.Translate(e);
        }
    }

    /// <summary>
    /// Implements <c>shadowRoot</c>: the element's shadow root, open or closed, when it was attached by the element's own class (while the
    /// element was being constructed or after); null otherwise.
    /// </summary>
    public virtual partial ShadowRoot? ShadowRoot => _host.Bridge.Wrap(_inner.ShadowRoot) as ShadowRoot;

    /// <summary>Implements <c>form</c>: the form owner, or null.</summary>
    public virtual partial HTMLFormElement? Form => Translate(() => _host.Bridge.Wrap(_inner.Form) as HTMLFormElement);

    /// <summary>Implements <c>willValidate</c>: whether the element is a candidate for constraint validation.</summary>
    public virtual partial bool WillValidate => Translate(() => _inner.WillValidate);

    /// <summary>Implements <c>validity</c>: the same object every time.</summary>
    public virtual partial ValidityState Validity =>
        _validity ??= Translate(() =>
        {
            _ = _inner.WillValidate; // throws NotSupportedError for an element that is not form-associated
            return new ValidityState(() => _inner.Validity);
        });

    /// <summary>Implements <c>validationMessage</c>: the message given to <c>setValidity</c>, empty when valid or not a candidate.</summary>
    public virtual partial string ValidationMessage => Translate(() => _inner.WillValidate ? _inner.ValidationMessage : string.Empty);

    /// <summary>Implements <c>labels</c>: the <c>label</c> elements that label the element, in tree order.</summary>
    public virtual partial NodeList Labels =>
        _host.Bridge.CreateNodeList(Translate(() =>
        {
            _ = _inner.WillValidate;
            return LabelLookup.LabelsOf(_host.Core, Node);
        }));

    /// <summary>Implements <c>states</c>: the <c>:state()</c> names of the element; the same object every time.</summary>
    public virtual partial CustomStateSet States => _states ??= new CustomStateSet(_inner.States);

    /// <summary>
    /// Implements <c>setValidity</c>: no flag set (or null flags) makes the element valid; a flag needs a non-empty message (<c>TypeError</c>); the
    /// anchor must be an element inside the element's shadow-including subtree (<c>NotFoundError</c>).
    /// </summary>
    public virtual partial void SetValidity(ValidityStateFlags? flags, string? message, HTMLElement? anchor) =>
        Translate(() =>
        {
            _inner.SetValidity(ToProblems(flags), message, anchor is null ? default : _host.Bridge.NodeOf(anchor));
            return 0;
        });

    /// <summary>Implements <c>checkValidity</c>: false, after firing a cancelable <c>invalid</c> event at the element, when it is a candidate and has a problem.</summary>
    public virtual partial bool CheckValidity() => Check(report: false);

    /// <summary>
    /// Implements <c>reportValidity</c>: as <see cref="CheckValidity"/>; the host has no validation UI to show, so an event nobody cancelled
    /// changes nothing else.
    /// </summary>
    public virtual partial bool ReportValidity() => Check(report: true);

    private bool Check(bool report)
    {
        _ = report;
        if (!Translate(() => _inner.WillValidate) || _inner.IsValid)
        {
            return true;
        }

        // HTML §4.10.18.3: the user agent fires it, so it is a trusted event (a component's listener may check isTrusted to tell it from a script's).
        Fire.Simple(_element, "invalid", bubbles: false, cancelable: true);
        return false;
    }

    /// <summary>
    /// <c>setFormValue(value, state)</c> for string values: sets the value submitted with the form and the state kept for restoring it; with
    /// no state the value is the state. <c>File</c> and <c>FormData</c> values arrive with the File API.
    /// </summary>
    /// <param name="value">The submission value; null for none.</param>
    public void SetFormValue(string? value) => Translate(() =>
    {
        _inner.SetFormValue(value);
        return 0;
    });

    /// <summary>The two-argument <c>setFormValue(value, state)</c> for string values.</summary>
    /// <param name="value">The submission value; null for none.</param>
    /// <param name="state">The state that <c>formStateRestoreCallback</c> receives; null for none.</param>
    public void SetFormValue(string? value, string? state) => Translate(() =>
    {
        _inner.SetFormValue(value, state, stateGiven: true);
        return 0;
    });

    /// <summary>
    /// Implements <c>setFormValue(value, state)</c> (HTML 4.13.7): the submission value and the state kept for restoring the control. A
    /// <c>File</c>, a string or a <c>FormData</c> value is kept as given; a missing state is the value.
    /// </summary>
    public virtual partial void SetFormValue(Union<Files.File, string, Fetch.FormData>? value, Union<Files.File, string, Fetch.FormData>? state) => Translate(() =>
    {
        _inner.SetFormValue(value?.Value, state?.Value, stateGiven: state is not null);
        return 0;
    });

    /// <summary>The value last given to <c>setFormValue</c>, as the form submission reads it.</summary>
    public object? FormValue => _inner.FormValue;

    /// <summary>The state last given to <c>setFormValue</c>.</summary>
    public object? FormState => _inner.FormState;

    private static ValidationProblems ToProblems(ValidityStateFlags? f)
    {
        if (f is null)
        {
            return ValidationProblems.None;
        }

        var r = ValidationProblems.None;
        r |= f.ValueMissing ? ValidationProblems.ValueMissing : 0;
        r |= f.TypeMismatch ? ValidationProblems.TypeMismatch : 0;
        r |= f.PatternMismatch ? ValidationProblems.PatternMismatch : 0;
        r |= f.TooLong ? ValidationProblems.TooLong : 0;
        r |= f.TooShort ? ValidationProblems.TooShort : 0;
        r |= f.RangeUnderflow ? ValidationProblems.RangeUnderflow : 0;
        r |= f.RangeOverflow ? ValidationProblems.RangeOverflow : 0;
        r |= f.StepMismatch ? ValidationProblems.StepMismatch : 0;
        r |= f.BadInput ? ValidationProblems.BadInput : 0;
        r |= f.CustomError ? ValidationProblems.CustomError : 0;
        return r;
    }
}

/// <summary>The label lookup behind <c>ElementInternals.labels</c> (HTML 4.10.4 "labeled control").</summary>
internal static class LabelLookup
{
    /// <summary>The <c>label</c> elements whose labeled control is <paramref name="control"/>, in tree order.</summary>
    public static IReadOnlyList<MutableNode> LabelsOf(Mut.CustomElementRegistry registry, MutableNode control)
    {
        var result = new List<MutableNode>();
        var root = control.GetRootNode();
        Walk(root);
        return result;

        void Walk(MutableNode n)
        {
            for (var c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind != NodeKind.Element)
                {
                    continue;
                }

                if (c.Namespace == ElementNamespace.Html && c.LocalName == "label" && LabeledControl(registry, c) == control)
                {
                    result.Add(c);
                }

                Walk(c);
            }
        }
    }

    private static MutableNode LabeledControl(Mut.CustomElementRegistry registry, MutableNode label)
    {
        if (label.GetAttribute("for") is { } id)
        {
            var target = label.GetRootNode().GetElementById(id);
            return !target.IsNull && IsLabelable(registry, target) ? target : default;
        }

        return FirstLabelableDescendant(registry, label);
    }

    private static MutableNode FirstLabelableDescendant(Mut.CustomElementRegistry registry, MutableNode parent)
    {
        for (var c = parent.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind != NodeKind.Element)
            {
                continue;
            }

            if (IsLabelable(registry, c))
            {
                return c;
            }

            var inner = FirstLabelableDescendant(registry, c);
            if (!inner.IsNull)
            {
                return inner;
            }
        }

        return default;
    }

    private static bool IsLabelable(Mut.CustomElementRegistry registry, MutableNode e)
    {
        if (e.Namespace != ElementNamespace.Html)
        {
            return false;
        }

        return e.LocalName switch
        {
            "button" or "meter" or "output" or "progress" or "select" or "textarea" => true,
            "input" => !string.Equals(e.GetAttribute("type"), "hidden", StringComparison.OrdinalIgnoreCase),
            _ => registry.GetDefinition(e) is { FormAssociated: true } && registry.GetState(e) == CustomElementState.Custom,
        };
    }
}
