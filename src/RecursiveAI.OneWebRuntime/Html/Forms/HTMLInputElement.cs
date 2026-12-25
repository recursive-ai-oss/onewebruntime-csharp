using System;
using System.Collections.Generic;
using System.Globalization;
using RecursiveAI.OneHtml;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The <c>input</c> element (HTML §4.10.5): types, value modes and sanitization, checkedness, selection, steps and validation.</summary>
public partial class HTMLInputElement
{
    private string _lastType = "text";
    private bool _typeSeen;
    // The value, its dirty flag and the checkedness live on the node (HTML §4.10.5.4); this is the last value stored while the type had the
    // "value" mode, kept so a change to a type without that mode can move it to the attribute (the node ignores a stored value there).
    private string? _storedValue;
    private bool _userEdited;
    private bool _indeterminate;
    private string _customValidity = string.Empty;
    private int _selStart = -1, _selEnd = -1;
    private string _selDir = "none";

    private string TypeKeyword
    {
        get
        {
            var t = InputTypes.Normalize(GetAttribute("type"));
            if (!_typeSeen)
            {
                _typeSeen = true;
                _lastType = t;
            }
            else if (t != _lastType)
            {
                // The new type is recorded first: the change steps read the type again (through the value length).
                string from = _lastType;
                _lastType = t;
                TypeChanged(from, t);
            }
            return t;
        }
    }

    // HTML §4.10.5.4 "when the type attribute changes state": the value moves between the attribute and the element's own state.
    private void TypeChanged(string from, string to)
    {
        var oldMode = InputTypes.ModeOf(from);
        var newMode = InputTypes.ModeOf(to);
        if (oldMode == ValueMode.Value && newMode is ValueMode.Default or ValueMode.DefaultOn)
        {
            var current = _storedValue ?? GetAttribute("value") ?? string.Empty;
            if (current.Length > 0 || _storedValue is not null)
            {
                SetAttribute("value", current);
            }
        }
        else if (oldMode is ValueMode.Default or ValueMode.DefaultOn && newMode == ValueMode.Value)
        {
            _storedValue = GetAttribute("value") ?? string.Empty;
            Run(() => MNode.Value = _storedValue);
        }
        else if (oldMode == ValueMode.Filename && newMode != ValueMode.Filename)
        {
            _storedValue = null;
            _files = null;
        }
        _userEdited = false;
        if (_selEnd > ValueLength)
        {
            _selEnd = _selStart = ValueLength;
        }
    }

    private int ValueLength => RawValue(TypeKeyword).Length;

    private string Sanitized(string type, string raw) =>
        InputTypes.Sanitize(type, raw, HasAttribute("multiple"), GetAttribute("min"), GetAttribute("max"), GetAttribute("step"));

    // The node's value: the stored value while the dirty flag is up, else the attribute, through the type's sanitization algorithm.
    private string RawValue(string type) => MNode.Value;

    /// <summary>Implements <c>type</c>: the state keyword; unknown values are <c>text</c>.</summary>
    protected virtual partial string TypeCore
    {
        get => TypeKeyword;
        set => SetAttribute("type", value);
    }

    /// <summary>Implements <c>value</c> by the type's value mode (HTML §4.10.5.4).</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when a file input is set to anything but the empty string.</exception>
    protected virtual partial string ValueCore
    {
        get
        {
            var t = TypeKeyword;
            return InputTypes.ModeOf(t) switch
            {
                ValueMode.Value => TextControlSync.Shown(this, RawValue(t)),
                ValueMode.Default => GetAttribute("value") ?? string.Empty,
                ValueMode.DefaultOn => GetAttribute("value") ?? "on",
                // The "filename" mode: a made-up path, so no real one is revealed.
                _ => Files!.Item(0) is { } first ? "C:\\fakepath\\" + first.Name : string.Empty,
            };
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var t = TypeKeyword;
            switch (InputTypes.ModeOf(t))
            {
                case ValueMode.Value:
                    SetValueCore(t, value);
                    break;
                case ValueMode.Filename:
                    if (value.Length != 0)
                    {
                        throw new DomException("This input element accepts a filename, which may only be programmatically set to the empty string.", "InvalidStateError");
                    }
                    _files = null;
                    break;
                default:
                    SetAttribute("value", value);
                    break;
            }
        }
    }

    private void SetValueCore(string type, string value)
    {
        string old = RawValue(type);
        Run(() => MNode.Value = value);
        string current = MNode.Value;
        _storedValue = current;
        _userEdited = false;
        if (current != old)
        {
            _selStart = _selEnd = current.Length;
            _selDir = "none";
        }
        else
        {
            _selEnd = Math.Min(_selEnd, current.Length);
            _selStart = Math.Min(_selStart, _selEnd);
        }
        TextControlSync.PushValue(this, current, changed: current != old);
    }

    /// <summary>The value of a control whose value was set (by script or the user), else null: what a renderer made later must be told.</summary>
    internal string? DirtyTextValue => InputTypes.ModeOf(TypeKeyword) == ValueMode.Value && MNode.ValueIsDirty ? MNode.Value : null;

    /// <summary>
    /// Sets the value as the input layer does for typing or pasting: the dirty value flag is set and the value counts as edited by a user, so
    /// <c>tooLong</c> and <c>tooShort</c> apply. Fires no events; the caller fires <c>input</c> and <c>change</c>.
    /// </summary>
    /// <param name="value">The new value (sanitized by the type).</param>
    public void SetValueFromUser(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var t = TypeKeyword;
        if (InputTypes.ModeOf(t) != ValueMode.Value)
        {
            return;
        }
        SetValueCore(t, value);
        _userEdited = true;
    }

    /// <summary>
    /// Says that the user closed the file picker without choosing (HTML §4.10.5.1.17): fires a trusted <c>cancel</c> event, which bubbles,
    /// at this input, whether or not it is in a document. Does nothing unless the input takes files. Event-loop thread only.
    /// </summary>
    public void CancelFileSelection()
    {
        if (TypeKeyword == "file" && !Disabled)
        {
            Fire.Simple(this, "cancel", bubbles: true);
        }
    }

    /// <summary>Implements <c>checked</c>: checkedness (HTML §4.10.5.4); setting it sets the dirty checkedness flag and unchecks the rest of a radio group.</summary>
    public virtual partial bool Checked
    {
        get => MNode.Checked;
        set => Run(() => MNode.Checked = value);
    }

    /// <summary>Implements <c>indeterminate</c>.</summary>
    public virtual partial bool Indeterminate
    {
        get => _indeterminate;
        set => _indeterminate = value;
    }

    /// <summary>Implements <c>form</c>: the form owner.</summary>
    public virtual partial HTMLFormElement? Form => Forms.FormOwner(this);

    /// <summary>Implements <c>list</c>: the <c>datalist</c> the <c>list</c> attribute names, in the same tree; only for types that use a list.</summary>
    public virtual partial HTMLDataListElement? List
    {
        get
        {
            var id = GetAttribute("list");
            if (id is null || TypeKeyword is "hidden" or "password" or "checkbox" or "radio" or "file" or "submit" or "image" or "reset" or "button")
            {
                return null;
            }
            return Reflect.GetElement(this, "list") as HTMLDataListElement;
        }
    }

    /// <summary>Implements <c>width</c>: only for <c>type=image</c> the attribute (no layout here), else 0.</summary>
    protected virtual partial uint WidthCore
    {
        get => TypeKeyword == "image" ? (uint)Reflect.GetInteger(this, "width", 0, 0, int.MaxValue, Limit.Unsigned) : 0;
        set => Reflect.SetInteger(this, "width", value, 0, 0, int.MaxValue, Limit.Unsigned);
    }

    /// <summary>Implements <c>height</c>: see <see cref="Width"/>.</summary>
    protected virtual partial uint HeightCore
    {
        get => TypeKeyword == "image" ? (uint)Reflect.GetInteger(this, "height", 0, 0, int.MaxValue, Limit.Unsigned) : 0;
        set => Reflect.SetInteger(this, "height", value, 0, 0, int.MaxValue, Limit.Unsigned);
    }

    /// <summary>Implements <c>colorSpace</c>: <c>limited-srgb</c> or <c>display-p3</c>.</summary>
    protected virtual partial string ColorSpaceCore
    {
        get => Reflect.GetEnumerated(this, "colorspace", ["limited-srgb", "display-p3"], null, "limited-srgb", "limited-srgb")!;
        set => SetAttribute("colorspace", value);
    }

    /// <summary>Implements <c>autocomplete</c>: the attribute's tokens in lower case, as the autofill field name list is not modelled further.</summary>
    protected virtual partial string AutocompleteCore
    {
        get => (GetAttribute("autocomplete") ?? string.Empty).Trim(' ', '\t', '\n', '\f', '\r').ToLowerInvariant();
        set => SetAttribute("autocomplete", value);
    }

    /// <summary>Implements <c>formAction</c>: the resolved <c>formaction</c> URL, the document URL when absent or empty (HTML §4.10.18.6).</summary>
    protected virtual partial string FormActionCore
    {
        get => string.IsNullOrEmpty(GetAttribute("formaction")) ? NodeDocument.URL : Reflect.GetUrl(this, "formaction");
        set => SetAttribute("formaction", value);
    }

    // ---- number and date conversions ----

    /// <summary>Implements <c>valueAsNumber</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when setting for a type without a numeric value.</exception>
    public virtual partial double ValueAsNumber
    {
        get
        {
            var t = TypeKeyword;
            return InputTypes.HasNumber(t) && InputTypes.ToNumber(t, RawValue(t)) is { } n ? n : double.NaN;
        }
        set
        {
            var t = TypeKeyword;
            if (!InputTypes.HasNumber(t))
            {
                throw new DomException("This input element does not support Number values.", "InvalidStateError");
            }
            if (double.IsInfinity(value))
            {
                throw new ArgumentException("The provided double value is non-finite.", nameof(value));
            }
            SetValueCore(t, double.IsNaN(value) ? string.Empty : InputTypes.FromNumber(t, value));
        }
    }

    /// <summary>Implements <c>valueAsDate</c>: a <see cref="DateTimeOffset"/> in UTC for date, month, week and time, else null.</summary>
    public virtual partial object? ValueAsDate
    {
        get
        {
            var t = TypeKeyword;
            if (!InputTypes.HasDate(t) || InputTypes.ToNumber(t, RawValue(t)) is not { } n)
            {
                return null;
            }
            double ms = t == "month" ? MonthToMs(n) : n;
            return DateTimeOffset.UnixEpoch.AddMilliseconds(ms);
        }
        set
        {
            var t = TypeKeyword;
            if (!InputTypes.HasDate(t))
            {
                throw new DomException("This input element does not support Date values.", "InvalidStateError");
            }
            if (value is null)
            {
                SetValueCore(t, string.Empty);
                return;
            }
            double ms = value switch
            {
                DateTimeOffset o => (o - DateTimeOffset.UnixEpoch).TotalMilliseconds,
                DateTime d => (d.ToUniversalTime() - DateTime.UnixEpoch).TotalMilliseconds,
                _ => throw new ArgumentException("The provided value is not a Date.", nameof(value)),
            };
            if (double.IsNaN(ms))
            {
                SetValueCore(t, string.Empty);
                return;
            }
            if (t == "month")
            {
                var (y, m, _) = InputTypes.CivilFromDays((long)Math.Floor(ms / 86400000.0));
                ms = (y - 1970) * 12.0 + (m - 1);
            }
            else if (t == "time")
            {
                ms = ((ms % 86400000.0) + 86400000.0) % 86400000.0;
            }
            SetValueCore(t, InputTypes.FromNumber(t, ms));
        }
    }

    private static double MonthToMs(double months)
    {
        long m = (long)months;
        long y = 1970 + (long)Math.Floor(m / 12.0);
        int mo = (int)(m - (y - 1970) * 12) + 1;
        return InputTypes.DaysFromCivil((int)y, mo, 1) * 86400000.0;
    }

    // ---- stepUp and stepDown (HTML §4.10.5.? ) ----

    /// <summary>Implements <c>stepUp(n)</c>.</summary>
    public virtual partial void StepUp(int n) => StepBy(n, up: true);

    /// <summary>Implements <c>stepDown(n)</c>.</summary>
    public virtual partial void StepDown(int n) => StepBy(n, up: false);

    private void StepBy(int n, bool up)
    {
        var t = TypeKeyword;
        if (!InputTypes.HasRange(t))
        {
            throw new DomException("This form element does not have a step.", "InvalidStateError");
        }
        var info = StepInfo.For(t, GetAttribute("min"), GetAttribute("step"), GetAttribute("value"));
        if (info.Step is not { } step)
        {
            throw new DomException("This form element does not have an allowed value step.", "InvalidStateError");
        }
        double? min = InputTypes.ToNumber(t, GetAttribute("min") ?? string.Empty);
        double? max = InputTypes.ToNumber(t, GetAttribute("max") ?? string.Empty);
        if (min is { } mn && max is { } mx)
        {
            if (mn > mx)
            {
                return;
            }
            if (Math.Floor((mx - info.Base) / step) * step + info.Base < mn)
            {
                return;
            }
        }
        double value = ValueAsNumber;
        if (double.IsNaN(value))
        {
            value = 0;
        }
        double before = value;
        double q = (value - info.Base) / step;
        bool aligned = Math.Abs(q - Math.Round(q)) < 1e-9 * Math.Max(1, Math.Abs(q));
        if (!aligned)
        {
            value = info.Base + (up ? Math.Ceiling(q) : Math.Floor(q)) * step;
        }
        else
        {
            value += (up ? 1.0 : -1.0) * step * n;
        }
        if (min is { } lo && value < lo)
        {
            value = info.Base + Math.Ceiling((lo - info.Base) / step - 1e-9) * step;
        }
        if (max is { } hi && value > hi)
        {
            value = info.Base + Math.Floor((hi - info.Base) / step + 1e-9) * step;
        }
        if ((!up && before < value) || (up && value < before))
        {
            return;
        }
        SetValueCore(t, InputTypes.FromNumber(t, value));
    }

    // ---- selection (HTML §4.10.5.? "text entry cursor position") ----

    // Before anything sets it, the cursor sits at the end of the value.
    private int SelStart => _selStart < 0 ? ValueLength : _selStart;

    private int SelEnd => _selEnd < 0 ? ValueLength : _selEnd;

    private bool SelectionApplies => InputTypes.SupportsSelection(TypeKeyword);

    /// <summary>Implements <c>selectionStart</c>: null when the type has no selection.</summary>
    public virtual partial uint? SelectionStart
    {
        get => SelectionApplies ? (uint)Math.Min(SelStart, ValueLength) : null;
        set
        {
            RequireSelection();
            uint v = value ?? 0;
            SelectionRange(v, Math.Max(v, (uint)SelEnd), _selDir);
        }
    }

    /// <summary>Implements <c>selectionEnd</c>.</summary>
    public virtual partial uint? SelectionEnd
    {
        get => SelectionApplies ? (uint)Math.Min(SelEnd, ValueLength) : null;
        set
        {
            RequireSelection();
            SelectionRange((uint)SelStart, value ?? 0, _selDir);
        }
    }

    /// <summary>Implements <c>selectionDirection</c>: <c>forward</c>, <c>backward</c> or <c>none</c>.</summary>
    public virtual partial string? SelectionDirection
    {
        get => SelectionApplies ? _selDir : null;
        set
        {
            RequireSelection();
            SelectionRange((uint)SelStart, (uint)SelEnd, value ?? "none");
        }
    }

    private void RequireSelection()
    {
        if (!SelectionApplies)
        {
            throw new DomException("The input element's type ('" + TypeKeyword + "') does not support selection.", "InvalidStateError");
        }
    }

    private void SelectionRange(uint start, uint end, string direction)
    {
        int len = ValueLength;
        end = Math.Min(end, (uint)len);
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

    /// <summary>Implements <c>setSelectionRange(start, end, direction)</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> when the type has no selection.</exception>
    public virtual partial void SetSelectionRange(uint start, uint end, string? direction)
    {
        RequireSelection();
        SelectionRange(start, end, direction ?? "none");
    }

    /// <summary>Implements <c>setRangeText(replacement)</c>: replaces the selected text.</summary>
    public virtual partial void SetRangeText(string replacement)
    {
        RequireSelection();
        SetRangeTextCore(replacement, (uint)SelStart, (uint)SelEnd, SelectionMode.Preserve);
    }

    /// <summary>Implements <c>setRangeText(replacement, start, end, selectionMode)</c>.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> when <paramref name="start"/> is past <paramref name="end"/>.</exception>
    public virtual partial void SetRangeText(string replacement, uint start, uint end, SelectionMode selectionMode)
    {
        RequireSelection();
        SetRangeTextCore(replacement, start, end, selectionMode);
    }

    private void SetRangeTextCore(string replacement, uint start, uint end, SelectionMode mode)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (start > end)
        {
            throw new DomException("The provided start value (" + start + ") is larger than the provided end value (" + end + ").", "IndexSizeError");
        }
        string value = RawValue(TypeKeyword);
        int s = (int)Math.Min(start, (uint)value.Length), e = (int)Math.Min(end, (uint)value.Length);
        int oldStart = SelStart, oldEnd = SelEnd;
        string updated = string.Concat(value.AsSpan(0, s), replacement, value.AsSpan(e));
        SetValueCore(TypeKeyword, updated);
        int newEnd = s + replacement.Length;
        int delta = replacement.Length - (e - s);
        switch (mode)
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
        _selStart = Math.Min(_selStart, updated.Length);
        _selEnd = Math.Min(_selEnd, updated.Length);
        TextControlSync.PushSelection(this, _selStart, _selEnd);
        if (_selStart != oldStart || _selEnd != oldEnd)
        {
            TextControlSync.QueueSelect(this);
        }
    }

    /// <summary>Implements <c>select()</c>: selects all the text and queues a <c>select</c> event.</summary>
    public virtual partial void Select()
    {
        var t = TypeKeyword;
        if (!InputTypes.SupportsSelect(t))
        {
            return;
        }
        // Observed in Chrome 156: select() on a field that is not focused focuses it (the HTML text does not say so; editors rely on it).
        // Focusing first: it reports the caret the field had, which the selection then replaces.
        Focus(null);
        if (InputTypes.SupportsSelection(t))
        {
            _selStart = 0;
            _selEnd = ValueLength;
            _selDir = "none";
            TextControlSync.PushSelection(this, _selStart, _selEnd);
        }
        NodeDocument.QueueElementTask(() => Fire.Simple(this, "select", bubbles: true));
    }

    /// <summary>Implements <c>showPicker()</c>: needs a user gesture and a picker UI, so it always throws <c>NotAllowedError</c>.</summary>
    public virtual partial void ShowPicker() => throw new DomException("showPicker() requires a user gesture and a picker the host provides.", "NotAllowedError");

    // ---- constraint validation ----

    /// <summary>Implements <c>willValidate</c>.</summary>
    public virtual partial bool WillValidate => Validation.WillValidate(this);

    /// <summary>Implements <c>validity</c>.</summary>
    public virtual partial ValidityState Validity => Validation.StateOf(this);

    /// <summary>Implements <c>validationMessage</c>.</summary>
    public virtual partial string ValidationMessage => Validation.Message(this);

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

    /// <summary>Implements <c>labels</c>: null for <c>type=hidden</c>.</summary>
    public virtual partial NodeList? Labels => TypeKeyword == "hidden" ? null : Forms.Labels(this);

    internal override string CustomValidityMessage => _customValidity;

    internal override bool IsDisabledFormControl => HasAttribute("disabled") || Forms.IsDisabledByFieldset(MNode);

    private static bool ReadOnlyApplies(string t) => t is "text" or "search" or "url" or "tel" or "email" or "password" or "date" or "month" or "week" or "time" or "datetime-local" or "number";

    internal override bool IsBarredFromValidation
    {
        get
        {
            var t = TypeKeyword;
            return t is "hidden" or "reset" or "button" || IsDisabledFormControl || (HasAttribute("readonly") && ReadOnlyApplies(t)) || Forms.HasDatalistAncestor(MNode);
        }
    }

    internal override ValidationProblems ValidationProblemFlags()
    {
        var t = TypeKeyword;
        var flags = ValidationProblems.None;
        if (_customValidity.Length > 0)
        {
            flags |= ValidationProblems.CustomError;
        }
        string value = InputTypes.ModeOf(t) == ValueMode.Value ? RawValue(t) : string.Empty;
        if (HasAttribute("required") && t is not ("hidden" or "range" or "color" or "submit" or "image" or "reset" or "button"))
        {
            bool missing = t switch
            {
                "checkbox" => !Checked,
                "radio" => !RadioGroupHasChecked(),
                "file" => Files!.Length == 0,
                _ => value.Length == 0,
            };
            if (missing)
            {
                flags |= ValidationProblems.ValueMissing;
            }
        }
        if (t == "email" && value.Length > 0)
        {
            bool ok = true;
            foreach (var part in HasAttribute("multiple") ? value.Split(',') : [value])
            {
                ok &= Validation.IsValidEmail(part);
            }
            if (!ok)
            {
                flags |= ValidationProblems.TypeMismatch;
            }
        }
        else if (t == "url" && value.Length > 0 && !(Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme.Length > 0 && value.Contains(':', StringComparison.Ordinal)))
        {
            flags |= ValidationProblems.TypeMismatch;
        }
        if (t is "text" or "search" or "tel" or "url" or "email" or "password")
        {
            var pattern = GetAttribute("pattern");
            if (pattern is not null && value.Length > 0)
            {
                bool ok = true;
                foreach (var part in t == "email" && HasAttribute("multiple") ? value.Split(',') : [value])
                {
                    ok &= Validation.MatchesPattern(pattern, part);
                }
                if (!ok)
                {
                    flags |= ValidationProblems.PatternMismatch;
                }
            }
            if (_userEdited && MNode.ValueIsDirty && value.Length > 0)
            {
                if (Reflect.ParseInteger(GetAttribute("maxlength")) is { } maxLength && maxLength >= 0 && Validation.Length(value) > maxLength)
                {
                    flags |= ValidationProblems.TooLong;
                }
                if (Reflect.ParseInteger(GetAttribute("minlength")) is { } minLength && minLength >= 0 && Validation.Length(value) < minLength)
                {
                    flags |= ValidationProblems.TooShort;
                }
            }
        }
        if (InputTypes.HasRange(t) && value.Length > 0 && InputTypes.ToNumber(t, value) is { } v)
        {
            double? min = InputTypes.ToNumber(t, GetAttribute("min") ?? string.Empty);
            double? max = InputTypes.ToNumber(t, GetAttribute("max") ?? string.Empty);
            bool reversed = t is "time" && min is { } a && max is { } b && a > b;
            if (reversed)
            {
                if (v > max && v < min)
                {
                    flags |= ValidationProblems.RangeUnderflow | ValidationProblems.RangeOverflow;
                }
            }
            else
            {
                if (min is { } lo && v < lo)
                {
                    flags |= ValidationProblems.RangeUnderflow;
                }
                if (max is { } hi && v > hi)
                {
                    flags |= ValidationProblems.RangeOverflow;
                }
            }
            var info = StepInfo.For(t, GetAttribute("min"), GetAttribute("step"), GetAttribute("value"));
            if (info.Step is { } step)
            {
                double q = (v - info.Base) / step;
                if (Math.Abs(q - Math.Round(q)) > 1e-9 * Math.Max(1, Math.Abs(q)))
                {
                    flags |= ValidationProblems.StepMismatch;
                }
            }
        }
        return flags;
    }

    private bool RadioGroupHasChecked()
    {
        if (Checked)
        {
            return true;
        }
        var name = GetAttribute("name");
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }
        var owner = Forms.FormOwner(this);
        var root = MNode.GetRootNode();
        for (var n = root; !n.IsNull; n = DomHost.NextInTree(n, root))
        {
            if (n.Kind == NodeKind.Element && n.LocalName == "input" && n.GetAttribute("name") == name && Ctx.Wrap(n) is HTMLInputElement o
                && o.TypeKeyword == "radio" && o.Checked && ReferenceEquals(Forms.FormOwner(o), owner))
            {
                return true;
            }
        }
        return false;
    }

    // HTML §4.10.18.? "reset algorithm" for input.
    internal void ResetControl()
    {
        _storedValue = null;
        _userEdited = false;
        _files = null;
        Run(() => MNode.ResetFormState());
        _selStart = _selEnd = -1;
        _selDir = "none";
        TextControlSync.PushValue(this, MNode.Value);
    }

    /// <summary>The entry list contribution of an <c>input</c> (HTML §4.10.21.4).</summary>
    internal void AppendEntries(Fetch.FormData entries, HTMLElement? submitter, string encodingName)
    {
        var t = TypeKeyword;
        var name = GetAttribute("name") ?? string.Empty;
        if (t is "submit" or "reset" or "button" || (t == "image" && !ReferenceEquals(submitter, this)))
        {
            if (!ReferenceEquals(submitter, this) || t == "reset" || t == "button")
            {
                return;
            }
        }
        if (t == "image")
        {
            string prefix = name.Length == 0 ? string.Empty : name + ".";
            entries.AppendEntry(prefix + "x", "0");
            entries.AppendEntry(prefix + "y", "0");
            return;
        }
        if (name.Length == 0)
        {
            return;
        }
        if (t is "checkbox" or "radio" && !Checked)
        {
            return;
        }
        if (t == "hidden" && name == "_charset_")
        {
            entries.AppendEntry(name, encodingName);
            return;
        }
        if (t == "file")
        {
            // HTML §4.10.21.4, file state: an entry per selected file, or one empty file when none is selected.
            var files = Files!;
            for (uint i = 0; i < files.Length; i++)
            {
                entries.AppendEntry(name, files.Item(i)!);
            }
            if (files.Length == 0)
            {
                entries.AppendEntry(name, RecursiveAI.OneWebRuntime.Files.File.CreateEmpty());
            }
        }
        else
        {
            entries.AppendEntry(name, Value);
        }
        if (GetAttribute("dirname") is { Length: > 0 } dir && t is "text" or "search" or "tel" or "url" or "email" or "password" && !string.IsNullOrEmpty(dir))
        {
            entries.AppendEntry(dir, "ltr");
        }
    }
}
