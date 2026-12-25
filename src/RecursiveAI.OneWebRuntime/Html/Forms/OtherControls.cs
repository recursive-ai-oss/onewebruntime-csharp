using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Document = RecursiveAI.OneWebRuntime.Dom.Document;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The <c>textarea</c> element (HTML §4.10.11).</summary>
public partial class HTMLTextAreaElement
{
    private bool _userEdited;
    private string _customValidity = string.Empty;
    private int _selStart, _selEnd;
    private string _selDir = "none";

    // The value lives on the node: its own once the dirty value flag is set, else the child text content (HTML §4.10.11), newlines normalized.
    private string RawValue => MNode.Value;

    private static string NormalizeNewlines(string s) => s.Contains('\r', StringComparison.Ordinal) ? s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : s;

    /// <summary>Implements <c>type</c>: <c>textarea</c>.</summary>
    public virtual partial string Type => "textarea";

    /// <summary>Implements <c>form</c>.</summary>
    public virtual partial HTMLFormElement? Form => Forms.FormOwner(this);

    /// <summary>Implements <c>defaultValue</c>: the child text content.</summary>
    protected virtual partial string DefaultValueCore
    {
        get => TextContent ?? string.Empty;
        set => TextContent = value;
    }

    /// <summary>Implements <c>value</c>: the raw value with line breaks normalized to LF.</summary>
    public virtual partial string Value
    {
        get => NormalizeNewlines(TextControlSync.Shown(this, RawValue));
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            string old = RawValue;
            Run(() => MNode.Value = value);
            _userEdited = false;
            bool changed = NormalizeNewlines(old) != NormalizeNewlines(value);
            if (changed)
            {
                _selStart = _selEnd = Value.Length;
                _selDir = "none";
            }
            TextControlSync.PushValue(this, Value, changed);
        }
    }

    /// <summary>The value of a control whose value was set (by script or the user), else null: what a renderer made later must be told.</summary>
    internal string? DirtyTextValue => MNode.ValueIsDirty ? MNode.Value : null;

    /// <summary>As <see cref="HTMLInputElement.SetValueFromUser"/>, for a textarea.</summary>
    /// <param name="value">The new value.</param>
    public void SetValueFromUser(string value)
    {
        Value = value;
        _userEdited = true;
    }

    /// <summary>Implements <c>textLength</c>: the length of the value in code units.</summary>
    public virtual partial uint TextLength => (uint)Value.Length;

    /// <summary>Implements <c>selectionStart</c>.</summary>
    public virtual partial uint SelectionStart
    {
        get => (uint)Math.Min(_selStart, Value.Length);
        set => SetSelectionRange(value, Math.Max(value, (uint)_selEnd), _selDir);
    }

    /// <summary>Implements <c>selectionEnd</c>.</summary>
    public virtual partial uint SelectionEnd
    {
        get => (uint)Math.Min(_selEnd, Value.Length);
        set => SetSelectionRange((uint)_selStart, value, _selDir);
    }

    /// <summary>Implements <c>selectionDirection</c>.</summary>
    public virtual partial string SelectionDirection
    {
        get => _selDir;
        set => SetSelectionRange((uint)_selStart, (uint)_selEnd, value);
    }

    /// <summary>Implements <c>setSelectionRange(start, end, direction)</c>.</summary>
    public virtual partial void SetSelectionRange(uint start, uint end, string? direction)
    {
        end = Math.Min(end, (uint)Value.Length);
        start = Math.Min(start, end);
        var old = (_selStart, _selEnd, _selDir);
        _selStart = (int)start;
        _selEnd = (int)end;
        _selDir = direction is "forward" or "backward" ? direction : "none";
        TextControlSync.PushSelection(this, _selStart, _selEnd);
        if (old != (_selStart, _selEnd, _selDir))
        {
            TextControlSync.QueueSelect(this);
        }
    }

    /// <summary>Implements <c>setRangeText(replacement)</c>.</summary>
    public virtual partial void SetRangeText(string replacement) => SetRangeText(replacement, (uint)_selStart, (uint)_selEnd, SelectionMode.Preserve);

    /// <summary>Implements <c>setRangeText(replacement, start, end, selectionMode)</c>.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> when start is past end.</exception>
    public virtual partial void SetRangeText(string replacement, uint start, uint end, SelectionMode selectionMode)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (start > end)
        {
            throw new DomException("The provided start value (" + start + ") is larger than the provided end value (" + end + ").", "IndexSizeError");
        }
        string value = Value;
        int s = (int)Math.Min(start, (uint)value.Length), e = (int)Math.Min(end, (uint)value.Length);
        int oldStart = _selStart, oldEnd = _selEnd;
        string updated = string.Concat(value.AsSpan(0, s), replacement, value.AsSpan(e));
        Value = updated;
        int newEnd = s + replacement.Length, delta = replacement.Length - (e - s);
        switch (selectionMode)
        {
            case SelectionMode.Select:
                _selStart = s;
                _selEnd = newEnd;
                break;
            case SelectionMode.Start:
                _selStart = _selEnd = s;
                break;
            case SelectionMode.End:
                _selStart = _selEnd = newEnd;
                break;
            default:
                _selStart = oldStart > e ? oldStart + delta : oldStart > s ? s : oldStart;
                _selEnd = oldEnd > e ? oldEnd + delta : oldEnd > s ? newEnd : oldEnd;
                break;
        }
        TextControlSync.PushSelection(this, _selStart, _selEnd);
        if (_selStart != oldStart || _selEnd != oldEnd)
        {
            TextControlSync.QueueSelect(this);
        }
    }

    /// <summary>Implements <c>select()</c>.</summary>
    public virtual partial void Select()
    {
        // Observed in Chrome 156: select() on a field that is not focused focuses it. Focusing first: it reports the caret the field had.
        Focus(null);
        _selStart = 0;
        _selEnd = Value.Length;
        _selDir = "none";
        TextControlSync.PushSelection(this, _selStart, _selEnd);
        NodeDocument.QueueElementTask(() => Fire.Simple(this, "select", bubbles: true));
    }

    /// <summary>Implements <c>autocomplete</c>.</summary>
    protected virtual partial string AutocompleteCore
    {
        get => (GetAttribute("autocomplete") ?? string.Empty).Trim(' ', '\t', '\n', '\f', '\r').ToLowerInvariant();
        set => SetAttribute("autocomplete", value);
    }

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

    internal override bool IsBarredFromValidation => IsDisabledFormControl || HasAttribute("readonly") || Forms.HasDatalistAncestor(MNode);

    internal override ValidationProblems ValidationProblemFlags()
    {
        var flags = _customValidity.Length > 0 ? ValidationProblems.CustomError : ValidationProblems.None;
        string value = Value;
        if (HasAttribute("required") && value.Length == 0)
        {
            flags |= ValidationProblems.ValueMissing;
        }
        if (MNode.ValueIsDirty && _userEdited && value.Length > 0)
        {
            // The length counts a line break as one code unit, as the API value does.
            if (Reflect.ParseInteger(GetAttribute("maxlength")) is { } max && max >= 0 && value.Length > max)
            {
                flags |= ValidationProblems.TooLong;
            }
            if (Reflect.ParseInteger(GetAttribute("minlength")) is { } min && min >= 0 && value.Length < min)
            {
                flags |= ValidationProblems.TooShort;
            }
        }
        return flags;
    }

    internal void ResetControl()
    {
        Run(() => MNode.ResetFormState());
        _userEdited = false;
        _selStart = _selEnd = Value.Length;
        _selDir = "none";
        TextControlSync.PushValue(this, Value);
    }

    internal void AppendEntries(Fetch.FormData entries)
    {
        var name = GetAttribute("name") ?? string.Empty;
        if (name.Length == 0)
        {
            return;
        }
        entries.AppendEntry(name, Value);
        if (GetAttribute("dirname") is { Length: > 0 } dir)
        {
            entries.AppendEntry(dir, "ltr");
        }
    }
}

/// <summary>The <c>button</c> element (HTML §4.10.6).</summary>
public partial class HTMLButtonElement
{
    private string _customValidity = string.Empty;

    /// <summary>
    /// Whether the button has no <c>type</c> of its own and has <c>command</c> or <c>commandfor</c>: it is then no submit button.
    /// </summary>
    internal bool IsAutoCommandButton => (HasAttribute("command") || HasAttribute("commandfor"))
        && Reflect.GetEnumerated(this, "type", ["submit", "reset", "button"], null, "", "") is "";

    /// <summary>Implements <c>type</c> (HTML §4.10.6): <c>submit</c>, <c>reset</c> or <c>button</c>.</summary>
    protected virtual partial string TypeCore
    {
        get => IsAutoCommandButton ? "button" : Reflect.GetEnumerated(this, "type", ["submit", "reset", "button"], null, "submit", "submit")!;
        set => Reflect.SetString(this, "type", value);
    }

    /// <summary>Implements <c>command</c> (HTML §4.10.18.4 command attribute): the keyword in lower case for a built-in command, the value itself for a custom command (<c>--</c> prefix), otherwise the empty string.</summary>
    protected virtual partial string CommandCore
    {
        get
        {
            string raw = GetAttribute("command") ?? string.Empty;
            string lower = raw.ToLowerInvariant();
            if (lower is "toggle-popover" or "show-popover" or "hide-popover" or "close" or "request-close" or "show-modal")
            {
                return lower;
            }
            return raw.StartsWith("--", StringComparison.Ordinal) ? raw : string.Empty;
        }
        set => SetAttribute("command", value);
    }

    /// <summary>Implements <c>form</c>.</summary>
    public virtual partial HTMLFormElement? Form => Forms.FormOwner(this);

    /// <summary>Implements <c>formAction</c>: the resolved <c>formaction</c> URL, the document URL when absent or empty (HTML §4.10.18.6).</summary>
    protected virtual partial string FormActionCore
    {
        get => string.IsNullOrEmpty(GetAttribute("formaction")) ? NodeDocument.URL : Reflect.GetUrl(this, "formaction");
        set => SetAttribute("formaction", value);
    }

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

    internal override bool IsBarredFromValidation => IsDisabledFormControl || Type != "submit" || Forms.HasDatalistAncestor(MNode);

    internal override ValidationProblems ValidationProblemFlags() => _customValidity.Length > 0 ? ValidationProblems.CustomError : ValidationProblems.None;
}

/// <summary>The <c>fieldset</c> element (HTML §4.10.15).</summary>
public partial class HTMLFieldSetElement
{
    private string _customValidity = string.Empty;
    private HTMLCollection? _elements;

    /// <summary>Implements <c>type</c>: <c>fieldset</c>.</summary>
    public virtual partial string Type => "fieldset";

    /// <summary>Implements <c>form</c>.</summary>
    public virtual partial HTMLFormElement? Form => Forms.FormOwner(this);

    /// <summary>Implements <c>elements</c>: the listed elements that are descendants.</summary>
    public virtual partial HTMLCollection Elements => _elements ??= LiveHtmlCollection.ForListed(this, n => n.Namespace == ElementNamespace.Html && Ctx.Wrap(n) is HTMLElement h && Forms.IsListed(h));

    /// <summary>Implements <c>willValidate</c>: false, a fieldset is barred from constraint validation.</summary>
    public virtual partial bool WillValidate => false;

    /// <summary>Implements <c>validity</c>.</summary>
    public virtual partial ValidityState Validity => Validation.StateOf(this);

    /// <summary>Implements <c>validationMessage</c>.</summary>
    public virtual partial string ValidationMessage => string.Empty;

    /// <summary>Implements <c>checkValidity()</c>: true.</summary>
    public virtual partial bool CheckValidity() => true;

    /// <summary>Implements <c>reportValidity()</c>: true.</summary>
    public virtual partial bool ReportValidity() => true;

    /// <summary>Implements <c>setCustomValidity(error)</c>.</summary>
    public virtual partial void SetCustomValidity(string error)
    {
        ArgumentNullException.ThrowIfNull(error);
        _customValidity = error;
    }

    internal override string CustomValidityMessage => _customValidity;

    internal override bool IsDisabledFormControl => HasAttribute("disabled") || Forms.IsDisabledByFieldset(MNode);
}

/// <summary>The <c>output</c> element (HTML §4.10.12).</summary>
public partial class HTMLOutputElement
{
    private string _customValidity = string.Empty;
    private string? _defaultValueOverride;
    private bool _valueModeValue;

    /// <summary>Implements <c>type</c>: <c>output</c>.</summary>
    public virtual partial string Type => "output";

    /// <summary>Implements <c>form</c>.</summary>
    public virtual partial HTMLFormElement? Form => Forms.FormOwner(this);

    /// <summary>Implements <c>defaultValue</c>.</summary>
    protected virtual partial string DefaultValueCore
    {
        get => _defaultValueOverride ?? TextContent ?? string.Empty;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!_valueModeValue)
            {
                TextContent = value;
            }
            else
            {
                _defaultValueOverride = value;
            }
        }
    }

    /// <summary>Implements <c>value</c>: the text content; setting it enters value mode and replaces the content.</summary>
    protected virtual partial string ValueCore
    {
        get => TextContent ?? string.Empty;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _defaultValueOverride ??= TextContent ?? string.Empty;
            _valueModeValue = true;
            TextContent = value;
        }
    }

    /// <summary>Implements <c>willValidate</c>: false, an output is barred.</summary>
    public virtual partial bool WillValidate => false;

    /// <summary>Implements <c>validity</c>.</summary>
    public virtual partial ValidityState Validity => Validation.StateOf(this);

    /// <summary>Implements <c>validationMessage</c>.</summary>
    public virtual partial string ValidationMessage => string.Empty;

    /// <summary>Implements <c>labels</c>.</summary>
    public virtual partial NodeList Labels => Forms.Labels(this);

    /// <summary>Implements <c>checkValidity()</c>: true.</summary>
    public virtual partial bool CheckValidity() => true;

    /// <summary>Implements <c>reportValidity()</c>: true.</summary>
    public virtual partial bool ReportValidity() => true;

    /// <summary>Implements <c>setCustomValidity(error)</c>.</summary>
    public virtual partial void SetCustomValidity(string error)
    {
        ArgumentNullException.ThrowIfNull(error);
        _customValidity = error;
    }

    internal override string CustomValidityMessage => _customValidity;

    internal void ResetControl()
    {
        var def = DefaultValue;
        _valueModeValue = false;
        _defaultValueOverride = null;
        TextContent = def;
    }
}

/// <summary>The <c>label</c> element (HTML §4.10.4).</summary>
public partial class HTMLLabelElement
{
    /// <summary>Implements <c>form</c>: the form owner of the labeled control.</summary>
    public virtual partial HTMLFormElement? Form => Forms.LabeledControl(this) is { } c ? Forms.FormOwner(c) : null;

    /// <summary>Implements <c>control</c>: the labeled control.</summary>
    public virtual partial HTMLElement? Control => Forms.LabeledControl(this);
}

/// <summary>The <c>legend</c> element (HTML §4.10.16).</summary>
public partial class HTMLLegendElement
{
    /// <summary>Implements <c>form</c>: the form owner of the parent fieldset, null when the parent is not one.</summary>
    public virtual partial HTMLFormElement? Form => ParentNode is HTMLFieldSetElement f ? Forms.FormOwner(f) : null;
}

/// <summary>The <c>meter</c> element (HTML §4.10.14).</summary>
public partial class HTMLMeterElement
{
    private double Num(string attr, double fallback) => Reflect.ParseDouble(GetAttribute(attr)) ?? fallback;

    private double MinValue => Num("min", 0);

    private double MaxValue => Math.Max(Num("max", 1), MinValue);

    private double LowValue => Math.Clamp(Num("low", MinValue), MinValue, MaxValue);

    private double HighValue => Math.Clamp(Num("high", MaxValue), LowValue, MaxValue);

    /// <summary>Implements <c>value</c>: clamped to the range, 0 when absent.</summary>
    protected virtual partial double ValueCore
    {
        get => Math.Clamp(Num("value", 0), MinValue, MaxValue);
        set => Reflect.SetDouble(this, "value", value, Limit.Any);
    }

    /// <summary>Implements <c>min</c>.</summary>
    protected virtual partial double MinCore
    {
        get => MinValue;
        set => Reflect.SetDouble(this, "min", value, Limit.Any);
    }

    /// <summary>Implements <c>max</c>: at least <c>min</c>.</summary>
    protected virtual partial double MaxCore
    {
        get => MaxValue;
        set => Reflect.SetDouble(this, "max", value, Limit.Any);
    }

    /// <summary>Implements <c>low</c>.</summary>
    protected virtual partial double LowCore
    {
        get => LowValue;
        set => Reflect.SetDouble(this, "low", value, Limit.Any);
    }

    /// <summary>Implements <c>high</c>.</summary>
    protected virtual partial double HighCore
    {
        get => HighValue;
        set => Reflect.SetDouble(this, "high", value, Limit.Any);
    }

    /// <summary>Implements <c>optimum</c>: the midpoint when absent.</summary>
    protected virtual partial double OptimumCore
    {
        get => Math.Clamp(Num("optimum", MinValue + (MaxValue - MinValue) / 2), MinValue, MaxValue);
        set => Reflect.SetDouble(this, "optimum", value, Limit.Any);
    }

    /// <summary>Implements <c>labels</c>.</summary>
    public virtual partial NodeList Labels => Forms.Labels(this);
}

/// <summary>The <c>progress</c> element (HTML §4.10.13).</summary>
public partial class HTMLProgressElement
{
    /// <summary>Implements <c>value</c>: 0 when absent or invalid, at most <c>max</c>.</summary>
    protected virtual partial double ValueCore
    {
        get
        {
            double v = Reflect.ParseDouble(GetAttribute("value")) is { } d && d >= 0 ? d : 0;
            return Math.Min(v, Max);
        }
        set
        {
            if (value >= 0)
            {
                Reflect.SetDouble(this, "value", value, Limit.Any);
            }
        }
    }

    /// <summary>Implements <c>position</c>: -1 when indeterminate, else value over max.</summary>
    public virtual partial double Position => Reflect.ParseDouble(GetAttribute("value")) is { } d && d >= 0 ? Math.Min(d, Max) / Max : -1;

    /// <summary>Implements <c>labels</c>.</summary>
    public virtual partial NodeList Labels => Forms.Labels(this);
}

/// <summary>The <c>img</c> element's script-facing state (HTML §4.8.3); loading and decoding are the host's.</summary>
public partial class HTMLImageElement
{
    private ImageStateSnapshot Image => new(Ctx.Images is { } host ? host.Query(MNode) : Ctx.Seams.Images.Query(this));

    private readonly record struct ImageStateSnapshot(Host.ImageState State);

    /// <summary>Implements <c>width</c>: the attribute when it is a valid non-negative integer, else the natural width.</summary>
    protected virtual partial uint WidthCore
    {
        get => Reflect.ParseInteger(GetAttribute("width")) is { } w && w >= 0 && w <= int.MaxValue ? (uint)w : NaturalWidth;
        set => Reflect.SetInteger(this, "width", value, 0, 0, int.MaxValue, Limit.Unsigned);
    }

    /// <summary>Implements <c>height</c>.</summary>
    protected virtual partial uint HeightCore
    {
        get => Reflect.ParseInteger(GetAttribute("height")) is { } h && h >= 0 && h <= int.MaxValue ? (uint)h : NaturalHeight;
        set => Reflect.SetInteger(this, "height", value, 0, 0, int.MaxValue, Limit.Unsigned);
    }

    /// <summary>Implements <c>naturalWidth</c>.</summary>
    public virtual partial uint NaturalWidth => Image.State.NaturalWidth;

    /// <summary>Implements <c>naturalHeight</c>.</summary>
    public virtual partial uint NaturalHeight => Image.State.NaturalHeight;

    /// <summary>Implements <c>complete</c>.</summary>
    public virtual partial bool Complete => Image.State.Complete;

    /// <summary>Implements <c>currentSrc</c>.</summary>
    public virtual partial string CurrentSrc => Image.State.CurrentSrc;

    /// <summary>Implements <c>decode()</c>: the image source decodes; the task faults with <c>EncodingError</c> when it cannot.</summary>
    public virtual partial Task Decode() => Ctx.Images is { } host ? host.Decode(MNode, CancellationToken.None) : Ctx.Seams.Images.Decode(this, CancellationToken.None);
}

/// <summary>The <c>template</c> element's declarative shadow root settings reflect enumerated attributes through the generator.</summary>
public partial class HTMLTemplateElement
{
}
